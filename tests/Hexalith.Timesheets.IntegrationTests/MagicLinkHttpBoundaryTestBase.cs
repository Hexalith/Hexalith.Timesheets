using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Dapr.Actors;
using Dapr.Actors.Runtime;

using Hexalith.EventStore.Client.Discovery;
using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Client.Handlers;
using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Events;
using Hexalith.EventStore.Contracts.Projections;
using Hexalith.EventStore.Contracts.Queries;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.EventStore.DomainService;
using Hexalith.EventStore.Server.Actors;
using Hexalith.EventStore.Server.Commands;
using Hexalith.EventStore.Server.Configuration;
using Hexalith.EventStore.Server.DomainServices;
using Hexalith.EventStore.Server.Events;
using Hexalith.EventStore.ServiceDefaults.Authentication;
using Hexalith.EventStore.Testing.Fakes;
using Hexalith.Timesheets.Contracts.Commands.ExternalContributions;
using Hexalith.Timesheets.Contracts.Commands.MagicLinks;
using Hexalith.Timesheets.Contracts.Events.ActivityTypes;
using Hexalith.Timesheets.Contracts.Events.MagicLinks;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Models.MagicLinks;
using Hexalith.Timesheets.Contracts.Policies;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Projections.ActivityTypes;
using Hexalith.Timesheets.Projections.MagicLinks;
using Hexalith.Timesheets.Projections.TimeEntries;
using Hexalith.Timesheets.ReadModels.ActivityTypes;
using Hexalith.Timesheets.Runtime;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.MagicLinks.Commands;
using Hexalith.Timesheets.Server.Policies;
using Hexalith.Timesheets.Server.Runtime;
using Hexalith.Timesheets.Server.TimeEntries;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

using NSubstitute;

using Shouldly;

using ServerCapabilityState = Hexalith.Timesheets.Server.MagicLinks.MagicLinkCapabilityState;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>Shared stateless helpers and test host factory for parallel magic-link HTTP boundary test classes.</summary>
public abstract class MagicLinkHttpBoundaryTestBase(MagicLinkHttpBoundaryHostPool? hostPool = null)
{
    protected static readonly DateTimeOffset ObservedAtUtc = new(2026, 6, 19, 13, 30, 0, TimeSpan.Zero);
    internal static DateTimeOffset ObservedAtUtcValue => ObservedAtUtc;
    protected static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    protected static readonly MagicLinkSubmissionPollingOptions FastPollingOptions = new()
    {
        Timeout = TimeSpan.FromMilliseconds(250),
        PollInterval = TimeSpan.FromMilliseconds(10),
        ReadbackTimeout = TimeSpan.FromMilliseconds(100)
    };

    protected MagicLinkHttpBoundaryFactory CreateFactory(
        bool useConcreteLoader = false,
        int? internalPort = null,
        int? localPort = null,
        bool? useMismatchedClaims = null,
        Claim[]? claims = null,
        string? providerLoggingCategory = null,
        IMagicLinkTokenGenerator? tokenGenerator = null,
        IWorkloadAssertionIssuer? workloadAssertionIssuer = null,
        HttpMessageHandler? workloadGatewayHandler = null,
        ExternalContributionPolicyOptions? externalContributionPolicy = null,
        ITimeEntryCommentPublicationAuthority? commentAuthority = null,
        InMemoryReadModelStore? batchStore = null,
        IMagicLinkConfirmationCapabilityStateLoader? stateLoader = null,
        bool useLiveFixtureAdmission = false,
        IMagicLinkSystemExpiryAuthorizer? systemExpiryAuthorizer = null,
        IReadModelStore? readModelStore = null,
        MagicLinkSubmissionPollingOptions? pollingOptions = null)
        => new(
            useConcreteLoader: useConcreteLoader,
            internalPort: internalPort,
            localPort: localPort,
            useMismatchedClaims: useMismatchedClaims,
            claims: claims,
            providerLoggingCategory: providerLoggingCategory,
            tokenGenerator: tokenGenerator,
            workloadAssertionIssuer: workloadAssertionIssuer,
            workloadGatewayHandler: workloadGatewayHandler,
            externalContributionPolicy: externalContributionPolicy,
            commentAuthority: commentAuthority,
            batchStore: batchStore,
            stateLoader: stateLoader,
            useLiveFixtureAdmission: useLiveFixtureAdmission,
            systemExpiryAuthorizer: systemExpiryAuthorizer,
            readModelStore: readModelStore,
            pollingOptions: pollingOptions,
            hostPool: hostPool);

    protected static string RenderedDiagnostics(MagicLinkHttpBoundaryFactory factory)
        => string.Join(
            ' ',
            factory.Logs.Records
                .Where(static record => record.Category.StartsWith("Hexalith.Timesheets", StringComparison.Ordinal))
                .Select(static record => string.Join(' ', record.State)));

