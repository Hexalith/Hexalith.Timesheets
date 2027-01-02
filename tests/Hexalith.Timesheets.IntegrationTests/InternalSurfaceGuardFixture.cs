using System.Security.Claims;

using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.DomainService;
using Hexalith.Timesheets.Endpoints.MagicLinks;
using Hexalith.Timesheets.Projections.MagicLinks;
using Hexalith.Timesheets.Runtime;
using Hexalith.Timesheets.Server.MagicLinks;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>
/// Shares two booted in-process hosts (guard closed and guard open) across sequential
/// <see cref="InternalSurfaceGuardTests"/> methods while preserving production default registrations
/// and full per-test isolation via scoped delegates.
/// </summary>
public sealed class InternalSurfaceGuardFixture : IDisposable
{
    private readonly OpenHostSlots _openSlots = new();
    private readonly GuardedWebHost _closedHost;
    private readonly GuardedWebHost _openHost;

    /// <summary>Initializes the closed-guard and open-guard test hosts.</summary>
    public InternalSurfaceGuardFixture()
    {
        _closedHost = new GuardedWebHost(allowOnAnyPort: false, slots: null);
        _openHost = new GuardedWebHost(allowOnAnyPort: true, slots: _openSlots);
    }

    /// <summary>Gets the service provider of the closed-guard host.</summary>
    internal IServiceProvider ClosedServices => _closedHost.Services;

    /// <summary>Creates an HTTP client against the closed-guard host.</summary>
    internal HttpClient CreateClosedClient() => _closedHost.CreateClient();

    /// <summary>
    /// Configures per-test overrides on the open-guard host and restores previous overrides on disposal.
    /// </summary>
    internal OpenHostLease Open(
        IReadModelStore? store = null,
        IMagicLinkIndexMigrationAuthority? migrationAuthority = null,
        bool authenticatedOperator = false,
        IMagicLinkV1VerifiedInventoryProvider? inventory = null,
        IMagicLinkIndexMigrationCallerAuthorizer? callerAuthorizer = null,
        string operatorId = "certified-operator")
    {
        OpenHostSlotSnapshot previous = _openSlots.Push(
            store,
            migrationAuthority,
            inventory,
            callerAuthorizer);
        return new OpenHostLease(_openHost, _openSlots, previous, authenticatedOperator, operatorId);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _openHost.Dispose();
        _closedHost.Dispose();
    }

    internal sealed class OpenHostLease(
        GuardedWebHost host,
        OpenHostSlots slots,
        OpenHostSlotSnapshot previous,
        bool authenticatedOperator,
        string operatorId) : IDisposable
    {
        private bool _disposed;

        public IServiceProvider Services => host.Services;

        public HttpClient CreateClient()
        {
            HttpClient client = host.CreateClient();
            if (authenticatedOperator)
            {
                client.DefaultRequestHeaders.Authorization = new("Bearer", HttpBoundaryHumanCredential.Create(operatorId));
            }

            return client;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            slots.Restore(previous);
        }
    }

    internal readonly record struct OpenHostSlotSnapshot(
        IReadModelStore? Store,
        IReadModelBatchStore? BatchStore,
        SharedProjectionEpochCoordinator? Coordinator,
        IMagicLinkIndexMigrationAuthority? MigrationAuthority,
        IMagicLinkV1VerifiedInventoryProvider? Inventory,
        IMagicLinkIndexMigrationCallerAuthorizer? CallerAuthorizer);

    internal sealed class OpenHostSlots
    {
        public IReadModelStore? Store { get; private set; }

        public IReadModelBatchStore? BatchStore { get; private set; }

        public SharedProjectionEpochCoordinator? Coordinator { get; private set; }

        public IMagicLinkIndexMigrationAuthority? MigrationAuthority { get; private set; }

        public IMagicLinkV1VerifiedInventoryProvider? Inventory { get; private set; }

        public IMagicLinkIndexMigrationCallerAuthorizer? CallerAuthorizer { get; private set; }

