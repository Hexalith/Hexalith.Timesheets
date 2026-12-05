using Hexalith.Timesheets.Server.Authorization;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Supplies trusted tenant-local period rules for a new submission.</summary>
public interface ITimesheetPeriodPolicyProvider
{
    /// <summary>Reads configured rules, or returns null when the tenant has no authoritative policy.</summary>
    ValueTask<TenantTimesheetPeriodPolicy?> ReadAsync(TimesheetsRequestContext context, CancellationToken cancellationToken);
}
