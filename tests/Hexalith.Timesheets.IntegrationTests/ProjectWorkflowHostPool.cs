using System.Text;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Queries;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.EventStore.DomainService;
using Hexalith.EventStore.ServiceDefaults.Authentication;
using Hexalith.EventStore.Testing.Fakes;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Queries.Reporting;
using Hexalith.Timesheets.Projections.MagicLinks;
using Hexalith.Timesheets.Server.ApprovalAuthority;
using Hexalith.Timesheets.Server.ApprovedTimeLedger;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.Policies;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>
/// Pools warm <see cref="WebApplicationFactory{TEntryPoint}"/> instances for sequential
/// <see cref="ProjectWorkflowHostTests"/> runs, keyed by immutable startup/DI configuration while
/// rebinding per-test stores, coordinators, gateways, sibling transports, and loggers.
/// </summary>
public sealed class ProjectWorkflowHostPool : IDisposable
{
    private const string SecretHeader = "workflow-private-transport";
    private static readonly byte[] s_signingKey = Encoding.UTF8.GetBytes(new string('w', 32));

    private readonly object _gate = new();
    private readonly Dictionary<PoolKey, Stack<PooledProjectWorkflowWebHost>> _idle = [];
    private readonly List<PooledProjectWorkflowWebHost> _all = [];

    internal HostLease Rent(
        InMemoryReadModelStore store,
        IEventStoreGatewayClient gateway,
        string? unavailable,
        bool contributorIsApprover = false,
        TimesheetsEvidencePolicyOptions? kernelOptions = null,
        ILoggerProvider? logger = null)
    {
        var key = new PoolKey(
            OptingOut: unavailable == "opting-out",
            PolicyUnavailable: unavailable == "policy",
            LedgerUnavailable: unavailable == "ledger",
            ApprovalUnavailable: unavailable == "approval-unavailable",
            ContributorIsApprover: contributorIsApprover,
            KernelOptions: kernelOptions);

        PooledProjectWorkflowWebHost? host = null;
        lock (_gate)
        {
            if (_idle.TryGetValue(key, out Stack<PooledProjectWorkflowWebHost>? stack) && stack.Count > 0)
            {
                host = stack.Pop();
            }
        }

        if (host is null)
        {
            host = new PooledProjectWorkflowWebHost(key);
            lock (_gate)
            {
                _all.Add(host);
            }
        }

        var binding = new LeaseBinding(
            store,
            new SharedProjectionEpochCoordinator(store, store),
            gateway,
            new ProjectWorkflowSiblingTransport(unavailable),
            logger);
        host.Bind(binding);
        return new HostLease(this, key, host, binding);
    }

    private void Return(PoolKey key, PooledProjectWorkflowWebHost host)
    {
        host.Unbind();
        lock (_gate)
        {
            if (!_idle.TryGetValue(key, out Stack<PooledProjectWorkflowWebHost>? stack))
            {
                stack = new Stack<PooledProjectWorkflowWebHost>();
                _idle[key] = stack;
            }

            stack.Push(host);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        PooledProjectWorkflowWebHost[] hosts;
        lock (_gate)
        {
            hosts = [.. _all];
            _all.Clear();
            _idle.Clear();
        }

        foreach (PooledProjectWorkflowWebHost host in hosts)
        {
            host.Dispose();
        }
    }

    internal readonly record struct PoolKey(
        bool OptingOut,
        bool PolicyUnavailable,
        bool LedgerUnavailable,
        bool ApprovalUnavailable,
        bool ContributorIsApprover,
        TimesheetsEvidencePolicyOptions? KernelOptions);

    internal sealed class LeaseBinding(
        InMemoryReadModelStore store,
        SharedProjectionEpochCoordinator coordinator,
        IEventStoreGatewayClient gateway,
        ProjectWorkflowSiblingTransport transport,
        ILoggerProvider? logger) : IDisposable
    {
        public InMemoryReadModelStore Store { get; } = store;

        public SharedProjectionEpochCoordinator Coordinator { get; } = coordinator;

        public IEventStoreGatewayClient Gateway { get; } = gateway;

        public ProjectWorkflowSiblingTransport Transport { get; } = transport;

        public ILoggerProvider? Logger { get; } = logger;

        public void Dispose() => Transport.Dispose();
    }

    internal sealed class HostLease(
        ProjectWorkflowHostPool pool,
        PoolKey key,
        PooledProjectWorkflowWebHost host,
        LeaseBinding binding) : IDisposable
    {
        private bool _disposed;

        public WebApplicationFactory<Program> Host => host;

        public HttpRouteCatalogFixture Catalog => host.RouteCatalog;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            pool.Return(key, host);
            binding.Dispose();
        }
    }

    internal sealed class PooledProjectWorkflowWebHost(PoolKey key) : WebApplicationFactory<Program>
    {
        private readonly HttpRouteCatalogFixture _routeCatalog = new();
        private volatile LeaseBinding? _binding;

