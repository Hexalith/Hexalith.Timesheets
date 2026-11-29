using System.Diagnostics;

using Microsoft.Extensions.Logging;

namespace Hexalith.Timesheets.Server.TimeEntries;

/// <summary>Records fixed Project workflow decisions without recording request or event values.</summary>
internal static partial class ProjectWorkflowLog
{
    /// <summary>Records a completed decision with the active trace identifier.</summary>
    internal static void Accepted(ILogger? logger, string outcome) => Write(logger, outcome, accepted: true);

    /// <summary>Records the fixed gate or outcome that prevented completion.</summary>
    internal static void Withheld(ILogger? logger, string gate) => Write(logger, gate, accepted: false);

    private static void Write(ILogger? logger, string decision, bool accepted)
    {
        if (logger is null)
        {
            return;
        }

        string traceId = Activity.Current?.TraceId.ToHexString() ?? string.Empty;
        try
        {
            if (accepted)
            {
                Completed(logger, decision, traceId);
            }
            else
            {
                Incomplete(logger, decision, traceId);
            }
        }
        catch (Exception)
        {
            // Diagnostic providers cannot replace the selected workflow outcome.
        }
    }

    [LoggerMessage(EventId = 1405, Level = LogLevel.Information,
        Message = "Project workflow completed: outcome={Outcome} trace={TraceId}")]
    private static partial void Completed(ILogger logger, string outcome, string traceId);

    [LoggerMessage(EventId = 1406, Level = LogLevel.Warning,
        Message = "Project workflow withheld: decision={Decision} trace={TraceId}")]
    private static partial void Incomplete(ILogger logger, string decision, string traceId);
}
