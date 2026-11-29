using System.Diagnostics;

namespace Hexalith.Timesheets.Runtime.ProjectWorkflow;

/// <summary>Records refusals at host authority gates using fixed names only.</summary>
internal static partial class ProjectWorkflowAuthorityLog
{
    /// <summary>Records the unavailable or refusing provider and the active trace identifier.</summary>
    internal static void Refused(ILogger logger, string gate)
    {
        try
        {
            AuthorityWithheld(logger, gate, Activity.Current?.TraceId.ToHexString() ?? string.Empty);
        }
        catch (Exception)
        {
            // Diagnostic providers cannot replace a refusal with an exception.
        }
    }

    [LoggerMessage(EventId = 1407, Level = LogLevel.Warning,
        Message = "Project workflow authority withheld: gate={Gate} trace={TraceId}")]
    private static partial void AuthorityWithheld(ILogger logger, string gate, string traceId);
}