    protected static async Task<HttpResponseMessage> SendAsync(HttpClient client, ExternalRoute route, string token)
    {
        if (route.Method == HttpMethod.Get)
        {
            return await client.GetAsync($"{route.Path}?t={token}", TestContext.Current.CancellationToken)
                .ConfigureAwait(false);
        }

        object command = route.Action == MagicLinkAllowedAction.Confirm
            ? new ConfirmTimeThroughMagicLink()
            : AdjustCommand();
        return await client.PostAsJsonAsync($"{route.Path}?t={token}", command, TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
    }

    protected static async Task<HttpResponseMessage> SendWithRawQueryAsync(HttpClient client, ExternalRoute route, string rawQuery)
    {
        string url = rawQuery.Length == 0 ? route.Path : $"{route.Path}?{rawQuery}";
        if (route.Method == HttpMethod.Get)
        {
            return await client.GetAsync(url, TestContext.Current.CancellationToken).ConfigureAwait(false);
        }

        object command = route.Action == MagicLinkAllowedAction.Confirm
            ? new ConfirmTimeThroughMagicLink()
            : AdjustCommand();
        return await client.PostAsJsonAsync(url, command, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    protected static async Task<CapturedFailure> CaptureFailureAsync(
        HttpResponseMessage response,
        string name,
        string token)
    {
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)
            .ConfigureAwait(false);

        AssertSensitiveResponseMaterialAbsent(body, token);
        AssertSensitiveResponseHeadersAbsent(response, token);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, name);
        response.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("application/problem+json", name);

        JsonObject problem = JsonNode.Parse(body).ShouldNotBeNull().AsObject();
        problem["title"]?.GetValue<string>().ShouldBe(MagicLinkInvalidLinkDenial.Default.Title, name);
        problem["detail"]?.GetValue<string>().ShouldBe(MagicLinkInvalidLinkDenial.Default.Detail, name);
        problem.ContainsKey("errors").ShouldBeFalse(name);
        problem.ContainsKey("recoveryPath").ShouldBeFalse(name);
        problem.ContainsKey("RecoveryPath").ShouldBeFalse(name);

        return new CapturedFailure(
            name,
            response.StatusCode,
            response.Content.Headers.ContentType.MediaType!,
            NormalizeProblemJson(problem),
            HeaderSet(response),
            body);
    }

    protected static void AssertPrivateLinkHeaders(HttpResponseMessage response)
    {
        response.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        response.Headers.GetValues("Referrer-Policy").ShouldBe(["no-referrer"]);
    }

    protected static void AssertSensitiveDiagnosticsAbsent(LogRecord record, string token, params string[] identifiers)
    {
        string rendered = $"{record.Category} {record.Message} {string.Join(' ', record.State)} {string.Join(' ', record.Scopes)} {record.Exception}";
        AssertProtectedMaterialAbsent(rendered, token);
        foreach (string identifier in identifiers)
        {
            rendered.ShouldNotContain(identifier, Case.Insensitive);
        }

        if (record.Category.StartsWith("Hexalith.Timesheets", StringComparison.Ordinal))
        {
            AssertSensitiveMaterialAbsent(rendered, token);
            AssertDiagnosticDurationEvidenceAbsent(record);
        }
    }

    protected static void AssertProtectedMaterialAbsent(string content, string token)
    {
        string[] forbiddenTerms =
        [
            token,
            string.IsNullOrWhiteSpace(token) ? string.Empty : Hash(token),
            "party-1",
            "party-2",
            "project-1",
            "work-1",
            "time-entry-1",
            "time-entry-2",
            "sensitive customer comment"
        ];

        foreach (string forbiddenTerm in forbiddenTerms.Where(static value => !string.IsNullOrWhiteSpace(value)))
        {
            content.ShouldNotContain(forbiddenTerm, Case.Insensitive);
        }
    }

    protected static void AssertSensitiveMaterialAbsent(string content, string token)
    {
        AssertProtectedMaterialAbsent(content, token);
        string[] forbiddenTerms =
        [
            "comment",
            "token",
            "Delivery",
            "durationMinutes",
            "Draft",
            "RecoveryPath",
            "revoked",
            "used",
            "unauthorized",
            "cross-tenant",
            "wrong-recipient",
            "wrong-action",
            "stale-catalog",
            "project-owned",
            "repeated-token"
        ];

        foreach (string forbiddenTerm in forbiddenTerms.Where(static value => !string.IsNullOrWhiteSpace(value)))
        {
            content.ShouldNotContain(forbiddenTerm, Case.Insensitive);
        }
    }

    protected static void AssertSensitiveResponseMaterialAbsent(string content, string token)
    {
        AssertProtectedResponseMaterialAbsent(content, token);
        AssertSensitiveMaterialAbsent(content, token);
        AssertResponseDurationEvidenceAbsent(content);
    }

    protected static string NormalizeProblemJson(JsonObject problem)
    {
        JsonObject normalized = [];
        foreach ((string key, JsonNode? value) in problem.OrderBy(static property => property.Key, StringComparer.Ordinal))
        {
            if (key.Equals("traceId", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            normalized[key] = value?.DeepClone();
        }

        return normalized.ToJsonString(JsonOptions);
    }

    // Raw bodies retain traceId. These TestServer responses use fixed-width W3C Activity identifiers;
    // revisit this assertion if the host falls back to variable-width HttpContext.TraceIdentifier values.
    protected static int RawByteLength(string body) => Encoding.UTF8.GetByteCount(body);

    protected static string[] HeaderSet(HttpResponseMessage response)
        => response.Headers
            .Concat(response.Content.Headers)
            .Where(static header => !header.Key.Equals("Date", StringComparison.OrdinalIgnoreCase))
            .Select(static header => $"{header.Key}:{string.Join(",", header.Value)}")
            .Order(StringComparer.Ordinal)
            .ToArray();

    protected static (string Query, string Label)[] BlankTokenQueries()
        =>
        [
            ("t=", "empty"),
            ("t=%20%20", "whitespace"),
            (string.Empty, "missing")
        ];

    protected static string[] InternalDisclosureMaterial()
        =>
        [
            "sensitive customer comment",
            "supplier-api",
            "request-1",
            "Draft",
            "party-1",
            "party-2",
            "time-entry-1",
            "tenant-1"
        ];

    protected static string[] InvalidCaseNames()
        =>
        [
            "malformed",
            "unknown",
            "expired",
            "used",
            "revoked",
            "unauthorized",
            "cross-tenant",
            "wrong-recipient",
            "wrong-action",
            "stale-catalog",
            "project-owned",
            "repeated-token"
        ];

    protected static ExternalRoute[] ExternalRoutes()
        =>
        [
            new("confirm-get", HttpMethod.Get, "/api/timesheets/magic-links/confirm", MagicLinkAllowedAction.Confirm),
            new("confirm-submit", HttpMethod.Post, "/api/timesheets/magic-links/confirm/submit", MagicLinkAllowedAction.Confirm),
            new("adjust-get", HttpMethod.Get, "/api/timesheets/magic-links/adjust", MagicLinkAllowedAction.Adjust),
            new("adjust-submit", HttpMethod.Post, "/api/timesheets/magic-links/adjust/submit", MagicLinkAllowedAction.Adjust)
        ];

    protected static string Token(ExternalRoute route, string caseName) => $"{route.Name}-{caseName}";

    protected static string ValidConfirmToken() => "valid-confirm-token";

    protected static string ValidAdjustToken() => "valid-adjust-token";

    protected static string Hash(string token) => new CryptographicMagicLinkTokenGenerator().DeriveHash(token).Value;

    protected static AdjustTimeThroughMagicLink AdjustCommand()
        => new(
            new DateOnly(2026, 6, 20),
            75,
            ActivityId(),
            BillableState.NonBillable);

    protected static ServerCapabilityState IssuedState(
        string token,
        MagicLinkAllowedAction allowedAction,
        TenantReference? tenant = null,
        PartyReference? contributor = null,
        DateTimeOffset? expiresAtUtc = null)
    {
        ServerCapabilityState state = new();
        state.Apply(new MagicLinkConfirmationCapabilityIssued(
            new MagicLinkCapabilityId($"capability-{token}"),
            tenant ?? Tenant(),
            contributor ?? Contributor(),
            TimeEntryTargetReference.ForProject(Project()),
            ActivityId(),
            TimeEntryId(),
            MagicLinkTargetKind.ProposedTimeEntry,
            allowedAction,
            new MagicLinkTokenHash(Hash(token)),
            expiresAtUtc ?? ObservedAtUtc.AddDays(1),
            Operator(),
            ObservedAtUtc.AddHours(-1),
            new MagicLinkAuditMetadata("timesheets", "issue-1"),
            true));
        return state;
    }

    protected static TimeEntryState RecordedExternalState(
        PartyReference? contributor = null,
        TimeEntryId? timeEntryId = null,
        ActivityTypeScope activityTypeScope = ActivityTypeScope.Tenant)
    {
        TimeEntryState state = new();
        state.Apply(new TimeEntryRecorded(
            timeEntryId ?? TimeEntryId(),
            TimeEntryTargetReference.ForProject(Project()),
            contributor ?? Contributor(),
            ActivityId(),
            activityTypeScope,
            new DateOnly(2026, 6, 19),
            60,
            BillableState.Billable,
            TimeEntryApprovalState.Draft,
            ContributorCategory.ExternalContributor,
            null)
        {
            Comment = new TimeEntryComment("sensitive customer comment", TimeEntryCommentPolicy.SensitiveDefault),
            ExternalSource = new ExternalContributionSource("supplier-api", "request-1")
        });
        return state;
    }

    protected static ActivityTypeCatalogReadModel FreshCatalog()
        => new(
            [
                new(
                    ActivityId(),
                    ActivityTypeScope.Tenant,
                    null,
                    "Delivery",
                    true,
                    BillableState.Billable)
            ],
            ProjectionFreshnessMetadata.Fresh)
        {
            ProjectPolicy = new(new TenantReference("tenant-1"), true, [])
        };

    protected static ActivityTypeCreated ActivityCreated(ActivityTypeId? activityTypeId = null)
        => new(
            activityTypeId ?? ActivityId(),
            ActivityTypeScope.Tenant,
            null,
            "Delivery",
            BillableState.Billable);

    protected static ActivityTypeCatalogReadModel StaleCatalog()
        => new([], ProjectionFreshnessMetadata.Stale());

    // Mirrors the concrete loader's UnavailableTokenState(): no capability and no catalog.
    protected static ActivityTypeCatalogReadModel UnavailableCatalog()
        => new([], ProjectionFreshnessMetadata.Unavailable());

    protected static TenantReference Tenant() => new("tenant-1");

    protected static TenantReference OtherTenant() => new("tenant-2");

    protected static ProjectReference Project() => new("project-1");

    protected static PartyReference Contributor() => new("party-1");

    protected static PartyReference OtherContributor() => new("party-2");

    protected static PartyReference UnauthorizedContributor() => new("party-unauthorized");

    protected static PartyReference Operator() => new("operator-1");

    protected static ActivityTypeId ActivityId() => new("activity-type-1");

    protected static TimeEntryId TimeEntryId() => new("time-entry-1");

    protected sealed record ExternalRoute(
        string Name,
        HttpMethod Method,
        string Path,
        MagicLinkAllowedAction Action);

    protected sealed record CapturedFailure(
        string Name,
        HttpStatusCode StatusCode,
        string ContentType,
        string NormalizedBody,
        string[] Headers,
        string RawBody);

    protected internal sealed class MagicLinkHttpBoundaryFactory : IDisposable
    {
        private const string ChannelToken = MagicLinkHttpBoundaryHostPool.PooledMagicLinkWebHost.ChannelToken;

        private readonly MagicLinkHttpBoundaryHostPool? _hostPool;
        private readonly MagicLinkHttpBoundaryHostPool.PooledMagicLinkWebHost? _pooledHost;
        private readonly StandaloneMagicLinkWebHost? _standaloneHost;
        private readonly HttpRouteCatalogFixture _standaloneRouteCatalog = new();
        private bool _disposed;

        public MagicLinkHttpBoundaryFactory(
            bool useConcreteLoader = false,
            int? internalPort = null,
            int? localPort = null,
            bool? useMismatchedClaims = null,
            Claim[]? claims = null,
            string? providerLoggingCategory = null,
            IMagicLinkTokenGenerator? tokenGenerator = null,
            IWorkloadAssertionIssuer? workloadAssertionIssuer = null,
            HttpMessageHandler? workloadGatewayHandler = null,
            ExternalContributionPolicyOptions? externalContributionPolicy = null,
            ITimeEntryCommentPublicationAuthority? commentAuthority = null,
            InMemoryReadModelStore? batchStore = null,
            IMagicLinkConfirmationCapabilityStateLoader? stateLoader = null,
            bool useLiveFixtureAdmission = false,
            IMagicLinkSystemExpiryAuthorizer? systemExpiryAuthorizer = null,
            IReadModelStore? readModelStore = null,
            MagicLinkSubmissionPollingOptions? pollingOptions = null,
            MagicLinkHttpBoundaryHostPool? hostPool = null)
        {
            UseConcreteLoader = useConcreteLoader;
            LocalPort = localPort;
            CustomTokenGenerator = tokenGenerator;
            CustomCommentAuthority = commentAuthority;
            CustomStateLoader = stateLoader;
            CustomSystemExpiryAuthorizer = systemExpiryAuthorizer;
            CustomPollingOptions = pollingOptions;
            EffectiveReadModelStore = readModelStore ?? (batchStore is not null
                ? batchStore
                : useConcreteLoader ? Store : new UnavailableReadModelStore());
            EffectiveBatchStore = batchStore is not null ? batchStore : Store;
            Coordinator = new SharedProjectionEpochCoordinator(EffectiveReadModelStore, EffectiveBatchStore);
            AdminClaims = claims ??
            [
                new Claim("tenant_id", (useMismatchedClaims ?? useConcreteLoader) ? OtherTenant().TenantId : Tenant().TenantId),
                new Claim("party_id", (useMismatchedClaims ?? useConcreteLoader) ? OtherContributor().PartyId : Contributor().PartyId),
                new Claim(ClaimTypes.NameIdentifier,
                    (useMismatchedClaims ?? useConcreteLoader) ? OtherContributor().PartyId : Contributor().PartyId)
            ];

            bool canUsePool = hostPool is not null
                && internalPort is null
                && providerLoggingCategory is null
                && workloadAssertionIssuer is null
                && workloadGatewayHandler is null
                && externalContributionPolicy is null
                && !useLiveFixtureAdmission;
            if (canUsePool)
            {
                _hostPool = hostPool;
                _pooledHost = hostPool!.Rent(this);
            }
            else
            {
                _standaloneHost = new StandaloneMagicLinkWebHost(
                    this,
                    useConcreteLoader,
                    internalPort,
                    useMismatchedClaims,
                    claims,
                    providerLoggingCategory,
                    tokenGenerator,
                    workloadAssertionIssuer,
                    workloadGatewayHandler,
                    externalContributionPolicy,
                    commentAuthority,
                    batchStore,
                    stateLoader,
                    useLiveFixtureAdmission,
                    systemExpiryAuthorizer,
                    readModelStore,
                    pollingOptions);
            }
        }

        private WebApplicationFactory<Program> ActiveHost
            => (WebApplicationFactory<Program>?)_pooledHost ?? _standaloneHost!;

        public IServiceProvider Services => ActiveHost.Services;

        public TestServer Server => ActiveHost.Server;

        public HttpClient CreateClient() => ActiveHost.CreateClient();

        public WebApplicationFactory<Program> WithWebHostBuilder(Action<IWebHostBuilder> configuration)
            => ActiveHost.WithWebHostBuilder(configuration);

        /// <summary>Gets the isolated catalog observation used by the HTTP fixture.</summary>
        internal HttpRouteCatalogFixture RouteCatalog => _pooledHost?.RouteCatalog ?? _standaloneRouteCatalog;

        internal bool UseConcreteLoader { get; }

        internal Claim[] AdminClaims { get; }

        internal IMagicLinkTokenGenerator? CustomTokenGenerator { get; }

        internal ITimeEntryCommentPublicationAuthority? CustomCommentAuthority { get; }

        internal IMagicLinkConfirmationCapabilityStateLoader? CustomStateLoader { get; }

        internal IMagicLinkSystemExpiryAuthorizer? CustomSystemExpiryAuthorizer { get; }

        internal MagicLinkSubmissionPollingOptions? CustomPollingOptions { get; }

        internal IReadModelStore EffectiveReadModelStore { get; }

        internal IReadModelBatchStore EffectiveBatchStore { get; }

        internal SharedProjectionEpochCoordinator Coordinator { get; }

        public ScriptedAccessGuard AccessGuard { get; } = new();

        /// <summary>Gets the tenant/role admission seam used before transition state reads.</summary>
        public ITimesheetsTenantAccessValidator TenantAccessValidator { get; } = CreateTenantAccessValidator();

        public CapturingLoggerProvider Logs { get; } = new();

        /// <summary>Gets the actual authenticated request principal after the host boundary ran.</summary>
        public ClaimsPrincipal? AuthenticatedPrincipal { get; private set; }

        internal void SetAuthenticatedPrincipal(ClaimsPrincipal principal) => AuthenticatedPrincipal = principal;

        public ProjectionBackedReadModelStore Store { get; } = new();

        private ScriptedEventStoreGateway? _gateway;

        public ScriptedEventStoreGateway Gateway => _gateway ??= new ScriptedEventStoreGateway(() => Services);

        /// <summary>Gets the context observed from the actual host accessor during the latest request.</summary>
        public (TenantReference? Tenant, PartyReference? Actor, string? CorrelationId) ObservedTrustedContext { get; private set; }

        internal void SetObservedTrustedContext((TenantReference? Tenant, PartyReference? Actor, string? CorrelationId) context)
            => ObservedTrustedContext = context;

        /// <summary>Gets or sets the simulated local port for subsequent requests to this host.</summary>
        public int? LocalPort { get; set; }

        /// <summary>Gets the latest index dispatch using the host's admitted route fingerprint.</summary>
        public ProjectionDispatchRequest? LastIndexDispatch { get; private set; }

        /// <summary>Gets the setup coordinator so controlled cleanup tests can drain its own work.</summary>
        public SharedProjectionEpochCoordinator? CatalogSetupCoordinator { get; private set; }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_pooledHost is not null)
            {
                _hostPool!.Return(_pooledHost);
            }
            else
            {
                _standaloneHost?.Dispose();
            }
        }

        public async Task ProjectValidStateAsync(
            HttpClient client,
            string token,
            MagicLinkAllowedAction action,
            MagicLinkCapabilityId capabilityId,
            TimeEntryId timeEntryId,
            bool deactivateActivityType = false,
            ActivityTypeId? replacementActivityTypeId = null)
        {
            MagicLinkConfirmationCapabilityIssued issued = new(
                capabilityId,
                Tenant(),
                Contributor(),
                TimeEntryTargetReference.ForProject(Project()),
                ActivityId(),
                timeEntryId,
                MagicLinkTargetKind.ProposedTimeEntry,
                action,
                new MagicLinkTokenHash(Hash(token)),
                ObservedAtUtc.AddDays(1),
                Operator(),
                ObservedAtUtc.AddHours(-1),
                new MagicLinkAuditMetadata("timesheets", "issue-1"),
                true);
            TimeEntryRecorded recorded = RecordedExternalState(timeEntryId: timeEntryId).IsRecorded
                ? new TimeEntryRecorded(
                    timeEntryId,
                    TimeEntryTargetReference.ForProject(Project()),
                    Contributor(),
                    ActivityId(),
                    ActivityTypeScope.Tenant,
                    new DateOnly(2026, 6, 19),
                    60,
                    BillableState.Billable,
                    TimeEntryApprovalState.Draft,
                    ContributorCategory.ExternalContributor,
                    null)
                : throw new InvalidOperationException();

            ProjectionEventDto issuedProjectionEvent = ProjectionEvent(1, issued);
            using IServiceScope scope = Services.CreateScope();
            DomainProjectionIdentityOptions projectionIdentity = scope.ServiceProvider
                .GetRequiredService<IOptions<DomainProjectionIdentityOptions>>()
                .Value;
            ProjectionDispatchRoute[] routes = scope.ServiceProvider
                .GetServices<IAsyncDomainProjectionHandler>()
                .Where(static handler => string.Equals(handler.Domain, "timesheets", StringComparison.Ordinal))
                .Select(static handler => new ProjectionDispatchRoute(handler.Domain, handler.ProjectionType))
                .ToArray();
            string fingerprint = ProjectionRouteCatalogFingerprint.Compute(
                projectionIdentity.AppId,
                projectionIdentity.ServiceVersion,
                routes);
            await DispatchProjectionAsync(
                client,
                new ProjectionRequest(Tenant().TenantId, "timesheets", capabilityId.Value, [issuedProjectionEvent]),
                MagicLinkTokenHashCapabilityIndexProjection.ProjectionName,
                $"dispatch-{capabilityId.Value}",
                fingerprint);

            if (!Store.ContainsSelectedCatalog(Tenant()))
            {
                await DispatchProjectionAsync(
                    client,
                    new ProjectionRequest(
                        Tenant().TenantId,
                        "timesheets",
                        ActivityId().Value,
                        deactivateActivityType
                            ? [ProjectionEvent(1, ActivityCreated()), ProjectionEvent(2, new ActivityTypeDeactivated(ActivityId()))]
                            : [ProjectionEvent(1, ActivityCreated())]),
                    TenantActivityTypeCatalogProjection.ProjectionName,
                    "dispatch-catalog-live",
                    fingerprint);
                Store.GetSelectedCatalog(Tenant())
                    .ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Fresh);
                var catalogHandler = new TenantActivityTypeCatalogProjectionHandler(Store);
                var catalogCoordinator = new SharedProjectionEpochCoordinator(Store, Store);
                CatalogSetupCoordinator = catalogCoordinator;
                SharedProjectionScope catalogScope = catalogHandler.CreateScope(Tenant().TenantId);
                var rebuildIdentity = new DomainSharedProjectionRebuildIdentity(Tenant().TenantId, "timesheets",
                    catalogHandler.ProjectionType, "fixture-catalog-rebuild", fingerprint);
                ProjectionRequest completeCatalogHistory = new(Tenant().TenantId, "timesheets", ActivityId().Value,
                    deactivateActivityType
                        ? [ProjectionEvent(1, ActivityCreated()), ProjectionEvent(2, new ActivityTypeDeactivated(ActivityId()))]
                        : [ProjectionEvent(1, ActivityCreated())]);
                await catalogCoordinator.BeginAsync(catalogScope, rebuildIdentity.OperationId, "fixture-inventory",
                    new Dictionary<string, long> { [ActivityId().Value] = completeCatalogHistory.Events[^1].GlobalPosition });
                DomainSharedProjectionRebuildCandidate catalogCandidate = await catalogHandler.CreateEmptyCandidateAsync(
                    rebuildIdentity, TestContext.Current.CancellationToken);
                catalogCandidate = await catalogHandler.AccumulateAsync(rebuildIdentity, catalogCandidate,
                    completeCatalogHistory, TestContext.Current.CancellationToken);
                DomainProjectionRebuildPlan catalogPlan = await catalogHandler.FinalizeAsync(rebuildIdentity,
                    catalogCandidate, TestContext.Current.CancellationToken);
                await catalogCoordinator.StageAsync(catalogScope, rebuildIdentity.OperationId, catalogPlan.Operations);
                await catalogCoordinator.CommitAsync(catalogScope, rebuildIdentity.OperationId);
                await catalogCoordinator.CatchUpAsync(catalogScope,
                    (delivery, generation, cancellation) => catalogHandler.FoldCatchUpAsync(
                        delivery, generation, catalogCoordinator, cancellation));
            }

            Gateway.WithStream(Tenant().TenantId, capabilityId.Value, StreamEvent(1, issued));
            Gateway.WithStream(Tenant().TenantId, timeEntryId.Value, StreamEvent(1, recorded));
            if (replacementActivityTypeId is not null)
            {
                await DispatchProjectionAsync(client,
                    new ProjectionRequest(Tenant().TenantId, "timesheets", replacementActivityTypeId.Value,
                        [ProjectionEvent(1, ActivityCreated(replacementActivityTypeId))]),
                    TenantActivityTypeCatalogProjection.ProjectionName, "dispatch-active-replacement", fingerprint);
            }
        }

        public Task<ProjectionDispatchOutcome> DeliverProjectRestrictionAsync(
            HttpClient client, TenantReference tenant, ActivityTypeId[] allowed)
            => DispatchProjectionAsync(client, new ProjectionRequest(tenant.TenantId, "timesheets", "project-policy-source",
                [ProjectionEvent(1, new ProjectActivityTypeCatalogRestrictionConfigured(Project(), true, allowed, []))]),
                TenantActivityTypeCatalogProjection.ProjectionName, "restriction-" + tenant.TenantId,
                LastIndexDispatch!.CatalogFingerprint);

        public async Task ProjectCrossTenantCandidateAsync(
            HttpClient client,
            string token,
            MagicLinkAllowedAction action,
            MagicLinkCapabilityId capabilityId,
            TimeEntryId timeEntryId)
        {
            await ProjectValidStateAsync(client, token, action, capabilityId, timeEntryId);
            var mismatched = new MagicLinkConfirmationCapabilityIssued(
                capabilityId,
                OtherTenant(),
                Contributor(),
                TimeEntryTargetReference.ForProject(Project()),
                ActivityId(),
                timeEntryId,
                MagicLinkTargetKind.ProposedTimeEntry,
                action,
                new MagicLinkTokenHash(Hash(token)),
                ObservedAtUtc.AddDays(1),
                Operator(),
                ObservedAtUtc.AddHours(-1),
                new MagicLinkAuditMetadata("timesheets", "issue-1"),
                true);
            Gateway.WithStream(Tenant().TenantId, capabilityId.Value, StreamEvent(1, mismatched));
        }

        public async Task ProjectRejectedCatalogStateAsync(HttpClient client, string token, string scenario)
        {
            var capabilityId = new MagicLinkCapabilityId($"capability-{scenario}");
            var timeEntryId = new TimeEntryId($"time-entry-{scenario}");
            MagicLinkConfirmationCapabilityIssued issued = new(
                capabilityId,
                Tenant(),
                Contributor(),
                TimeEntryTargetReference.ForProject(Project()),
                ActivityId(),
                timeEntryId,
                MagicLinkTargetKind.ProposedTimeEntry,
                MagicLinkAllowedAction.Confirm,
                new MagicLinkTokenHash(Hash(token)),
                ObservedAtUtc.AddDays(1),
                Operator(),
                ObservedAtUtc.AddHours(-1),
                new MagicLinkAuditMetadata("timesheets", "issue-1"),
                true);
            var recorded = new TimeEntryRecorded(
                timeEntryId,
                TimeEntryTargetReference.ForProject(Project()),
                Contributor(),
                ActivityId(),
                ActivityTypeScope.Tenant,
                new DateOnly(2026, 6, 19),
                60,
                BillableState.Billable,
                TimeEntryApprovalState.Draft,
                ContributorCategory.ExternalContributor,
                null);
            ProjectionEventDto[] rejectedCatalogEvents = scenario switch
            {
                "missing-sequence" =>
                [
                    ProjectionEvent(1, ActivityCreated()),
                    ProjectionEvent(3, new ActivityTypeRenamed(ActivityId(), "Renamed"))
                ],
                "identity-conflict" =>
                [ProjectionEvent(1, ActivityCreated(new ActivityTypeId("activity-type-other")))],
                "unreadable" =>
                [
                    ProjectionEvent(1, ActivityCreated()),
                    ProjectionEvent(2, new ActivityTypeRenamed(ActivityId(), "Renamed")) with
                    {
                        Payload = "{"u8.ToArray()
                    }
                ],
                _ => throw new InvalidOperationException($"Unknown rejected catalog scenario '{scenario}'.")
            };

            using IServiceScope scope = Services.CreateScope();
            DomainProjectionIdentityOptions projectionIdentity = scope.ServiceProvider
                .GetRequiredService<IOptions<DomainProjectionIdentityOptions>>()
                .Value;
            ProjectionDispatchRoute[] routes = scope.ServiceProvider
                .GetServices<IAsyncDomainProjectionHandler>()
                .Where(static handler => string.Equals(handler.Domain, "timesheets", StringComparison.Ordinal))
                .Select(static handler => new ProjectionDispatchRoute(handler.Domain, handler.ProjectionType))
                .ToArray();
            string fingerprint = ProjectionRouteCatalogFingerprint.Compute(
                projectionIdentity.AppId,
                projectionIdentity.ServiceVersion,
                routes);
            await DispatchProjectionAsync(
                client,
                new ProjectionRequest(
                    Tenant().TenantId,
                    "timesheets",
                    capabilityId.Value,
                    [ProjectionEvent(1, issued)]),
                MagicLinkTokenHashCapabilityIndexProjection.ProjectionName,
                $"dispatch-{capabilityId.Value}",
                fingerprint);
            await DispatchProjectionAsync(
                client,
                new ProjectionRequest(
                    Tenant().TenantId,
                    "timesheets",
                    ActivityId().Value,
                    rejectedCatalogEvents),
                TenantActivityTypeCatalogProjection.ProjectionName,
                $"dispatch-catalog-{scenario}",
                fingerprint,
                scenario == "missing-sequence" ? ProjectionDispatchStatus.Failed : ProjectionDispatchStatus.Retryable,
                scenario == "missing-sequence" ? ProjectionDispatchReasonCodes.MalformedOutcome
                    : ProjectionDispatchReasonCodes.PartialRetry);

            Gateway.WithStream(Tenant().TenantId, capabilityId.Value, StreamEvent(1, issued));
            Gateway.WithStream(Tenant().TenantId, timeEntryId.Value, StreamEvent(1, recorded));
        }

        private sealed class StandaloneMagicLinkWebHost(
            MagicLinkHttpBoundaryFactory owner,
            bool useConcreteLoader,
            int? internalPort,
            bool? useMismatchedClaims,
            Claim[]? claims,
            string? providerLoggingCategory,
            IMagicLinkTokenGenerator? tokenGenerator,
            IWorkloadAssertionIssuer? workloadAssertionIssuer,
            HttpMessageHandler? workloadGatewayHandler,
            ExternalContributionPolicyOptions? externalContributionPolicy,
            ITimeEntryCommentPublicationAuthority? commentAuthority,
            InMemoryReadModelStore? batchStore,
            IMagicLinkConfirmationCapabilityStateLoader? stateLoader,
            bool useLiveFixtureAdmission,
            IMagicLinkSystemExpiryAuthorizer? systemExpiryAuthorizer,
            IReadModelStore? readModelStore,
            MagicLinkSubmissionPollingOptions? pollingOptions) : WebApplicationFactory<Program>
        {
            protected override void ConfigureWebHost(IWebHostBuilder builder)
            {
                if (useLiveFixtureAdmission)
                {
                    builder.UseEnvironment("Development");
                    builder.UseSetting("Timesheets:LiveDaprFixture:Enabled", "true");
                }

                builder.UseSetting(DaprAppChannelToken.ConfigurationKey, ChannelToken);
                builder.UseSetting("EventStore:DomainService:AppId", "timesheets");
                builder.UseSetting("Authentication:JwtBearer:Issuer", "timesheets-test-issuer");
                builder.UseSetting("Authentication:JwtBearer:Audience", "hexalith-eventstore");
                builder.UseSetting("Authentication:JwtBearer:SigningKey", Convert.ToBase64String(Encoding.UTF8.GetBytes(new string('k', 32))));
                builder.UseSetting("Authentication:JwtBearer:AllowedAlgorithms:0", SecurityAlgorithms.HmacSha256);
                builder.UseSetting("Authentication:JwtBearer:RequireHttpsMetadata", "false");
                builder.UseSetting("Authentication:WorkloadIssuer:Workload", "eventstore");

                if (providerLoggingCategory is not null)
                {
                    string providerName = typeof(CapturingLoggerProvider).FullName!;
                    builder.UseSetting($"Logging:{providerName}:LogLevel:{providerLoggingCategory}", "Information");
                    builder.UseSetting($"Logging:{providerName}:LogLevel:Hexalith.Timesheets.Tests.LoggingProbe", "Debug");
                }

                if (internalPort is { } port)
                {
                    builder.UseSetting("Timesheets:InternalSurface:Port", port.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }

                builder.ConfigureLogging(logging =>
                {
                    logging.ClearProviders();
                    logging.AddProvider(owner.Logs);
                });

                builder.ConfigureServices(services =>
                {
                    owner._standaloneRouteCatalog.Configure(services, workloadGatewayHandler is CapturingWorkloadGatewayHandler captured
                        ? captured.CreateInvocationTransport : null);
                    // Port-specific tests set Connection.LocalPort before the guard; other in-process
                    // journeys explicitly open the projection route without claiming listener coverage.
                    services.Configure<InternalSurfaceOptions>(options => options.AllowOnAnyPort = internalPort is null);
                    if (stateLoader is not null)
                    {
                        services.RemoveAll<IMagicLinkConfirmationCapabilityStateLoader>();
                        services.AddSingleton(stateLoader);
                    }
                    else if (!useConcreteLoader)
                    {
                        services.RemoveAll<IMagicLinkConfirmationCapabilityStateLoader>();
                        services.AddScoped<IMagicLinkConfirmationCapabilityStateLoader, ScriptedMagicLinkStateLoader>();
                    }

                    if (!useLiveFixtureAdmission)
                    {
                        services.RemoveAll<ITimesheetsAccessGuard>();
                        services.AddSingleton<ITimesheetsAccessGuard>(owner.AccessGuard);
                        services.RemoveAll<ITimesheetsTenantAccessValidator>();
                        services.AddSingleton(owner.TenantAccessValidator);
                    }

                    if (externalContributionPolicy is not null)
                    {
                        services.RemoveAll<ExternalContributionPolicyOptions>();
                        services.AddSingleton(externalContributionPolicy);
                    }

                    if (commentAuthority is not null)
                    {
                        services.RemoveAll<ITimeEntryCommentPublicationAuthority>();
                        services.AddSingleton(commentAuthority);
                    }

                    if (systemExpiryAuthorizer is not null)
                    {
                        services.RemoveAll<IMagicLinkSystemExpiryAuthorizer>();
                        services.AddSingleton(systemExpiryAuthorizer);
                    }

                    if (tokenGenerator is not null)
                    {
                        services.RemoveAll<IMagicLinkTokenGenerator>();
                        services.AddSingleton<IMagicLinkTokenGenerator>(tokenGenerator);
                    }

                    services.RemoveAll<IReadModelStore>();
                    services.RemoveAll<DaprReadModelStore>();
                    IReadModelStore projectionStore = readModelStore ?? (batchStore is not null
                        ? batchStore
                        : useConcreteLoader ? owner.Store : new UnavailableReadModelStore());
                    services.AddSingleton<IReadModelStore>(provider =>
                    {
                        owner.Store.HttpContextAccessor = provider.GetRequiredService<IHttpContextAccessor>();
                        return projectionStore;
                    });
                    services.RemoveAll<IReadModelBatchStore>();
                    services.AddSingleton<IReadModelBatchStore>(batchStore is not null
                        ? batchStore : owner.Store);

                    if (workloadGatewayHandler is null)
                    {
                        services.RemoveAll<IEventStoreGatewayClient>();
                        services.AddSingleton<IEventStoreGatewayClient>(owner.Gateway);
                    }
                    else
                    {
                        services.Configure<HttpClientFactoryOptions>(nameof(IEventStoreGatewayClient),
                            options => options.HttpMessageHandlerBuilderActions.Add(
                                handlerBuilder => handlerBuilder.PrimaryHandler = workloadGatewayHandler));
                    }

                    if (workloadAssertionIssuer is not null)
                    {
                        services.RemoveAll<IWorkloadAssertionIssuer>();
                        services.AddSingleton(workloadAssertionIssuer);
                    }

                    if (pollingOptions is not null)
                    {
                        services.PostConfigure<MagicLinkSubmissionPollingOptions>(options =>
                        {
                            options.Timeout = pollingOptions.Timeout;
                            options.PollInterval = pollingOptions.PollInterval;
                            options.ReadbackTimeout = pollingOptions.ReadbackTimeout;
                        });
                    }

                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(new StaticTimeProvider(ObservedAtUtc));

                    Claim[] adminClaims = claims ??
                    [
                        new Claim("tenant_id", (useMismatchedClaims ?? useConcreteLoader) ? OtherTenant().TenantId : Tenant().TenantId),
                        new Claim("party_id", (useMismatchedClaims ?? useConcreteLoader) ? OtherContributor().PartyId : Contributor().PartyId),
                        new Claim(ClaimTypes.NameIdentifier,
                            (useMismatchedClaims ?? useConcreteLoader) ? OtherContributor().PartyId : Contributor().PartyId)
                    ];
                    services.AddSingleton<IClaimsTransformation>(provider =>
                        new MagicLinkFixtureClaimsTransformation(provider.GetRequiredService<IHttpContextAccessor>(), adminClaims));

                    services.AddSingleton<IStartupFilter>(new ClaimsStartupFilter(
                        useMismatchedClaims ?? useConcreteLoader,
                        () => owner.LocalPort,
                        accessor => owner.ObservedTrustedContext = (accessor.CurrentTenant, accessor.CurrentActor, accessor.CurrentCorrelationId),
                        claims,
                        principal => owner.AuthenticatedPrincipal = principal));
                });
            }
        }

        private async Task<ProjectionDispatchOutcome> DispatchProjectionAsync(
            HttpClient client,
            ProjectionRequest request,
            string projectionType,
            string dispatchId,
            string fingerprint,
            ProjectionDispatchStatus expectedStatus = ProjectionDispatchStatus.Completed,
            string? expectedReasonCode = null)
        {
            var dispatch = new ProjectionDispatchRequest(request, [projectionType], dispatchId, fingerprint);
            if (projectionType == MagicLinkTokenHashCapabilityIndexProjection.ProjectionName)
            {
                LastIndexDispatch = dispatch;
            }
            using HttpResponseMessage projectionResponse = await PostProjectionAsync(client, "/project/v2", dispatch);
            projectionResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
            ProjectionDispatchOutcome outcome = (await projectionResponse.Content
                    .ReadFromJsonAsync<ProjectionDispatchResponse>(JsonOptions, TestContext.Current.CancellationToken))
                .ShouldNotBeNull()
                .Outcomes
                .ShouldHaveSingleItem();
            outcome.ProjectionType.ShouldBe(projectionType);
            outcome.Status.ShouldBe(expectedStatus);
            outcome.ReasonCode.ShouldBe(expectedReasonCode);
            return outcome;
        }

        public async Task<HttpResponseMessage> PostProjectionAsync(
            HttpClient client,
            string route,
            ProjectionDispatchRequest dispatch,
            string? assertion = null)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, route)
            {
                Content = JsonContent.Create(dispatch, options: JsonOptions)
            };
            await AddWorkloadHeadersAsync(request, EventStoreWorkloadOperations.DomainServiceProject, assertion);

            return await client.SendAsync(request, TestContext.Current.CancellationToken);
        }

