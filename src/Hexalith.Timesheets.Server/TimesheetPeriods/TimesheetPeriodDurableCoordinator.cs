using Hexalith.Timesheets.Contracts.Commands.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Events.Rejections;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.ActivityTypes;
using Hexalith.Timesheets.Server.ApprovalAuthority;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.TimeEntries;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Admits and resumes whole-period operations through the EventStore owners.</summary>
public sealed class TimesheetPeriodDurableCoordinator
{
    private readonly ITimesheetsAccessGuard _guard;
    private readonly TimesheetPeriodRecovery _recovery;
    private readonly TimesheetPeriodAdmissionPlanner _planner;
    private readonly MagicLinkDurableSubmissionService _transport;
    private readonly ILogger _logger;

    /// <summary>Creates a coordinator for an authorized host composition.</summary>
    internal TimesheetPeriodDurableCoordinator(ITimesheetsAccessGuard guard, TimesheetPeriodRecovery recovery,
        TimesheetPeriodAdmissionPlanner planner, MagicLinkDurableSubmissionService transport,
        ILogger<TimesheetPeriodDurableCoordinator>? logger = null)
        => (_guard, _recovery, _planner, _transport, _logger)
            = (guard, recovery, planner, transport, (ILogger?)logger ?? NullLogger.Instance);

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
        if (context.Tenant is not { } tenant)
        {
            return new(InitialDenial(TimesheetsDenialCategory.MissingTenant));
        }

        if (context.Actor is not { } actor)
        {
            return new(InitialDenial(TimesheetsDenialCategory.UnknownUser));
        }

        context = new(tenant, actor, context.CorrelationId);
        var authorization = await _guard.AuthorizeAsync(new(context, TimesheetsOperation.Command)
        {
            Contributor = contributor
        }, token).ConfigureAwait(false);
        if (!authorization.IsAuthorized)
        {
            return new(TimesheetPeriodApprovalCommandService.SafeAuthorization(authorization));
        }

        if (submit is not null && (id is null || contributor is null))
        {
            List<TimesheetsFieldError> errors = [];
            if (id is null)
            {
                errors.Add(new("timesheetPeriodId", "required", "Timesheet Period ID is required."));
            }

            if (contributor is null)
            {
                errors.Add(new("contributor", "required", "Contributor Party reference is required."));
            }

            return new(authorization, PeriodResult: TimesheetsDomainResult.Rejection([
                new(TimesheetsRejectionCode.ValidationFailed, "Timesheet Period submission failed validation.", errors)
            ]));
        }

        if (id is null)
        {
            return new(authorization);
        }

        TimesheetPeriodJournal journal;
        try
        {
            journal = await _recovery.ReadPeriodAsync(tenant, id, token).ConfigureAwait(false);
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            return new(authorization, PeriodReadFailure("initial-read", exception));
        }

        ApprovalAuthorityResolutionResult? liveAuthority = null;
        try
        {
            var operationContributor = contributor ?? journal.Contributor;
            if (!await CanDiscloseAsync(context, journal, token).ConfigureAwait(false) || operationContributor is null)
            {
                return new(authorization);
            }

            var intent = new AdmitTimesheetPeriodOperation(tenant, actor, operationContributor, submit, approve, reject).Canonicalize();
            if (submit is null)
            {
                liveAuthority = await _planner.AuthorizeReviewAsync(context, operationContributor, reject is not null, token)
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
                    TimesheetPeriodLineage.Step(tenant, id, intent.DecisionId, "admit"), tenant, "admit", token).ConfigureAwait(false);
                try
                {
                    journal = await _recovery.ReadPeriodAsync(tenant, id, token).ConfigureAwait(false);
                }
                catch (Exception exception) when (!token.IsCancellationRequested)
                {
                    return new(authorization, PeriodReadFailure("admission-read", exception));
                }

                if (!await CanDiscloseAsync(context, journal, token).ConfigureAwait(false))
                {
                    return new(authorization);
                }

                admitted = submit is null ? journal.Review : journal.Submission;
                if (admitted is null)
                {
                    return new(authorization, TimesheetPeriodOperationStatus.Unavailable, liveAuthority);
                }
            }

