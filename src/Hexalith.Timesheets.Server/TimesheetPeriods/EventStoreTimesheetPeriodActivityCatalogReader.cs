using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Uses the authoritative tenant catalog reader for whole-period submission validation.</summary>
internal sealed class EventStoreTimesheetPeriodActivityCatalogReader(
    EventStoreMagicLinkConfirmationCapabilityStateLoader loader) : ITimesheetPeriodActivityCatalogReader
{
    /// <inheritdoc />
    public async ValueTask<ActivityTypeCatalogReadModel> ReadAsync(TimesheetsRequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Tenant is { } tenant
            ? await loader.LoadCatalogForTenantAsync(tenant, cancellationToken).ConfigureAwait(false)
            : new([], ProjectionFreshnessMetadata.Unavailable());
    }
}
