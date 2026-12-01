using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Queries;
using Hexalith.EventStore.Testing.Fakes;
using Hexalith.Timesheets.Contracts.Commands.TimeEntries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Queries.Reporting;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.Authorization;

using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using NSubstitute;
using Shouldly;

using static Hexalith.Timesheets.IntegrationTests.ProjectWorkflowHostTests;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>Exercises request JSON and discovery through the composed Project workflow routes.</summary>
public sealed class ProjectWorkflowRequestBodyTests
{
    /// <summary>Refuses invalid bodies before reaching workflow services and retains required body discovery.</summary>
    [Fact]
    public async Task InvalidBodiesAreOpaqueAcrossAllRoutesAndRetainDiscovery()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using var root = new WebApplicationFactory<Program>();
        var catalog = new HttpRouteCatalogFixture();
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        var guard = Substitute.For<ITimesheetsAccessGuard>();
        guard.AuthorizeAsync(Arg.Any<TimesheetsAuthorizationRequest>(), Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(TimesheetsAuthorizationDecision.Denied("fixture refusal")));
        using WebApplicationFactory<Program> configured = CreateHost(root, catalog, new InMemoryReadModelStore(), gateway, unavailable: null);
        using WebApplicationFactory<Program> host = configured.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ITimesheetsAccessGuard>();
                services.AddSingleton(guard);
                services.AddEndpointsApiExplorer();
            }));
        using HttpClient client = host.CreateClient();
        var owner = ConnectOwner(host, client, catalog, gateway);
        var capture = Capture();
        (string Pattern, object Command)[] routes =
        [
            ("/api/timesheets/time-entries", capture),
            ("/api/timesheets/time-entries/{id}/submit",
                new SubmitTimeEntriesForApproval(new("submission"), [new(Entry)], TimeEntrySubmissionScope.SelectedEntries)),
            ("/api/timesheets/time-entries/{id}/approve", new ApproveTimeEntry(new(Entry), new("decision"))),
            ("/api/timesheets/time-entries/{id}/corrections", Correction(capture)),
            ("/api/timesheets/approved-ledger", new QueryApprovedTimeLedger { Project = new(Project) })
        ];

        EndpointDataSource endpoints = host.Services.GetRequiredService<EndpointDataSource>();
        ApiDescription[] descriptions = host.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>()
            .ApiDescriptionGroups.Items.SelectMany(group => group.Items).ToArray();

        foreach ((string pattern, object command) in routes)
        {
            Type expectedBody = command.GetType();
            RouteEndpoint endpoint = endpoints.Endpoints.OfType<RouteEndpoint>()
                .Single(item => item.RoutePattern.RawText == pattern);
            IAcceptsMetadata accepts = endpoint.Metadata.GetMetadata<IAcceptsMetadata>().ShouldNotBeNull();
            accepts.RequestType.ShouldBe(expectedBody);
            accepts.IsOptional.ShouldBeFalse();
            accepts.ContentTypes.ShouldBe(["application/json"]);
            ApiDescription description = descriptions.Single(item => item.RelativePath == pattern.TrimStart('/'));
            description.SupportedRequestFormats.Select(format => format.MediaType).ShouldBe(["application/json"]);
            ApiParameterDescription describedBody = description
                .ParameterDescriptions.Single(item => item.Source == BindingSource.Body);
            describedBody.Type.ShouldBe(expectedBody);
            describedBody.IsRequired.ShouldBeTrue();

            string path = pattern.Replace("{id}", Entry, StringComparison.Ordinal);
            string json = JsonSerializer.Serialize(command, ProjectWorkflowHostTests.Json);
            using var document = JsonDocument.Parse(json);
            JsonProperty first = document.RootElement.EnumerateObject().First();
            string duplicate = json.Insert(1, $"{JsonSerializer.Serialize(first.Name.ToUpperInvariant())}:{first.Value.GetRawText()},");
            string nestedDuplicate = json.Insert(1, "\"unrecognized\":{\"field\":1,\"field\":1},");
            foreach ((string body, string mediaType, string? party) in new (string, string, string?)[]
            {
                (duplicate, "application/json", null),
                (nestedDuplicate, "application/json", null),
                ("{", "application/json", null),
                (string.Empty, "application/json", null),
                ("null", "application/json", null),
                (json, "application/json; charset=unsupported", null),
                (json, "application/json", "different-party")
            })
            {
                using var content = new StringContent(body, Encoding.UTF8);
                content.Headers.ContentType = MediaTypeHeaderValue.Parse(mediaType);
                using HttpResponseMessage response = await PostHumanContentAsync(client, path, content, "approver",
                    idempotency: "invalid-body", party: party);
                response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
                response.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
                (await response.Content.ReadAsStringAsync(cancellation)).ShouldBeEmpty();
            }

            // Non-JSON media types do not match Accepts("application/json"), so routing falls back
            // to the SDK's closed fallback policy before reaching the endpoint handler.
            using var nonJsonContent = new StringContent(json, Encoding.UTF8, "text/plain");
            using HttpResponseMessage nonJson = await PostHumanContentAsync(client, path, nonJsonContent, "approver",
                idempotency: "non-json-media-type");
            nonJson.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await nonJson.Content.ReadAsStringAsync(cancellation)).ShouldBeEmpty();

            if (pattern != "/api/timesheets/approved-ledger")
            {
                foreach ((string? key, string[]? keys) in new (string?, string[]?)[]
                {
                    (null, null),
                    ("   ", null),
                    (new string('k', 129), null),
                    (null, ["first-key", "second-key"])
                })
                {
                    using var keyContent = new StringContent(json, Encoding.UTF8, "application/json");
                    using HttpResponseMessage response = await PostHumanContentAsync(client, path, keyContent, "approver",
                        idempotency: key, idempotencyValues: keys);
                    response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
                    response.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
                    (await response.Content.ReadAsStringAsync(cancellation)).ShouldBeEmpty();
                }
            }

            using var anonymousContent = new StringContent(json, Encoding.UTF8, "application/json");
            using HttpResponseMessage anonymous = await client.PostAsync(path, anonymousContent, cancellation);
            anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        foreach ((string mismatchPath, object mismatchBody) in new (string, object)[]
        {
            ($"/api/timesheets/time-entries/{Entry}/submit",
                new SubmitTimeEntriesForApproval(new("submission"), [], TimeEntrySubmissionScope.SelectedEntries)),
            ($"/api/timesheets/time-entries/{Entry}/submit",
                new SubmitTimeEntriesForApproval(new("submission"), [new(Entry), new("other-entry")], TimeEntrySubmissionScope.SelectedEntries)),
            ($"/api/timesheets/time-entries/{Entry}/submit",
                new SubmitTimeEntriesForApproval(new("submission"), [new("other-entry")], TimeEntrySubmissionScope.SelectedEntries)),
            ($"/api/timesheets/time-entries/{Entry}/approve", new ApproveTimeEntry(new("other-entry"), new("decision"))),
            ($"/api/timesheets/time-entries/{Entry}/corrections", Correction(Capture("other-entry")))
        })
        {
            using HttpResponseMessage response = await PostHumanAsync(client, mismatchPath, mismatchBody, "approver",
                idempotency: "path-body-mismatch");
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            response.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
            (await response.Content.ReadAsStringAsync(cancellation)).ShouldBeEmpty();
        }

        guard.ReceivedCalls().ShouldBeEmpty();
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        (await owner.GetEventsAsync(0)).ShouldBeEmpty();

        using HttpResponseMessage supported = await PostHumanContentAsync(client, "/api/timesheets/approved-ledger",
            new StringContent("{}", Encoding.Unicode, "application/json"), "approver");
        supported.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        supported.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        await guard.Received(1).AuthorizeAsync(Arg.Any<TimesheetsAuthorizationRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Refuses Work-filtered ledger queries on both human and SDK surfaces while admitting Project reads.</summary>
    [Fact]
    public async Task LedgerEndpointsRefuseWorkFilterWithEmptyNotFound()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using var root = new WebApplicationFactory<Program>();
        var catalog = new HttpRouteCatalogFixture();
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using WebApplicationFactory<Program> host = CreateHost(root, catalog, new InMemoryReadModelStore(), gateway, unavailable: null);
        using HttpClient client = host.CreateClient();
        await SeedCatalogAsync(host);
        await SeedLedgerAsync(host, requireOwnerHandoff: false);

        using HttpResponseMessage baseline = await PostHumanAsync(client, "/api/timesheets/approved-ledger",
            new QueryApprovedTimeLedger { Project = new(Project) }, "approver");
        baseline.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await baseline.Content.ReadFromJsonAsync<ApprovedTimeLedgerReadModel>(cancellation)).ShouldNotBeNull()
            .Items.ShouldHaveSingleItem().TimeEntryId.Value.ShouldBe(ExistingApprovedEntry);

        foreach (QueryApprovedTimeLedger workQuery in new[]
        {
            new QueryApprovedTimeLedger { Work = new("work-1") },
            new QueryApprovedTimeLedger { Project = new(Project), Work = new("work-1") }
        })
        {
            using HttpResponseMessage human = await PostHumanAsync(client, "/api/timesheets/approved-ledger", workQuery, "approver");
            human.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            human.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
            (await human.Content.ReadAsStringAsync(cancellation)).ShouldBeEmpty();

            QueryResult sdk = await QuerySdkAsync(host, client, catalog, LedgerEnvelope(Tenant, "approver", workQuery));
            sdk.Success.ShouldBeFalse();
            sdk.PayloadBytes.ShouldBeNull();
        }
    }
}
