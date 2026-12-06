using System.Text.Json;

using Hexalith.Timesheets.Contracts.Commands.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.ActivityTypes;
using Hexalith.Timesheets.Server.ApprovalAuthority;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.TimeEntries;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Admits and resumes whole-period operations through the EventStore owners.</summary>
public sealed class TimesheetPeriodDurableCoordinator
{
    private readonly ITimesheetsAccessGuard _guard;
    private readonly TimesheetPeriodRecovery _recovery;
    private readonly TimesheetPeriodAdmissionPlanner _planner;
    private readonly MagicLinkDurableSubmissionService _transport;

    /// <summary>Creates a coordinator for an authorized host composition.</summary>
    internal TimesheetPeriodDurableCoordinator(ITimesheetsAccessGuard guard, TimesheetPeriodRecovery recovery,
        TimesheetPeriodAdmissionPlanner planner, MagicLinkDurableSubmissionService transport)
        => (_guard, _recovery, _planner, _transport) = (guard, recovery, planner, transport);

    /// <summary>Submits the period and resumes any matching outstanding entry transitions.</summary>
    public async Task<TimesheetPeriodSubmissionCommandResult> SubmitAsync(TimesheetsRequestContext context,
        SubmitTimesheetPeriod command, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command);
        var outcome = await ExecuteAsync(context, command.TimesheetPeriodId, command.Contributor,
            command, null, null, token).ConfigureAwait(false);
        if (outcome.Plan?.SubmissionResult is { } planningResult)
        {
            return planningResult with { EntryResults = [] };
        }

