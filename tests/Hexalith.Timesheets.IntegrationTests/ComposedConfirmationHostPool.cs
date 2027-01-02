using System.Security.Claims;
using System.Text;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Queries;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.EventStore.DomainService;
using Hexalith.EventStore.ServiceDefaults.Authentication;
using Hexalith.Timesheets.Runtime;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.Policies;
using Hexalith.Timesheets.Server.TimeEntries;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

using ComposedConfirmationHost = Hexalith.Timesheets.IntegrationTests.ExternalContributionConfirmationPersistenceTests.ComposedConfirmationHost;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>
/// Pools warm <see cref="WebApplicationFactory{TEntryPoint}"/> instances keyed by immutable
/// <see cref="ExternalContributionPolicyOptions"/> for sequential external-contribution tests,
/// while binding fresh per-test stores, actors, gateways, clocks, logs, and polling options.
/// </summary>
public sealed class ComposedConfirmationHostPool : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<ExternalContributionPolicyOptions, Stack<PooledConfirmationWebHost>> _idle = [];
    private readonly List<PooledConfirmationWebHost> _all = [];

    internal PooledConfirmationWebHost Rent(
        ExternalContributionPolicyOptions externalPolicy,
        ComposedConfirmationHost owner)
    {
        PooledConfirmationWebHost? host = null;
        lock (_gate)
        {
            if (_idle.TryGetValue(externalPolicy, out Stack<PooledConfirmationWebHost>? stack) && stack.Count > 0)
            {
                host = stack.Pop();
            }
        }

        if (host is null)
        {
            host = new PooledConfirmationWebHost(externalPolicy);
            lock (_gate)
            {
                _all.Add(host);
            }
        }

        host.Bind(owner);
        return host;
    }

    internal void Return(ExternalContributionPolicyOptions externalPolicy, PooledConfirmationWebHost host)
    {
        host.Unbind();
        lock (_gate)
        {
            if (!_idle.TryGetValue(externalPolicy, out Stack<PooledConfirmationWebHost>? stack))
            {
                stack = new Stack<PooledConfirmationWebHost>();
                _idle[externalPolicy] = stack;
            }

            stack.Push(host);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        PooledConfirmationWebHost[] hosts;
        lock (_gate)
        {
            hosts = [.. _all];
            _all.Clear();
            _idle.Clear();
        }

        foreach (PooledConfirmationWebHost host in hosts)
        {
            host.Dispose();
        }
    }

    internal sealed class PooledConfirmationWebHost(
        ExternalContributionPolicyOptions externalPolicy) : WebApplicationFactory<Program>
    {
        internal const string ChannelToken = "timesheets-confirm-test-channel-token";
        private readonly HttpRouteCatalogFixture _routeCatalog = new();
        private volatile ComposedConfirmationHost? _owner;

        internal ComposedConfirmationHost RequireOwner()
            => _owner ?? throw new InvalidOperationException("No active ComposedConfirmationHost is bound to this pooled web host.");

        internal void Bind(ComposedConfirmationHost owner) => _owner = owner;

        internal void Unbind() => _owner = null;

        internal Task AddRouteCatalogHeadersAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _routeCatalog.AddHeadersAsync(Services, request, cancellationToken);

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
                services.Configure<InternalSurfaceOptions>(options => options.AllowOnAnyPort = true);
                services.AddSingleton<IStartupFilter>(
                    new RecordingRequestCompletionFilter(failure => _owner?.RecordingRequestCompleted?.Invoke(failure)));

                services.RemoveAll<ExternalContributionPolicyOptions>();
                services.AddSingleton(externalPolicy);

                services.RemoveAll<ITimesheetsAccessGuard>();
                services.AddSingleton<ITimesheetsAccessGuard>(new DelegatingAccessGuard(this));

                PooledReadModelStoreRegistration.RegisterTransientStores(
                    services,
                    _ => RequireOwner().ReadModels,
                    _ => RequireOwner().ReadModels);

                services.RemoveAll<SharedProjectionEpochCoordinator>();
                services.AddTransient(_ => RequireOwner().Coordinator);

                services.RemoveAll<IEventStoreGatewayClient>();
                services.AddSingleton<IEventStoreGatewayClient>(new DelegatingGatewayClient(this));

                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new DelegatingTimeProvider(this));

                services.RemoveAll<IOptions<MagicLinkSubmissionPollingOptions>>();
                services.AddSingleton<IOptions<MagicLinkSubmissionPollingOptions>>(
                    new DelegatingPollingOptions(this));

                services.AddSingleton<IClaimsTransformation>(provider =>
                    new DelegatingClaimsTransformation(
                        provider.GetRequiredService<IHttpContextAccessor>(),
                        () => _owner?.GetRequestClaims() ?? []));
            });
        }

        private sealed class DelegatingLoggerProvider(PooledConfirmationWebHost host) : ILoggerProvider
        {
            public ILogger CreateLogger(string categoryName) => new Sink(categoryName, host);

            public void Dispose()
            {
            }

            private sealed class Sink(string category, PooledConfirmationWebHost host) : ILogger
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
                    => host._owner?.Logs.Write(category, formatter(state, exception));
            }
        }

        private sealed class DelegatingAccessGuard(PooledConfirmationWebHost host) : ITimesheetsAccessGuard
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

        private sealed class DelegatingGatewayClient(PooledConfirmationWebHost host) : IEventStoreGatewayClient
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

        private sealed class DelegatingTimeProvider(PooledConfirmationWebHost host) : TimeProvider
        {
            private TimeProvider Active => host._owner?.Clock ?? System;

            public override DateTimeOffset GetUtcNow() => Active.GetUtcNow();

            public override TimeZoneInfo LocalTimeZone => Active.LocalTimeZone;

            public override long TimestampFrequency => Active.TimestampFrequency;

            public override long GetTimestamp() => Active.GetTimestamp();

            public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
                => Active.CreateTimer(callback, state, dueTime, period);
        }

        private sealed class DelegatingPollingOptions(PooledConfirmationWebHost host)
            : IOptions<MagicLinkSubmissionPollingOptions>
        {
            public MagicLinkSubmissionPollingOptions Value => host.RequireOwner().EffectivePolling;
        }

        private sealed class DelegatingClaimsTransformation(
            IHttpContextAccessor accessor,
            Func<Claim[]> getClaims) : IClaimsTransformation
        {
            public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
            {
                if (accessor.HttpContext?.Request.Path.StartsWithSegments(
                    "/api/timesheets/external-contributions", StringComparison.OrdinalIgnoreCase) != true)
                {
                    return Task.FromResult(principal);
                }

                Claim[] claims = getClaims();
                return Task.FromResult(claims.Length == 0 ? principal : new ClaimsPrincipal(
                    principal.Identities.Append(new ClaimsIdentity(claims))));
            }
        }
    }
}