        internal HttpRouteCatalogFixture RouteCatalog => _routeCatalog;

        internal LeaseBinding RequireBinding()
            => _binding ?? throw new InvalidOperationException("No active ProjectWorkflow lease is bound to this pooled web host.");

        internal void Bind(LeaseBinding binding) => _binding = binding;

        internal void Unbind() => _binding = null;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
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
            builder.UseSetting("Timesheets:ProjectWorkflow:Enabled", (!key.OptingOut).ToString());
            builder.UseSetting("Timesheets:ProjectWorkflow:TenantId", ProjectWorkflowHostTests.Tenant);
            builder.UseSetting("Timesheets:ProjectWorkflow:ProjectId", ProjectWorkflowHostTests.Project);
            builder.UseSetting("Timesheets:ProjectWorkflow:AuthorityGatewayEndpoint", "https://workflow-gateway.example");
            builder.UseSetting("Timesheets:ProjectWorkflow:ApproverPartyIds:0", "approver");
            if (key.ContributorIsApprover)
            {
                builder.UseSetting("Timesheets:ProjectWorkflow:ApproverPartyIds:1", "contributor");
            }

            builder.UseSetting("Timesheets:ProjectWorkflow:EvidencePolicy:ProjectionCommentsAllowed", "true");
            builder.UseSetting("Timesheets:ProjectWorkflow:EvidencePolicy:LegalHoldPolicyConfigured", "true");
            builder.UseSetting("Timesheets:ProjectWorkflow:EvidencePolicy:TenantRetentionOverridePolicyConfigured", "true");
            builder.UseSetting("Timesheets:ProjectWorkflow:EvidencePolicy:CommentSensitivityPolicyConfigured", (!key.PolicyUnavailable).ToString());
            builder.UseSetting("EventStore:Authentication:Authority", "https://workflow-authority.example/root");
            builder.UseSetting("EventStore:Authentication:TokenEndpoint", "https://workflow-authority.example/root/token");
            builder.UseSetting("EventStore:Authentication:ClientId", "workflow-authority");
            builder.UseSetting("EventStore:Authentication:ClientSecret", "isolated-test-credential");
            builder.ConfigureLogging(logging =>
            {
                logging.ClearProviders();
                logging.AddProvider(new DelegatingLoggerProvider(this));
            });
            builder.ConfigureServices(services =>
            {
                for (int i = services.Count - 1; i >= 0; i--)
                {
                    if (services[i].ServiceType == typeof(IHostedService)
                        && services[i].ImplementationType == typeof(DomainSharedProjectionScratchCleanupService))
                    {
                        services.RemoveAt(i);
                    }
                }

                _routeCatalog.Configure(services);

                PooledReadModelStoreRegistration.RegisterTransientStores(
                    services,
                    _ => RequireBinding().Store,
                    _ => RequireBinding().Store);

                services.RemoveAll<SharedProjectionEpochCoordinator>();
                services.AddTransient(_ => RequireBinding().Coordinator);
                services.RemoveAll<MagicLinkTokenHashCapabilityIndexV6Migration>();
                services.AddScoped<MagicLinkTokenHashCapabilityIndexV6Migration>();
                services.RemoveAll<MagicLinkTokenHashCapabilityIndexV1Migration>();
                services.AddScoped<MagicLinkTokenHashCapabilityIndexV1Migration>();

                services.RemoveAll<IEventStoreGatewayClient>();
                services.AddSingleton<IEventStoreGatewayClient>(new DelegatingGatewayClient(this));

                if (key.KernelOptions is not null)
                {
                    services.AddSingleton(key.KernelOptions);
                }

                if (key.LedgerUnavailable)
                {
                    services.RemoveAll<IApprovedTimeLedgerProjectionReader>();
                    services.AddSingleton<IApprovedTimeLedgerProjectionReader, UnavailableApprovedTimeLedgerProjectionReader>();
                }
                else
                {
                    ServiceDescriptor? existingLedger = services.LastOrDefault(
                        static d => !d.IsKeyedService && d.ServiceType == typeof(IApprovedTimeLedgerProjectionReader));
                    if (existingLedger?.ImplementationType is { } ledgerType)
                    {
                        if (services.Any(static d => !d.IsKeyedService
                            && d.ServiceType == typeof(ProjectionBackedApprovedTimeLedgerReader)))
                        {
                            services.RemoveAll<ProjectionBackedApprovedTimeLedgerReader>();
                            services.AddTransient<ProjectionBackedApprovedTimeLedgerReader>();
                        }

                        services.RemoveAll<IApprovedTimeLedgerProjectionReader>();
                        services.AddSingleton<IApprovedTimeLedgerProjectionReader>(provider =>
                            new DelegatingApprovedTimeLedgerProjectionReader(provider, ledgerType));
                    }
                }

                if (key.ApprovalUnavailable)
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
                    .ConfigurePrimaryHttpMessageHandler(() => new DelegatingSiblingTransport(this));
                services.AddHttpClient("TimesheetsProjectWorkflowAuthority")
                    .ConfigurePrimaryHttpMessageHandler(() => new DelegatingSiblingTransport(this));
            });
        }