        return new(outcome.Authorization, outcome.PeriodResult,
            outcome.VerifiedEffects.Select(effect => new TimeEntrySubmissionEntryResult(effect.EntryId, outcome.Authorization,
                TimesheetsDomainResult.Success([effect.Event!]), true)).ToArray(), [])
        {
            RecoveryStatus = outcome.Status,
            ValidTimeEntryIds = outcome.Status == TimesheetPeriodOperationStatus.Completed ? command.TimeEntryIds : []
        };
    }

    /// <summary>Approves the submitted period and resumes any matching outstanding entry transitions.</summary>
    public Task<TimesheetPeriodApprovalCommandResult> ApproveAsync(TimesheetsRequestContext context,
        ApproveTimesheetPeriod command, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command);
        return ReviewAsync(context, command.TimesheetPeriodId, command, null, token);
    }

    /// <summary>Rejects selected entries and resumes any matching outstanding entry transitions.</summary>
    public Task<TimesheetPeriodApprovalCommandResult> RejectAsync(TimesheetsRequestContext context,
        RejectTimesheetPeriod command, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command);
        return ReviewAsync(context, command.TimesheetPeriodId, null, command, token);
    }

    private async Task<TimesheetPeriodApprovalCommandResult> ReviewAsync(TimesheetsRequestContext context,
        TimesheetPeriodId id, ApproveTimesheetPeriod? approve, RejectTimesheetPeriod? reject, CancellationToken token)
    {
        var outcome = await ExecuteAsync(context, id, null, null, approve, reject, token).ConfigureAwait(false);
        if (outcome.Plan?.ReviewResult is { } planningResult)
        {
            return planningResult with { EntryResults = [] };
        }

        return new(outcome.Authorization, outcome.Authority, outcome.PeriodResult,
            outcome.VerifiedEffects.Select(effect => new TimeEntryApprovalCommandResult(effect.EntryId, outcome.Authorization,
                outcome.Authority, TimesheetsDomainResult.Success([effect.Event!]), true)).ToArray(), [])
        {
            RecoveryStatus = outcome.Status
        };
    }

    private async Task<PeriodCommandRecoveryOutcome> ExecuteAsync(TimesheetsRequestContext context, TimesheetPeriodId id,
        PartyReference? contributor, SubmitTimesheetPeriod? submit, ApproveTimesheetPeriod? approve,
        RejectTimesheetPeriod? reject, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Tenant is not { } tenant || context.Actor is not { } actor)
        {
            return new(TimesheetsAuthorizationDecision.Denied("Access denied for this action."));
        }

        var authorization = await _guard.AuthorizeAsync(new(context, TimesheetsOperation.Command)
        {
            Contributor = contributor
        }, token).ConfigureAwait(false);
        if (!authorization.IsAuthorized || id is null)
        {
            return new(authorization.IsAuthorized
                ? authorization : TimesheetPeriodApprovalCommandService.SafeAuthorization(authorization));
        }

        TimesheetPeriodJournal journal;
        try
        {
            journal = await _recovery.ReadPeriodAsync(tenant, id, token).ConfigureAwait(false);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // An unreadable owner cannot establish who may know it exists.
            return new(authorization);
        }

        try
        {
            contributor ??= journal.Contributor;
            if (contributor is null)
            {
                return new(authorization);
            }

            authorization = await _guard.AuthorizeAsync(new(context, TimesheetsOperation.Command)
            {
                Contributor = journal.Contributor ?? contributor
            }, token).ConfigureAwait(false);
            if (!authorization.IsAuthorized)
            {
                return new(TimesheetPeriodApprovalCommandService.SafeAuthorization(authorization));
            }

            var intent = new AdmitTimesheetPeriodOperation(tenant, actor, contributor, submit, approve, reject).Canonicalize();
            ApprovalAuthorityResolutionResult? liveAuthority = null;
            if (submit is null)
            {
                liveAuthority = await _planner.AuthorizeReviewAsync(context, contributor, reject is not null, token)
                    .ConfigureAwait(false);
                if (!liveAuthority.IsAllowed || intent.DecisionId is null)
                {
                    return new(authorization, Authority: liveAuthority.IsAllowed
                        ? liveAuthority : TimesheetPeriodApprovalCommandService.SafeAuthority(liveAuthority));
                }
            }

            var admitted = submit is null ? journal.Review : journal.Submission;
            if (admitted is null)
            {
                if (submit is null && journal.Submission is not null && !journal.SubmissionWritten)
                {
                    var submission = await _recovery.ReconcileAsync(context, journal.Submission, false,
                        TimesheetsOperation.Command, token).ConfigureAwait(false);
                    return new(authorization, submission.Status, liveAuthority);
                }

                var plan = await _planner.PlanAsync(context, intent, journal, token).ConfigureAwait(false);
                if (plan.Admission is null)
                {
                    return new(authorization, Authority: liveAuthority, Plan: plan);
                }

                await DispatchAsync(intent, TimesheetPeriodLineage.Owner(id),
                    TimesheetPeriodLineage.Step(tenant, id, intent.DecisionId, "admit"), tenant, token).ConfigureAwait(false);
                journal = await _recovery.ReadPeriodAsync(tenant, id, token).ConfigureAwait(false);
                admitted = submit is null ? journal.Review : journal.Submission;
                if (admitted is null)
                {
                    return new(authorization, TimesheetPeriodOperationStatus.Unavailable, liveAuthority);
                }
            }

            if (!MatchesAdmittedIntent(intent, admitted))
            {
                return new(authorization, TimesheetPeriodOperationStatus.Conflict, liveAuthority);
            }

            if (admitted.Intent.DecisionId is not null && journal.Submission is { } submissionAdmission)
            {
                var prior = await _recovery.ReconcileAsync(context, submissionAdmission, journal.SubmissionWritten,
                    TimesheetsOperation.Command, token).ConfigureAwait(false);
                if (prior.Status != TimesheetPeriodOperationStatus.Completed)
                {
                    return new(authorization, prior.Status, liveAuthority);
                }
            }

            var verified = await ResumeAsync(context, journal, admitted, token).ConfigureAwait(false);
            var originalAuthority = admitted.PeriodDecision.Approved?.AuthoritySource ?? admitted.PeriodDecision.Rejected?.AuthoritySource;
            if (originalAuthority is not null)
            {
                liveAuthority = ApprovalAuthorityResolutionResult.Allowed(originalAuthority);
            }

            var verifiedIds = verified.VerifiedEntries.Select(item => item.TimeEntryId).ToHashSet();
            PeriodEntryEffect[] effects = admitted.Entries.Where(item => item.Event is not null
                && verifiedIds.Contains(item.EntryId) && !verified.MissingEffects.Contains(item.EntryId)).ToArray();
            return new(authorization, verified.Status, liveAuthority,
                verified.Status == TimesheetPeriodOperationStatus.Completed
                    ? TimesheetsDomainResult.Success([admitted.PeriodDecision.Event]) : null,
                effects);
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            return new(authorization, exception is JsonException or InvalidOperationException
                ? TimesheetPeriodOperationStatus.Conflict : TimesheetPeriodOperationStatus.Unavailable);
        }
    }

    private static bool MatchesAdmittedIntent(AdmitTimesheetPeriodOperation requested, TimesheetPeriodOperationAdmitted admitted)
    {
        if (requested.Submission is { Period: { } period } submission
            && admitted.Intent.Submission is { Period: { } originalPeriod })
        {
            if (period.PeriodKind != originalPeriod.PeriodKind || period.PeriodKind != admitted.Boundary.PeriodKind
                || period.LocalAnchorDate < admitted.Boundary.LocalStartDate || period.LocalAnchorDate > admitted.Boundary.LocalEndDate)
            {
                return false;
            }

            // The original tenant-local boundary is authoritative even if the tenant's rules changed.
            requested = requested with { Submission = submission with { Period = originalPeriod } };
        }

        return TimesheetPeriodLineage.Same(requested, admitted.Intent);
    }

    private async Task<PeriodOperationReconciliation> ResumeAsync(TimesheetsRequestContext context,
        TimesheetPeriodJournal journal, TimesheetPeriodOperationAdmitted admission, CancellationToken token)
    {
        var intent = admission.Intent;
        bool written = intent.DecisionId is null ? journal.SubmissionWritten : journal.ReviewWritten;
        var proof = await _recovery.ReconcileAsync(context, admission, written, TimesheetsOperation.Command, token).ConfigureAwait(false);
        if (proof.Status != TimesheetPeriodOperationStatus.Pending)
        {
            return proof;
        }

        string owner = TimesheetPeriodLineage.Owner(intent.PeriodId);
        if (!written)
        {
            var grouped = new CommitTimesheetPeriodEffect(intent.Tenant, intent.Actor, intent.Contributor,
                intent.PeriodId, intent.DecisionId, null, admission.ExpectedPeriodSequence);
            await DispatchAsync(grouped, owner, TimesheetPeriodLineage.Step(intent.Tenant, intent.PeriodId, intent.DecisionId, "period"),
                intent.Tenant, token).ConfigureAwait(false);
            journal = await _recovery.ReadPeriodAsync(intent.Tenant, intent.PeriodId, token).ConfigureAwait(false);
            written = intent.DecisionId is null ? journal.SubmissionWritten : journal.ReviewWritten;
            if (!written)
            {
                return proof;
            }
        }

        foreach (TimeEntryId entry in proof.MissingEffects)
        {
            var effect = admission.Entries.Single(item => item.EntryId == entry);
            var entryHistory = await _recovery.ReadEntryAsync(intent.Tenant, entry, token).ConfigureAwait(false);
            var matched = TimesheetPeriodRecovery.MatchEntry(admission, effect, entryHistory, out _);
            if (matched == TimesheetPeriodOperationStatus.Pending)
            {
                var step = new CommitTimesheetPeriodEffect(intent.Tenant, intent.Actor, intent.Contributor,
                    intent.PeriodId, intent.DecisionId, entry, effect.ExpectedSequence);
                await DispatchAsync(step, entry.Value,
                    TimesheetPeriodLineage.Step(intent.Tenant, intent.PeriodId, intent.DecisionId, "entry", entry),
                    intent.Tenant, token).ConfigureAwait(false);
                entryHistory = await _recovery.ReadEntryAsync(intent.Tenant, entry, token).ConfigureAwait(false);
                matched = TimesheetPeriodRecovery.MatchEntry(admission, effect, entryHistory, out _);
            }

            if (matched != TimesheetPeriodOperationStatus.Completed)
            {
                break;
            }
        }

        return await _recovery.ReconcileAsync(context, admission, written, TimesheetsOperation.Command, token).ConfigureAwait(false);
    }

    private async Task DispatchAsync(object command, string owner, string correlation, TenantReference tenant, CancellationToken token)
    {
        try
        {
            await _transport.DispatchScopedStepAsync(correlation, tenant.TenantId, owner, command, token).ConfigureAwait(false);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // The caller always reads the owner next, irrespective of transport status or a lost acknowledgement.
        }
    }
}
