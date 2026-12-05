using Hexalith.Timesheets.Server.Authorization;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Withholds admission unless the composition supplies trusted period policy.</summary>
internal sealed class UnavailableTimesheetPeriodPolicyProvider : ITimesheetPeriodPolicyProvider
{
    /// <inheritdoc />
    public ValueTask<TenantTimesheetPeriodPolicy?> ReadAsync(TimesheetsRequestContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<TenantTimesheetPeriodPolicy?>(null);
}