            if (!MatchesAdmittedIntent(intent, admitted))
            {
                PeriodRecoveryDiagnostics.Observe(_logger, "admission-match", "conflict");
                return new(authorization, TimesheetPeriodOperationStatus.Conflict, liveAuthority);
            }

            var originalAuthority = admitted.PeriodDecision.Approved?.AuthoritySource ?? admitted.PeriodDecision.Rejected?.AuthoritySource;
            if (originalAuthority is not null)
            {
                liveAuthority = ApprovalAuthorityResolutionResult.Allowed(originalAuthority);
            }

            PeriodOperationReconciliation? verified = null;
            if (admitted.Intent.DecisionId is not null && journal.Submission is { } submissionAdmission)
            {
                var prior = await _recovery.ReconcileAsync(context, submissionAdmission, journal.SubmissionWritten,
                    TimesheetsOperation.Command, token).ConfigureAwait(false);
                if (prior.Status != TimesheetPeriodOperationStatus.Completed)
                {
                    // A missing prerequisite blocks new effects, but cannot erase
                    // independently authorized sibling effects that have already committed.
                    var reviewProof = await _recovery.ReconcileAsync(context, admitted, journal.ReviewWritten,
                        TimesheetsOperation.Command, token).ConfigureAwait(false);
                    var scopedEntries = prior.VerifiedEntries.Select(item => item.TimeEntryId).ToHashSet();
                    verified = reviewProof with
                    {
                        Status = reviewProof.Status == TimesheetPeriodOperationStatus.Conflict ? reviewProof.Status : prior.Status,
                        VerifiedEntries = reviewProof.VerifiedEntries.Where(item => scopedEntries.Contains(item.TimeEntryId)).ToArray()
                    };
                }
            }

