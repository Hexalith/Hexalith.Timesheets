using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Events;
using Hexalith.EventStore.Contracts.Projections;
using Hexalith.EventStore.Contracts.Queries;
using Hexalith.EventStore.Contracts.Results;
using Hexalith.EventStore.DomainService;
using Hexalith.EventStore.Server.Actors;
using Hexalith.EventStore.Server.DomainServices;
using Hexalith.EventStore.Server.Events;
using Hexalith.EventStore.ServiceDefaults.Authentication;
using Hexalith.EventStore.Testing.Fakes;
using Hexalith.Timesheets.Contracts.Commands.TimeEntries;
using Hexalith.Timesheets.Contracts.Events.ActivityTypes;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Models.ActivityTypes;
using Hexalith.Timesheets.Contracts.Policies;
using Hexalith.Timesheets.Contracts.Queries.Reporting;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Projections.ActivityTypes;
using Hexalith.Timesheets.Projections.ApprovedTimeLedger;
using Hexalith.Timesheets.ReadModels.ActivityTypes;
using Hexalith.Timesheets.ReadModels.ApprovedTimeLedger;
using Hexalith.Timesheets.ReadModels.TimeEntries;
using Hexalith.Timesheets.Server.ApprovalAuthority;
using Hexalith.Timesheets.Server.ApprovedTimeLedger;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.Policies;
using Hexalith.Timesheets.Server.Runtime;
using Hexalith.Timesheets.Server.TimeEntries;
using Hexalith.Timesheets.Server.TimeEntries.Commands;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

