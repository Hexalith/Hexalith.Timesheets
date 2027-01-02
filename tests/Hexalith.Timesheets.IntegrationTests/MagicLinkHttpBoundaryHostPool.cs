using System.Security.Claims;
using System.Text;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Queries;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.EventStore.DomainService;
using Hexalith.EventStore.ServiceDefaults.Authentication;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Projections.MagicLinks;
using Hexalith.Timesheets.Runtime;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.Policies;
using Hexalith.Timesheets.Server.Runtime;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>
/// Pools warm in-process <see cref="WebApplicationFactory{TEntryPoint}"/> instances per test class
/// for <see cref="MagicLinkHttpBoundaryTestBase"/> subclasses, binding fresh per-test stores,
/// gateways, access guards, loaders, logs, claims, and clocks while keeping all test classes isolated.
/// </summary>
public sealed class MagicLinkHttpBoundaryHostPool : IDisposable
{
    private readonly object _gate = new();
    private readonly Stack<PooledMagicLinkWebHost> _idle = new();
    private readonly List<PooledMagicLinkWebHost> _all = [];

    internal PooledMagicLinkWebHost Rent(MagicLinkHttpBoundaryTestBase.MagicLinkHttpBoundaryFactory owner)
    {
        PooledMagicLinkWebHost? host = null;
        lock (_gate)
        {
            if (_idle.Count > 0)
            {
                host = _idle.Pop();
            }
        }

        if (host is null)
        {
            host = new PooledMagicLinkWebHost();
            lock (_gate)
            {
                _all.Add(host);
            }
        }

        host.Bind(owner);
        return host;
    }