        public OpenHostSlotSnapshot Push(
            IReadModelStore? store,
            IMagicLinkIndexMigrationAuthority? migrationAuthority,
            IMagicLinkV1VerifiedInventoryProvider? inventory,
            IMagicLinkIndexMigrationCallerAuthorizer? callerAuthorizer)
        {
            OpenHostSlotSnapshot previous = new(
                Store,
                BatchStore,
                Coordinator,
                MigrationAuthority,
                Inventory,
                CallerAuthorizer);

            IReadModelBatchStore? batchStore = store is null ? null : (IReadModelBatchStore)store;
            Store = store;
            BatchStore = batchStore;
            Coordinator = store is null ? null : new SharedProjectionEpochCoordinator(store, batchStore!);
            MigrationAuthority = migrationAuthority;
            Inventory = inventory;
            CallerAuthorizer = callerAuthorizer;
            return previous;
        }

        public void Restore(OpenHostSlotSnapshot snapshot)
        {
            Store = snapshot.Store;
            BatchStore = snapshot.BatchStore;
            Coordinator = snapshot.Coordinator;
            MigrationAuthority = snapshot.MigrationAuthority;
            Inventory = snapshot.Inventory;
            CallerAuthorizer = snapshot.CallerAuthorizer;
        }
    }

    internal sealed class GuardedWebHost(bool allowOnAnyPort, OpenHostSlots? slots) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            HttpBoundaryHumanCredential.Configure(builder);
            builder.ConfigureLogging(static logging => logging.ClearProviders());
            builder.ConfigureServices(services =>
            {
                RemoveHostedService<DomainSharedProjectionScratchCleanupService>(services);
                services.Configure<InternalSurfaceOptions>(
                    options => options.AllowOnAnyPort = allowOnAnyPort);

                if (slots is null)
                {
                    return;
                }

                PooledReadModelStoreRegistration.RegisterTransientStores(
                    services,
                    provider => slots.Store ?? provider.GetRequiredService<DaprReadModelStore>(),
                    provider => slots.BatchStore ?? provider.GetRequiredService<DaprReadModelStore>(),
                    removeDaprReadModelStore: false);

                services.RemoveAll<SharedProjectionEpochCoordinator>();
                services.AddTransient(provider => slots.Coordinator
                    ?? new SharedProjectionEpochCoordinator(
                        provider.GetRequiredService<IReadModelStore>(),
                        provider.GetRequiredService<IReadModelBatchStore>()));

                ReplaceWithTransientOverride<IMagicLinkIndexMigrationAuthority>(
                    services,
                    () => slots.MigrationAuthority);
                ReplaceWithTransientOverride<IMagicLinkIndexMigrationCallerAuthorizer>(
                    services,
                    () => slots.CallerAuthorizer);
                ReplaceWithTransientOverride<IMagicLinkV1VerifiedInventoryProvider>(
                    services,
                    () => slots.Inventory);

                services.RemoveAll<MagicLinkTokenHashCapabilityIndexV6Migration>();
                services.AddScoped<MagicLinkTokenHashCapabilityIndexV6Migration>();
                services.RemoveAll<MagicLinkTokenHashCapabilityIndexV1Migration>();
                services.AddScoped<MagicLinkTokenHashCapabilityIndexV1Migration>();
            });
        }

        private static void RemoveHostedService<TService>(IServiceCollection services)
        {
            for (int i = services.Count - 1; i >= 0; i--)
            {
                ServiceDescriptor descriptor = services[i];
                if (descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType == typeof(TService))
                {
                    services.RemoveAt(i);
                }
            }
        }

        private static void ReplaceWithTransientOverride<TService>(
            IServiceCollection services,
            Func<TService?> getOverride)
            where TService : class
        {
            ServiceDescriptor existing = services.Last(
                static d => !d.IsKeyedService && d.ServiceType == typeof(TService));
            services.RemoveAll<TService>();
            services.AddTransient(provider => getOverride() ?? ResolveDescriptor<TService>(provider, existing));
        }

        private static TService ResolveDescriptor<TService>(IServiceProvider provider, ServiceDescriptor descriptor)
            where TService : class
            => descriptor.ImplementationInstance is TService instance
                ? instance
                : descriptor.ImplementationFactory is not null
                    ? (TService)descriptor.ImplementationFactory(provider)
                    : (TService)ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!);
    }
}
