using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Server.Authorization;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Reads the trusted tenant and Project catalog evidence used at new period admission.</summary>
public interface ITimesheetPeriodActivityCatalogReader
{
    /// <summary>Reads the configured catalog for the already-authorized tenant.</summary>
    ValueTask<ActivityTypeCatalogReadModel> ReadAsync(TimesheetsRequestContext context, CancellationToken cancellationToken);
}