            verified ??= await ResumeAsync(context, journal, admitted, token).ConfigureAwait(false);
            if (verified is null)
            {
                return new(authorization);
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
            PeriodRecoveryDiagnostics.Observe(_logger, "orchestration",
                PeriodRecoveryDiagnostics.IsMalformedReplay(exception) ? "malformed" : "unavailable");
            return new(authorization, TimesheetPeriodOperationStatus.Unavailable, liveAuthority);
        }
    }

    private TimesheetsAuthorizationDecision InitialDenial(TimesheetsDenialCategory category)
    {
        PeriodRecoveryDiagnostics.Observe(_logger, "context", category.ToString());
        return TimesheetPeriodApprovalCommandService.SafeAuthorization(
            TimesheetsAuthorizationDecision.Denied(category, "Access denied for this action."));
    }

    private async ValueTask<bool> CanDiscloseAsync(TimesheetsRequestContext context,
        TimesheetPeriodJournal journal, CancellationToken token)
    {
        if (journal.Contributor is not { } persisted
            || (await _guard.AuthorizeAsync(new(context, TimesheetsOperation.Command) { Contributor = persisted }, token)
                .ConfigureAwait(false)).IsAuthorized)
        {
            return true;
        }

        PeriodRecoveryDiagnostics.Observe(_logger, "period-scope", "opaque");
        return false;
    }

    private TimesheetPeriodOperationStatus PeriodReadFailure(string stage, Exception exception)
    {
        bool malformed = PeriodRecoveryDiagnostics.IsMalformedReplay(exception);
        PeriodRecoveryDiagnostics.Observe(_logger, stage, malformed ? "malformed" : "unavailable");
        return malformed ? TimesheetPeriodOperationStatus.NotAdmitted : TimesheetPeriodOperationStatus.Unavailable;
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

    // Null represents an opaque refusal, so callers must not disclose admitted evidence.
    private async Task<PeriodOperationReconciliation?> ResumeAsync(TimesheetsRequestContext context,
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
                intent.Tenant, "grouped-effect", token).ConfigureAwait(false);
            try
            {
                journal = await _recovery.ReadPeriodAsync(intent.Tenant, intent.PeriodId, token).ConfigureAwait(false);
                var refreshed = intent.DecisionId is null ? journal.Submission : journal.Review;
                if (!await CanDiscloseAsync(context, journal, token).ConfigureAwait(false))
                {
                    return null;
                }

                if (refreshed is null || !TimesheetPeriodLineage.Same(admission, refreshed))
                {
                    PeriodRecoveryDiagnostics.Observe(_logger, "grouped-read", "incompatible");
                    return null;
                }

                written = intent.DecisionId is null ? journal.SubmissionWritten : journal.ReviewWritten;
            }
            catch (Exception exception) when (!token.IsCancellationRequested)
            {
                if (PeriodReadFailure("grouped-read", exception) == TimesheetPeriodOperationStatus.NotAdmitted)
                {
                    return null;
                }

                var refreshed = await _recovery.ReconcileAsync(context, admission, false, TimesheetsOperation.Command, token)
                    .ConfigureAwait(false);
                return refreshed.Status == TimesheetPeriodOperationStatus.Conflict
                    ? refreshed : refreshed with { Status = TimesheetPeriodOperationStatus.Unavailable };
            }

            proof = await _recovery.ReconcileAsync(context, admission, written, TimesheetsOperation.Command, token).ConfigureAwait(false);
            if (!written)
            {
                return proof;
            }
        }

        if (proof.Status != TimesheetPeriodOperationStatus.Pending)
        {
            return proof;
        }

        foreach (TimeEntryId entry in proof.MissingEffects)
        {
            var effect = admission.Entries.Single(item => item.EntryId == entry);
            try
            {
                var entryHistory = await _recovery.ReadEntryAsync(intent.Tenant, entry, token).ConfigureAwait(false);
                var matched = TimesheetPeriodRecovery.MatchEntry(admission, effect, entryHistory, out var cut);
                if (matched == TimesheetPeriodOperationStatus.Pending && cut is not null
                    && (await _recovery.AuthorizeEntryAsync(context, intent.Contributor, cut, TimesheetsOperation.Command, token)
                        .ConfigureAwait(false)).IsAuthorized)
                {
                    var step = new CommitTimesheetPeriodEffect(intent.Tenant, intent.Actor, intent.Contributor,
                        intent.PeriodId, intent.DecisionId, entry, effect.ExpectedSequence);
                    await DispatchAsync(step, entry.Value,
                        TimesheetPeriodLineage.Step(intent.Tenant, intent.PeriodId, intent.DecisionId, "entry", entry),
                        intent.Tenant, "entry-effect", token).ConfigureAwait(false);
                    entryHistory = await _recovery.ReadEntryAsync(intent.Tenant, entry, token).ConfigureAwait(false);
                    matched = TimesheetPeriodRecovery.MatchEntry(admission, effect, entryHistory, out _);
                }

                if (matched != TimesheetPeriodOperationStatus.Completed)
                {
                    break;
                }
            }
            catch (Exception exception) when (!token.IsCancellationRequested)
            {
                PeriodRecoveryDiagnostics.Observe(_logger, "entry-read", PeriodRecoveryDiagnostics.IsMalformedReplay(exception)
                    ? "malformed" : "unavailable");
                break;
            }
        }

        return await _recovery.ReconcileAsync(context, admission, written, TimesheetsOperation.Command, token).ConfigureAwait(false);
    }

    private async Task DispatchAsync(object command, string owner, string correlation, TenantReference tenant,
        string stage, CancellationToken token)
    {
        try
        {
            await _transport.DispatchScopedStepAsync(correlation, tenant.TenantId, owner, command, token).ConfigureAwait(false);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // The caller always reads the owner next, irrespective of transport status or a lost acknowledgement.
            PeriodRecoveryDiagnostics.Observe(_logger, stage, "transport-unconfirmed");
        }
    }
}