        public async Task<HttpResponseMessage> PostProjectionPartAsync(
            HttpClient client, ProjectionRebuildTransportPartRequest part)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, "/project/rebuild/part/v1")
            {
                Content = JsonContent.Create(part, options: JsonOptions)
            };
            await AddWorkloadHeadersAsync(request, EventStoreWorkloadOperations.DomainServiceProject);
            return await client.SendAsync(request, TestContext.Current.CancellationToken);
        }

        public async Task<HttpResponseMessage> PostSharedProjectionAsync(
            HttpClient client, DomainSharedProjectionRebuildRequest rebuild,
            CancellationToken cancellationToken)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, "/project/rebuild/shared/v1")
            {
                Content = JsonContent.Create(rebuild, options: JsonOptions)
            };
            await AddWorkloadHeadersAsync(request, EventStoreWorkloadOperations.DomainServiceProject);
            return await client.SendAsync(request, cancellationToken);
        }

        public async Task<HttpResponseMessage> ForwardCoordinatorProjectionAsync(
            HttpClient client, HttpRequestMessage source, CancellationToken cancellationToken)
        {
            string path = source.RequestUri?.AbsolutePath
                ?? throw new InvalidOperationException("The coordinator request has no route.");
            int routeStart = path.IndexOf("/project/", StringComparison.Ordinal);
            if (routeStart < 0)
            {
                throw new InvalidOperationException("The coordinator request is outside projection routes.");
            }

            using HttpRequestMessage request = new(source.Method, path[routeStart..]);
            if (source.Content is not null)
            {
                request.Content = new ByteArrayContent(
                    await source.Content.ReadAsByteArrayAsync(cancellationToken));
                request.Content.Headers.ContentType = source.Content.Headers.ContentType;
            }

            await AddWorkloadHeadersAsync(request, EventStoreWorkloadOperations.DomainServiceProject);
            return await client.SendAsync(request, cancellationToken);
        }

        public async Task<HttpResponseMessage> PostProtectedManagementAsync<T>(HttpClient client, string route, T body,
            string operation = EventStoreWorkloadOperations.DomainServiceProcess)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, route)
            {
                Content = JsonContent.Create(body, options: JsonOptions)
            };
            await AddWorkloadHeadersAsync(request, operation);
            return await client.SendAsync(request, TestContext.Current.CancellationToken);
        }

        private static ITimesheetsTenantAccessValidator CreateTenantAccessValidator()
        {
            ITimesheetsTenantAccessValidator validator = Substitute.For<ITimesheetsTenantAccessValidator>();
            validator.ValidateAsync(Arg.Any<TimesheetsRequestContext>(), Arg.Any<TimesheetsOperation>(), Arg.Any<CancellationToken>())
                .Returns(TimesheetsTenantAccessResult.Authorized());
            return validator;
        }

        private async Task AddWorkloadHeadersAsync(HttpRequestMessage request, string operation, string? assertion = null)
        {
            assertion ??= await IssueAssertionAsync(operation);
            request.Headers.Add(DaprAppChannelToken.HeaderName, ChannelToken);
            request.Headers.Add(EventStoreWorkloadAuthenticationDefaults.AssertionHeaderName, assertion);
            await AddCatalogHeadersAsync(request);
        }

        /// <summary>Binds a fixture call to the platform's committed generation.</summary>
        public Task AddCatalogHeadersAsync(HttpRequestMessage request)
            => RouteCatalog.AddHeadersAsync(Services, request, TestContext.Current.CancellationToken);

        public async Task<string> IssueAssertionAsync(string operation)
        {
            DomainProjectionIdentityOptions identity = Services
                .GetRequiredService<IOptions<DomainProjectionIdentityOptions>>()
                .Value;
            return (await Services.GetRequiredService<IWorkloadAssertionIssuer>()
                .IssueAsync(new WorkloadAssertionRequest(identity.AppId, operation),
                    TestContext.Current.CancellationToken)).ShouldNotBeNull();
        }

        /// <summary>Creates an event for mapped fixture projection delivery.</summary>
        public static ProjectionEventDto ProjectionEvent(long sequence, object payload)
            => new(
                payload.GetType().FullName!,
                JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions),
                "json",
                sequence,
                ObservedAtUtc,
                "correlation-1",
                $"projection-{sequence}",
                Operator().PartyId,
                sequence);

        private static StreamReadEvent StreamEvent(long sequence, object payload)
            => new(
                sequence,
                payload.GetType().FullName!,
                JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions),
                "json",
                1,
                $"stream-{sequence}",
                "correlation-1",
                null,
                ObservedAtUtc,
                Operator().PartyId);
    }

    protected sealed class ClaimsStartupFilter(
        bool useMismatchedClaims,
        Func<int?> localPort,
        Action<ITimesheetsTrustedContextAccessor> captureContext,
        Claim[]? claims,
        Action<ClaimsPrincipal> captureAuthenticatedPrincipal) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
            => app =>
            {
                app.Use(async (context, following) =>
                {
                    if (localPort() is { } port)
                    {
                        context.Connection.LocalPort = port;
                    }

                    context.User = new ClaimsPrincipal(new ClaimsIdentity(claims ??
                    [
                        new Claim("tenant_id", useMismatchedClaims ? OtherTenant().TenantId : Tenant().TenantId),
                        new Claim("party_id", useMismatchedClaims ? OtherContributor().PartyId : Contributor().PartyId),
                        new Claim(
                            ClaimTypes.NameIdentifier,
                            useMismatchedClaims ? OtherContributor().PartyId : Contributor().PartyId)
                    ], "TestAuth"));

                    captureContext(context.RequestServices.GetRequiredService<ITimesheetsTrustedContextAccessor>());

                    await following(context).ConfigureAwait(false);
                    captureAuthenticatedPrincipal(context.User);
                });
                next(app);
            };
    }

    protected internal sealed class ScriptedMagicLinkStateLoader : IMagicLinkConfirmationCapabilityStateLoader
    {
        public ValueTask<ActivityTypeCatalogReadModel> LoadActivityTypeCatalogAsync(CancellationToken cancellationToken)
            => ValueTask.FromResult(FreshCatalog());

        public ValueTask<ServerCapabilityState?> LoadCapabilityAsync(
            MagicLinkCapabilityId capabilityId,
            CancellationToken cancellationToken)
            => ValueTask.FromResult<ServerCapabilityState?>(null);

        public ValueTask<MagicLinkEndpointTokenState> LoadTokenStateAsync(
            string oneTimeToken,
            CancellationToken cancellationToken)
            => ValueTask.FromResult(StateFor(oneTimeToken));

        private static MagicLinkEndpointTokenState StateFor(string token)
        {
            if (token == ValidConfirmToken())
            {
                return new(IssuedState(token, MagicLinkAllowedAction.Confirm), RecordedExternalState(), FreshCatalog());
            }

            if (token == ValidAdjustToken())
            {
                return new(IssuedState(token, MagicLinkAllowedAction.Adjust), RecordedExternalState(), FreshCatalog());
            }

            ExternalRoute route = ExternalRoutes().Single(candidate => token.StartsWith($"{candidate.Name}-", StringComparison.Ordinal));
            string caseName = token[(route.Name.Length + 1)..];
            MagicLinkAllowedAction action = caseName == "wrong-action"
                ? route.Action == MagicLinkAllowedAction.Confirm ? MagicLinkAllowedAction.Adjust : MagicLinkAllowedAction.Confirm
                : route.Action;

            ServerCapabilityState? state = caseName switch
            {
                "malformed" or "unknown" or "unresolved" => null,
                "expired" => IssuedState(token, action, expiresAtUtc: ObservedAtUtc),
                // The concrete loader rejects a candidate/capability tenant mismatch before a
                // capability state can reach the HTTP boundary.
                "cross-tenant" => null,
                "wrong-recipient" => IssuedState(token, action, contributor: OtherContributor()),
                "unauthorized" => IssuedState(token, action, contributor: UnauthorizedContributor()),
                _ => IssuedState(token, action)
            };

            if (state is not null && caseName is "used" or "repeated-token")
            {
                state.Apply(new MagicLinkConfirmationCapabilityUsed(
                    state.CapabilityId!,
                    state.Tenant!,
                    state.Contributor!,
                    state.TimeEntryId!,
                    ObservedAtUtc.AddMinutes(-1),
                    new MagicLinkAuditMetadata("magic-link", state.CapabilityId!.Value))
                {
                    OutcomeCategory = action == MagicLinkAllowedAction.Adjust ? "adjusted" : "confirmed"
                });
            }

            if (state is not null && caseName == "revoked")
            {
                state.Apply(new MagicLinkConfirmationCapabilityRevoked(
                    state.CapabilityId!,
                    state.Tenant!,
                    Operator(),
                    ObservedAtUtc.AddMinutes(-1),
                    new MagicLinkAuditMetadata("timesheets", "revoke-1")));
            }

            return new(
                state,
                caseName switch
                {
                    "wrong-recipient" => RecordedExternalState(),
                    "project-owned" => RecordedExternalState(state?.Contributor, activityTypeScope: ActivityTypeScope.Project),
                    _ => RecordedExternalState(state?.Contributor)
                },
                caseName switch
                {
                    "stale-catalog" => StaleCatalog(),
                    "unresolved" => UnavailableCatalog(),
                    _ => FreshCatalog()
                });
        }
    }

    protected internal sealed class ScriptedAccessGuard : ITimesheetsAccessGuard
    {
        private int _authorizationCount;
        private int _trustedWorkExecutionCount;

        public int AuthorizationCount => Volatile.Read(ref _authorizationCount);

        public int TrustedWorkExecutionCount => Volatile.Read(ref _trustedWorkExecutionCount);

        public Func<CancellationToken, ValueTask>? OnAuthorizeAsync { get; set; }

        /// <summary>Overrides the gate decision to distinguish coarse and resource-level refusals.</summary>
        public Func<TimesheetsAuthorizationRequest, TimesheetsAuthorizationDecision>? DecisionOverride { get; set; }

        /// <summary>Gets the last request passed to the service's authorization boundary.</summary>
        public TimesheetsAuthorizationRequest? LastAuthorizationRequest { get; private set; }

        public async ValueTask<TimesheetsAuthorizationDecision> AuthorizeAsync(
            TimesheetsAuthorizationRequest request,
            CancellationToken cancellationToken)
        {
            _ = Interlocked.Increment(ref _authorizationCount);
            LastAuthorizationRequest = request;
            if (OnAuthorizeAsync is { } gate)
            {
                await gate(cancellationToken).ConfigureAwait(false);
            }

            return Decision(request);
        }

        public async ValueTask<TimesheetsAuthorizationDecision> ExecuteIfAuthorizedAsync(
            TimesheetsAuthorizationRequest request,
            Func<CancellationToken, ValueTask> trustedWork,
            CancellationToken cancellationToken)
        {
            TimesheetsAuthorizationDecision decision = Decision(request);
            if (decision.IsAuthorized)
            {
                _ = Interlocked.Increment(ref _trustedWorkExecutionCount);
                await trustedWork(cancellationToken).ConfigureAwait(false);
            }

            return decision;
        }

        public ValueTask<TimesheetsUiActionPolicyOutcome> EvaluateUiActionAsync(
            TimesheetsAuthorizationRequest request,
            TimesheetsUiActionVisibility deniedVisibility,
            CancellationToken cancellationToken)
            => ValueTask.FromResult(TimesheetsUiActionPolicyOutcome.FromDecision(
                request.UiAction ?? TimesheetsUiAction.Capture,
                Decision(request),
                deniedVisibility));

        private TimesheetsAuthorizationDecision Decision(TimesheetsAuthorizationRequest request)
            => DecisionOverride?.Invoke(request) ?? (request.Contributor == UnauthorizedContributor()
                ? TimesheetsAuthorizationDecision.Denied(TimesheetsDenialCategory.UnconfiguredPolicy, "Denied by test access guard.")
                : TimesheetsAuthorizationDecision.Allowed());
    }

    protected internal sealed class StaticTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    protected internal sealed class ProjectionBackedReadModelStore : IReadModelStore, IReadModelBatchStore
    {
        private readonly InMemoryReadModelStore _inner = new();

        public int DirectCatalogSeedCount { get; private set; }

        public int DirectIndexSeedCount { get; private set; }

        /// <summary>Gets all store reads, including detached SDK cleanup outside HTTP requests.</summary>
        internal ConcurrentQueue<HttpBoundaryReadObservation> Reads { get; } = new();

        /// <summary>Gets or sets the host accessor used to attribute reads to their actual request.</summary>
        public IHttpContextAccessor? HttpContextAccessor { get; set; }

        /// <summary>Gets or sets a barrier used to reproduce a delayed SDK cleanup read.</summary>
        internal Func<HttpBoundaryReadObservation, CancellationToken, Task>? BeforeReadAsync { get; set; }

        /// <summary>Gets or sets an observer invoked after a read has entered the audit.</summary>
        internal Action<HttpBoundaryReadObservation>? ReadObserved { get; set; }

        /// <summary>Snapshots every read belonging to the exact server-established HTTP request.</summary>
        internal HttpBoundaryReadObservation[] ReadsFor(string requestId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
            return Reads.Where(read => read.RequestId == requestId).ToArray();
        }

        public bool Contains(string key)
            => _inner.GetAsync<object>(MagicLinkTokenHashCapabilityIndexProjection.StateStoreName, key)
                .GetAwaiter().GetResult().Value is not null;

        public T Get<T>(string key)
            where T : class
            => _inner.GetAsync<T>(MagicLinkTokenHashCapabilityIndexProjection.StateStoreName, key)
                .GetAwaiter().GetResult().Value ?? throw new KeyNotFoundException(key);

        public byte[]? InspectRawBytes(string storeName, string key) => _inner.SnapshotRaw(storeName, key);

        public bool ContainsSelectedCatalog(TenantReference tenant)
            => InspectSelectedAsync<ActivityTypeCatalogReadModel>(MagicLinkActivityTypeCatalogReadModelAddress.StateStoreName,
                MagicLinkActivityTypeCatalogReadModelAddress.StateKey(tenant)).GetAwaiter().GetResult().Value is not null;

        public ActivityTypeCatalogReadModel GetSelectedCatalog(TenantReference tenant)
            => InspectSelectedAsync<ActivityTypeCatalogReadModel>(MagicLinkActivityTypeCatalogReadModelAddress.StateStoreName,
                MagicLinkActivityTypeCatalogReadModelAddress.StateKey(tenant)).GetAwaiter().GetResult().Value
                ?? throw new KeyNotFoundException("The selected catalog is missing.");

        public Task<ReadModelEntry<TValue>> InspectSelectedAsync<TValue>(string storeName, string logicalKey,
            CancellationToken cancellationToken = default) where TValue : class
            => _inner.GetAsync<TValue>(storeName, SelectedKey(logicalKey), cancellationToken);

        public Task<bool> MutateSelectedAsync<TValue>(string storeName, string logicalKey, TValue value, string etag,
            CancellationToken cancellationToken = default) where TValue : class
            => _inner.TrySaveAsync(storeName, SelectedKey(logicalKey), value, etag, cancellationToken);

        // Test inspection/mutation helpers accept the canonical logical address and resolve the
        // same selected generation as production. Epoch infrastructure reads already use physical keys.
        private string SelectedKey(string key)
        {
            const string prefix = "timesheets:magic-links:activity-type-catalog:";
            if (!key.StartsWith(prefix, StringComparison.Ordinal) || !key.EndsWith(":v1", StringComparison.Ordinal))
                return key;
            string tenantId = key[prefix.Length..^3];
            SharedProjectionScope scope = TenantActivityTypeCatalogEpoch.CreateScope(tenantId);
            string hash = scope.ComputeHash();
            JsonObject? state = _inner.GetAsync<JsonObject>(scope.StoreName,
                "shared-epoch:" + hash).GetAwaiter().GetResult().Value;
            return state is null ? key : $"shared-generation:{hash}:{state["activeGeneration"]!.GetValue<long>()}:"
                + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        }

        public MagicLinkTokenHashCapabilityIndexReadModel GetSelectedIndex()
        {
            var coordinator = new SharedProjectionEpochCoordinator(_inner, _inner);
            SharedProjectionScope scope = MagicLinkTokenHashCapabilityIndexProjection.GlobalScope();
            SharedProjectionReadResult<MagicLinkTokenHashCapabilityIndexTreeRoot> tree = coordinator
                .ReadAsync<MagicLinkTokenHashCapabilityIndexTreeRoot>(scope,
                    MagicLinkTokenHashCapabilityIndexTreeReader.RootKey)
                .GetAwaiter().GetResult();
            tree.IsAvailable.ShouldBeTrue();
            if (tree.Value is not null)
            {
                var reader = new MagicLinkTokenHashCapabilityIndexTreeReader(coordinator, scope);
                var rows = new List<KeyValuePair<string, MagicLinkTokenHashCapabilityIndexEntry>>();
                var visited = new HashSet<(long Generation, long NodeId)>();
                void Visit(MagicLinkTokenHashCapabilityIndexNodeReference? reference)
                {
                    if (reference is null) return;
                    visited.Add((reference.Generation, reference.NodeId)).ShouldBeTrue();
                    MagicLinkTokenHashCapabilityIndexTreeNode node = reader.ReadNodeAsync(reference)
                        .GetAwaiter().GetResult();
                    if (node.Row is not null)
                        rows.Add(new KeyValuePair<string, MagicLinkTokenHashCapabilityIndexEntry>(
                            node.Row.TokenHash, node.Row.Candidate));
                    foreach (MagicLinkTokenHashCapabilityIndexNodeReference child in node.Children.Values)
                        Visit(child);
                }
                Visit(tree.Value.TokenRoot);
                return MagicLinkTokenHashCapabilityIndexProjection.FromContributions(rows);
            }
            var contributions = new List<KeyValuePair<string, MagicLinkTokenHashCapabilityIndexEntry>>();
            for (int shard = 0; shard < MagicLinkTokenHashCapabilityIndexProjection.ShardCount; shard++)
            {
                SharedProjectionReadResult<MagicLinkTokenHashCapabilityIndexReadModel> selected = coordinator
                    .ReadAsync<MagicLinkTokenHashCapabilityIndexReadModel>(
                        MagicLinkTokenHashCapabilityIndexProjection.GlobalScope(),
                        MagicLinkTokenHashCapabilityIndexProjection.ShardKey(shard))
                    .GetAwaiter().GetResult();
                selected.IsAvailable.ShouldBeTrue();
                contributions.AddRange(MagicLinkTokenHashCapabilityIndexProjection.Expand(selected.Value));
                if (selected.Value is null) continue;
                foreach ((string hash, int pageCount) in selected.Value.CandidatePageCounts)
                {
                    IReadOnlyList<int> pageIds = selected.Value.CandidatePageIds[hash];
                    pageIds.Count.ShouldBe(pageCount);
                    foreach (int pageId in pageIds)
                    {
                        SharedProjectionReadResult<MagicLinkTokenHashCapabilityIndexPage> selectedPage =
                            coordinator.ReadAsync<MagicLinkTokenHashCapabilityIndexPage>(
                                MagicLinkTokenHashCapabilityIndexProjection.GlobalScope(),
                                MagicLinkTokenHashCapabilityIndexProjection.CandidatePageKey(shard, pageId))
                            .GetAwaiter().GetResult();
                        selectedPage.IsAvailable.ShouldBeTrue();
                        selectedPage.Value.ShouldNotBeNull().TokenHash.ShouldBe(hash);
                        contributions.AddRange(selectedPage.Value.ShouldNotBeNull().Candidates.Select(candidate =>
                            new KeyValuePair<string, MagicLinkTokenHashCapabilityIndexEntry>(hash, candidate)));
                    }
                }
                foreach (MagicLinkTokenHashCapabilityIndexDirectoryReference reference in selected.Value.DirectoryPages)
                {
                    SharedProjectionReadResult<MagicLinkTokenHashCapabilityIndexDirectoryPage> selectedPage =
                        coordinator.ReadAsync<MagicLinkTokenHashCapabilityIndexDirectoryPage>(
                            MagicLinkTokenHashCapabilityIndexProjection.GlobalScope(),
                            MagicLinkTokenHashCapabilityIndexProjection.DirectoryPageKey(shard, reference.PageId))
                        .GetAwaiter().GetResult();
                    selectedPage.IsAvailable.ShouldBeTrue();
                    MagicLinkTokenHashCapabilityIndexDirectoryEntry[] rows = [.. selectedPage.Value
                        .ShouldNotBeNull().Entries];
                    rows[0].TokenHash.ShouldBe(reference.FirstHash);
                    rows[^1].TokenHash.ShouldBe(reference.LastHash);
                    contributions.AddRange(rows.Select(static row =>
                        new KeyValuePair<string, MagicLinkTokenHashCapabilityIndexEntry>(
                            row.TokenHash, row.Candidate)));
                }
            }

            return MagicLinkTokenHashCapabilityIndexProjection.FromContributions(contributions);
        }

        public async Task<ReadModelEntry<TValue>> GetAsync<TValue>(
            string storeName,
            string key,
            CancellationToken cancellationToken = default)
            where TValue : class
        {
            var observation = new HttpBoundaryReadObservation(storeName, key, HttpContextAccessor?.HttpContext?.TraceIdentifier);
            if (BeforeReadAsync is { } beforeRead)
            {
                await beforeRead(observation, cancellationToken).ConfigureAwait(false);
            }

            Reads.Enqueue(observation);
            ReadModelEntry<TValue> result = await _inner.GetAsync<TValue>(storeName, key, cancellationToken).ConfigureAwait(false);
            ReadObserved?.Invoke(observation);
            return result;
        }

        // Direct, unconditional seeding is refused outright rather than merely counted. The counters
        // alone could never fail: every production write reaches this store through TrySaveAsync, so
        // a ShouldBe(0) assertion on them passed by construction and would not have caught the direct
        // seed it was added to catch. Throwing makes the journey prove itself through the projection
        // route, because a fixture that tried to shortcut it would fail loudly here.
        public Task SaveAsync<TValue>(
            string storeName,
            string key,
            TValue value,
            CancellationToken cancellationToken = default)
            where TValue : class
        {
            if (typeof(TValue) == typeof(MagicLinkTokenHashCapabilityIndexReadModel))
            {
                DirectIndexSeedCount++;
                throw new InvalidOperationException(
                    "The magic-link candidate index must be established through the projection route, not seeded directly.");
            }

            if (typeof(TValue) == typeof(ActivityTypeCatalogReadModel))
            {
                DirectCatalogSeedCount++;
                throw new InvalidOperationException(
                    "The Activity Type catalog must be established through the projection route, not seeded directly.");
            }

            return _inner.SaveAsync(storeName, key, value, cancellationToken);
        }

        public Task<bool> TrySaveAsync<TValue>(
            string storeName,
            string key,
            TValue value,
            string etag,
            CancellationToken cancellationToken = default)
            where TValue : class
        {
            return _inner.TrySaveAsync(storeName, key, value, etag, cancellationToken);
        }

        public Task<ReadModelBatchResult> ExecuteAsync(ReadModelBatch batch,
            CancellationToken cancellationToken = default)
            => _inner.ExecuteAsync(batch, cancellationToken);
    }

    protected internal sealed class ScriptedEventStoreGateway(Func<IServiceProvider> services) : IEventStoreGatewayClient
    {
        private readonly SemaphoreSlim _submissionGate = new(1, 1);
        private readonly object _stateGate = new();
        private readonly Dictionary<string, CommandStatusQueryResponse> _statuses = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Tenant, string Aggregate), StreamReadEvent[]> _streams = [];
        private readonly Dictionary<(string Tenant, string Aggregate), string> _missingStreamReasons = [];

        public CommandStatus? OverrideSuccessfulStatus { get; set; }

        public int CompletedStatusReadsToDelay { get; set; }

        public Func<CommandStatusQueryResponse, CommandStatusQueryResponse>? StatusTransform { get; set; }

        public Func<string, string>? AcceptedMessageIdTransform { get; set; }

        public Func<object, object>? StoredPayloadTransform { get; set; }

        public Func<StreamReadEvent, StreamReadEvent>? StoredEventTransform { get; set; }

        /// <summary>Optionally coordinates a test's submissions before any events are stored.</summary>
        public Func<SubmitCommandRequest, CancellationToken, Task>? BeforeSubmitAsync { get; set; }

        /// <summary>Optionally scripts the workload command submission response or fault.</summary>
        public Func<SubmitCommandRequest, CancellationToken, Task<SubmitCommandResponse>>? ScriptSubmitAsync { get; set; }

        public Func<SubmitCommandRequest, CancellationToken, Task>? AfterStoredBeforeResponseAsync { get; set; }

        public int TransientWorkloadStatusFailures { get; set; }

        public bool StatusUnavailableUntilSubmission { get; set; }

        public int TransientCommitBatchReadFailures { get; set; }

        public int TransientIssueReadFailures { get; set; }

        public int? TransientReadFailureStatusCode { get; set; }

        public int StaleIssueReadbacks { get; set; }

        public int StaleCommitBatchReadbacks { get; set; }

        public Task<CommandStatusQueryResponse?> GetCommandStatusAsync(
            string messageId,
            CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Magic-link submissions must use the workload status route.");

        public Task<CommandStatusQueryResponse?> GetWorkloadCommandStatusAsync(
            string tenant,
            string messageId,
            CancellationToken cancellationToken = default)
        {
            _ = Interlocked.Increment(ref _statusProbeCount);
            lock (_stateGate)
            {
                if (StatusUnavailableUntilSubmission && SubmissionCount == 0)
                {
                    return Task.FromException<CommandStatusQueryResponse?>(
                        new EventStoreGatewayException(503, "Status preflight unavailable"));
                }

                if (TransientWorkloadStatusFailures > 0)
                {
                    TransientWorkloadStatusFailures--;
                    return Task.FromException<CommandStatusQueryResponse?>(
                        new EventStoreGatewayException(500, "Transient status fault"));
                }

                CommandStatusQueryResponse? status = _statuses.GetValueOrDefault(messageId);
                if (status?.Status == nameof(CommandStatus.Completed) && CompletedStatusReadsToDelay > 0)
                {
                    CompletedStatusReadsToDelay--;
                    status = status with
                    {
                        Status = nameof(CommandStatus.Processing),
                        StatusCode = (int)CommandStatus.Processing
                    };
                }
                return Task.FromResult(status?.TenantId == tenant
                    ? StatusTransform?.Invoke(status) ?? status
                    : null);
            }
        }

        public List<StreamReadRequest> Requests { get; } = [];

        private int _submissionCount;
        private int _statusProbeCount;

        public int SubmissionCount => Volatile.Read(ref _submissionCount);

        public int StatusProbeCount => Volatile.Read(ref _statusProbeCount);

        public void WithStream(string tenant, string aggregate, params StreamReadEvent[] events)
        {
            lock (_stateGate)
            {
                _streams[(tenant, aggregate)] = events;
            }
        }

        public void ReportMissingStream(string tenant, string aggregate, string reasonCode)
        {
            lock (_stateGate)
            {
                _streams.Remove((tenant, aggregate));
                _missingStreamReasons[(tenant, aggregate)] = reasonCode;
            }
        }

        public StreamReadEvent[] StoredEvents(string tenant, string aggregate)
        {
            lock (_stateGate)
            {
                return _streams.GetValueOrDefault((tenant, aggregate))?.ToArray() ?? [];
            }
        }

        public Task<SubmitCommandResponse> SubmitCommandAsync(
            SubmitCommandRequest request,
            CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Magic-link submissions must use the workload command route.");

        private async Task<SubmitCommandResponse> SubmitScriptedCommandAsync(
            SubmitCommandRequest request,
            CancellationToken cancellationToken = default)
        {
            _ = Interlocked.Increment(ref _submissionCount);
            await _submissionGate.WaitAsync(cancellationToken);
            try
            {
                if (_statuses.ContainsKey(request.MessageId))
                {
                    return new SubmitCommandResponse(request.CorrelationId ?? request.MessageId, MessageId: request.MessageId);
                }

                using IServiceScope scope = services().CreateScope();
                MagicLinkEventStoreDomainProcessor processor = scope.ServiceProvider
                    .GetRequiredService<MagicLinkEventStoreDomainProcessor>();
                object? currentState = CurrentState(request);
                string? actor = scope.ServiceProvider.GetRequiredService<ITimesheetsTrustedContextAccessor>()
                    .CurrentActor?.PartyId;
                Dictionary<string, string> verifiedExtensions = new(StringComparer.Ordinal)
                {
                    [EventStoreGatewayVerifiedOrigin.ExtensionKey] = "timesheets"
                };
                if (!string.IsNullOrWhiteSpace(actor))
                {
                    verifiedExtensions[EventStoreGatewayVerifiedOrigin.ActorExtensionKey] = actor;
                }
                var envelope = new CommandEnvelope(
                    request.MessageId,
                    request.Tenant,
                    request.Domain,
                    request.AggregateId,
                    request.CommandType,
                    Encoding.UTF8.GetBytes(request.Payload.GetRawText()),
                    request.CorrelationId ?? request.MessageId,
                    null,
                    actor ?? "timesheets",
                    verifiedExtensions);
                var result = await processor.ProcessAsync(envelope, currentState, cancellationToken);
                var key = (request.Tenant, request.AggregateId);
                StreamReadEvent[] before = StoredEvents(request.Tenant, request.AggregateId);
                CommandStatus status = result.IsSuccess
                    ? OverrideSuccessfulStatus ?? CommandStatus.Completed
                    : CommandStatus.Rejected;
                bool eventsStored = result.IsRejection
                    || (result.IsSuccess && status is CommandStatus.Completed or CommandStatus.EventsStored or CommandStatus.PublishFailed);
                if (eventsStored)
                {
                    List<StreamReadEvent> stored = [.. before];
                    for (int index = 0; index < result.Events.Count; index++)
                    {
                        object payload = StoredPayloadTransform?.Invoke(result.Events[index]) ?? result.Events[index];
                        StreamReadEvent persisted = new(
                            stored.Count + 1,
                            payload.GetType().FullName!,
                            JsonSerializer.SerializeToUtf8Bytes(payload, payload.GetType(), JsonOptions),
                            "json",
                            1,
                            $"{request.MessageId}-{index}",
                            request.CorrelationId ?? request.MessageId,
                            request.MessageId,
                            ObservedAtUtc,
                            "fixture");
                        stored.Add(StoredEventTransform?.Invoke(persisted) ?? persisted);
                    }

                    lock (_stateGate)
                    {
                        _streams[key] = [.. stored];
                    }
                }

                CommandStatusQueryResponse commandStatus = new(
                    request.CorrelationId ?? request.MessageId,
                    status.ToString(),
                    (int)status,
                    result.IsRejection ? result.Events[0].GetType().FullName : null,
                    request.MessageId)
                {
                    CommittedEventSequence = eventsStored
                        ? before.Length + result.Events.Count : null,
                    EventCount = eventsStored
                        ? result.Events.Count : 0,
                    TenantId = request.Tenant,
                    Domain = request.Domain,
                    AggregateId = request.AggregateId
                };
                lock (_stateGate)
                {
                    _statuses[request.MessageId] = commandStatus;
                }
                return new SubmitCommandResponse(request.CorrelationId ?? request.MessageId,
                    MessageId: AcceptedMessageIdTransform?.Invoke(request.MessageId) ?? request.MessageId);
            }
            finally
            {
                _submissionGate.Release();
            }
        }

        public async Task<SubmitCommandResponse> SubmitWorkloadCommandAsync(
            SubmitCommandRequest request,
            CancellationToken cancellationToken = default)
        {
            if (BeforeSubmitAsync is { } beforeSubmit)
            {
                await beforeSubmit(request, cancellationToken);
            }

            if (ScriptSubmitAsync is { } scriptSubmit)
            {
                _ = Interlocked.Increment(ref _submissionCount);
                return await scriptSubmit(request, cancellationToken);
            }

            SubmitCommandResponse receipt = await SubmitScriptedCommandAsync(request, cancellationToken);
            if (AfterStoredBeforeResponseAsync is { } afterStored)
            {
                await afterStored(request, cancellationToken);
            }

            return receipt;
        }

        private object? CurrentState(SubmitCommandRequest request)
        {
            StreamReadEvent[] events = StoredEvents(request.Tenant, request.AggregateId);
            if (events.Length == 0)
            {
                return null;
            }

            // Match the EventStore actor's snapshot-aware domain-service handoff, rather than
            // handing the processor a pre-folded state from this fixture.
            Hexalith.EventStore.Contracts.Events.EventEnvelope[] envelopes = events.Select(item => new Hexalith.EventStore.Contracts.Events.EventEnvelope(
                new EventMetadata(
                    item.MessageId, request.AggregateId, "timesheets", request.Tenant, request.Domain,
                    item.SequenceNumber, item.SequenceNumber, item.Timestamp,
                    item.CorrelationId ?? request.MessageId, item.CausationId ?? request.MessageId,
                    item.UserId ?? "fixture", "fixture", item.EventTypeName,
                    item.MetadataVersion, item.SerializationFormat),
                item.Payload, null)).ToArray();
            return new DomainServiceCurrentState(null, envelopes, 0, events[^1].SequenceNumber);
        }

        public Task<EventStoreQueryResult> SubmitQueryAsync(
            SubmitQueryRequest request,
            string? ifNoneMatch = null,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<EventStoreQueryResult<T>> SubmitQueryAsync<T>(
            SubmitQueryRequest request,
            string? ifNoneMatch = null,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<StreamReadPage> ReadStreamAsync(
            StreamReadRequest request,
            CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Magic-link reads must use the workload stream route.");

        private Task<StreamReadPage> ReadScriptedStreamAsync(
            StreamReadRequest request,
            CancellationToken cancellationToken = default)
        {
            StreamReadEvent[] all;
            lock (_stateGate)
            {
                Requests.Add(request);
                all = request.AggregateId is not null
                    && _streams.TryGetValue((request.Tenant, request.AggregateId), out StreamReadEvent[]? stream)
                        ? stream
                        : [];
            }
            StreamReadEvent[] page = all
                .Where(item => item.SequenceNumber > request.FromSequence)
                .OrderBy(static item => item.SequenceNumber)
                .Take(request.PageSize)
                .ToArray();
            long latest = all.Select(static item => item.SequenceNumber).DefaultIfEmpty(0).Max();
            long? last = page.Length == 0 ? null : page[^1].SequenceNumber;
            return Task.FromResult(new StreamReadPage(
                request.Tenant,
                request.Domain,
                request.AggregateId,
                page,
                new StreamReadMetadata(
                    request.FromSequence,
                    request.ToSequence,
                    last,
                    latest,
                    page.Length,
                    last is not null && last < latest,
                    null)));
        }

        public Task<StreamReadPage> ReadWorkloadStreamAsync(
            StreamReadRequest request,
            CancellationToken cancellationToken = default)
        {
            lock (_stateGate)
            {
                if (request.PageSize == 1 && TransientIssueReadFailures > 0)
                {
                    TransientIssueReadFailures--;
                    return Task.FromException<StreamReadPage>(
                        new EventStoreGatewayException(TransientReadFailureStatusCode ?? 503, "Transient issue read fault"));
                }

                if (request.PageSize == 1 && StaleIssueReadbacks > 0)
                {
                    StaleIssueReadbacks--;
                    return SuppressReadbackEventsAsync(request, cancellationToken);
                }

                if (request.FromSequence >= 1 && request.PageSize == 2
                    && TransientCommitBatchReadFailures > 0)
                {
                    TransientCommitBatchReadFailures--;
                    return Task.FromException<StreamReadPage>(
                        new EventStoreGatewayException(TransientReadFailureStatusCode ?? 429, "Transient batch read fault"));
                }

                if (request.FromSequence >= 1 && request.PageSize == 2
                    && StaleCommitBatchReadbacks > 0)
                {
                    StaleCommitBatchReadbacks--;
                    return SuppressReadbackEventsAsync(request, cancellationToken);
                }

                if (request.AggregateId is not null
                    && !_streams.ContainsKey((request.Tenant, request.AggregateId))
                    && _missingStreamReasons.TryGetValue((request.Tenant, request.AggregateId), out string? reason))
                {
                    return Task.FromException<StreamReadPage>(
                        new EventStoreGatewayException(404, "Not Found", reasonCode: reason));
                }
            }

            return ReadScriptedStreamAsync(request, cancellationToken);
        }

        private async Task<StreamReadPage> SuppressReadbackEventsAsync(
            StreamReadRequest request, CancellationToken cancellationToken)
        {
            StreamReadPage page = await ReadScriptedStreamAsync(request, cancellationToken).ConfigureAwait(false);
            return page with { Events = [] };
        }
    }

    protected sealed class UnavailableReadModelStore : IReadModelStore
    {
        public Task<ReadModelEntry<TValue>> GetAsync<TValue>(
            string storeName,
            string key,
            CancellationToken cancellationToken = default)
            where TValue : class
            => Task.FromResult(new ReadModelEntry<TValue>(null, null));

        public Task SaveAsync<TValue>(
            string storeName,
            string key,
            TValue value,
            CancellationToken cancellationToken = default)
            where TValue : class
            => Task.CompletedTask;

        public Task<bool> TrySaveAsync<TValue>(
            string storeName,
            string key,
            TValue value,
            string etag,
            CancellationToken cancellationToken = default)
            where TValue : class
            => Task.FromResult(true);
    }

    protected internal sealed class CapturingLoggerProvider : ILoggerProvider, ISupportExternalScope
    {
        private readonly object _sync = new();
        private readonly List<LogRecord> _records = [];
        private IExternalScopeProvider _scopeProvider = new LoggerExternalScopeProvider();

        public bool ThrowBoundaryDiagnostics { get; set; }

        public IReadOnlyList<LogRecord> Records
        {
            get
            {
                lock (_sync)
                {
                    return [.. _records];
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, this, () => _scopeProvider);

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopeProvider = scopeProvider;

        internal void Write<TState>(
            string category,
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter,
            IExternalScopeProvider scopeProvider)
        {
            _ = eventId;
            if (ThrowBoundaryDiagnostics && category == "Hexalith.Timesheets.MagicLinkBoundary")
            {
                throw new IOException("Diagnostic provider unavailable.");
            }

            string[] structuredState = state is IEnumerable<KeyValuePair<string, object?>> values
                ? values.Select(static value => $"{value.Key}={value.Value}").ToArray()
                : [];
            List<string> scopes = [];
            scopeProvider.ForEachScope(static (scope, captured) =>
            {
                if (scope is IEnumerable<KeyValuePair<string, object?>> fields)
                {
                    captured.AddRange(fields.Select(static field => $"{field.Key}={field.Value}"));
                }
                else
                {
                    captured.Add(scope?.ToString() ?? string.Empty);
                }
            }, scopes);

            lock (_sync)
            {
                _records.Add(new LogRecord(category, formatter(state, exception), structuredState)
                {
                    Scopes = [.. scopes],
                    Exception = exception?.ToString(),
                    Level = logLevel
                });
            }
        }

        public void Dispose()
        {
        }
    }

    protected sealed class CapturingLogger(
        string category,
        CapturingLoggerProvider provider,
        Func<IExternalScopeProvider> scopeProvider) : ILogger
    {
        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull
            => scopeProvider().Push(state);

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => provider.Write(category, logLevel, eventId, state, exception, formatter, scopeProvider());
    }

    protected internal sealed record LogRecord(string Category, string Message, string[] State)
    {
        public string[] Scopes { get; init; } = [];

        public string? Exception { get; init; }

        public LogLevel Level { get; init; }
    }

    protected sealed class CoordinatorHostForwarder(MagicLinkHttpBoundaryFactory factory,
        HttpClient host) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
            => factory.ForwardCoordinatorProjectionAsync(host, request, cancellationToken);
    }

    protected sealed class FailFirstCommitForwarder(MagicLinkHttpBoundaryFactory factory,
        HttpClient host) : HttpMessageHandler
    {
        public int FailedCommits { get; private set; }

        public int ProjectionCalls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath.EndsWith("/project/v2", StringComparison.Ordinal) == true)
                ProjectionCalls++;
            if (FailedCommits == 0 && request.RequestUri?.AbsolutePath.EndsWith(
                    "/project/rebuild/commit/v1", StringComparison.Ordinal) == true)
            {
                FailedCommits++;
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                };
            }
            return await factory.ForwardCoordinatorProjectionAsync(host, request, cancellationToken);
        }
    }


    internal static void AssertAdminCatalogReadSet(
        IReadOnlyList<HttpBoundaryReadObservation> reads, TenantReference tenant, int expectedPhysicalReads)
    {
        SharedProjectionScope scope = TenantActivityTypeCatalogEpoch.CreateScope(tenant.TenantId);
        string epochKey = "shared-epoch:" + scope.ComputeHash();
        string physicalPrefix = "shared-generation:" + scope.ComputeHash() + ":";
        reads.ShouldAllBe(read => read.StoreName == scope.StoreName);
        string[] keys = reads.Select(read => read.Key).ToArray();
        keys.ShouldNotContain(MagicLinkActivityTypeCatalogReadModelAddress.StateKey(tenant));
        keys.ShouldContain(epochKey);
        keys.Count(key => key.StartsWith(physicalPrefix, StringComparison.Ordinal)).ShouldBe(expectedPhysicalReads);
        keys.ShouldAllBe(key => key == epochKey || key.StartsWith(physicalPrefix, StringComparison.Ordinal));
    }


    protected static ProjectionDispatchRequest DeadlineDelivery(MagicLinkHttpBoundaryFactory factory,
        MagicLinkCapabilityId capabilityId, ProjectionEventDto projectionEvent)
    {
        using IServiceScope serviceScope = factory.Services.CreateScope();
        IServiceProvider services = serviceScope.ServiceProvider;
        DomainProjectionIdentityOptions identity = services.GetRequiredService<IOptions<DomainProjectionIdentityOptions>>().Value;
        ProjectionDispatchRoute[] routes = services.GetServices<IAsyncDomainProjectionHandler>()
            .Where(handler => handler.Domain == "timesheets")
            .Select(handler => new ProjectionDispatchRoute(handler.Domain, handler.ProjectionType)).ToArray();
        return new(new ProjectionRequest(Tenant().TenantId, "timesheets", capabilityId.Value, [projectionEvent]),
            [MagicLinkTokenHashCapabilityIndexProjection.ProjectionName], "http-deadline-delivery",
            ProjectionRouteCatalogFingerprint.Compute(identity.AppId, identity.ServiceVersion, routes));
    }


    protected static void AssertSensitiveResponseHeadersAbsent(HttpResponseMessage response, string token)
    {
        foreach ((string name, IEnumerable<string> values) in response.Headers.Concat(response.Content.Headers))
        {
            foreach (string content in values.Prepend(name))
            {
                AssertProtectedResponseMaterialAbsent(content, token);
                foreach (string businessValue in new[] { "durationMinutes", "Draft", "Delivery", "RecoveryPath" })
                {
                    content.ShouldNotContain(businessValue, Case.Insensitive);
                }

                if (!IsNumericProtocolHeader(name))
                {
                    AssertDurationEvidenceAbsent(content);
                }
            }
        }
    }

    protected static void AssertProtectedResponseMaterialAbsent(string content, string token)
    {
        AssertProtectedMaterialAbsent(content, token);
        content.ShouldNotContain("tenant-1", Case.Insensitive);
        content.ShouldNotContain("tenant-2", Case.Insensitive);
    }

    protected static bool IsNumericProtocolHeader(string name)
        => new[] { "Content-Length", "Date", "Age", "Expires", "Last-Modified", "Retry-After",
            "Cache-Control", "Content-Type", "traceparent", "X-Correlation-Id", "Request-Id" }
            .Contains(name, StringComparer.OrdinalIgnoreCase);

    protected static void AssertDurationEvidenceAbsent(string content)
        => Regex.IsMatch(content, @"(?<!\d)60(?!\d)",
            RegexOptions.CultureInvariant).ShouldBeFalse("Duration evidence must not appear outside permitted metadata fields.");

    protected static void AssertDiagnosticDurationEvidenceAbsent(LogRecord record)
    {
        AssertDurationEvidenceAbsent(record.Category);
        foreach (string field in record.State.Concat(record.Scopes))
        {
            int delimiter = field.IndexOf('=');
            if (delimiter < 0 || !IsPermittedNumericMetadata(field[..delimiter], field[(delimiter + 1)..]))
            {
                AssertDurationEvidenceAbsent(field);
            }
        }

        // The known rendered denial has explicit metadata positions. Arbitrary prose, exception text,
        // and ordinary field values containing metadata-like text receive no exemption.
        Match denial = Regex.Match(record.Message,
            @"\AExternal link denial emitted with category (?<category>\S+) at (?<timestamp>.+) for correlation (?<correlation>[\w.:\-]+)\.\z",
            RegexOptions.CultureInvariant);
        if (denial.Success
            && IsPermittedNumericMetadata("TimestampUtc", denial.Groups["timestamp"].Value)
            && IsPermittedNumericMetadata("CorrelationId", denial.Groups["correlation"].Value))
        {
            AssertDurationEvidenceAbsent(denial.Groups["category"].Value);
        }
        else if (!Regex.IsMatch(record.Message,
            @"\A(?:External link request failed: operation=[a-z-]+|State read failed: operation=[a-z-]+ outcome=[a-z-]+) trace=(?:[a-f0-9]{32})?\z",
            RegexOptions.CultureInvariant))
        {
            AssertDurationEvidenceAbsent(record.Message);
        }

        AssertDurationEvidenceAbsent(record.Exception ?? string.Empty);
    }

    protected static bool IsPermittedNumericMetadata(string name, string value)
        => name.Equals("TimestampUtc", StringComparison.OrdinalIgnoreCase)
            ? DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            : new[] { "CorrelationId", "TraceId", "SpanId", "RequestId" }.Contains(name, StringComparer.OrdinalIgnoreCase)
                && Regex.IsMatch(value, @"\A[\w.:\-]+\z", RegexOptions.CultureInvariant);

    protected static void AssertResponseDurationEvidenceAbsent(string content)
    {
        try
        {
            JsonNode? node = JsonNode.Parse(content);
            if (node is JsonObject problem)
            {
                foreach (string field in new[] { "traceId", "correlationId", "timestampUtc" })
                {
                    if (problem[field] is JsonValue value && value.TryGetValue(out string? metadata)
                        && metadata is not null && IsPermittedNumericMetadata(field, metadata))
                    {
                        problem[field] = "";
                    }
                }
            }

            AssertJsonDurationAbsent(node);
            AssertDurationEvidenceAbsent(node?.ToJsonString() ?? content);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            // Duplicate properties and malformed JSON must not abort raw privacy checks or header scans.
            AssertDurationEvidenceAbsent(content);
        }
    }

    protected static void AssertJsonDurationAbsent(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue(out double number))
        {
            number.ShouldNotBe(60d, "Numeric duration evidence includes exponent representations.");
        }
        else if (node is JsonObject problem)
        {
            foreach ((_, JsonNode? child) in problem)
            {
                AssertJsonDurationAbsent(child);
            }
        }
        else if (node is JsonArray items)
        {
            foreach (JsonNode? item in items)
            {
                AssertJsonDurationAbsent(item);
            }
        }
    }

    protected static SubmitExternalTimeEntry RecordingCommand(TimeEntryId entryId, string requestId)
        => new(entryId, TimeEntryTargetReference.ForProject(Project()), Contributor(), ActivityId(),
            new DateOnly(2026, 6, 19), 60, BillableState.Billable,
            new ExternalContributionSource("supplier-api", requestId));


    protected static CommitMagicLinkIssue CreateIssueIntent(MagicLinkCapabilityId capabilityId, TimeEntryId entryId)
        => new(
            new IssueMagicLinkConfirmationCapability(
                capabilityId,
                new MagicLinkConfirmationScope(Contributor(), TimeEntryTargetReference.ForProject(Project()),
                    ActivityId(), entryId, MagicLinkTargetKind.ProposedTimeEntry),
                MagicLinkAllowedAction.Confirm, ObservedAtUtc.AddDays(1),
                new MagicLinkAuditMetadata("timesheets", "actor-issue")),
            Tenant(), Operator(), new MagicLinkTokenHash(Hash(ValidConfirmToken())), ObservedAtUtc);


    protected internal static AggregateActor CreateMagicLinkActor(
        TimeEntryId entryId,
        InMemoryStateManager stateManager,
        ICommandStatusStore statusStore,
        IDomainServiceInvoker invoker,
        string? tenant = null,
        FakeEventPublisher? publisher = null)
    {
        var host = ActorHost.CreateForTest<AggregateActor>(new ActorTestOptions
        {
            ActorId = new ActorId($"{tenant ?? Tenant().TenantId}:timesheets:{entryId.Value}")
        });
        var actor = new AggregateActor(
            host,
            Substitute.For<ILogger<AggregateActor>>(),
            invoker,
            new FakeSnapshotManager(),
            new NoOpEventPayloadProtectionService(),
            statusStore,
            publisher ?? new FakeEventPublisher(),
            Options.Create(new EventDrainOptions()),
            Options.Create(new BackpressureOptions()),
            Substitute.For<IDeadLetterPublisher>());
        typeof(Actor).GetProperty("StateManager", BindingFlags.Public | BindingFlags.Instance)!
            .SetValue(actor, stateManager);
        return actor;
    }

    protected static T Persisted<T>(StreamReadEvent streamEvent)
        where T : class
    {
        streamEvent.EventTypeName.ShouldBe(typeof(T).FullName);
        return JsonSerializer.Deserialize<T>(streamEvent.Payload, JsonOptions).ShouldNotBeNull();
    }

    protected sealed class CapturingWorkloadGatewayHandler(CapturingWorkloadGatewayHandler? capture = null) : HttpMessageHandler
    {
        public string? Path { get; private set; }

        public string? Assertion { get; private set; }

        /// <summary>Gets the generation root observed by the gateway fixture.</summary>
        public string? CatalogRoot { get; private set; }

        /// <summary>Gets the commit epoch observed by the gateway fixture.</summary>
        public string? CatalogEpoch { get; private set; }

        /// <summary>Gets every invocation that reached the gateway fixture.</summary>
        public int SendCount { get; private set; }

        /// <summary>Gets invocations sent through the separately owned primary transport.</summary>
        public int InvocationSendCount { get; private set; }

        /// <summary>Creates a separately owned non-redirecting transport over the same fixture observation.</summary>
        public HttpMessageHandler CreateInvocationTransport(HttpMessageHandler original)
            => ReferenceEquals(original, this) ? new CapturingWorkloadGatewayHandler(this)
                : throw new InvalidOperationException("The fixture cannot clone a foreign transport.");

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CapturingWorkloadGatewayHandler observed = capture ?? this;
            observed.SendCount++;
            if (capture is not null)
            {
                observed.InvocationSendCount++;
            }
            observed.Path = request.RequestUri?.AbsolutePath;
            observed.Assertion = request.Headers.TryGetValues("X-Hexalith-Workload-Assertion", out IEnumerable<string>? values)
                ? values.Single() : null;
            observed.CatalogRoot = request.Headers.TryGetValues("X-Hexalith-Route-Catalog-Root", out IEnumerable<string>? roots)
                ? roots.Single() : null;
            observed.CatalogEpoch = request.Headers.TryGetValues("X-Hexalith-Route-Catalog-Epoch", out IEnumerable<string>? epochs)
                ? epochs.Single() : null;
            if (observed.Path != "/api/v1/commands/workload" || request.Method != HttpMethod.Post)
            {
                throw new InvalidOperationException("The fixture only implements workload command submission.");
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new SubmitCommandResponse("host-message", MessageId: "host-message"))
            });
        }
    }
}
