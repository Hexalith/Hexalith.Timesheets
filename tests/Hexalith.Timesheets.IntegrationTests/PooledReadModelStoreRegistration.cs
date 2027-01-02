using Hexalith.EventStore.Client.Projections;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>
/// Replaces all singleton read-model store interfaces registered by <c>AddEventStoreReadModelStore</c>
/// with transient resolutions against the currently bound test lease so no companion interface caches
/// a prior test's store instance across pooled host reuse.
/// </summary>
internal static class PooledReadModelStoreRegistration
{
    public static void RegisterTransientStores(
        IServiceCollection services,
        Func<IServiceProvider, IReadModelStore> getStore,
        Func<IServiceProvider, IReadModelBatchStore> getBatchStore,
        bool removeDaprReadModelStore = true)
    {
        services.RemoveAll<IReadModelStore>();
        if (removeDaprReadModelStore)
        {
            services.RemoveAll<DaprReadModelStore>();
        }

        services.RemoveAll<IReadModelExpiringStore>();
        services.RemoveAll<IReadModelBulkStore>();
        services.RemoveAll<IReadModelBatchStore>();
        services.RemoveAll<IReadModelPendingBatchRecoveryStore>();
        services.RemoveAll<IReadModelOwnerProofStore>();
        services.RemoveAll<IReadModelAppliedReceiptStore>();
        services.RemoveAll<IReadModelAppliedReceiptRecoveryStore>();
        services.RemoveAll<IReadModelBatchStagingStore>();
        services.RemoveAll<IReadModelConditionalEraser>();

        services.AddTransient(getStore);
        services.AddTransient(getBatchStore);
        RegisterOptional<IReadModelExpiringStore>(services);
        RegisterOptional<IReadModelBulkStore>(services);
        RegisterOptional<IReadModelPendingBatchRecoveryStore>(services);
        RegisterOptional<IReadModelOwnerProofStore>(services);
        RegisterOptional<IReadModelAppliedReceiptStore>(services);
        RegisterOptional<IReadModelAppliedReceiptRecoveryStore>(services);
        RegisterOptional<IReadModelBatchStagingStore>(services);
        RegisterOptional<IReadModelConditionalEraser>(services);
    }

    private static void RegisterOptional<TInterface>(IServiceCollection services)
        where TInterface : class
    {
        services.AddTransient(static sp =>
            sp.GetRequiredService<IReadModelStore>() as TInterface
            ?? sp.GetRequiredService<IReadModelBatchStore>() as TInterface
            ?? sp.GetService<DaprReadModelStore>() as TInterface
            ?? null!);
    }
}
