using System.Globalization;

using Hexalith.Timesheets.Contracts.Events.Rejections;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Events.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.ReadModels.TimesheetPeriods;
using Hexalith.Timesheets.Server.ActivityTypes;
using Hexalith.Timesheets.Server.ApprovalAuthority;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.TimeEntries;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Builds a complete set of owner decisions from trusted bindings and authoritative owner cuts.</summary>
internal sealed class TimesheetPeriodAdmissionPlanner(
    TimesheetPeriodRecovery recovery,
    TimesheetPeriodSubmissionCommandService submissionPlanner,
    TimesheetPeriodApprovalCommandService reviewPlanner,
    ITimesheetPeriodPolicyProvider policy,
    ITimesheetPeriodSummaryProjectionReader summaries,
    ITimesheetPeriodActivityCatalogReader catalog,
    ITimesheetsApprovalAuthorityResolver authority,
    TimeProvider clock,
    ILogger<TimesheetPeriodAdmissionPlanner>? logger = null)
{
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <summary>Re-resolves the current review authority without replacing stored attribution.</summary>
    internal ValueTask<ApprovalAuthorityResolutionResult> AuthorizeReviewAsync(TimesheetsRequestContext context,
        PartyReference contributor, bool isRejection, CancellationToken token)
    {
        var action = isRejection ? ApprovalAuthorityAction.PeriodRejection : ApprovalAuthorityAction.PeriodApproval;
        return authority.ResolveAsync(new(new(context, TimesheetsOperation.Command)
        {
            Contributor = contributor,
            ApprovalAction = action
        }, action, contributor), token);
    }

    /// <summary>Validates an unreserved intent without writing any aggregate effects.</summary>
    internal async Task<TimesheetPeriodPlan> PlanAsync(TimesheetsRequestContext context,
        AdmitTimesheetPeriodOperation intent, TimesheetPeriodJournal journal, CancellationToken token)
    {
        if (intent.Submission is { } submission)
        {
            if (journal.Sequence != 0 || submission.Contributor != intent.Contributor)
            {
                return new();
            }

            TenantTimesheetPeriodPolicy? binding = await policy.ReadAsync(context, token).ConfigureAwait(false);
            if (binding is null)
            {
                PeriodRecoveryDiagnostics.Observe(_logger, "submission-policy", "unavailable");
                return new(SubmissionResult: new(TimesheetsAuthorizationDecision.Denied("Tenant period policy is unavailable."),
                    null, [], []));
            }

            var owners = await ReadRosterAsync(intent.Tenant, submission.TimeEntryIds ?? [], token).ConfigureAwait(false);
            ActivityTypeCatalogReadModel catalogSnapshot = await catalog.ReadAsync(context, token).ConfigureAwait(false);
            TimesheetPeriodSubmissionCommandResult plan = await submissionPlanner.PlanAsync(context, submission,
                null, States(owners), catalogSnapshot, binding, clock.GetUtcNow(), true, token).ConfigureAwait(false);
            if (plan.PeriodResult?.Events is not [TimesheetPeriodSubmitted submitted] || plan.HasBlockedEntries)
            {
                return new(SubmissionResult: plan);
            }

            Dictionary<TimeEntryId, TimeEntrySubmitted?> expected = plan.EntryResults.ToDictionary(item => item.TimeEntryId,
                item => item.DomainResult?.Events is [TimeEntrySubmitted transition] ? transition : null);
            List<PeriodEntryEffect> effects = [];
            foreach (TimeEntryId id in submitted.IncludedTimeEntryIds)
            {
                if (owners[id] is not { } owner)
                {
                    return new();
                }

                expected.TryGetValue(id, out TimeEntrySubmitted? transition);
                PeriodEntrySubmissionEvidence? preSubmitted = owner.State.ApprovalState == TimeEntryApprovalState.Submitted
                    ? TimesheetPeriodRecovery.PreSubmitted(intent.Tenant, id, owner) : null;
                if ((transition is null) == (preSubmitted is null))
                {
                    return new();
                }

                effects.Add(new(id, owner.Events.LongLength, transition, null, null, preSubmitted));
            }

            return new(new(intent, new(submitted.PeriodKind, submitted.PeriodKey, submitted.LocalStartDate,
                submitted.LocalEndDate, submitted.TenantTimeZoneId), 1, new(Submitted: submitted), effects));
        }

        if (journal is not { Sequence: 2, Submission: { } prior, SubmissionWritten: true }
            || journal.Contributor != intent.Contributor || intent.DecisionId is null)
        {
            return new();
        }

        ApprovalAuthorityResolutionResult authorization = await AuthorizeReviewAsync(context, intent.Contributor,
            intent.Rejection is not null, token).ConfigureAwait(false);
        if (!authorization.IsAllowed)
        {
            return new(ReviewResult: new(TimesheetsAuthorizationDecision.Allowed(),
                TimesheetPeriodApprovalCommandService.SafeAuthority(authorization), null, [], []));
        }

        var observe = recovery.ObserveEntries(intent.Tenant, token);
        PeriodOperationReconciliation reconciliation = await recovery.ReconcileAsync(context, prior, true,
            TimesheetsOperation.Command, token, observe).ConfigureAwait(false);
        if (reconciliation.Status != TimesheetPeriodOperationStatus.Completed)
        {
            const string guidance = "Refresh the period evidence before reviewing.";
            var rejection = TimesheetsDomainResult.Rejection([
                new(TimesheetsRejectionCode.ValidationFailed, guidance, [new("projectionFreshness", "not-fresh", guidance)])
            ]);
            return new(ReviewResult: new(TimesheetsAuthorizationDecision.Allowed(), authorization, rejection, [],
                [new(new("period-evidence"), "projectionFreshness", "not-fresh", guidance)])
            {
                RecoveryStatus = reconciliation.Status
            });
        }

        IReadOnlyList<TimeEntryId> roster = journal.State.IncludedTimeEntryIds;
        Dictionary<TimeEntryId, PeriodEntryHistory?> reviewOwners = [];
        foreach (TimeEntryId id in roster)
        {
            reviewOwners.Add(id, await observe(id).ConfigureAwait(false));
        }

        var reviewStates = States(reviewOwners);
        TimesheetPeriodSummaryReadModel? summary = await summaries.ReadAsync(context, intent.PeriodId, token).ConfigureAwait(false);
        if (summary is not null && (summary.EntrySummaries is null || summary.EntrySummaries.Any(item =>
                item?.TimeEntryId is not { } id || reviewOwners.GetValueOrDefault(id) is not { } owner
                || item.ProjectionFreshness?.Cursor != "entry:" + owner.Events.LongLength.ToString(CultureInfo.InvariantCulture))))
        {
            // Let the review planner return its usual whole-roster freshness guidance.
            summary = null;
        }

        DateTimeOffset now = clock.GetUtcNow();
        TimesheetPeriodApprovalCommandResult review = intent.Approval is { } approve
            ? await reviewPlanner.ApproveAsync(context, approve, journal.State, reviewStates, summary, now, token).ConfigureAwait(false)
            : await reviewPlanner.RejectAsync(context, intent.Rejection!, journal.State, reviewStates, summary, now, token).ConfigureAwait(false);

        StoredTimesheetPeriodDecision? decision = review.PeriodResult?.Events switch
        {
            [TimesheetPeriodApproved approved] => new(Approved: approved),
            [TimesheetPeriodRejected rejected] => new(Rejected: rejected),
            _ => null
        };
        if (decision is null || review.HasBlockedEntries)
        {
            return new(ReviewResult: review);
        }

        var planned = review.EntryResults.ToDictionary(item => item.TimeEntryId, item => item.DomainResult?.Events.SingleOrDefault());
        List<PeriodEntryEffect> reviewEffects = [];
        foreach (TimeEntryId id in roster)
        {
            if (reviewOwners[id] is not { } owner)
            {
                return new(ReviewResult: new(TimesheetsAuthorizationDecision.Allowed(), authorization, null, [], [])
                {
                    RecoveryStatus = TimesheetPeriodOperationStatus.Unavailable
                });
            }

            var decisionForEntry = await recovery.AuthorizeEntryAsync(context, intent.Contributor, owner.State,
                TimesheetsOperation.Command, token).ConfigureAwait(false);
            if (!decisionForEntry.IsAuthorized)
            {
                PeriodRecoveryDiagnostics.Observe(_logger, "review-roster", "denied");
                return new(ReviewResult: new(TimesheetPeriodApprovalCommandService.SafeAuthorization(decisionForEntry),
                    authorization, null, [], []));
            }

            bool affected = intent.Approval is not null || intent.Rejection!.RejectedEntries.Any(item => item.TimeEntryId == id);
            planned.TryGetValue(id, out object? transition);
            if (affected && (intent.Approval is not null ? transition is not TimeEntryApproved : transition is not TimeEntryRejected)
                || !affected && transition is not null)
            {
                return new();
            }

            reviewEffects.Add(new(id, owner.Events.LongLength, null, transition as TimeEntryApproved,
                transition as TimeEntryRejected, null));
        }

        return new(new(intent, journal.State.Boundary!, 3, decision, reviewEffects));
    }

    private async Task<Dictionary<TimeEntryId, PeriodEntryHistory?>> ReadRosterAsync(TenantReference tenant,
        IReadOnlyList<TimeEntryId> ids, CancellationToken token)
    {
        Dictionary<TimeEntryId, PeriodEntryHistory?> owners = [];
        foreach (TimeEntryId id in ids.Where(id => id is not null).Distinct())
        {
            owners[id] = TimesheetPeriodLineage.IsEntryOwner(id)
                ? await recovery.ReadEntryAsync(tenant, id, token).ConfigureAwait(false) : null;
        }

        return owners;
    }

    private static Dictionary<TimeEntryId, TimeEntryState?> States(Dictionary<TimeEntryId, PeriodEntryHistory?> owners)
        => owners.ToDictionary(item => item.Key, item => item.Value?.State);
}
