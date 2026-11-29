using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.Policies;

namespace Hexalith.Timesheets.Runtime.ProjectWorkflow;

/// <summary>Applies configured evidence policy and limits ledger rows to their contributor or Project approver.</summary>
internal sealed class ProjectWorkflowEvidencePolicy(
    ProjectWorkflowOptions options, TimesheetsEvidencePolicyOptions kernelOptions,
    ILogger<ProjectWorkflowEvidencePolicy> logger) : ITimesheetsPolicyEvaluator
{
    private readonly TimesheetsEvidencePolicyEvaluator _evidence = new(options.EvidencePolicy);
    private readonly TimesheetsEvidencePolicyEvaluator _kernelEvidence = new(kernelOptions);

    /// <inheritdoc />
    public async ValueTask<TimesheetsPolicyEvaluationResult> EvaluateAsync(
        TimesheetsAuthorizationRequest request, CancellationToken cancellationToken)
    {
        if (!request.Context.IsProjectWorkflow || request.Context.Tenant?.TenantId != options.TenantId
            || request.Work is not null || request.Project is { } project && project.ProjectId != options.ProjectId)
        {
            return await _kernelEvidence.EvaluateAsync(request, cancellationToken).ConfigureAwait(false);
        }

        if (request.Operation == TimesheetsOperation.ProjectionRead)
        {
            if (request.Contributor is { } contributor && contributor != request.Context.Actor
                && !options.ApproverPartyIds.Contains(request.Context.Actor?.PartyId, StringComparer.Ordinal))
            {
                ProjectWorkflowAuthorityLog.Refused(logger, "ledger-contributor-scope");
                return TimesheetsPolicyEvaluationResult.Denied(
                    TimesheetsDenialCategory.InsufficientRole, "The workflow scope is unavailable.");
            }

            request = request with { Operation = TimesheetsOperation.Command };
        }

        TimesheetsPolicyEvaluationResult decision = await _evidence.EvaluateAsync(request, cancellationToken).ConfigureAwait(false);
        if (!decision.IsAllowed)
        {
            ProjectWorkflowAuthorityLog.Refused(logger, "evidence-policy");
        }

        return decision;
    }
}