using NSubstitute;
using Shouldly;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>Exercises the release composition, mapped SDK endpoints and owner event store together.</summary>
public sealed class ProjectWorkflowHostTests(ProjectWorkflowHostPool hostPool)
    : IClassFixture<ProjectWorkflowHostPool>
{
    /// <summary>Gets the enrolled tenant identifier for Project workflow fixtures.</summary>
    internal const string Tenant = "workflow-tenant";

    /// <summary>Gets the primary Time Entry identifier for Project workflow fixtures.</summary>
    internal const string Entry = "workflow-entry";

    /// <summary>Gets the enrolled Project identifier for Project workflow fixtures.</summary>
    internal const string Project = "workflow-project";

    /// <summary>Gets the secondary seeded Time Entry identifier for Project workflow fixtures.</summary>
    internal const string ExistingApprovedEntry = "existing-approved-entry";

    /// <summary>Gets the seeded Activity Type identifier for Project workflow fixtures.</summary>
    internal const string Activity = "workflow-activity";

    private const string SecretHeader = "workflow-private-transport";
    private static readonly byte[] s_signingKey = Encoding.UTF8.GetBytes(new string('w', 32));

    /// <summary>Gets the web JSON serializer options shared by Project workflow tests.</summary>
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions s_json = Json;
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Validates enabled workflow options before accepting host traffic.</summary>
    [Theory]
    [InlineData("approval")]
    [InlineData("approver-whitespace")]
    [InlineData("tenant-missing")]
    [InlineData("tenant-whitespace")]
    [InlineData("project-missing")]
    [InlineData("project-whitespace")]
    [InlineData("endpoint-missing")]
    [InlineData("endpoint-http")]
    [InlineData("endpoint-userinfo")]
    [InlineData("endpoint-path")]
    [InlineData("endpoint-query")]
    [InlineData("endpoint-fragment")]
    public void EnabledWorkflowWithIncompleteConfigurationFailsStartup(string scenario)
    {
        using var root = new WebApplicationFactory<Program>();
        using WebApplicationFactory<Program> host = CreateHost(root, new(), new(),
            Substitute.For<IEventStoreGatewayClient>(), scenario);
        Should.Throw<OptionsValidationException>(() => host.CreateClient()).Message.ShouldContain("at least one approver");
    }

    /// <summary>Verifies the un-overridden production authority HTTP client disables automatic redirects.</summary>
    [Fact]
    public void AuthorityHttpClientDisablesAutoRedirectByDefault()
    {
        const string ClientName = "TimesheetsProjectWorkflowAuthority";
        using var root = new WebApplicationFactory<Program>();
        using WebApplicationFactory<Program> host = root.WithWebHostBuilder(builder =>
        {
            builder.UseSetting(DaprAppChannelToken.ConfigurationKey, SecretHeader);
            builder.UseSetting("Timesheets:InternalSurface:Port", "0");
            builder.UseSetting("EventStore:DomainService:AppId", "timesheets");
            builder.UseSetting("Authentication:JwtBearer:Issuer", "workflow-test");
            builder.UseSetting("Authentication:JwtBearer:Audience", "workflow-human");
            builder.UseSetting("Authentication:JwtBearer:SigningKey", Encoding.UTF8.GetString(s_signingKey));
            builder.UseSetting("Authentication:JwtBearer:AllowedAlgorithms:0", SecurityAlgorithms.HmacSha256);
            builder.UseSetting("Authentication:JwtBearer:RequireHttpsMetadata", "false");
            builder.UseSetting("Authentication:WorkloadIssuer:Workload", "eventstore");
            builder.UseSetting("Timesheets:ProjectWorkflow:Enabled", "true");
            builder.UseSetting("Timesheets:ProjectWorkflow:TenantId", Tenant);
            builder.UseSetting("Timesheets:ProjectWorkflow:ProjectId", Project);
            builder.UseSetting("Timesheets:ProjectWorkflow:AuthorityGatewayEndpoint", "https://workflow-gateway.example");
            builder.UseSetting("Timesheets:ProjectWorkflow:ApproverPartyIds:0", "approver");
            builder.UseSetting("EventStore:Authentication:Authority", "https://workflow-authority.example/root");
            builder.UseSetting("EventStore:Authentication:TokenEndpoint", "https://workflow-authority.example/root/token");
            builder.UseSetting("EventStore:Authentication:ClientId", "workflow-authority");
            builder.UseSetting("EventStore:Authentication:ClientSecret", "isolated-test-credential");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureServices(services =>
            {
                var store = new InMemoryReadModelStore();
                services.RemoveAll<IReadModelStore>();
                services.RemoveAll<IReadModelBatchStore>();
                services.AddSingleton<IReadModelStore>(store);
                services.AddSingleton<IReadModelBatchStore>(store);
            });
        });
        using IServiceScope scope = host.Services.CreateScope();
        HttpClientFactoryOptions options = scope.ServiceProvider
            .GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>()
            .Get(ClientName);
        HttpMessageHandlerBuilder handlerBuilder = scope.ServiceProvider.GetRequiredService<HttpMessageHandlerBuilder>();
        handlerBuilder.Name = ClientName;
        foreach (Action<HttpMessageHandlerBuilder> configure in options.HttpMessageHandlerBuilderActions)
        {
            configure(handlerBuilder);
        }

        handlerBuilder.PrimaryHandler.ShouldBeOfType<HttpClientHandler>().AllowAutoRedirect.ShouldBeFalse();
    }

    /// <summary>Admits TenantOwner membership and Partial Project admission for both writes and reads.</summary>
    [Theory]
    [InlineData("tenant-owner")]
    [InlineData("project-partial")]
    public async Task AdmittedSiblingAuthorityVariantsAllowCaptureAndLedgerReads(string variant)
    {
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using ProjectWorkflowHostPool.HostLease hostLease = hostPool.Rent(new(), gateway, variant);
        WebApplicationFactory<Program> host = hostLease.Host;
        HttpRouteCatalogFixture catalog = hostLease.Catalog;
        using HttpClient client = host.CreateClient();
        AggregateActor actor = ConnectOwner(host, client, catalog, gateway);
        await SeedCatalogAsync(host);
        await SeedLedgerAsync(host, requireOwnerHandoff: false);

        await SubmitAsync(client, "/api/timesheets/time-entries", Capture(), "contributor");
        (await actor.GetEventsAsync(0)).ShouldHaveSingleItem().EventTypeName.ShouldBe(typeof(StoredTimeEntryRecorded).FullName);

        using HttpResponseMessage human = await PostHumanAsync(client, "/api/timesheets/approved-ledger",
            new QueryApprovedTimeLedger(), "contributor");
        human.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await human.Content.ReadFromJsonAsync<ApprovedTimeLedgerReadModel>(Cancellation)).ShouldNotBeNull()
            .Items.ShouldHaveSingleItem().TimeEntryId.Value.ShouldBe(ExistingApprovedEntry);

        ApprovedTimeLedgerReadModel sdk = ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog,
            LedgerEnvelope(Tenant, "contributor", new QueryApprovedTimeLedger())));
        sdk.Items.ShouldHaveSingleItem().TimeEntryId.Value.ShouldBe(ExistingApprovedEntry);
    }

    /// <summary>Maps observed statuses to an opaque response and offers retries only when recovery is possible.</summary>
    [Theory]
    [InlineData("publication-failed", CommandStatus.PublishFailed, HttpStatusCode.NoContent)]
    [InlineData("publication-unverified", CommandStatus.PublishFailed, HttpStatusCode.GatewayTimeout)]
    [InlineData("publication-retrying", CommandStatus.PublishFailed, HttpStatusCode.ServiceUnavailable)]
    [InlineData("completed-unverified", CommandStatus.Completed, HttpStatusCode.GatewayTimeout)]
    [InlineData("timed-out", CommandStatus.TimedOut, HttpStatusCode.GatewayTimeout)]
    [InlineData("infrastructure-rejected", CommandStatus.Rejected, HttpStatusCode.GatewayTimeout)]
    [InlineData("rejected-without-evidence", CommandStatus.Rejected, HttpStatusCode.GatewayTimeout)]
    [InlineData("infrastructure-retrying", CommandStatus.Rejected, HttpStatusCode.ServiceUnavailable)]
    [InlineData("domain-rejected", CommandStatus.Rejected, HttpStatusCode.NotFound)]
    public async Task CommandStatusReturnsTheMatchingRetryContract(string scenario, CommandStatus observed, HttpStatusCode expected)
    {
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using ProjectWorkflowHostPool.HostLease hostLease = hostPool.Rent(new(), gateway, unavailable: null);
        WebApplicationFactory<Program> host = hostLease.Host;
        HttpRouteCatalogFixture catalog = hostLease.Catalog;
        using HttpClient client = host.CreateClient();
        var publisher = new FakeEventPublisher();
        if (observed == CommandStatus.PublishFailed)
        {
            publisher.SetupFailure();
        }
        CommandStatusQueryResponse? terminal = null;
        AggregateActor actor = ConnectOwner(host, client, catalog, gateway, publisher: publisher, observeStatus: status =>
        {
            terminal = scenario == "publication-failed" || status is null ? status : status with
            {
                Status = observed.ToString(),
                StatusCode = (int)observed,
                EventCount = null,
                CommittedEventSequence = null,
                RejectionEventType = scenario == "domain-rejected" ? "FixtureDomainRejection" : null,
                FailureReason = scenario is "infrastructure-rejected" or "infrastructure-retrying" ? "FixtureInfrastructureFailure" : null,
                Retryable = scenario is "infrastructure-retrying" or "publication-retrying"
            };
            return terminal;
        });
        await SeedCatalogAsync(host);
        _ = await host.Services.GetRequiredService<SharedProjectionEpochCoordinator>().RegisterWriterAsync(
            ApprovedTimeLedgerEpoch.CreateScope(Tenant), ApprovedTimeLedgerEpoch.OrdinaryWriterId, Cancellation);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using HttpResponseMessage response = await PostHumanAsync(client, "/api/timesheets/time-entries",
                Capture(), "contributor", idempotency: "terminal-owner-outcome");
            response.StatusCode.ShouldBe(expected);
            if (expected == HttpStatusCode.ServiceUnavailable)
            {
                response.Headers.RetryAfter?.Delta.ShouldBe(TimeSpan.FromSeconds(1));
            }
            else
            {
                response.Headers.RetryAfter.ShouldBeNull();
            }
            (await response.Content.ReadAsStringAsync(Cancellation)).ShouldBeEmpty();
        }

        terminal.ShouldNotBeNull().Status.ShouldBe(observed.ToString());
        (await actor.GetEventsAsync(0)).ShouldHaveSingleItem().EventTypeName.ShouldBe(typeof(StoredTimeEntryRecorded).FullName);
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Uses the opaque refusal when the submitted command receives a definitive gateway error.</summary>
    [Fact]
    public async Task GatewaySubmitRefusalReturnsOpaqueNotFoundWithoutPollingOrOwnerEffects()
    {
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using ProjectWorkflowHostPool.HostLease hostLease = hostPool.Rent(new(), gateway, unavailable: null);
        WebApplicationFactory<Program> host = hostLease.Host;
        HttpRouteCatalogFixture catalog = hostLease.Catalog;
        using HttpClient client = host.CreateClient();
        AggregateActor actor = ConnectOwner(host, client, catalog, gateway);
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SubmitCommandResponse>(new EventStoreGatewayException(403, "private gateway detail")));
        await SeedCatalogAsync(host);
        _ = await host.Services.GetRequiredService<SharedProjectionEpochCoordinator>().RegisterWriterAsync(
            ApprovedTimeLedgerEpoch.CreateScope(Tenant), ApprovedTimeLedgerEpoch.OrdinaryWriterId, Cancellation);

        for (int attempt = 0; attempt < 2; attempt++)
        {
            using HttpResponseMessage response = await PostHumanAsync(client, "/api/timesheets/time-entries",
                Capture(), "contributor", idempotency: "refused-submit");
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            response.Headers.RetryAfter.ShouldBeNull();
            (await response.Content.ReadAsStringAsync(Cancellation)).ShouldBeEmpty();
        }

        (await actor.GetEventsAsync(0)).ShouldBeEmpty();
        await gateway.Received(2).GetWorkloadCommandStatusAsync(Tenant, Arg.Any<string>(), Arg.Any<CancellationToken>());
        await gateway.Received(2).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Rejects values that cannot be projected before storing capture or correction evidence.</summary>
    [Fact]
    public async Task LedgerIncompatibleCaptureAndCorrectionValuesLeaveOwnerHistoryUnchanged()
    {
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using ProjectWorkflowHostPool.HostLease hostLease = hostPool.Rent(new(), gateway, unavailable: null);
        WebApplicationFactory<Program> host = hostLease.Host;
        HttpRouteCatalogFixture catalog = hostLease.Catalog;
        using HttpClient client = host.CreateClient();
        AggregateActor actor = ConnectOwner(host, client, catalog, gateway, ownerSeed: ApprovedOwnerEvents(Entry, "contributor"));
        await SeedCatalogAsync(host);
        _ = await host.Services.GetRequiredService<SharedProjectionEpochCoordinator>().RegisterWriterAsync(
            ApprovedTimeLedgerEpoch.CreateScope(Tenant), ApprovedTimeLedgerEpoch.OrdinaryWriterId, Cancellation);

        const string capturePath = "/api/timesheets/time-entries";
        RecordTimeEntry capture = Capture();
        await AssertHumanRefusalAsync(client, capturePath, capture with { ServiceDate = default }, "contributor",
            requestKey: "capture-missing-date");
        await AssertHumanRefusalAsync(client, capturePath, capture with { BillableState = (BillableState)999 }, "contributor",
            requestKey: "capture-undefined-billable");
        foreach ((string field, AiEffortMetrics? metrics, TimeEntryComment? comment) in InvalidOptionalLedgerValues())
        {
            await AssertHumanRefusalAsync(client, capturePath, capture with { AiMetrics = metrics, Comment = comment },
                "contributor", requestKey: $"capture-undefined-{field}");
        }
        (await actor.GetEventsAsync(0)).ShouldBeEmpty();

        for (int index = 0; index < 3; index++)
        {
            await SeedOwnerAsync(actor, index);
        }

        string correctionPath = $"/api/timesheets/time-entries/{Entry}/corrections";
        CorrectApprovedTimeEntry correction = Correction(capture);
        await AssertHumanRefusalAsync(client, correctionPath, correction with { ServiceDate = default }, "approver",
            requestKey: "correction-missing-date");
        await AssertHumanRefusalAsync(client, correctionPath, correction with { BillableState = (BillableState)999 }, "approver",
            requestKey: "correction-undefined-billable");
        await AssertHumanRefusalAsync(client, correctionPath,
            correction with { ContributorCategory = (ContributorCategory)999 }, "approver", requestKey: "correction-undefined-category");
        foreach ((string field, AiEffortMetrics? metrics, TimeEntryComment? comment) in InvalidOptionalLedgerValues())
        {
            await AssertHumanRefusalAsync(client, correctionPath, correction with { AiMetrics = metrics, Comment = comment },
                "approver", requestKey: $"correction-undefined-{field}");
        }
        (await actor.GetEventsAsync(0)).Length.ShouldBe(3);
        await SubmitAsync(client, correctionPath, correction with
        {
            ContributorCategory = ContributorCategory.AutomatedAgent,
            AiMetrics = AiEffortMetrics.Unavailable,
            Comment = new("Valid evidence", TimeEntryCommentPolicy.SensitiveDefault)
        }, "approver");
        (await actor.GetEventsAsync(0)).Length.ShouldBe(4);
    }

    private static (string Field, AiEffortMetrics? Metrics, TimeEntryComment? Comment)[] InvalidOptionalLedgerValues()
    {
        AiEffortMetrics metrics = AiEffortMetrics.Unavailable;
        TimeEntryCommentPolicy policy = TimeEntryCommentPolicy.SensitiveDefault;
        const TimesheetsCommentPolicyDecision undefinedDecision = (TimesheetsCommentPolicyDecision)999;
        return
        [
            ("metric-availability", metrics with { Availability = (AiMetricAvailability)999 }, null),
            ("metric-token-availability", metrics with { TokenAvailability = (AiTokenMetricAvailability)999 }, null),
            ("metric-source", metrics with
            {
                Source = AiEffortMetricSourceMetadata.Unavailable with { SourceCategory = (AiEffortMetricSourceCategory)999 }
            }, null),
            ("comment-internal-display", null, new("Evidence", policy with { InternalDisplay = undefinedDecision })),
            ("comment-export-inclusion", null, new("Evidence", policy with { ExportInclusion = undefinedDecision })),
            ("comment-support-diagnostics", null, new("Evidence", policy with { SupportDiagnostics = undefinedDecision })),
            ("comment-retention-category", null, new("Evidence", policy with { RetentionCategory = (TimesheetsEvidenceRetentionCategory)999 }))
        ];
    }

    /// <summary>Uses the kernel's configured policy outside the enrolled Project request scope.</summary>
    [Fact]
    public async Task ProjectEvidencePolicyIsScopedToTheEnrolledWorkflow()
    {
        using var root = new WebApplicationFactory<Program>();
        var kernel = new TimesheetsEvidencePolicyOptions
        {
            LegalHoldPolicyConfigured = true,
            TenantRetentionOverridePolicyConfigured = true
        };
        using WebApplicationFactory<Program> host = CreateHost(root, new(), new(), Substitute.For<IEventStoreGatewayClient>(),
            unavailable: null, kernelOptions: kernel);
        using HttpClient client = host.CreateClient();
        var evaluator = host.Services.GetRequiredService<ITimesheetsPolicyEvaluator>();
        var enrolled = TimesheetsRequestContext.ForProjectWorkflow(new(Tenant), new("contributor"), "workflow-policy");
        var request = new TimesheetsAuthorizationRequest(enrolled, TimesheetsOperation.Command) { Project = new(Project) };
        (await evaluator.EvaluateAsync(request, Cancellation)).IsAllowed.ShouldBeTrue();
        foreach (TimesheetsAuthorizationRequest fallback in new[]
        {
            request with { Context = new(new(Tenant), new("contributor"), "unscoped-policy") },
            request with { Context = TimesheetsRequestContext.ForProjectWorkflow(new("different-tenant"), new("contributor"), "foreign-policy") },
            request with { Project = new("different-project") },
            request with { Work = new("different-work") }
        })
        {
            TimesheetsPolicyEvaluationResult result = await evaluator.EvaluateAsync(fallback, Cancellation);
            result.IsAllowed.ShouldBeFalse();
            result.DenialCategory.ShouldBe(TimesheetsDenialCategory.CommentPolicyMissing);
        }
    }

    /// <summary>Refuses unusable entry identifiers before calling the EventStore gateway.</summary>
    [Theory]
    [InlineData("bad/owner")]
    [InlineData("badümer")]
    [InlineData("-owner")]
    [InlineData("owner.")]
    [InlineData("finance-export-01ARZ3NDEKTSV4RRFFQ69G5FAV")]
    [InlineData(null)]
    public async Task InvalidOwnerIsRefusedBeforeDispatch(string? owner)
    {
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using ProjectWorkflowHostPool.HostLease hostLease = hostPool.Rent(new(), gateway, unavailable: null);
        WebApplicationFactory<Program> host = hostLease.Host;
        HttpRouteCatalogFixture catalog = hostLease.Catalog;
        using HttpClient client = host.CreateClient();
        AggregateActor actor = ConnectOwner(host, client, catalog, gateway);
        await SeedCatalogAsync(host);
        _ = await host.Services.GetRequiredService<SharedProjectionEpochCoordinator>().RegisterWriterAsync(
            ApprovedTimeLedgerEpoch.CreateScope(Tenant), ApprovedTimeLedgerEpoch.OrdinaryWriterId, Cancellation);
        await AssertHumanRefusalAsync(client, "/api/timesheets/time-entries", Capture(owner ?? new string('a', 257)),
            "contributor", requestKey: "invalid-owner");
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        (await actor.GetEventsAsync(0)).ShouldBeEmpty();
    }

    /// <summary>Refuses well-formed JSON whose nested identifier cannot be constructed.</summary>
    [Fact]
    public async Task InvalidNestedIdentifierIsRefusedWithoutDispatchOrDisclosure()
    {
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using ProjectWorkflowHostPool.HostLease hostLease = hostPool.Rent(new(), gateway, unavailable: null);
        WebApplicationFactory<Program> host = hostLease.Host;
        HttpRouteCatalogFixture catalog = hostLease.Catalog;
        using HttpClient client = host.CreateClient();
        AggregateActor actor = ConnectOwner(host, client, catalog, gateway);
        await SeedCatalogAsync(host);
        await SeedLedgerAsync(host, requireOwnerHandoff: false);

        string entryPath = $"/api/timesheets/time-entries/{Entry}";
        RecordTimeEntry capture = Capture();
        (string Path, object Body, string Reference, string Property)[] requests =
        [
            ("/api/timesheets/time-entries", capture, "contributor", "partyId"),
            ($"{entryPath}/submit", new SubmitTimeEntriesForApproval(new("submission"), [new(Entry)], TimeEntrySubmissionScope.SelectedEntries),
                "timeEntrySubmissionId", "value"),
            ($"{entryPath}/approve", new ApproveTimeEntry(new(Entry), new("decision")), "timeEntryApprovalDecisionId", "value"),
            ($"{entryPath}/corrections", Correction(capture), "timeEntryCorrectionId", "value"),
            ("/api/timesheets/approved-ledger", new QueryApprovedTimeLedger { Project = new(Project) }, "project", "projectId")
        ];
        foreach ((string path, object body, string reference, string property) in requests)
        {
            JsonObject invalid = JsonSerializer.SerializeToNode(body, s_json)!.AsObject();
            invalid[reference]![property] = " ";
            await AssertHumanRefusalAsync(client, path, invalid, "approver", requestKey: "invalid-nested-id");
        }

        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        (await actor.GetEventsAsync(0)).ShouldBeEmpty();
    }

    /// <summary>Rejects a bearer subject reserved for workload authentication before accepting human workflow requests.</summary>
    [Fact]
    public async Task WorkloadSubjectCannotSubmitOrReadThroughTheHumanWorkflow()
    {
        const string workload = "workload:eventstore";
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using ProjectWorkflowHostPool.HostLease hostLease = hostPool.Rent(new(), gateway, unavailable: null);
        WebApplicationFactory<Program> host = hostLease.Host;
        HttpRouteCatalogFixture catalog = hostLease.Catalog;
        using HttpClient client = host.CreateClient();
        AggregateActor actor = ConnectOwner(host, client, catalog, gateway);
        await SeedCatalogAsync(host);
        await RebuildLedgerAsync(host, ExistingApprovedEntry, FixtureLedgerEvents(ExistingApprovedEntry, workload));

        await AssertHumanRefusalAsync(client, "/api/timesheets/time-entries", Capture() with { Contributor = new(workload) },
            workload, requestKey: "workload-subject");
        await AssertHumanRefusalAsync(client, "/api/timesheets/approved-ledger", new QueryApprovedTimeLedger(), workload);
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        (await actor.GetEventsAsync(0)).ShouldBeEmpty();
    }

    /// <summary>Read-only tenant membership permits the contributor's ledger read and blocks capture.</summary>
    [Fact]
    public async Task TenantReaderCanReadOwnLedgerButCannotWrite()
    {
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using ProjectWorkflowHostPool.HostLease hostLease = hostPool.Rent(new(), gateway, "tenant-reader");
        WebApplicationFactory<Program> host = hostLease.Host;
        HttpRouteCatalogFixture catalog = hostLease.Catalog;
        using HttpClient client = host.CreateClient();
        AggregateActor actor = ConnectOwner(host, client, catalog, gateway);
        await SeedCatalogAsync(host);
        await SeedLedgerAsync(host, requireOwnerHandoff: false);
        await AssertHumanRefusalAsync(client, "/api/timesheets/time-entries", Capture(), "contributor", requestKey: "reader-write");
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        (await actor.GetEventsAsync(0)).ShouldBeEmpty();
        using HttpResponseMessage response = await PostHumanAsync(client, "/api/timesheets/approved-ledger",
            new QueryApprovedTimeLedger(), "contributor");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<ApprovedTimeLedgerReadModel>(Cancellation)).ShouldNotBeNull()
            .Items.ShouldHaveSingleItem().Contributor.PartyId.ShouldBe("contributor");
    }

    /// <summary>Rejects a configured approver's own entry and allows another approver after Activity Type deactivation.</summary>
    [Fact]
    public async Task SubmittedEntryCanBeApprovedAfterItsActivityTypeIsDeactivated()
    {
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using ProjectWorkflowHostPool.HostLease hostLease = hostPool.Rent(new(), gateway, unavailable: null,
            contributorIsApprover: true);
        WebApplicationFactory<Program> host = hostLease.Host;
        HttpRouteCatalogFixture catalog = hostLease.Catalog;
        using HttpClient client = host.CreateClient();
        AggregateActor actor = ConnectOwner(host, client, catalog, gateway);
        await SeedCatalogAsync(host);
        _ = await host.Services.GetRequiredService<SharedProjectionEpochCoordinator>().RegisterWriterAsync(
            ApprovedTimeLedgerEpoch.CreateScope(Tenant), ApprovedTimeLedgerEpoch.OrdinaryWriterId, Cancellation);
        await SubmitAsync(client, "/api/timesheets/time-entries", Capture(), "contributor");
        await SubmitAsync(client, $"/api/timesheets/time-entries/{Entry}/submit",
            new SubmitTimeEntriesForApproval(new("submission"), [new(Entry)], TimeEntrySubmissionScope.SelectedEntries), "contributor");
        await DeactivateActivityAsync(host);

        string path = $"/api/timesheets/time-entries/{Entry}/approve";
        var approval = new ApproveTimeEntry(new(Entry), new("decision"));
        await AssertHumanRefusalAsync(client, path, approval, "contributor", requestKey: "self-approval");
        (await actor.GetEventsAsync(0)).Length.ShouldBe(2);
        await SubmitAsync(client, path, approval, "approver");
        (await actor.GetEventsAsync(0)).Select(item => item.EventTypeName).ShouldBe(
            [typeof(StoredTimeEntryRecorded).FullName!, typeof(StoredTimeEntrySubmitted).FullName!, typeof(StoredTimeEntryApproved).FullName!]);
    }

    /// <summary>Refuses submission when current Project policy excludes the entry's still-active Activity Type.</summary>
    [Fact]
    public async Task SubmissionRefusesAnActiveActivityTypeExcludedByCurrentProjectPolicy()
    {
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using var logs = new ExternalContributionConfirmationPersistenceTests.TestLoggerProvider();
        using ProjectWorkflowHostPool.HostLease hostLease = hostPool.Rent(new(), gateway, unavailable: null, logger: logs);
        WebApplicationFactory<Program> host = hostLease.Host;
        HttpRouteCatalogFixture catalog = hostLease.Catalog;
        using HttpClient client = host.CreateClient();
        AggregateActor actor = ConnectOwner(host, client, catalog, gateway);
        await SeedCatalogAsync(host);
        var coordinator = host.Services.GetRequiredService<SharedProjectionEpochCoordinator>();
        _ = await coordinator.RegisterWriterAsync(ApprovedTimeLedgerEpoch.CreateScope(Tenant),
            ApprovedTimeLedgerEpoch.OrdinaryWriterId, Cancellation);
        await SubmitAsync(client, "/api/timesheets/time-entries", Capture(), "contributor");

        await RestrictActiveActivityAsync(host, coordinator);
        await AssertHumanRefusalAsync(client, $"/api/timesheets/time-entries/{Entry}/submit",
            new SubmitTimeEntriesForApproval(new("submission"), [new(Entry)], TimeEntrySubmissionScope.SelectedEntries),
            "contributor", requestKey: "submit-disallowed-activity");
        (await actor.GetEventsAsync(0)).ShouldHaveSingleItem().EventTypeName.ShouldBe(typeof(StoredTimeEntryRecorded).FullName);
        logs.MessagesFor(typeof(ProjectTimeEntryEventStoreReceiver).FullName!).ShouldHaveSingleItem()
            .ShouldContain("decision=activity-type");
    }

    /// <summary>Refuses capture and correction when fresh Project policy excludes a still-active Activity Type.</summary>
    [Fact]
    public async Task CaptureAndCorrectionRefuseAnActiveActivityTypeExcludedByCurrentProjectPolicy()
    {
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using ProjectWorkflowHostPool.HostLease hostLease = hostPool.Rent(new(), gateway, unavailable: null);
        WebApplicationFactory<Program> host = hostLease.Host;
        HttpRouteCatalogFixture catalog = hostLease.Catalog;
        using HttpClient client = host.CreateClient();
        AggregateActor actor = ConnectOwner(host, client, catalog, gateway, ownerSeed: ApprovedOwnerEvents(Entry, "contributor"));
        await SeedCatalogAsync(host);
        var coordinator = host.Services.GetRequiredService<SharedProjectionEpochCoordinator>();
        _ = await coordinator.RegisterWriterAsync(ApprovedTimeLedgerEpoch.CreateScope(Tenant),
            ApprovedTimeLedgerEpoch.OrdinaryWriterId, Cancellation);
        await RestrictActiveActivityAsync(host, coordinator);

        RecordTimeEntry capture = Capture();
        await AssertHumanRefusalAsync(client, "/api/timesheets/time-entries", capture, "contributor", requestKey: "capture-disallowed-activity");
        (await actor.GetEventsAsync(0)).ShouldBeEmpty();

        for (int index = 0; index < 3; index++)
        {
            await SeedOwnerAsync(actor, index);
        }

        string[] history = (await actor.GetEventsAsync(0)).Select(item => item.MessageId).ToArray();
        history.Length.ShouldBe(3);
        await AssertHumanRefusalAsync(client, $"/api/timesheets/time-entries/{Entry}/corrections",
            Correction(capture), "approver", requestKey: "correction-disallowed-activity");
        (await actor.GetEventsAsync(0)).Select(item => item.MessageId).ShouldBe(history);
    }

    /// <summary>Verifies durable owner order and current and superseded lineage through both ledger surfaces.</summary>
    [Fact]
    public async Task HumanCommandsCommitOneOwnerHistoryAndSdkDeliverySuppliesLedgerAsync()
    {
        var store = new InMemoryReadModelStore();
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using ProjectWorkflowHostPool.HostLease hostLease = hostPool.Rent(store, gateway, unavailable: null);
        WebApplicationFactory<Program> host = hostLease.Host;
        HttpRouteCatalogFixture catalog = hostLease.Catalog;
        using HttpClient client = host.CreateClient();
        bool observeTimeout = false;
        AggregateActor actor = ConnectOwner(host, client, catalog, gateway, observeStatus: status => observeTimeout ? null : status);
        await SeedCatalogAsync(host);
        var coordinator = host.Services.GetRequiredService<SharedProjectionEpochCoordinator>();
        SharedProjectionScope ledgerScope = ApprovedTimeLedgerEpoch.CreateScope(Tenant);
        SharedProjectionLease lease = await coordinator.RegisterWriterAsync(ledgerScope,
            ApprovedTimeLedgerEpoch.OrdinaryWriterId, Cancellation);
        host.Services.GetRequiredService<TimesheetsEvidencePolicyOptions>().AllowsProjectionPublication().ShouldBeFalse();
        RecordTimeEntry capture = Capture();
        var captureIntent = new CommitProjectTimeEntryRecord(capture, new(Tenant), new("contributor"));
        await AssertSdkCommandRefusedAsync(host, client, catalog, captureIntent with { Tenant = new("different-tenant") }, "contributor");
        await AssertSdkCommandRefusedAsync(host, client, catalog, captureIntent, "approver");
        await AssertSdkCommandRefusedAsync(host, client, catalog, captureIntent with { Actor = new("approver") }, "approver");
        await AssertSdkCommandRefusedAsync(host, client, catalog, captureIntent, "contributor", origin: null);
        await AssertSdkCommandRefusedAsync(host, client, catalog, captureIntent, "contributor", origin: "different-owner");
        await AssertSdkCommandRefusedAsync(host, client, catalog, captureIntent, "contributor", owner: "different-entry");
        const string receiptOwner = "finance-export-01ARZ3NDEKTSV4RRFFQ69G5FAV";
        await AssertSdkCommandRefusedAsync(host, client, catalog, captureIntent with { Command = Capture(receiptOwner) }, "contributor",
            owner: receiptOwner);
        await AssertSdkCommandRefusedAsync(host, client, catalog, captureIntent, "contributor", domain: "foreign-domain");
        (await actor.GetEventsAsync(0)).ShouldBeEmpty();

        const string capturePath = "/api/timesheets/time-entries";
        await AssertHumanRefusalAsync(client, capturePath, capture, "approver", requestKey: "different-contributor");
        await AssertHumanRefusalAsync(client, capturePath,
            capture with { Target = TimeEntryTargetReference.ForProject(new("different-project")) }, "contributor",
            requestKey: "different-project");
        (await actor.GetEventsAsync(0)).ShouldBeEmpty();
        observeTimeout = true;
        using HttpResponseMessage uncertain = await PostHumanAsync(client, capturePath, capture, "contributor",
            Tenant, $"workflow-{capturePath}");
        uncertain.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        uncertain.Headers.RetryAfter?.Delta.ShouldBe(TimeSpan.FromSeconds(1));
        (await uncertain.Content.ReadAsStringAsync(Cancellation)).ShouldBeEmpty();
        (await actor.GetEventsAsync(0)).Length.ShouldBe(1);
        observeTimeout = false;
        await SubmitAsync(client, capturePath, capture, "contributor");
        (await actor.GetEventsAsync(0)).Length.ShouldBe(1);
        await gateway.Received(3).SubmitWorkloadCommandAsync(
            Arg.Is<SubmitCommandRequest>(request => request.CommandType == typeof(CommitProjectTimeEntryRecord).FullName),
            Arg.Any<CancellationToken>());
        ProjectionEventDto captured = DeliveryEvents(await actor.GetEventsAsync(0)).Single();
        var pending = new ProjectionRequest(Tenant, "timesheets", Entry, [captured]);
        var journal = new SharedProjectionDelivery(Entry, captured.GlobalPosition,
            JsonSerializer.SerializeToUtf8Bytes(pending, s_json), [1], OwnerSequenceNumber: 1);
        (await coordinator.JournalAsync(ledgerScope, lease, journal, Cancellation)).ShouldBe(SharedProjectionJournalResult.Journaled);
        var pendingLedger = await coordinator.ReadAsync<JsonObject>(ledgerScope, ApprovedTimeLedgerEpoch.SlotName, Cancellation);
        pendingLedger.IsAvailable.ShouldBeTrue();
        pendingLedger.IsStale.ShouldBeTrue();
        pendingLedger.IsDegraded.ShouldBeFalse();
        var submission = new SubmitTimeEntriesForApproval(new("submission"), [new(Entry)], TimeEntrySubmissionScope.SelectedEntries);
        string submissionPath = $"/api/timesheets/time-entries/{Entry}/submit";
        await AssertHumanRefusalAsync(client, submissionPath, submission, "approver", requestKey: "different-contributor-submit");
        (await actor.GetEventsAsync(0)).Length.ShouldBe(1);
        await SubmitAsync(client, submissionPath, submission, "contributor");
        (await actor.GetEventsAsync(0)).Length.ShouldBe(2);
        var approval = new ApproveTimeEntry(new(Entry), new("decision"));
        string approvalPath = $"/api/timesheets/time-entries/{Entry}/approve";
        using HttpResponseMessage nonApprover = await PostHumanAsync(client, approvalPath, approval, "contributor",
            Tenant, "unapproved-actor");
        nonApprover.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await nonApprover.Content.ReadAsStringAsync(Cancellation)).ShouldBeEmpty();
        (await actor.GetEventsAsync(0)).Length.ShouldBe(2);
        await AssertHumanRefusalAsync(client, approvalPath, approval, "contributor", requestKey: "forged-party", party: "approver");
        (await actor.GetEventsAsync(0)).Length.ShouldBe(2);
        await SubmitAsync(client, approvalPath, approval, "approver");
        string correctionPath = $"/api/timesheets/time-entries/{Entry}/corrections";
        CorrectApprovedTimeEntry correction = Correction(capture);
        await AssertHumanRefusalAsync(client, correctionPath, correction, "contributor", requestKey: "non-approver-correction");
        (await actor.GetEventsAsync(0)).Length.ShouldBe(3);
        await SubmitAsync(client, correctionPath, correction, "approver");

        var stored = await actor.GetEventsAsync(0);
        stored.Select(item => item.SequenceNumber).ShouldBe([1L, 2L, 3L, 4L]);
        stored.Select(item => item.EventTypeName).ShouldBe([
            typeof(StoredTimeEntryRecorded).FullName!, typeof(StoredTimeEntrySubmitted).FullName!,
            typeof(StoredTimeEntryApproved).FullName!, typeof(StoredTimeEntryApprovedCorrected).FullName!]);
        stored.ShouldAllBe(item => !Encoding.UTF8.GetString(item.Payload).Contains("Sibling ", StringComparison.Ordinal));

        ProjectionEventDto[] delivery = DeliveryEvents(stored);
        using IServiceScope scope = host.Services.CreateScope();
        var ledgerHandler = scope.ServiceProvider.GetServices<IAsyncDomainProjectionHandler>()
            .OfType<ApprovedTimeLedgerProjectionHandler>().Single();
        (await coordinator.CatchUpAsync(ledgerScope, (item, generation, token) =>
            ledgerHandler.FoldCatchUpAsync(item, generation, coordinator, token), Cancellation)).ShouldBe(1);
        DomainProjectionIdentityOptions identity = scope.ServiceProvider.GetRequiredService<IOptions<DomainProjectionIdentityOptions>>().Value;
        string fingerprint = ProjectionRouteCatalogFingerprint.Compute(identity.AppId, identity.ServiceVersion,
            scope.ServiceProvider.GetServices<IAsyncDomainProjectionHandler>()
                .Select(handler => new ProjectionDispatchRoute(handler.Domain, handler.ProjectionType)));
        var project = new ProjectionDispatchRequest(new(Tenant, "timesheets", Entry, delivery[1..]),
            [ApprovedTimeLedgerEpoch.ProjectionName], "workflow-ledger", fingerprint);
        using HttpResponseMessage projectionResponse = await PostWorkloadAsync(host, client, catalog, "/project/v2",
            EventStoreWorkloadOperations.DomainServiceProject, project);
        projectionResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await projectionResponse.Content.ReadFromJsonAsync<ProjectionDispatchResponse>(Cancellation)).ShouldNotBeNull()
            .Outcomes.Single().Status.ShouldBe(ProjectionDispatchStatus.Completed);

        var query = new QueryApprovedTimeLedger { IncludeSupersededRows = true };
        using HttpResponseMessage human = await PostHumanAsync(client, "/api/timesheets/approved-ledger", query, "approver");
        human.StatusCode.ShouldBe(HttpStatusCode.OK);
        ApprovedTimeLedgerReadModel page = (await human.Content.ReadFromJsonAsync<ApprovedTimeLedgerReadModel>(Cancellation)).ShouldNotBeNull();
        AssertLedger(page);
        using HttpResponseMessage current = await PostHumanAsync(client, "/api/timesheets/approved-ledger",
            new QueryApprovedTimeLedger(), "approver");
        current.StatusCode.ShouldBe(HttpStatusCode.OK);
        ApprovedTimeLedgerRowReadModel currentRow = (await current.Content.ReadFromJsonAsync<ApprovedTimeLedgerReadModel>(Cancellation))
            .ShouldNotBeNull().Items.ShouldHaveSingleItem();
        currentRow.RowState.ShouldBe(ApprovedTimeLedgerRowState.Current);
        currentRow.DurationMinutes.ShouldBe(75);
        await AssertHumanRefusalAsync(client, "/api/timesheets/approved-ledger", query, "contributor", party: "approver");

        QueryEnvelope envelope = LedgerEnvelope(Tenant, "approver", query);
        QueryEnvelope pagedEnvelope = envelope with
        {
            Payload = JsonSerializer.SerializeToUtf8Bytes(new { query.IncludeSupersededRows }, s_json),
            Paging = new(PageSize: 1)
        };
        ApprovedTimeLedgerReadModel sdk = ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog, envelope with { EntityId = Project }));
        JsonSerializer.Serialize(sdk, s_json).ShouldBe(JsonSerializer.Serialize(page, s_json));
        ApprovedTimeLedgerReadModel first = ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog, pagedEnvelope), 1);
        first.ExportSnapshotId.ShouldBe(page.ExportSnapshotId);
        first.Items.Count.ShouldBe(1);
        first.NextCursor.ShouldNotBeNullOrWhiteSpace();
        first.NextCursor.ShouldNotBe("1");
        // The period matches after trimming, but the protected cursor binds the entire untrimmed filter.
        var padded = query with { TenantLocalPeriodKey = "2026-11" + new string(' ', 4096) };
        using HttpResponseMessage paddedHuman = await PostHumanAsync(client, "/api/timesheets/approved-ledger", padded, "approver");
        paddedHuman.StatusCode.ShouldBe(HttpStatusCode.OK);
        AssertLedger((await paddedHuman.Content.ReadFromJsonAsync<ApprovedTimeLedgerReadModel>(Cancellation)).ShouldNotBeNull());
        AssertLedger(ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog, LedgerEnvelope(Tenant, "approver", padded))));
        await AssertHumanRefusalAsync(client, "/api/timesheets/approved-ledger", padded with { PageSize = 1 }, "approver");
        AssertSdkRefusal(await QuerySdkAsync(host, client, catalog, LedgerEnvelope(Tenant, "approver", padded with { PageSize = 1 })));
        ApprovedTimeLedgerReadModel zeroOffsetFirst = ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog,
            pagedEnvelope with { Paging = new(PageSize: 1, Offset: 0) }), 1);
        JsonSerializer.Serialize(zeroOffsetFirst.Items, s_json).ShouldBe(JsonSerializer.Serialize(first.Items, s_json));
        zeroOffsetFirst.NextCursor.ShouldNotBeNullOrWhiteSpace();
        QueryEnvelope continuation = pagedEnvelope with { Paging = new(PageSize: 1, Cursor: first.NextCursor) };
        ApprovedTimeLedgerReadModel second = ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog, continuation), 1);
        second.ExportSnapshotId.ShouldBe(page.ExportSnapshotId);
        second.Items.Count.ShouldBe(1);
        second.NextCursor.ShouldBeNull();
        AssertLedger(first with { Items = [.. first.Items, .. second.Items] });

        byte[] payloadContinuation = JsonSerializer.SerializeToUtf8Bytes(query with { PageSize = 1, Cursor = first.NextCursor }, s_json);
        foreach (QueryEnvelope admitted in new[]
        {
            continuation with { Payload = payloadContinuation },
            envelope with { Payload = payloadContinuation },
            continuation with { Payload = JsonSerializer.SerializeToUtf8Bytes(query with { PageSize = 1 }, s_json) }
        })
        {
            ApprovedTimeLedgerReadModel payloadPage = ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog, admitted), 1);
            payloadPage.NextCursor.ShouldBeNull();
            AssertLedger(first with { Items = [.. first.Items, .. payloadPage.Items] });
        }

        QueryEnvelope undelegated = continuation with { CallerAuthority = null };
        using HttpResponseMessage missingCaller = await PostWorkloadAsync(host, client, catalog, "/query",
            EventStoreWorkloadOperations.DomainServiceQuery, undelegated, QueryCallerAuthorityBinding.Bind(undelegated));
        missingCaller.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await missingCaller.Content.ReadAsByteArrayAsync(Cancellation)).ShouldBeEmpty();
        missingCaller.Headers.ETag.ShouldBeNull();

        foreach (QueryEnvelope denied in new[]
        {
            envelope with { AggregateId = "different-project" },
            envelope with { EntityId = Entry },
            envelope with { Payload = JsonSerializer.SerializeToUtf8Bytes(query with { Project = new("different-project") }, s_json) },
            envelope with { TenantId = "different-tenant" },
            pagedEnvelope with { Paging = new(PageSize: 1, Offset: 1) },
            pagedEnvelope with { Paging = new(PageSize: 1, Offset: -1) },
            pagedEnvelope with { Paging = new(PageSize: 1, Offset: 0, Cursor: first.NextCursor) },
            envelope with { Payload = payloadContinuation, Paging = new(PageSize: 1, Offset: 0) },
            pagedEnvelope with { Payload = envelope.Payload },
            pagedEnvelope with { Payload = """{"includeSupersededRows":true,"PAGESIZE":2}"""u8.ToArray() },
            continuation with { Payload = """{"includeSupersededRows":true,"CuRsOr":"different"}"""u8.ToArray() },
            continuation with { Payload = """{"includeSupersededRows":true,"cursor":""}"""u8.ToArray() },
            pagedEnvelope with { Payload = """{"includeSupersededRows":true,"pageSize":1,"pageSize":1}"""u8.ToArray() },
            pagedEnvelope with { Payload = """{"includeSupersededRows":true,"pageSize":1,"PageSize":1}"""u8.ToArray() },
            pagedEnvelope with { Payload = """{"includeSupersededRows":true,"unknown":{"mode":1,"mode":1}}"""u8.ToArray() },
            continuation with { UserId = "contributor", OriginalActorId = "contributor" },
            continuation with { TenantId = "different-tenant" },
            continuation with { Payload = """{"includeSupersededRows":false}"""u8.ToArray() },
            continuation with { Paging = new(PageSize: 2, Cursor: first.NextCursor) }
        })
        {
            AssertSdkRefusal(await QuerySdkAsync(host, client, catalog, denied));
        }

        var otherHistory = FixtureLedgerEvents(ExistingApprovedEntry, "other-contributor");
        long beforeDelivery = (await coordinator.GetStatusAsync(ledgerScope, Cancellation)).ActiveGeneration;
        ProjectionEventDto nextCaptured = otherHistory[0];
        var nextPending = new ProjectionRequest(Tenant, "timesheets", ExistingApprovedEntry, [nextCaptured]);
        var nextJournal = new SharedProjectionDelivery(ExistingApprovedEntry, nextCaptured.GlobalPosition,
            JsonSerializer.SerializeToUtf8Bytes(nextPending, s_json), [2], OwnerSequenceNumber: 1);
        (await coordinator.JournalAsync(ledgerScope, lease, nextJournal, Cancellation)).ShouldBe(SharedProjectionJournalResult.Journaled);
        var populatedPending = await coordinator.ReadAsync<JsonObject>(ledgerScope, ApprovedTimeLedgerEpoch.SlotName, Cancellation);
        populatedPending.Value.ShouldNotBeNull();
        populatedPending.IsAvailable.ShouldBeTrue();
        populatedPending.IsStale.ShouldBeTrue();
        await AssertHumanRefusalAsync(client, "/api/timesheets/approved-ledger", query, "approver");
        AssertSdkRefusal(await QuerySdkAsync(host, client, catalog, envelope));
        AssertSdkRefusal(await QuerySdkAsync(host, client, catalog, continuation));
        (await coordinator.CatchUpAsync(ledgerScope, (item, generation, token) =>
            ledgerHandler.FoldCatchUpAsync(item, generation, coordinator, token), Cancellation)).ShouldBe(1);
        (await coordinator.GetStatusAsync(ledgerScope, Cancellation)).ActiveGeneration.ShouldBe(beforeDelivery);
        AssertSdkRefusal(await QuerySdkAsync(host, client, catalog, continuation));
        ApprovedTimeLedgerReadModel refreshed = ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog, pagedEnvelope), 1);
        refreshed.ExportSnapshotId.ShouldNotBe(first.ExportSnapshotId);
        refreshed.Items.ShouldHaveSingleItem();
        refreshed.NextCursor.ShouldNotBeNullOrWhiteSpace();
        QueryEnvelope refreshedContinuation = pagedEnvelope with { Paging = new(PageSize: 1, Cursor: refreshed.NextCursor) };
        ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog, refreshedContinuation), 1).Items.ShouldHaveSingleItem();

        await RebuildLedgerAsync(host, Entry, delivery, additionalHistory: otherHistory);
        AssertSdkRefusal(await QuerySdkAsync(host, client, catalog, refreshedContinuation));
        ApprovedTimeLedgerReadModel rebuilt = ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog, envelope));
        rebuilt.ExportSnapshotId.ShouldNotBe(refreshed.ExportSnapshotId);
        rebuilt.Items.Count.ShouldBe(3);
        AssertLedger(rebuilt with { Items = rebuilt.Items.Where(row => row.TimeEntryId == new TimeEntryId(Entry)).ToArray() });
        QueryApprovedTimeLedger memberQuery = query with { PageSize = 1, SortBy = TimeEntryQuerySortBy.TimeEntryId };
        using HttpResponseMessage member = await PostHumanAsync(client, "/api/timesheets/approved-ledger", memberQuery, "contributor");
        member.StatusCode.ShouldBe(HttpStatusCode.OK);
        ApprovedTimeLedgerReadModel memberFirst = (await member.Content.ReadFromJsonAsync<ApprovedTimeLedgerReadModel>(Cancellation)).ShouldNotBeNull();
        memberFirst.Items.ShouldHaveSingleItem().Contributor.PartyId.ShouldBe("contributor");
        memberFirst.NextCursor.ShouldNotBeNullOrWhiteSpace();
        using HttpResponseMessage memberContinuation = await PostHumanAsync(client, "/api/timesheets/approved-ledger",
            memberQuery with { Cursor = memberFirst.NextCursor }, "contributor");
        memberContinuation.StatusCode.ShouldBe(HttpStatusCode.OK);
        ApprovedTimeLedgerReadModel memberLast = (await memberContinuation.Content.ReadFromJsonAsync<ApprovedTimeLedgerReadModel>(Cancellation))
            .ShouldNotBeNull();
        memberLast.Items.ShouldHaveSingleItem().Contributor.PartyId.ShouldBe("contributor");
        memberLast.NextCursor.ShouldBeNull();
        AssertLedger(memberFirst with { Items = [.. memberFirst.Items, .. memberLast.Items] });
        (await actor.GetEventsAsync(0)).Length.ShouldBe(4);

        using HttpResponseMessage foreign = await PostHumanAsync(client, "/api/timesheets/approved-ledger", query, "approver", "different-tenant");
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await foreign.Content.ReadAsStringAsync(Cancellation)).ShouldBeEmpty();
    }

    /// <summary>Reports ledger payload limits separately from the gateway's explicit paging limits.</summary>
    [Fact]
    public async Task SdkLedgerReportsAdmittedPageSizeAsync()
    {
        using ProjectWorkflowHostPool.HostLease hostLease = hostPool.Rent(new(), Substitute.For<IEventStoreGatewayClient>(), null);
        WebApplicationFactory<Program> host = hostLease.Host;
        HttpRouteCatalogFixture catalog = hostLease.Catalog;
        using HttpClient client = host.CreateClient();
        await SeedCatalogAsync(host);
        await SeedLedgerAsync(host, requireOwnerHandoff: false);
        QueryEnvelope omitted = LedgerEnvelope(Tenant, "approver", new()) with { Payload = "{}"u8.ToArray() };
        foreach (var (request, size) in new[]
        {
            (omitted, 50),
            (omitted with { Payload = """{"pageSize":0}"""u8.ToArray() }, 50),
            (omitted with { Payload = """{"pageSize":501}"""u8.ToArray() }, 500),
            (omitted with { Paging = new(PageSize: 200) }, 200)
        })
        {
            ApprovedTimeLedgerReadModel page = ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog, request), size);
            page.Items.ShouldHaveSingleItem();
            page.NextCursor.ShouldBeNull();
        }

        foreach (int size in new[] { -1, 0, 201 })
        {
            AssertSdkRefusal(await QuerySdkAsync(host, client, catalog, omitted with { Paging = new(PageSize: size) }));
        }
    }

    /// <summary>Refuses a disclosed page if the reader cannot certify both freshness and snapshot identity.</summary>
    [Theory]
    [InlineData(ProjectionFreshnessState.Fresh, null)]
    [InlineData(ProjectionFreshnessState.Fresh, " ")]
    [InlineData(ProjectionFreshnessState.Stale, "snapshot")]
    [InlineData(ProjectionFreshnessState.Degraded, "snapshot")]
    public async Task SdkLedgerRequiresFreshSnapshotEvidenceAsync(ProjectionFreshnessState state, string? snapshotId)
    {
        var reader = Substitute.For<IApprovedTimeLedgerProjectionReader>();
        reader.QueryAsync(Arg.Any<TimesheetsRequestContext>(), Arg.Any<QueryApprovedTimeLedger>(), Arg.Any<CancellationToken>())
            .Returns(new ApprovedTimeLedgerReadModel([], "undisclosed", ProjectionFreshnessMetadata.StatusOnly(state), true, "")
            {
                ExportSnapshotId = snapshotId
            });
        using var root = new WebApplicationFactory<Program>();
        var catalog = new HttpRouteCatalogFixture();
        using var configured = CreateHost(root, catalog, new(), Substitute.For<IEventStoreGatewayClient>(), null);
        using var host = configured.WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddSingleton(reader)));
        using HttpClient client = host.CreateClient();

        AssertSdkRefusal(await QuerySdkAsync(host, client, catalog, LedgerEnvelope(Tenant, "approver", new())));
        await reader.Received(1).QueryAsync(Arg.Any<TimesheetsRequestContext>(), Arg.Any<QueryApprovedTimeLedger>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Discloses a reassigned entry only when the actor can read both sides of its correction lineage.</summary>
    [Fact]
    public async Task ReassignedLedgerRetainsBothContributorsOnlyForAuthorizedApprover()
    {
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using ProjectWorkflowHostPool.HostLease hostLease = hostPool.Rent(new(), gateway, unavailable: null);
        WebApplicationFactory<Program> host = hostLease.Host;
        HttpRouteCatalogFixture catalog = hostLease.Catalog;
        using HttpClient client = host.CreateClient();
        AggregateActor actor = ConnectOwner(host, client, catalog, gateway, ownerSeed: ApprovedOwnerEvents(Entry, "contributor"));
        await SeedCatalogAsync(host);
        _ = await host.Services.GetRequiredService<SharedProjectionEpochCoordinator>().RegisterWriterAsync(
            ApprovedTimeLedgerEpoch.CreateScope(Tenant), ApprovedTimeLedgerEpoch.OrdinaryWriterId, Cancellation);
        for (int index = 0; index < 3; index++)
        {
            await SeedOwnerAsync(actor, index);
        }

        CorrectApprovedTimeEntry correction = Correction(Capture()) with { Contributor = new("other-contributor") };
        await SubmitAsync(client, $"/api/timesheets/time-entries/{Entry}/corrections", correction, "approver");
        var stored = await actor.GetEventsAsync(0);
        stored.Length.ShouldBe(4);
        stored[^1].EventTypeName.ShouldBe(typeof(StoredTimeEntryApprovedCorrected).FullName);
        await RebuildLedgerAsync(host, Entry, DeliveryEvents(stored),
            additionalHistory: FixtureLedgerEvents(ExistingApprovedEntry, "contributor"));

        const string path = "/api/timesheets/approved-ledger";
        var query = new QueryApprovedTimeLedger { IncludeSupersededRows = true };
        using HttpResponseMessage approved = await PostHumanAsync(client, path, query, "approver");
        approved.StatusCode.ShouldBe(HttpStatusCode.OK);
        ApprovedTimeLedgerReadModel page = (await approved.Content.ReadFromJsonAsync<ApprovedTimeLedgerReadModel>(Cancellation)).ShouldNotBeNull();
        ApprovedTimeLedgerReadModel sdkPage = ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog,
            LedgerEnvelope(Tenant, "approver", query)));
        foreach (ApprovedTimeLedgerReadModel disclosed in new[] { page, sdkPage })
        {
            disclosed.Items.Count.ShouldBe(3);
            var reassigned = disclosed.Items.Where(row => row.TimeEntryId.Value == Entry).ToArray();
            reassigned.Single(row => row.RowState == ApprovedTimeLedgerRowState.Current).Contributor.PartyId.ShouldBe("other-contributor");
            reassigned.Single(row => row.RowState == ApprovedTimeLedgerRowState.Superseded).Contributor.PartyId.ShouldBe("contributor");
            foreach (ApprovedTimeLedgerRowReadModel row in reassigned)
            {
                TimeEntryApprovedCorrectionEvidence lineage = row.ApprovedCorrection.ShouldNotBeNull();
                lineage.PreviousValues.Contributor.PartyId.ShouldBe("contributor");
                lineage.CorrectedValues.Contributor.PartyId.ShouldBe("other-contributor");
            }
        }

        foreach (string contributor in new[] { "contributor", "other-contributor" })
        {
            using HttpResponseMessage human = await PostHumanAsync(client, path, query, contributor);
            human.StatusCode.ShouldBe(HttpStatusCode.OK);
            var member = (await human.Content.ReadFromJsonAsync<ApprovedTimeLedgerReadModel>(Cancellation)).ShouldNotBeNull();
            var sdk = ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog, LedgerEnvelope(Tenant, contributor, query)));
            sdk.ExportSnapshotId.ShouldBe(sdkPage.ExportSnapshotId);
            JsonSerializer.Serialize(sdk, s_json).ShouldBe(JsonSerializer.Serialize(member, s_json));
            sdk.Items.Select(row => row.TimeEntryId.Value).ShouldBe(contributor == "contributor" ? [ExistingApprovedEntry] : Array.Empty<string>());
        }

        // The superseded row sorts first, but its correction names another contributor.
        var ordered = query with { PageSize = 1, SortBy = TimeEntryQuerySortBy.TimeEntryId, SortDirection = TimeEntryQuerySortDirection.Descending };
        var first = ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog, LedgerEnvelope(Tenant, "contributor", ordered)), 1);
        first.Items.ShouldBeEmpty();
        first.NextCursor.ShouldNotBeNullOrWhiteSpace();
        var next = ordered with { Cursor = first.NextCursor };
        var last = ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog, LedgerEnvelope(Tenant, "contributor", next)), 1);
        last.ExportSnapshotId.ShouldBe(first.ExportSnapshotId);
        last.Items.ShouldHaveSingleItem().TimeEntryId.Value.ShouldBe(ExistingApprovedEntry);
        last.NextCursor.ShouldBeNull();
    }

    /// <summary>Rechecks per-value publication and access for conditional reads of the same ledger snapshot.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task SdkLedgerReauthorizesCommentsOnUnchangedSnapshotAsync(bool allowOriginal, bool allowCorrection)
    {
        const string Original = "Original capture comment";
        const string Corrected = "Corrected duration comment";
        var publication = Substitute.For<ITimeEntryCommentPublicationAuthority>();
        publication.MayPublish(Arg.Any<TimesheetsRequestContext>(), Arg.Is<TimeEntryComment>(comment => comment.Text == Original))
            .Returns(allowOriginal);
        publication.MayPublish(Arg.Any<TimesheetsRequestContext>(), Arg.Is<TimeEntryComment>(comment => comment.Text == Corrected))
            .Returns(allowCorrection);
        var policy = new TimesheetsEvidencePolicyOptions { CommentSensitivityPolicyConfigured = true, ProjectionCommentsAllowed = true };
        var store = new InMemoryReadModelStore();
        using var root = new WebApplicationFactory<Program>();
        var catalog = new HttpRouteCatalogFixture();
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using var configured = CreateHost(root, catalog, store, gateway, unavailable: null, kernelOptions: policy);
        using var host = configured.WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddSingleton(publication)));
        using HttpClient client = host.CreateClient();
        AggregateActor actor = ConnectOwner(host, client, catalog, gateway);
        await SeedCatalogAsync(host);
        _ = await host.Services.GetRequiredService<SharedProjectionEpochCoordinator>().RegisterWriterAsync(
            ApprovedTimeLedgerEpoch.CreateScope(Tenant), ApprovedTimeLedgerEpoch.OrdinaryWriterId, Cancellation);
        RecordTimeEntry capture = Capture() with { Comment = new(Original, TimeEntryCommentPolicy.SensitiveDefault) };
        CorrectApprovedTimeEntry correction = Correction(capture) with { Comment = new(Corrected, TimeEntryCommentPolicy.SensitiveDefault) };
        await SubmitAsync(client, "/api/timesheets/time-entries", capture, "contributor");
        await SubmitAsync(client, $"/api/timesheets/time-entries/{Entry}/submit",
            new SubmitTimeEntriesForApproval(new("submission"), [new(Entry)], TimeEntrySubmissionScope.SelectedEntries), "contributor");
        await SubmitAsync(client, $"/api/timesheets/time-entries/{Entry}/approve",
            new ApproveTimeEntry(new(Entry), new("decision")), "approver");
        await SubmitAsync(client, $"/api/timesheets/time-entries/{Entry}/corrections", correction, "approver");
        var stored = await actor.GetEventsAsync(0);
        stored.Length.ShouldBe(4);
        await RebuildLedgerAsync(host, Entry, DeliveryEvents(stored));

        var query = new QueryApprovedTimeLedger { IncludeSupersededRows = true };
        QueryEnvelope envelope = LedgerEnvelope(Tenant, "approver", query);
        var page = ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog, envelope));
        AssertComments(page, allowOriginal ? Original : null, allowCorrection ? Corrected : null);
        var priorValidator = new EntityTagHeaderValue($"\"{page.ExportSnapshotId}\"");
        client.DefaultRequestHeaders.IfNoneMatch.Add(priorValidator);
        var repeated = ReadSuccessfulPage(await QuerySdkAsync(host, client, catalog, envelope));
        repeated.ExportSnapshotId.ShouldBe(page.ExportSnapshotId);
        AssertComments(repeated, allowOriginal ? Original : null, allowCorrection ? Corrected : null);

        using ProjectWorkflowHostPool.HostLease restrictedLease = hostPool.Rent(store, Substitute.For<IEventStoreGatewayClient>(), null,
            kernelOptions: policy with { ProjectionCommentsAllowed = false });
        WebApplicationFactory<Program> restricted = restrictedLease.Host;
        HttpRouteCatalogFixture restrictedCatalog = restrictedLease.Catalog;
        using HttpClient restrictedClient = restricted.CreateClient();
        restrictedClient.DefaultRequestHeaders.IfNoneMatch.Add(priorValidator);
        var redacted = ReadSuccessfulPage(await QuerySdkAsync(restricted, restrictedClient, restrictedCatalog, envelope));
        redacted.ExportSnapshotId.ShouldBe(page.ExportSnapshotId);
        AssertComments(redacted, null, null);

        using ProjectWorkflowHostPool.HostLease withdrawnLease = hostPool.Rent(store, Substitute.For<IEventStoreGatewayClient>(),
            "tenant-membership-disabled", kernelOptions: policy);
        WebApplicationFactory<Program> withdrawn = withdrawnLease.Host;
        HttpRouteCatalogFixture withdrawnCatalog = withdrawnLease.Catalog;
        using HttpClient withdrawnClient = withdrawn.CreateClient();
        withdrawnClient.DefaultRequestHeaders.IfNoneMatch.Add(priorValidator);
        AssertSdkRefusal(await QuerySdkAsync(withdrawn, withdrawnClient, withdrawnCatalog, envelope));

        static void AssertComments(ApprovedTimeLedgerReadModel page, string? original, string? corrected)
        {
            AssertLedger(page);
            foreach (var row in page.Items)
            {
                (row.Comment?.Text).ShouldBe(row.RowState == ApprovedTimeLedgerRowState.Current ? corrected : original);
                var lineage = row.ApprovedCorrection.ShouldNotBeNull();
                (lineage.PreviousValues.Comment?.Text).ShouldBe(original);
                (lineage.CorrectedValues.Comment?.Text).ShouldBe(corrected);
            }
        }
    }

    /// <summary>Verifies that a missing workflow authority leaves the owner stream empty and withholds reads.</summary>
    [Theory]
    [InlineData("tenants")]
    [InlineData("tenant-lifecycle-unknown")]
    [InlineData("tenant-membership-disabled")]
    [InlineData("tenant-membership-unknown-role")]
    [InlineData("tenant-membership-wrong-scope")]
    [InlineData("tenant-membership-multiple")]
    [InlineData("tenant-membership-total-count-gt-one")]
    [InlineData("tenant-membership-payload-incomplete")]
    [InlineData("tenant-membership-metadata-incomplete")]
    [InlineData("tenant-membership-paging-missing")]
    [InlineData("party")]
    [InlineData("party-id-mismatch")]
    [InlineData("projects")]
    [InlineData("project-id-mismatch")]
    [InlineData("project-version-zero")]
    [InlineData("project-lifecycle-missing")]
    [InlineData("project-admission-missing")]
    [InlineData("sibling-redirect")]
    [InlineData("catalog")]
    [InlineData("project-archived")]
    [InlineData("project-denied")]
    [InlineData("project-unavailable")]
    [InlineData("party-inactive")]
    [InlineData("party-restricted")]
    [InlineData("party-erased")]
    [InlineData("party-stale")]
    [InlineData("party-restriction-missing")]
    [InlineData("party-erasure-missing")]
    [InlineData("party-metadata-missing")]
    [InlineData("party-provenance-handler-computed")]
    [InlineData("party-lifecycle-unknown")]
    [InlineData("party-lifecycle-header-missing")]
    [InlineData("party-lifecycle-stale")]
    [InlineData("party-lifecycle-degraded")]
    [InlineData("approval-unavailable")]
    [InlineData("policy")]
    [InlineData("ledger")]
    [InlineData("ledger-unenrolled")]
    [InlineData("ledger-building")]
    [InlineData("ledger-offboarded")]
    [InlineData("ledger-catching-up")]
    [InlineData("ledger-degraded")]
    [InlineData("opting-out")]
    [InlineData("cross-tenant")]
    public async Task RefusedWorkflowDoesNotCommitOrDiscloseAsync(string unavailable)
    {
        var store = new InMemoryReadModelStore();
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using ProjectWorkflowHostPool.HostLease hostLease = hostPool.Rent(store, gateway, unavailable);
        WebApplicationFactory<Program> host = hostLease.Host;
        HttpRouteCatalogFixture catalog = hostLease.Catalog;
        using HttpClient client = host.CreateClient();
        IEventPayload[] seed = ApprovedOwnerEvents(Entry, "contributor");
        AggregateActor actor = ConnectOwner(host, client, catalog, gateway, ownerSeed: seed);
        if (unavailable != "catalog")
        {
            await SeedCatalogAsync(host);
        }

        if (unavailable != "ledger-unenrolled")
        {
            await SeedLedgerAsync(host, requireOwnerHandoff: unavailable == "ledger-catching-up");
        }

        var coordinator = host.Services.GetRequiredService<SharedProjectionEpochCoordinator>();
        SharedProjectionScope ledgerScope = ApprovedTimeLedgerEpoch.CreateScope(Tenant);
        if (unavailable == "ledger-offboarded")
        {
            await coordinator.OffboardTenantAsync(ledgerScope, "workflow-offboarding-fixture", Cancellation);
        }
        else if (unavailable == "ledger-building")
        {
            _ = await coordinator.BeginAsync(ledgerScope, "rebuild-admission-fixture", "workflow-ledger-inventory",
                new Dictionary<string, long> { [ExistingApprovedEntry] = 22 }, Cancellation);
            (await coordinator.GetStatusAsync(ledgerScope, Cancellation)).IsBuilding.ShouldBeTrue();
            var rebuilding = await coordinator.ReadAsync<JsonObject>(ledgerScope, ApprovedTimeLedgerEpoch.SlotName, Cancellation);
            rebuilding.Value.ShouldNotBeNull();
            rebuilding.IsAvailable.ShouldBeTrue();
            rebuilding.IsStale.ShouldBeTrue();
        }
        else if (unavailable == "ledger-degraded")
        {
            using IServiceScope scope = host.Services.CreateScope();
            var handler = scope.ServiceProvider.GetServices<IAsyncDomainProjectionHandler>()
                .OfType<ApprovedTimeLedgerProjectionHandler>().Single();
            SharedProjectionLease lease = await coordinator.RegisterWriterAsync(
                ledgerScope, handler.OrdinaryWriterId, Cancellation);
            var invalid = new SharedProjectionDelivery("unreadable-ledger-owner", 100, "{}"u8.ToArray(), [100], OwnerSequenceNumber: 1);
            (await coordinator.JournalAsync(ledgerScope, lease, invalid, Cancellation)).ShouldBe(SharedProjectionJournalResult.Journaled);
            await Should.ThrowAsync<SharedProjectionRetryableFoldException>(() => coordinator.CatchUpAsync(ledgerScope,
                (delivery, generation, token) => handler.FoldCatchUpAsync(delivery, generation, coordinator, token), Cancellation));
            _ = await coordinator.CatchUpAsync(ledgerScope,
                (delivery, generation, token) => handler.FoldCatchUpAsync(delivery, generation, coordinator, token), Cancellation);
            var degraded = await coordinator.ReadAsync<JsonObject>(ledgerScope, ApprovedTimeLedgerEpoch.SlotName, Cancellation);
            degraded.Value.ShouldNotBeNull();
            degraded.IsStale.ShouldBeFalse();
            degraded.IsDegraded.ShouldBeTrue();
        }

        string tenant = unavailable == "cross-tenant" ? "different-tenant" : Tenant;
        if (unavailable != "approval-unavailable")
        {
            await AssertSdkCommandRefusedAsync(host, client, catalog,
                new CommitProjectTimeEntryRecord(Capture(), new(tenant), new("contributor")), "contributor", envelopeTenant: tenant);
            await AssertHumanRefusalAsync(client, "/api/timesheets/time-entries", Capture(), "contributor", tenant, "refused-capture");
            (await actor.GetEventsAsync(0)).ShouldBeEmpty();
        }

        await SeedOwnerAsync(actor, 0);
        if (unavailable != "approval-unavailable")
        {
            var submit = new SubmitTimeEntriesForApproval(new("submission"), [new(Entry)], TimeEntrySubmissionScope.SelectedEntries);
            await AssertSdkCommandRefusedAsync(host, client, catalog,
                new CommitProjectTimeEntrySubmit(submit, new(tenant), new("contributor")), "contributor",
                state: await ReadOwnerStateAsync(actor), envelopeTenant: tenant);
            await AssertHumanRefusalAsync(client, $"/api/timesheets/time-entries/{Entry}/submit", submit,
                "contributor", tenant, "refused-submit");
            (await actor.GetEventsAsync(0)).Length.ShouldBe(1);
        }

        await SeedOwnerAsync(actor, 1);
        if (unavailable != "catalog")
        {
            var approve = new ApproveTimeEntry(new(Entry), new("decision"));
            await AssertSdkCommandRefusedAsync(host, client, catalog,
                new CommitProjectTimeEntryApprove(approve, new(tenant), new("approver")), "approver",
                state: await ReadOwnerStateAsync(actor), envelopeTenant: tenant);
            await AssertHumanRefusalAsync(client, $"/api/timesheets/time-entries/{Entry}/approve", approve,
                "approver", tenant, "refused-approval");
            (await actor.GetEventsAsync(0)).Length.ShouldBe(2);
        }

        await SeedOwnerAsync(actor, 2);
        CorrectApprovedTimeEntry correction = Correction(Capture());
        await AssertSdkCommandRefusedAsync(host, client, catalog,
            new CommitProjectTimeEntryCorrect(correction, new(tenant), new("approver")), "approver",
            state: await ReadOwnerStateAsync(actor), envelopeTenant: tenant);
        await AssertHumanRefusalAsync(client, $"/api/timesheets/time-entries/{Entry}/corrections", correction, "approver", tenant, "refused-correction");
        (await actor.GetEventsAsync(0)).Length.ShouldBe(3);

        if (unavailable != "approval-unavailable")
        {
            var ledgerQuery = new QueryApprovedTimeLedger { IncludeSupersededRows = true };
            await AssertHumanRefusalAsync(client, "/api/timesheets/approved-ledger", ledgerQuery, "contributor", tenant);
            AssertSdkRefusal(await QuerySdkAsync(host, client, catalog, LedgerEnvelope(tenant, "contributor", ledgerQuery)));
        }

        if (unavailable == "ledger-building")
        {
            await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        }
    }

    /// <summary>Asserts that an SDK command dispatch returns a NoOp with zero emitted events.</summary>
    internal static async Task AssertSdkCommandRefusedAsync(
        WebApplicationFactory<Program> host, HttpClient client, HttpRouteCatalogFixture catalog, object intent,
        string verifiedActor, string? origin = "timesheets", string owner = Entry, string domain = "timesheets",
        DomainServiceCurrentState? state = null, string envelopeTenant = Tenant)
    {
        var extensions = new Dictionary<string, string> { [EventStoreGatewayVerifiedOrigin.ActorExtensionKey] = verifiedActor };
        if (origin is not null)
        {
            extensions[EventStoreGatewayVerifiedOrigin.ExtensionKey] = origin;
        }

        var command = new CommandEnvelope("mismatched-admission", envelopeTenant, domain, owner, intent.GetType().FullName!,
            JsonSerializer.SerializeToUtf8Bytes(intent, s_json), "workflow-command-mismatch", null, verifiedActor, extensions);
        if (domain != "timesheets")
        {
            // The SDK routes foreign domains elsewhere. Verify the processor's own scope gate directly.
            using IServiceScope scope = host.Services.CreateScope();
            var processor = scope.ServiceProvider.GetRequiredService<MagicLinkEventStoreDomainProcessor>();
            (await processor.ProcessAsync(command, state, Cancellation)).Events.ShouldBeEmpty();
            return;
        }

        using HttpResponseMessage response = await PostWorkloadAsync(host, client, catalog, "/process",
            EventStoreWorkloadOperations.DomainServiceProcess, new DomainServiceRequest(command, state));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<DomainServiceWireResult>(s_json, Cancellation)).ShouldNotBeNull()
            .Events.ShouldBeEmpty();
    }

    /// <summary>Builds a signed SDK ledger query envelope for the given tenant and actor.</summary>
    internal static QueryEnvelope LedgerEnvelope(string tenant, string actor, QueryApprovedTimeLedger query)
        => new(tenant, "timesheets", Project, nameof(QueryApprovedTimeLedger),
            JsonSerializer.SerializeToUtf8Bytes(query, s_json), "workflow-query", actor, null, false,
            null, actor, "timesheets-test-human", false, null, null)
        {
            CallerAuthority = new QueryCallerAuthority("authenticated-caller", [], [])
        };

    /// <summary>Dispatches a signed SDK query envelope to <c>/query</c>.</summary>
    internal static async Task<QueryResult> QuerySdkAsync(
        WebApplicationFactory<Program> host, HttpClient client, HttpRouteCatalogFixture catalog, QueryEnvelope envelope)
    {
        using HttpResponseMessage response = await PostWorkloadAsync(host, client, catalog, "/query",
            EventStoreWorkloadOperations.DomainServiceQuery, envelope, QueryCallerAuthorityBinding.Bind(envelope));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.ETag.ShouldBeNull();
        return (await response.Content.ReadFromJsonAsync<QueryResult>(Cancellation)).ShouldNotBeNull();
    }

    /// <summary>Reads a successful approved-ledger page from an SDK <see cref="QueryResult"/>.</summary>
    internal static ApprovedTimeLedgerReadModel ReadSuccessfulPage(QueryResult result, int expectedSize = 50)
    {
        result.Success.ShouldBeTrue(result.ErrorMessage);
        result.ProjectionType.ShouldBe("approved-time-ledger");
        ApprovedTimeLedgerReadModel page = result.GetPayload().Deserialize<ApprovedTimeLedgerReadModel>(s_json).ShouldNotBeNull();
        page.ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Fresh);
        page.ExportSnapshotId.ShouldNotBeNullOrWhiteSpace();
        QueryResponseMetadata metadata = result.Metadata.ShouldNotBeNull();
        metadata.Provenance.ShouldBe(QueryResponseProvenance.ProjectionBacked);
        metadata.Lifecycle.ShouldBe(ProjectionLifecycleState.Current);
        metadata.IsStale.ShouldBe(false);
        metadata.IsDegraded.ShouldBe(false);
        metadata.ProjectionVersion.ShouldBe(page.ExportSnapshotId);
        metadata.ETag.ShouldBeNull();
        metadata.IsNotModified.ShouldBeNull();
        QueryPagingMetadata paging = metadata.Paging.ShouldNotBeNull();
        paging.PageSize.ShouldBe(expectedSize);
        paging.Offset.ShouldBeNull();
        paging.TotalCount.ShouldBeNull();
        paging.NextCursor.ShouldBe(page.NextCursor);
        paging.HasMore.ShouldBe(page.NextCursor is not null);
        return page;
    }

    private static void AssertSdkRefusal(QueryResult result)
    {
        result.Success.ShouldBeFalse();
        result.ErrorMessage.ShouldBe(QueryAdapterFailureReason.Forbidden);
        result.PayloadBytes.ShouldBeNull();
        result.ProjectionType.ShouldBeNull();
        result.Metadata.ShouldBeNull();
    }

    /// <summary>Asserts the expected current and superseded row values and lineage on an approved-ledger page.</summary>
    internal static void AssertLedger(ApprovedTimeLedgerReadModel page)
    {
        page.Items.Count.ShouldBe(2);
        ApprovedTimeLedgerRowReadModel current = page.Items.Single(row => row.RowState == ApprovedTimeLedgerRowState.Current);
        ApprovedTimeLedgerRowReadModel original = page.Items.Single(row => row.RowState == ApprovedTimeLedgerRowState.Superseded);
        current.DurationMinutes.ShouldBe(75);
        original.DurationMinutes.ShouldBe(60);
        foreach (ApprovedTimeLedgerRowReadModel row in page.Items)
        {
            row.ApprovalDecision.TimeEntryApprovalDecisionId.Value.ShouldBe("decision");
            row.ApprovalDecision.Tenant.TenantId.ShouldBe(Tenant);
            row.ApprovedCorrection.ShouldNotBeNull().TimeEntryCorrectionId.Value.ShouldBe("correction");
            row.ApprovedCorrection.SourceApprovalDecisionId.Value.ShouldBe("decision");
            row.EventLineage.Select(item => item.Ordinal).ShouldBe([1L, 2L, 3L, 4L]);
        }
    }

    /// <summary>Creates a fixture <see cref="RecordTimeEntry"/> command for the enrolled Project.</summary>
    internal static RecordTimeEntry Capture(string owner = Entry) => new(new(owner), TimeEntryTargetReference.ForProject(new(Project)),
        new("contributor"), new(Activity), new(2026, 11, 28), 60, BillableState.Billable, ContributorCategory.Employee, null);

    /// <summary>Creates a fixture <see cref="CorrectApprovedTimeEntry"/> command updating duration to 75 minutes.</summary>
    internal static CorrectApprovedTimeEntry Correction(RecordTimeEntry capture) =>
        new(capture.TimeEntryId, new("correction"), capture.Target, capture.Contributor, capture.ActivityTypeId,
            capture.ServiceDate, 75, capture.BillableState, capture.ContributorCategory, null, new("Duration correction"));

    /// <summary>Asserts that a human Project workflow request fails closed with an empty 404.</summary>
    internal static async Task AssertHumanRefusalAsync(HttpClient client, string path, object payload, string actor,
        string tenant = Tenant, string? requestKey = null, string? party = null)
    {
        using HttpResponseMessage response = await PostHumanAsync(client, path, payload, actor, tenant, requestKey, party);
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync(Cancellation)).ShouldBeEmpty();
    }

    /// <summary>Submits a human Project workflow command and asserts HTTP 204 No Content.</summary>
    internal static async Task SubmitAsync(HttpClient client, string path, object command, string actor)
    {
        using HttpResponseMessage response = await PostHumanAsync(client, path, command, actor, Tenant, $"workflow-{path}");
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Cancellation));
    }

    /// <summary>Posts a signed human bearer request to the specified Project workflow route.</summary>
    internal static Task<HttpResponseMessage> PostHumanAsync(HttpClient client, string path, object payload, string actor,
        string tenant = Tenant, string? idempotency = null, string? party = null)
        => PostHumanContentAsync(client, path, JsonContent.Create(payload, options: s_json), actor, tenant, idempotency, party);

    /// <summary>Posts raw content using the same signed human bearer request as the JSON fixture.</summary>
    internal static async Task<HttpResponseMessage> PostHumanContentAsync(HttpClient client, string path, HttpContent content, string actor,
        string tenant = Tenant, string? idempotency = null, string? party = null, IEnumerable<string>? idempotencyValues = null)
    {
        var claims = new Dictionary<string, object> { ["sub"] = actor, ["tenant_id"] = tenant };
        if (party is not null)
        {
            claims["party_id"] = party;
        }

        string token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "workflow-test", Audience = "workflow-human",
            Claims = claims,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(s_signingKey), SecurityAlgorithms.HmacSha256),
            Expires = DateTime.UtcNow.AddMinutes(10)
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (idempotencyValues is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyValues);
        }
        else if (idempotency is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotency);
        }

        return await client.SendAsync(request, Cancellation);
    }

    /// <summary>Posts a signed internal workload request to the specified SDK route.</summary>
    internal static async Task<HttpResponseMessage> PostWorkloadAsync<T>(
        WebApplicationFactory<Program> host, HttpClient client, HttpRouteCatalogFixture catalog, string path, string operation, T payload,
        IReadOnlyDictionary<string, string>? bindings = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload, options: s_json) };
        var issuer = host.Services.GetRequiredService<IWorkloadAssertionIssuer>();
        string assertion = (await issuer.IssueAsync(new WorkloadAssertionRequest("timesheets", operation, bindings), Cancellation)).ShouldNotBeNull();
        request.Headers.Add(DaprAppChannelToken.HeaderName, SecretHeader);
        request.Headers.Add(EventStoreWorkloadAuthenticationDefaults.AssertionHeaderName, assertion);
        await catalog.AddHeadersAsync(host.Services, request, Cancellation);
        return await client.SendAsync(request, Cancellation);
    }

    /// <summary>Creates a composed in-process Timesheets HTTP host with the Project workflow enabled.</summary>
    internal static WebApplicationFactory<Program> CreateHost(WebApplicationFactory<Program> root,
        HttpRouteCatalogFixture catalog, InMemoryReadModelStore store, IEventStoreGatewayClient gateway, string? unavailable,
        bool contributorIsApprover = false, TimesheetsEvidencePolicyOptions? kernelOptions = null, ILoggerProvider? logger = null)
        => root.WithWebHostBuilder(builder =>
        {
            builder.UseSetting(DaprAppChannelToken.ConfigurationKey, SecretHeader);
            builder.UseSetting("Timesheets:InternalSurface:Port", "0");
            builder.UseSetting("EventStore:DomainService:AppId", "timesheets");
            builder.UseSetting("Authentication:JwtBearer:Issuer", "workflow-test");
            builder.UseSetting("Authentication:JwtBearer:Audience", "workflow-human");
            builder.UseSetting("Authentication:JwtBearer:SigningKey", Encoding.UTF8.GetString(s_signingKey));
            builder.UseSetting("Authentication:JwtBearer:AllowedAlgorithms:0", SecurityAlgorithms.HmacSha256);
            builder.UseSetting("Authentication:JwtBearer:RequireHttpsMetadata", "false");
            builder.UseSetting("Authentication:WorkloadIssuer:Workload", "eventstore");
            builder.UseSetting("Timesheets:ProjectWorkflow:Enabled", (unavailable != "opting-out").ToString());
            builder.UseSetting("Timesheets:ProjectWorkflow:TenantId", unavailable switch
            {
                "tenant-missing" => string.Empty,
                "tenant-whitespace" => "   ",
                _ => Tenant
            });
            builder.UseSetting("Timesheets:ProjectWorkflow:ProjectId", unavailable switch
            {
                "project-missing" => string.Empty,
                "project-whitespace" => "   ",
                _ => Project
            });
            builder.UseSetting("Timesheets:ProjectWorkflow:AuthorityGatewayEndpoint", unavailable switch
            {
                "endpoint-missing" => string.Empty,
                "endpoint-http" => "http://workflow-gateway.example",
                "endpoint-userinfo" => "https://user:pass@workflow-gateway.example",
                "endpoint-path" => "https://workflow-gateway.example/api",
                "endpoint-query" => "https://workflow-gateway.example/?a=1",
                "endpoint-fragment" => "https://workflow-gateway.example/#frag",
                _ => "https://workflow-gateway.example"
            });
            if (unavailable != "approval")
            {
                builder.UseSetting("Timesheets:ProjectWorkflow:ApproverPartyIds:0", "approver");
                if (unavailable == "approver-whitespace")
                {
                    builder.UseSetting("Timesheets:ProjectWorkflow:ApproverPartyIds:1", "   ");
                }
                else if (contributorIsApprover)
                {
                    builder.UseSetting("Timesheets:ProjectWorkflow:ApproverPartyIds:1", "contributor");
                }
            }
            builder.UseSetting("Timesheets:ProjectWorkflow:EvidencePolicy:ProjectionCommentsAllowed", "true");
            builder.UseSetting("Timesheets:ProjectWorkflow:EvidencePolicy:LegalHoldPolicyConfigured", "true");
            builder.UseSetting("Timesheets:ProjectWorkflow:EvidencePolicy:TenantRetentionOverridePolicyConfigured", "true");
            builder.UseSetting("Timesheets:ProjectWorkflow:EvidencePolicy:CommentSensitivityPolicyConfigured", (unavailable != "policy").ToString());
            builder.UseSetting("EventStore:Authentication:Authority", "https://workflow-authority.example/root");
            builder.UseSetting("EventStore:Authentication:TokenEndpoint", "https://workflow-authority.example/root/token");
            builder.UseSetting("EventStore:Authentication:ClientId", "workflow-authority");
            builder.UseSetting("EventStore:Authentication:ClientSecret", "isolated-test-credential");
            builder.ConfigureLogging(logging =>
            {
                logging.ClearProviders();
                if (logger is not null)
                {
                    logging.AddProvider(logger);
                }
            });
            builder.ConfigureServices(services =>
            {
                catalog.Configure(services);
                services.RemoveAll<IReadModelStore>();
                services.RemoveAll<IReadModelBatchStore>();
                services.RemoveAll<IEventStoreGatewayClient>();
                services.AddSingleton<IReadModelStore>(store);
                services.AddSingleton<IReadModelBatchStore>(store);
                services.AddSingleton(gateway);
                if (kernelOptions is not null)
                {
                    services.AddSingleton(kernelOptions);
                }
                if (unavailable == "ledger")
                {
                    services.RemoveAll<IApprovedTimeLedgerProjectionReader>();
                    services.AddSingleton<IApprovedTimeLedgerProjectionReader, UnavailableApprovedTimeLedgerProjectionReader>();
                }
                if (unavailable == "approval-unavailable")
                {
                    services.RemoveAll<IApprovalAuthoritySourceProvider>();
                }

                services.ConfigureAll<HttpStandardResilienceOptions>(options =>
                {
                    options.Retry.Delay = TimeSpan.FromMilliseconds(1);
                    options.Retry.UseJitter = false;
                });
                services.PostConfigure<MagicLinkSubmissionPollingOptions>(options =>
                {
                    options.Timeout = TimeSpan.FromSeconds(5);
                    options.PollInterval = TimeSpan.FromMilliseconds(10);
                    options.ReadbackTimeout = TimeSpan.FromSeconds(2);
                });

                services.AddHttpClient("EventStoreGatewayAuthorityToken")
                    .ConfigurePrimaryHttpMessageHandler(() => new ProjectWorkflowSiblingTransport(unavailable));
                services.AddHttpClient("TimesheetsProjectWorkflowAuthority")
                    .ConfigurePrimaryHttpMessageHandler(() => new ProjectWorkflowSiblingTransport(unavailable));
            });
        });

    /// <summary>Seeds the enrolled tenant's Activity Type catalog with the workflow Activity Type.</summary>
    internal static async Task SeedCatalogAsync(WebApplicationFactory<Program> host)
    {
        using IServiceScope scope = host.Services.CreateScope();
        var coordinator = scope.ServiceProvider.GetRequiredService<SharedProjectionEpochCoordinator>();
        var handler = scope.ServiceProvider.GetServices<IAsyncDomainProjectionHandler>()
            .OfType<TenantActivityTypeCatalogProjectionHandler>().Single();
        var identity = new DomainSharedProjectionRebuildIdentity(Tenant, "timesheets", handler.ProjectionType,
            "workflow-activity-rebuild", "isolated-catalog");
        var activity = new ActivityTypeCreated(new(Activity), ActivityTypeScope.Tenant, null, "Delivery", BillableState.Billable);
        ProjectionEventDto[] events = [new(typeof(ActivityTypeCreated).FullName!, JsonSerializer.SerializeToUtf8Bytes(activity, s_json),
            "json", 1, DateTimeOffset.UtcNow, "activity-seed", "activity-created", "operator", 1)];
        DomainSharedProjectionRebuildCandidate candidate = await handler.CreateEmptyCandidateAsync(identity, Cancellation);
        candidate = await handler.AccumulateAsync(identity, candidate, new(Tenant, "timesheets", Activity, events), Cancellation);
        DomainProjectionRebuildPlan plan = await handler.FinalizeAsync(identity, candidate, Cancellation);
        SharedProjectionScope projectionScope = handler.CreateScope(Tenant);
        _ = await coordinator.RegisterWriterAsync(projectionScope, handler.OrdinaryWriterId, Cancellation);
        _ = await coordinator.BeginAsync(projectionScope, identity.OperationId, "workflow-activity-inventory",
            new Dictionary<string, long> { [Activity] = 1 }, Cancellation);
        _ = await coordinator.StageAsync(projectionScope, identity.OperationId, plan.Operations, Cancellation);
        await coordinator.CommitAsync(projectionScope, identity.OperationId, Cancellation, requireOwnerSequenceHandoff: true);
        await coordinator.SeedCapturedOwnerSequenceAsync(projectionScope, identity.OperationId, Activity, 1, Cancellation);
        await coordinator.CompleteOwnerSequenceHandoffAsync(projectionScope, identity.OperationId, Cancellation);
        _ = await coordinator.CatchUpAsync(projectionScope,
            (delivery, generation, token) => handler.FoldCatchUpAsync(delivery, generation, coordinator, token), Cancellation);
    }

    /// <summary>Seeds the enrolled tenant's delivered ledger with one approved Project entry.</summary>
    internal static async Task SeedLedgerAsync(WebApplicationFactory<Program> host, bool requireOwnerHandoff)
        => await RebuildLedgerAsync(host, ExistingApprovedEntry,
            FixtureLedgerEvents(ExistingApprovedEntry, "contributor"), requireOwnerHandoff);

    private static Task DeactivateActivityAsync(WebApplicationFactory<Program> host)
        => DeliverCatalogEventAsync(host, Activity, 2, new ActivityTypeDeactivated(new(Activity)));

    private static async Task RestrictActiveActivityAsync(WebApplicationFactory<Program> host, SharedProjectionEpochCoordinator coordinator)
    {
        await DeliverCatalogEventAsync(host, "workflow-activity-policy", 1, new ProjectActivityTypeCatalogRestrictionConfigured(
            new(Project), IsRestricted: true, [], []));
        SharedProjectionReadResult<ActivityTypeCatalogReadModel> selected = await coordinator.ReadAsync<ActivityTypeCatalogReadModel>(
            TenantActivityTypeCatalogEpoch.CreateScope(Tenant), TenantActivityTypeCatalogReadModelAddress.StateKey(new(Tenant)), Cancellation);
        selected.IsStale.ShouldBeFalse();
        ActivityTypeCatalogReadModel current = selected.Value.ShouldNotBeNull();
        ActivityTypeCatalogItem activity = current.Items.ShouldHaveSingleItem();
        activity.IsActive.ShouldBeTrue();
        activity.IsAvailableForCapture.ShouldBeTrue();
        current.ProjectPolicy.ShouldNotBeNull().Restrictions.ShouldHaveSingleItem().IsRestricted.ShouldBeTrue();
    }

    private static async Task DeliverCatalogEventAsync(WebApplicationFactory<Program> host, string owner, long sequence, object payload)
    {
        const long position = 2;
        using IServiceScope scope = host.Services.CreateScope();
        var coordinator = scope.ServiceProvider.GetRequiredService<SharedProjectionEpochCoordinator>();
        var handler = scope.ServiceProvider.GetServices<IAsyncDomainProjectionHandler>()
            .OfType<TenantActivityTypeCatalogProjectionHandler>().Single();
        SharedProjectionScope catalogScope = handler.CreateScope(Tenant);
        SharedProjectionLease lease = await coordinator.RefreshLeaseAsync(catalogScope, handler.OrdinaryWriterId, Cancellation);
        Type payloadType = payload.GetType();
        ProjectionEventDto[] events = [new(payloadType.FullName!,
            JsonSerializer.SerializeToUtf8Bytes(payload, payloadType, s_json), "json", sequence, DateTimeOffset.UtcNow,
            "activity-seed", "activity-catalog-updated", "operator", position)];
        var request = new ProjectionRequest(Tenant, "timesheets", owner, events);
        var delivery = new SharedProjectionDelivery(owner, position, JsonSerializer.SerializeToUtf8Bytes(request, s_json), [2],
            OwnerSequenceNumber: sequence);
        (await coordinator.JournalAsync(catalogScope, lease, delivery, Cancellation)).ShouldBe(SharedProjectionJournalResult.Journaled);
        (await coordinator.CatchUpAsync(catalogScope, (item, generation, token) =>
            handler.FoldCatchUpAsync(item, generation, coordinator, token), Cancellation)).ShouldBe(1);
    }

    private static IEventPayload[] ApprovedOwnerEvents(string owner, string contributor)
    {
        var entry = new TimeEntryId(owner);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return
        [
            new StoredTimeEntryRecorded(new(entry, TimeEntryTargetReference.ForProject(new(Project)), new(contributor),
                new(Activity), ActivityTypeScope.Tenant, new(2026, 11, 28), 60, BillableState.Billable,
                TimeEntryApprovalState.Draft, ContributorCategory.Employee, null)),
            new StoredTimeEntrySubmitted(new(entry, new(contributor), new(Tenant), now, new("existing-submission"),
                TimeEntrySubmissionScope.SelectedEntries, TimeEntryApprovalState.Submitted)),
            new StoredTimeEntryApproved(new(entry, new("approver"), new(Tenant), now, new("existing-decision"),
                TimeEntryApprovalState.Approved, new(ApprovalAuthorityAction.EntryApproval, ApprovalAuthoritySource.ProjectApprover,
                    ApprovalAuthorityDecisionState.Allowed, "fixture-policy", "v1", ProjectionFreshnessMetadata.Fresh),
                TimeEntryApprovalScope.IndividualEntry))
        ];
    }

    private static ProjectionEventDto[] FixtureLedgerEvents(string owner, string contributor)
        => ApprovedOwnerEvents(owner, contributor).Select((item, index) => new ProjectionEventDto(item.GetType().FullName!,
            JsonSerializer.SerializeToUtf8Bytes(item, item.GetType(), s_json), "json", index + 1, DateTimeOffset.UtcNow,
            "existing-ledger-correlation", $"existing-ledger-event-{index}", "approver", index + 20)).ToArray();

    /// <summary>Maps persisted EventStore actor envelopes into projection delivery events.</summary>
    internal static ProjectionEventDto[] DeliveryEvents(IEnumerable<Hexalith.EventStore.Server.Events.EventEnvelope> stored)
        => stored.Select(item => new ProjectionEventDto(item.EventTypeName, item.Payload, item.SerializationFormat,
            item.SequenceNumber, item.Timestamp, item.CorrelationId, item.MessageId, item.UserId, item.SequenceNumber + 10)).ToArray();

    private static async Task SeedOwnerAsync(AggregateActor actor, int index)
    {
        string message = $"fixture-seed-{index}";
        var command = new CommandEnvelope(message, Tenant, "timesheets", Entry, "fixture-seed",
            JsonSerializer.SerializeToUtf8Bytes(index), message, message, "approver", null);
        (await actor.ProcessCommandAsync(command, Cancellation)).Accepted.ShouldBeTrue();
    }

    /// <summary>Reads the current owner aggregate history as a <see cref="DomainServiceCurrentState"/>.</summary>
    internal static async Task<DomainServiceCurrentState> ReadOwnerStateAsync(AggregateActor actor)
    {
        var history = await actor.GetEventsAsync(0);
        return new(null, [.. history.Select(AggregateActor.ToContractEventEnvelope)], 0, history[^1].SequenceNumber);
    }

    private static async Task RebuildLedgerAsync(
        WebApplicationFactory<Program> host, string owner, ProjectionEventDto[] events, bool requireOwnerHandoff = false,
        ProjectionEventDto[]? additionalHistory = null)
    {
        using IServiceScope scope = host.Services.CreateScope();
        var coordinator = scope.ServiceProvider.GetRequiredService<SharedProjectionEpochCoordinator>();
        var handler = scope.ServiceProvider.GetServices<IAsyncDomainProjectionHandler>()
            .OfType<ApprovedTimeLedgerProjectionHandler>().Single();
        var identity = new DomainSharedProjectionRebuildIdentity(Tenant, "timesheets", handler.ProjectionType,
            "workflow-ledger-rebuild", "isolated-catalog");
        DomainSharedProjectionRebuildCandidate candidate = await handler.CreateEmptyCandidateAsync(identity, Cancellation);
        candidate = await handler.AccumulateAsync(identity, candidate, new(Tenant, "timesheets", owner, events), Cancellation);
        var boundaries = new Dictionary<string, long> { [owner] = events[^1].GlobalPosition };
        if (additionalHistory is not null)
        {
            candidate = await handler.AccumulateAsync(identity, candidate,
                new(Tenant, "timesheets", ExistingApprovedEntry, additionalHistory), Cancellation);
            boundaries[ExistingApprovedEntry] = additionalHistory[^1].GlobalPosition;
        }

        DomainProjectionRebuildPlan plan = await handler.FinalizeAsync(identity, candidate, Cancellation);
        SharedProjectionScope projectionScope = handler.CreateScope(Tenant);
        _ = await coordinator.RegisterWriterAsync(projectionScope, handler.OrdinaryWriterId, Cancellation);
        _ = await coordinator.BeginAsync(projectionScope, identity.OperationId, "workflow-ledger-inventory",
            boundaries, Cancellation);
        _ = await coordinator.StageAsync(projectionScope, identity.OperationId, plan.Operations, Cancellation);
        await coordinator.CommitAsync(projectionScope, identity.OperationId, Cancellation, requireOwnerSequenceHandoff: requireOwnerHandoff);
        if (!requireOwnerHandoff)
        {
            _ = await coordinator.CatchUpAsync(projectionScope,
                (delivery, generation, token) => handler.FoldCatchUpAsync(delivery, generation, coordinator, token), Cancellation);
        }
    }

    /// <summary>Connects an owner <see cref="AggregateActor"/> to the composed HTTP host and gateway mock.</summary>
    internal static AggregateActor ConnectOwner(
        WebApplicationFactory<Program> host, HttpClient client, HttpRouteCatalogFixture catalog, IEventStoreGatewayClient gateway,
        Func<CommandStatusQueryResponse?, CommandStatusQueryResponse?>? observeStatus = null,
        IReadOnlyList<IEventPayload>? ownerSeed = null, FakeEventPublisher? publisher = null,
        InMemoryStateManager? actorState = null, InMemoryCommandStatusStore? commandStatuses = null,
        IDictionary<string, AggregateActor>? actorsByOwner = null)
    {
        InMemoryCommandStatusStore statuses = commandStatuses ?? new InMemoryCommandStatusStore();
        InMemoryStateManager stateManager = actorState ?? new InMemoryStateManager();
        var invoker = Substitute.For<IDomainServiceInvoker>();
        invoker.InvokeAsync(Arg.Any<CommandEnvelope>(), Arg.Any<object?>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                CommandEnvelope command = call.ArgAt<CommandEnvelope>(0);
                if (ownerSeed is not null && command.CommandType == "fixture-seed")
                {
                    return DomainResult.Success([ownerSeed[JsonSerializer.Deserialize<int>(command.Payload)]]);
                }

                using HttpResponseMessage response = await PostWorkloadAsync(host, client, catalog, "/process",
                    EventStoreWorkloadOperations.DomainServiceProcess, new DomainServiceRequest(command, call.ArgAt<object?>(1)));
                response.EnsureSuccessStatusCode();
                DomainServiceWireResult wire = (await response.Content.ReadFromJsonAsync<DomainServiceWireResult>(s_json, Cancellation)).ShouldNotBeNull();
                return new DomainResult([.. wire.Events.Select(item => new SerializedDomainEventPayload(item.EventTypeName,
                    item.Payload, item.SerializationFormat, item.MetadataVersion, item.EventContractType, item.PayloadVersion))]);
            });

        AggregateActor actor = MagicLinkConfirmationHttpBoundaryTests.CreateMagicLinkActor(new TimeEntryId(Entry),
            stateManager, statuses, invoker, Tenant, publisher);
        if (actorsByOwner is not null)
        {
            actorsByOwner[Entry] = actor;
        }

        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                SubmitCommandRequest request = call.ArgAt<SubmitCommandRequest>(0);
                string assertion = (await host.Services.GetRequiredService<IEventStoreGatewayWorkloadAssertionSource>()
                    .IssueAsync(EventStoreWorkloadOperations.GatewayCommandSubmit, request.Tenant, call.ArgAt<CancellationToken>(1)))
                    .ShouldNotBeNull();
                var signed = new JsonWebToken(assertion);
                signed.GetClaim(EventStoreWorkloadAuthenticationDefaults.TenantBindingClaimType).Value.ShouldBe(request.Tenant);
                signed.GetClaim(EventStoreWorkloadAuthenticationDefaults.DomainBindingClaimType).Value.ShouldBe(request.Domain);
                string person = signed.GetClaim(EventStoreWorkloadAuthenticationDefaults.ActorBindingClaimType).Value;
                var envelope = new CommandEnvelope(request.MessageId, request.Tenant, request.Domain, request.AggregateId,
                    request.CommandType, Encoding.UTF8.GetBytes(request.Payload.GetRawText()), request.MessageId, request.MessageId,
                    person, new()
                    {
                        [EventStoreGatewayVerifiedOrigin.ExtensionKey] = "timesheets",
                        [EventStoreGatewayVerifiedOrigin.ActorExtensionKey] = person
                    });
                AggregateActor targetActor = actor;
                if (actorsByOwner is not null && !actorsByOwner.TryGetValue(request.AggregateId, out targetActor!))
                {
                    targetActor = MagicLinkConfirmationHttpBoundaryTests.CreateMagicLinkActor(
                        new TimeEntryId(request.AggregateId), new InMemoryStateManager(), statuses, invoker, Tenant, publisher);
                    actorsByOwner[request.AggregateId] = targetActor;
                }

                _ = await targetActor.ProcessCommandAsync(envelope, call.ArgAt<CancellationToken>(1));
                return new SubmitCommandResponse(request.MessageId, MessageId: request.MessageId);
            });
        gateway.GetWorkloadCommandStatusAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                string tenant = call.ArgAt<string>(0);
                string message = call.ArgAt<string>(1);
                var status = await statuses.ReadStatusAsync(tenant, message, call.ArgAt<CancellationToken>(2));
                CommandStatusQueryResponse? observed = status is null ? null : new CommandStatusQueryResponse(status.CorrelationId!,
                    status.Status.ToString(), (int)status.Status, status.RejectionEventType, status.MessageId)
                {
                    TenantId = tenant, Domain = status.Domain, AggregateId = status.AggregateId, EventCount = status.EventCount,
                    CommittedEventSequence = status.CommittedEventSequence, FailureReason = status.FailureReason, Retryable = status.Retryable
                };
                return observeStatus is null ? observed : observeStatus(observed);
            });
        return actor;
    }
}