    internal void Return(PooledMagicLinkWebHost host)
    {
        host.Unbind();
        lock (_gate)
        {
            _idle.Push(host);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        PooledMagicLinkWebHost[] hosts;
        lock (_gate)
        {
            hosts = [.. _all];
            _all.Clear();
            _idle.Clear();
        }

        foreach (PooledMagicLinkWebHost host in hosts)
        {
            host.Dispose();
        }
    }

    internal sealed class PooledMagicLinkWebHost : WebApplicationFactory<Program>
    {
        internal const string ChannelToken = "timesheets-test-app-channel-token";
        private readonly HttpRouteCatalogFixture _routeCatalog = new();
        private readonly MagicLinkHttpBoundaryTestBase.StaticTimeProvider _timeProvider =
            new(MagicLinkHttpBoundaryTestBase.ObservedAtUtcValue);
        private volatile MagicLinkHttpBoundaryTestBase.MagicLinkHttpBoundaryFactory? _owner;

        internal HttpRouteCatalogFixture RouteCatalog => _routeCatalog;

        internal MagicLinkHttpBoundaryTestBase.MagicLinkHttpBoundaryFactory RequireOwner()
            => _owner ?? throw new InvalidOperationException("No active MagicLinkHttpBoundaryFactory is bound to this pooled web host.");

        internal void Bind(MagicLinkHttpBoundaryTestBase.MagicLinkHttpBoundaryFactory owner)
        {
            _timeProvider.UtcNow = MagicLinkHttpBoundaryTestBase.ObservedAtUtcValue;
            _owner = owner;
            owner.Store.HttpContextAccessor = Services.GetRequiredService<IHttpContextAccessor>();
        }

        internal void Unbind()
        {
            _owner = null;
            _timeProvider.UtcNow = MagicLinkHttpBoundaryTestBase.ObservedAtUtcValue;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting(DaprAppChannelToken.ConfigurationKey, ChannelToken);
            builder.UseSetting("EventStore:DomainService:AppId", "timesheets");
            builder.UseSetting("Authentication:JwtBearer:Issuer", "timesheets-test-issuer");
            builder.UseSetting("Authentication:JwtBearer:Audience", "hexalith-eventstore");
            builder.UseSetting("Authentication:JwtBearer:SigningKey", Convert.ToBase64String(Encoding.UTF8.GetBytes(new string('k', 32))));
            builder.UseSetting("Authentication:JwtBearer:AllowedAlgorithms:0", SecurityAlgorithms.HmacSha256);
            builder.UseSetting("Authentication:JwtBearer:RequireHttpsMetadata", "false");
            builder.UseSetting("Authentication:WorkloadIssuer:Workload", "eventstore");

            builder.ConfigureLogging(logging =>
            {
                logging.ClearProviders();
                logging.AddProvider(new DelegatingCapturingLoggerProvider(this));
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
                services.Configure<InternalSurfaceOptions>(static options => options.AllowOnAnyPort = true);

                services.AddScoped<MagicLinkHttpBoundaryTestBase.ScriptedMagicLinkStateLoader>();
                services.RemoveAll<IMagicLinkConfirmationCapabilityStateLoader>();
                services.AddScoped<IMagicLinkConfirmationCapabilityStateLoader>(provider =>
                {
                    MagicLinkHttpBoundaryTestBase.MagicLinkHttpBoundaryFactory owner = RequireOwner();
                    if (owner.CustomStateLoader is { } customLoader)
                    {
                        return customLoader;
                    }

                    return owner.UseConcreteLoader
                        ? provider.GetRequiredService<EventStoreMagicLinkConfirmationCapabilityStateLoader>()
                        : provider.GetRequiredService<MagicLinkHttpBoundaryTestBase.ScriptedMagicLinkStateLoader>();
                });

                services.RemoveAll<ITimesheetsAccessGuard>();
                services.AddSingleton<ITimesheetsAccessGuard>(new DelegatingAccessGuard(this));
                services.RemoveAll<ITimesheetsTenantAccessValidator>();
                services.AddSingleton<ITimesheetsTenantAccessValidator>(new DelegatingTenantAccessValidator(this));

                ReplaceWithDelegate<ITimeEntryCommentPublicationAuthority>(
                    services,
                    fallback => new DelegatingCommentPublicationAuthority(this, fallback));
                ReplaceWithDelegate<IMagicLinkSystemExpiryAuthorizer>(
                    services,
                    fallback => new DelegatingSystemExpiryAuthorizer(this, fallback));
                ReplaceWithDelegate<IMagicLinkTokenGenerator>(
                    services,
                    fallback => new DelegatingTokenGenerator(this, fallback));

                PooledReadModelStoreRegistration.RegisterTransientStores(
                    services,
                    _ => RequireOwner().EffectiveReadModelStore,
                    _ => RequireOwner().EffectiveBatchStore);

                services.RemoveAll<SharedProjectionEpochCoordinator>();
                services.AddTransient(_ => RequireOwner().Coordinator);
                services.RemoveAll<MagicLinkTokenHashCapabilityIndexV6Migration>();
                services.AddScoped<MagicLinkTokenHashCapabilityIndexV6Migration>();
                services.RemoveAll<MagicLinkTokenHashCapabilityIndexV1Migration>();
                services.AddScoped<MagicLinkTokenHashCapabilityIndexV1Migration>();

                services.RemoveAll<IEventStoreGatewayClient>();
                services.AddSingleton<IEventStoreGatewayClient>(new DelegatingGatewayClient(this));

                var defaultPolling = new MagicLinkSubmissionPollingOptions();
                services.RemoveAll<IOptions<MagicLinkSubmissionPollingOptions>>();
                services.AddSingleton<IOptions<MagicLinkSubmissionPollingOptions>>(
                    new DelegatingPollingOptions(this, defaultPolling));

                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(_timeProvider);

                services.AddSingleton<IClaimsTransformation>(provider =>
                    new DynamicMagicLinkFixtureClaimsTransformation(
                        provider.GetRequiredService<IHttpContextAccessor>(),
                        () => RequireOwner().AdminClaims));

                services.AddSingleton<IStartupFilter>(new DynamicClaimsStartupFilter(this));
            });
        }

        private static void ReplaceWithDelegate<TService>(
            IServiceCollection services,
            Func<TService, TService> wrap)
            where TService : class
        {
            ServiceDescriptor existing = services.Last(
                static d => !d.IsKeyedService && d.ServiceType == typeof(TService));
            services.RemoveAll<TService>();
            services.AddSingleton(provider =>
            {
                TService fallback = existing.ImplementationInstance is TService instance
                    ? instance
                    : existing.ImplementationFactory is not null
                        ? (TService)existing.ImplementationFactory(provider)
                        : (TService)ActivatorUtilities.CreateInstance(provider, existing.ImplementationType!);
                return wrap(fallback);
            });
        }

        private sealed class DelegatingCapturingLoggerProvider(PooledMagicLinkWebHost host)
            : ILoggerProvider, ISupportExternalScope
        {
            private IExternalScopeProvider _scopeProvider = new LoggerExternalScopeProvider();

            public ILogger CreateLogger(string categoryName)
                => new DelegatingCapturingLogger(categoryName, host, () => _scopeProvider);

            public void SetScopeProvider(IExternalScopeProvider scopeProvider)
                => _scopeProvider = scopeProvider;

            public void Dispose()
            {
            }

            private sealed class DelegatingCapturingLogger(
                string category,
                PooledMagicLinkWebHost host,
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
                {
                    if (host._owner is { } owner)
                    {
                        owner.Logs.Write(category, logLevel, eventId, state, exception, formatter, scopeProvider());
                    }
                }
            }
        }

        private sealed class DelegatingAccessGuard(PooledMagicLinkWebHost host) : ITimesheetsAccessGuard
        {
            public ValueTask<TimesheetsAuthorizationDecision> AuthorizeAsync(
                TimesheetsAuthorizationRequest request,
                CancellationToken cancellationToken)
                => host.RequireOwner().AccessGuard.AuthorizeAsync(request, cancellationToken);

            public ValueTask<TimesheetsAuthorizationDecision> ExecuteIfAuthorizedAsync(
                TimesheetsAuthorizationRequest request,
                Func<CancellationToken, ValueTask> trustedWork,
                CancellationToken cancellationToken)
                => host.RequireOwner().AccessGuard.ExecuteIfAuthorizedAsync(request, trustedWork, cancellationToken);

            public ValueTask<TimesheetsUiActionPolicyOutcome> EvaluateUiActionAsync(
                TimesheetsAuthorizationRequest request,
                TimesheetsUiActionVisibility deniedVisibility,
                CancellationToken cancellationToken)
                => host.RequireOwner().AccessGuard.EvaluateUiActionAsync(request, deniedVisibility, cancellationToken);
        }

        private sealed class DelegatingTenantAccessValidator(PooledMagicLinkWebHost host) : ITimesheetsTenantAccessValidator
        {
            public ValueTask<TimesheetsTenantAccessResult> ValidateAsync(
                TimesheetsRequestContext context,
                TimesheetsOperation operation,
                CancellationToken cancellationToken)
                => host.RequireOwner().TenantAccessValidator.ValidateAsync(context, operation, cancellationToken);
        }

        private sealed class DelegatingCommentPublicationAuthority(
            PooledMagicLinkWebHost host,
            ITimeEntryCommentPublicationAuthority fallback) : ITimeEntryCommentPublicationAuthority
        {
            private ITimeEntryCommentPublicationAuthority Active => host.RequireOwner().CustomCommentAuthority ?? fallback;

            public bool MayPublish(TimesheetsRequestContext context, TimeEntryComment comment)
                => Active.MayPublish(context, comment);

            public bool MayDisplayExternally(TimesheetsRequestContext context, TimeEntryComment comment)
                => Active.MayDisplayExternally(context, comment);

            public bool MayDisplayUnredactedExternally(TimesheetsRequestContext context, TimeEntryComment comment)
                => Active.MayDisplayUnredactedExternally(context, comment);

            public bool MayExportUnredacted(TimesheetsRequestContext context, string text)
                => Active.MayExportUnredacted(context, text);
        }

        private sealed class DelegatingSystemExpiryAuthorizer(
            PooledMagicLinkWebHost host,
            IMagicLinkSystemExpiryAuthorizer fallback) : IMagicLinkSystemExpiryAuthorizer
        {
            public ValueTask<bool> AuthorizeAsync(
                string verifiedWorkload,
                TenantReference tenant,
                MagicLinkCapabilityId capabilityId,
                TimeEntryId timeEntryId,
                TimeEntryTargetReference target,
                CancellationToken cancellationToken)
                => (host.RequireOwner().CustomSystemExpiryAuthorizer ?? fallback).AuthorizeAsync(
                    verifiedWorkload, tenant, capabilityId, timeEntryId, target, cancellationToken);
        }

        private sealed class DelegatingTokenGenerator(
            PooledMagicLinkWebHost host,
            IMagicLinkTokenGenerator fallback) : IMagicLinkTokenGenerator
        {
            public MagicLinkTokenMaterial Generate()
                => (host.RequireOwner().CustomTokenGenerator ?? fallback).Generate();

            public MagicLinkTokenHash DeriveHash(string oneTimeToken)
                => (host.RequireOwner().CustomTokenGenerator ?? fallback).DeriveHash(oneTimeToken);
        }

        private sealed class DelegatingGatewayClient(PooledMagicLinkWebHost host) : IEventStoreGatewayClient
        {
            public Task<SubmitCommandResponse> SubmitCommandAsync(SubmitCommandRequest request, CancellationToken cancellationToken = default)
                => host.RequireOwner().Gateway.SubmitCommandAsync(request, cancellationToken);

            public Task<CommandStatusQueryResponse?> GetCommandStatusAsync(string messageId, CancellationToken cancellationToken = default)
                => host.RequireOwner().Gateway.GetCommandStatusAsync(messageId, cancellationToken);

            public Task<StreamReadPage> ReadStreamAsync(StreamReadRequest request, CancellationToken cancellationToken = default)
                => host.RequireOwner().Gateway.ReadStreamAsync(request, cancellationToken);

            public Task<EventStoreQueryResult> SubmitQueryAsync(
                SubmitQueryRequest request,
                string? ifNoneMatch = null,
                CancellationToken cancellationToken = default)
                => host.RequireOwner().Gateway.SubmitQueryAsync(request, ifNoneMatch, cancellationToken);

            public Task<EventStoreQueryResult<T>> SubmitQueryAsync<T>(
                SubmitQueryRequest request,
                string? ifNoneMatch = null,
                CancellationToken cancellationToken = default)
                => host.RequireOwner().Gateway.SubmitQueryAsync<T>(request, ifNoneMatch, cancellationToken);

            public Task<SubmitCommandResponse> SubmitWorkloadCommandAsync(
                SubmitCommandRequest request,
                CancellationToken cancellationToken = default)
                => host.RequireOwner().Gateway.SubmitWorkloadCommandAsync(request, cancellationToken);

            public Task<CommandStatusQueryResponse?> GetWorkloadCommandStatusAsync(
                string tenant,
                string messageId,
                CancellationToken cancellationToken = default)
                => host.RequireOwner().Gateway.GetWorkloadCommandStatusAsync(tenant, messageId, cancellationToken);

            public Task<StreamReadPage> ReadWorkloadStreamAsync(
                StreamReadRequest request,
                CancellationToken cancellationToken = default)
                => host.RequireOwner().Gateway.ReadWorkloadStreamAsync(request, cancellationToken);
        }

        private sealed class DelegatingPollingOptions(
            PooledMagicLinkWebHost host,
            MagicLinkSubmissionPollingOptions fallback) : IOptions<MagicLinkSubmissionPollingOptions>
        {
            public MagicLinkSubmissionPollingOptions Value => host.RequireOwner().CustomPollingOptions ?? fallback;
        }

        private sealed class DynamicMagicLinkFixtureClaimsTransformation(
            IHttpContextAccessor contextAccessor,
            Func<Claim[]> getClaims) : IClaimsTransformation
        {
            public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
            {
                if (contextAccessor.HttpContext?.Request.Path.StartsWithSegments(
                        "/api/timesheets/magic-links/confirmation-capabilities", StringComparison.OrdinalIgnoreCase) != true
                    && contextAccessor.HttpContext?.Request.Path.StartsWithSegments(
                        "/api/timesheets/external-contributions", StringComparison.OrdinalIgnoreCase) != true)
                {
                    return Task.FromResult(principal);
                }

                var transformed = new ClaimsPrincipal(
                    new[] { new ClaimsIdentity(getClaims()) }.Concat(principal.Identities));
                return Task.FromResult(transformed);
            }
        }

        private sealed class DynamicClaimsStartupFilter(PooledMagicLinkWebHost host) : IStartupFilter
        {
            public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
                => app =>
                {
                    app.Use(async (context, following) =>
                    {
                        MagicLinkHttpBoundaryTestBase.MagicLinkHttpBoundaryFactory owner = host.RequireOwner();
                        if (owner.LocalPort is { } port)
                        {
                            context.Connection.LocalPort = port;
                        }

                        context.User = new ClaimsPrincipal(new ClaimsIdentity(owner.AdminClaims, "TestAuth"));

                        ITimesheetsTrustedContextAccessor accessor =
                            context.RequestServices.GetRequiredService<ITimesheetsTrustedContextAccessor>();
                        owner.SetObservedTrustedContext(
                            (accessor.CurrentTenant, accessor.CurrentActor, accessor.CurrentCorrelationId));

                        await following(context).ConfigureAwait(false);
                        owner.SetAuthenticatedPrincipal(context.User);
                    });
                    next(app);
                };
        }
    }
}