        private sealed class DelegatingApprovedTimeLedgerProjectionReader(
            IServiceProvider rootProvider,
            Type implementationType) : IApprovedTimeLedgerProjectionReader
        {
            private IApprovedTimeLedgerProjectionReader CreateInstance()
                => (IApprovedTimeLedgerProjectionReader)ActivatorUtilities.CreateInstance(rootProvider, implementationType);

            public ValueTask<bool> IsDeliveryAvailableAsync(TimesheetsRequestContext context, CancellationToken cancellationToken)
                => CreateInstance().IsDeliveryAvailableAsync(context, cancellationToken);

            public ValueTask<ApprovedTimeLedgerReadModel?> QueryAsync(
                TimesheetsRequestContext context,
                QueryApprovedTimeLedger query,
                CancellationToken cancellationToken)
                => CreateInstance().QueryAsync(context, query, cancellationToken);
        }

        private sealed class DelegatingSiblingTransport(PooledProjectWorkflowWebHost host) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => host.RequireBinding().Transport.DispatchAsync(request, cancellationToken);
        }

        private sealed class DelegatingLoggerProvider(PooledProjectWorkflowWebHost host) : ILoggerProvider
        {
            public ILogger CreateLogger(string categoryName) => new Sink(categoryName, host);

            public void Dispose()
            {
            }

            private sealed class Sink(string category, PooledProjectWorkflowWebHost host) : ILogger
            {
                public IDisposable? BeginScope<TState>(TState state)
                    where TState : notnull
                    => null;

                public bool IsEnabled(LogLevel logLevel) => true;

                public void Log<TState>(
                    LogLevel logLevel,
                    EventId eventId,
                    TState state,
                    Exception? exception,
                    Func<TState, Exception?, string> formatter)
                {
                    if (host._binding?.Logger is ExternalContributionConfirmationPersistenceTests.TestLoggerProvider testLogger)
                    {
                        testLogger.Write(category, formatter(state, exception));
                    }
                    else if (host._binding?.Logger is { } loggerProvider)
                    {
                        loggerProvider.CreateLogger(category).Log(logLevel, eventId, state, exception, formatter);
                    }
                }
            }
        }

        private sealed class DelegatingGatewayClient(PooledProjectWorkflowWebHost host) : IEventStoreGatewayClient
        {
            public Task<SubmitCommandResponse> SubmitCommandAsync(SubmitCommandRequest request, CancellationToken cancellationToken = default)
                => host.RequireBinding().Gateway.SubmitCommandAsync(request, cancellationToken);

            public Task<CommandStatusQueryResponse?> GetCommandStatusAsync(string messageId, CancellationToken cancellationToken = default)
                => host.RequireBinding().Gateway.GetCommandStatusAsync(messageId, cancellationToken);

            public Task<StreamReadPage> ReadStreamAsync(StreamReadRequest request, CancellationToken cancellationToken = default)
                => host.RequireBinding().Gateway.ReadStreamAsync(request, cancellationToken);

            public Task<EventStoreQueryResult> SubmitQueryAsync(
                SubmitQueryRequest request,
                string? ifNoneMatch = null,
                CancellationToken cancellationToken = default)
                => host.RequireBinding().Gateway.SubmitQueryAsync(request, ifNoneMatch, cancellationToken);

            public Task<EventStoreQueryResult<T>> SubmitQueryAsync<T>(
                SubmitQueryRequest request,
                string? ifNoneMatch = null,
                CancellationToken cancellationToken = default)
                => host.RequireBinding().Gateway.SubmitQueryAsync<T>(request, ifNoneMatch, cancellationToken);

            public Task<SubmitCommandResponse> SubmitWorkloadCommandAsync(
                SubmitCommandRequest request,
                CancellationToken cancellationToken = default)
                => host.RequireBinding().Gateway.SubmitWorkloadCommandAsync(request, cancellationToken);

            public Task<CommandStatusQueryResponse?> GetWorkloadCommandStatusAsync(
                string tenant,
                string messageId,
                CancellationToken cancellationToken = default)
                => host.RequireBinding().Gateway.GetWorkloadCommandStatusAsync(tenant, messageId, cancellationToken);

            public Task<StreamReadPage> ReadWorkloadStreamAsync(
                StreamReadRequest request,
                CancellationToken cancellationToken = default)
                => host.RequireBinding().Gateway.ReadWorkloadStreamAsync(request, cancellationToken);
        }
    }
}
