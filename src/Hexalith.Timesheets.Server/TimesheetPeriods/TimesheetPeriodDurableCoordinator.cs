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
        TimesheetPeriodId? id, ApproveTimesheetPeriod? approve, RejectTimesheetPeriod? reject, CancellationToken token)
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

    private async Task<PeriodCommandRecoveryOutcome> ExecuteAsync(TimesheetsRequestContext context, TimesheetPeriodId? id,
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

        if (submit is null && TimesheetPeriodApprovalCommandService.RejectInvalidInput(authorization, null, id,
            approve?.TimesheetPeriodApprovalDecisionId ?? reject?.TimesheetPeriodApprovalDecisionId, reject) is { } invalid)
        {
            return new(authorization, Plan: new(ReviewResult: invalid));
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

        var operationContributor = contributor ?? journal.Contributor;
        ApprovalAuthorityResolutionResult? liveAuthority = null;
        try
        {
            if (operationContributor is null || !await CanDiscloseAsync(context, journal, token).ConfigureAwait(false))
            {
                return new(authorization);
            }

            if (submit is null)
            {
                liveAuthority = await _planner.AuthorizeReviewAsync(context, operationContributor, reject is not null, token)
                    .ConfigureAwait(false);
                if (!liveAuthority.IsAllowed)
                {
                    return new(authorization, Authority: TimesheetPeriodApprovalCommandService.SafeAuthority(liveAuthority));
                }
            }

            var intent = new AdmitTimesheetPeriodOperation(tenant, actor, operationContributor, submit, approve, reject).Canonicalize();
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
                    var observed = await PollReadbackAsync(async readToken =>
                    {
                        var owner = await _recovery.ReadPeriodAsync(tenant, id, readToken).ConfigureAwait(false);
                        return (Journal: owner, Authorized: await CanDiscloseAsync(context, owner, readToken, operationContributor)
                            .ConfigureAwait(false));
                    }, read => read.Authorized && (submit is null ? read.Journal.Review : read.Journal.Submission) is null,
                        token).ConfigureAwait(false);
                    if (!observed.Authorized)
                    {
                        return new(authorization);
                    }

                    journal = observed.Journal;
                }
                catch (Exception exception) when (!token.IsCancellationRequested)
                {
                    var status = PeriodReadFailure("admission-read", exception);
                    return status == TimesheetPeriodOperationStatus.Unavailable
                        && await CanDiscloseContributorAsync(context, operationContributor, token).ConfigureAwait(false)
                        ? new(authorization, status, liveAuthority) : new(authorization);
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

            var verified = await ResumeAsync(context, journal, admitted, token).ConfigureAwait(false);
            if (verified is null || !await CanDiscloseContributorAsync(context, operationContributor, token).ConfigureAwait(false))
            {
                return new(authorization);
            }

            var verifiedIds = verified.VerifiedEntries.Select(item => item.TimeEntryId).ToHashSet();
            PeriodEntryEffect[] effects = admitted.Entries.Where(item => item.Event is not null
                && (verifiedIds.Contains(item.EntryId) && !verified.MissingEffects.Contains(item.EntryId)
                    || verified.RetainedEffectIds.Contains(item.EntryId))).ToArray();
            return new(authorization, verified.Status, liveAuthority,
                verified.Status == TimesheetPeriodOperationStatus.Completed
                    ? TimesheetsDomainResult.Success([admitted.PeriodDecision.Event]) : null,
                effects);
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            PeriodRecoveryDiagnostics.Observe(_logger, "orchestration",
                PeriodRecoveryDiagnostics.IsMalformedReplay(exception) ? "malformed" : "unavailable");
            return operationContributor is not null
                && await CanDiscloseContributorAsync(context, operationContributor, token).ConfigureAwait(false)
                ? new(authorization, TimesheetPeriodOperationStatus.Unavailable, liveAuthority) : new(authorization);
        }
    }

    private TimesheetsAuthorizationDecision InitialDenial(TimesheetsDenialCategory category)
    {
        PeriodRecoveryDiagnostics.Observe(_logger, "context", category.ToString());
        return TimesheetPeriodApprovalCommandService.SafeAuthorization(
            TimesheetsAuthorizationDecision.Denied(category, "Access denied for this action."));
    }

    private ValueTask<bool> CanDiscloseAsync(TimesheetsRequestContext context,
        TimesheetPeriodJournal journal, CancellationToken token, PartyReference? previouslyKnownContributor = null)
        => (journal.Contributor ?? previouslyKnownContributor) is { } contributor
            ? CanDiscloseContributorAsync(context, contributor, token) : ValueTask.FromResult(true);

    private async ValueTask<bool> CanDiscloseContributorAsync(TimesheetsRequestContext context,
        PartyReference contributor, CancellationToken token)
    {
        try
        {
            if ((await _guard.AuthorizeAsync(new(context, TimesheetsOperation.Command) { Contributor = contributor }, token)
                .ConfigureAwait(false)).IsAuthorized)
            {
                return true;
            }
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            PeriodRecoveryDiagnostics.Observe(_logger, "period-scope", "unavailable");
            return false;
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

    private async Task<(PeriodOperationReconciliation Proof, bool PrerequisiteComplete)> ReconcileOperationAsync(
        TimesheetsRequestContext context, TimesheetPeriodJournal journal, TimesheetPeriodOperationAdmitted admission,
        bool written, Func<TimeEntryId, Task<PeriodEntryHistory>> observe, CancellationToken token,
        Func<PeriodEntryEffect, PeriodEntryHistory, Task<bool>>? isReadbackLag = null)
    {
        PeriodOperationReconciliation? prior = admission.Intent.DecisionId is not null && journal.Submission is { } submission
            ? await _recovery.ReconcileAsync(context, submission, journal.SubmissionWritten,
                TimesheetsOperation.Command, token, observe, isReadbackLag).ConfigureAwait(false)
            : null;
        var proof = await _recovery.ReconcileAsync(context, admission, written, TimesheetsOperation.Command, token, observe, isReadbackLag)
            .ConfigureAwait(false);
        if (prior is null || prior.Status == TimesheetPeriodOperationStatus.Completed)
        {
            return (proof, true);
        }

        // A missing prerequisite blocks new effects, but cannot erase
        // independently authorized sibling effects that have already committed.
        var scopedEntries = prior.VerifiedEntries.Select(item => item.TimeEntryId).ToHashSet();
        var status = TimesheetPeriodRecovery.RequireSubmission(prior.Status, proof.Status);
        return (proof with
        {
            Status = status,
            HasOnlyTransientUnavailability = status == TimesheetPeriodOperationStatus.Unavailable
                && (prior.Status != TimesheetPeriodOperationStatus.Unavailable
                || prior.HasOnlyTransientUnavailability) && (proof.Status != TimesheetPeriodOperationStatus.Unavailable
                || proof.HasOnlyTransientUnavailability),
            VerifiedEntries = proof.VerifiedEntries.Where(item => scopedEntries.Contains(item.TimeEntryId)).ToArray()
        }, false);
    }

    // Null represents an opaque refusal, so callers must not disclose admitted evidence.
    private async Task<PeriodOperationReconciliation?> ResumeAsync(TimesheetsRequestContext context,
        TimesheetPeriodJournal journal, TimesheetPeriodOperationAdmitted admission, CancellationToken token)
    {
        var intent = admission.Intent;
        bool written = intent.DecisionId is null ? journal.SubmissionWritten : journal.ReviewWritten;
        var observe = _recovery.ObserveEntries(intent.Tenant, token);
        var (proof, prerequisiteComplete) = await ReconcileOperationAsync(context, journal, admission, written, observe, token)
            .ConfigureAwait(false);
        if (!prerequisiteComplete || proof.Status != TimesheetPeriodOperationStatus.Pending)
        {
            return proof;
        }

        if (!written)
        {
            var grouped = new CommitTimesheetPeriodEffect(intent.Tenant, intent.Actor, intent.Contributor,
                intent.PeriodId, intent.DecisionId, null, admission.ExpectedPeriodSequence);
            await DispatchAsync(grouped, TimesheetPeriodLineage.Owner(intent.PeriodId),
                TimesheetPeriodLineage.Step(intent.Tenant, intent.PeriodId, intent.DecisionId, "period"),
                intent.Tenant, "grouped-effect", token).ConfigureAwait(false);
            try
            {
                var readback = await PollReadbackAsync(async readToken =>
                {
                    var refreshedJournal = await _recovery.ReadPeriodAsync(intent.Tenant, intent.PeriodId, readToken).ConfigureAwait(false);
                    if (!await CanDiscloseAsync(context, refreshedJournal, readToken, intent.Contributor).ConfigureAwait(false))
                    {
                        return (Proof: (PeriodOperationReconciliation?)null, PrerequisiteComplete: false, Retry: false);
                    }

                    var refreshed = intent.DecisionId is null ? refreshedJournal.Submission : refreshedJournal.Review;
                    if (refreshed is not null && !TimesheetPeriodLineage.Same(admission, refreshed))
                    {
                        PeriodRecoveryDiagnostics.Observe(_logger, "grouped-read", "incompatible");
                        return (Proof: (PeriodOperationReconciliation?)null, PrerequisiteComplete: false, Retry: false);
                    }

                    bool receipt = intent.DecisionId is null ? refreshedJournal.SubmissionWritten : refreshedJournal.ReviewWritten;
                    var checks = await ReconcileOperationAsync(context, refreshed is null ? journal : refreshedJournal,
                        admission, receipt, _recovery.ObserveEntries(intent.Tenant, readToken), readToken,
                        async (effect, shortOwner) => await IsAuthorizedReadbackLagAsync(shortOwner,
                            await observe(effect.EntryId).ConfigureAwait(false), readToken).ConfigureAwait(false)).ConfigureAwait(false);
                    bool retry = checks.Proof.Status == TimesheetPeriodOperationStatus.Unavailable
                        ? checks.Proof.HasOnlyTransientUnavailability
                        : !receipt && checks.PrerequisiteComplete && checks.Proof.Status == TimesheetPeriodOperationStatus.Pending;
                    return (Proof: (PeriodOperationReconciliation?)checks.Proof, checks.PrerequisiteComplete, Retry: retry);
                }, sample => sample.Retry, token).ConfigureAwait(false);
                if (readback.Proof is null)
                {
                    return null;
                }

                proof = readback.Proof;
                written = proof.PeriodWritten;
                if (!written || !readback.PrerequisiteComplete || proof.Status != TimesheetPeriodOperationStatus.Pending)
                {
                    return proof;
                }
            }
            catch (Exception exception) when (!token.IsCancellationRequested)
            {
                if (PeriodReadFailure("grouped-read", exception) == TimesheetPeriodOperationStatus.NotAdmitted
                    || !await CanDiscloseContributorAsync(context, intent.Contributor, token).ConfigureAwait(false))
                {
                    return null;
                }

                var refreshed = await ReconcileOperationAsync(context, journal, admission, false,
                    _recovery.ObserveEntries(intent.Tenant, token), token).ConfigureAwait(false);
                return refreshed.Proof.Status == TimesheetPeriodOperationStatus.Conflict ? refreshed.Proof
                    : refreshed.Proof with { Status = TimesheetPeriodOperationStatus.Unavailable };
            }

            // The readback phase after the dispatch owns a separate observation.
            // Entry commit checks take a fresh cut before they dispatch their own write.
            observe = _recovery.ObserveEntries(intent.Tenant, token);
        }

        TimeEntryId? lastId = null;
        Task<PeriodEntryHistory>? lastObservation = null;
        Dictionary<TimeEntryId, PeriodEntryHistory> postWrite = [];
        foreach (TimeEntryId entry in proof.MissingEffects)
        {
            var effect = admission.Entries.Single(item => item.EntryId == entry);
            lastId = entry;
            try
            {
                var history = await observe(entry).ConfigureAwait(false);
                var matched = await CheckEntryAsync(admission, effect, history, token).ConfigureAwait(false);
                if (matched == TimesheetPeriodOperationStatus.Pending)
                {
                    var step = new CommitTimesheetPeriodEffect(intent.Tenant, intent.Actor, intent.Contributor,
                        intent.PeriodId, intent.DecisionId, entry, effect.ExpectedSequence);
                    await DispatchAsync(step, entry.Value,
                        TimesheetPeriodLineage.Step(intent.Tenant, intent.PeriodId, intent.DecisionId, "entry", entry),
                        intent.Tenant, "entry-effect", token).ConfigureAwait(false);
                    var sample = await PollReadbackAsync(async readToken =>
                    {
                        var owner = await _recovery.ReadEntryAsync(intent.Tenant, entry, readToken).ConfigureAwait(false);
                        if (!await CanDiscloseContributorAsync(context, intent.Contributor, readToken).ConfigureAwait(false))
                        {
                            return (Owner: (PeriodEntryHistory?)null, Status: TimesheetPeriodOperationStatus.Unavailable);
                        }

                        if (owner.Events.LongLength < effect.ExpectedSequence
                            && await IsAuthorizedReadbackLagAsync(owner, history, readToken).ConfigureAwait(false))
                        {
                            return (Owner: (PeriodEntryHistory?)owner, Status: TimesheetPeriodOperationStatus.Pending);
                        }

                        return (Owner: (PeriodEntryHistory?)owner,
                            Status: await CheckEntryAsync(admission, effect, owner, readToken).ConfigureAwait(false));
                    }, sample => sample.Status == TimesheetPeriodOperationStatus.Pending, token).ConfigureAwait(false);
                    if (sample.Owner is null)
                    {
                        return null;
                    }

                    history = sample.Owner;
                    matched = sample.Status;
                    if (matched == TimesheetPeriodOperationStatus.Completed)
                    {
                        postWrite[entry] = history;
                    }

                    observe = _recovery.ObserveEntries(intent.Tenant, token);
                }

                lastObservation = Task.FromResult(history);
                if (matched != TimesheetPeriodOperationStatus.Completed)
                {
                    break;
                }
            }
            catch (Exception exception) when (!token.IsCancellationRequested)
            {
                // Keep this failed observation for final reconciliation. The other
                // owners can still contribute independently authorized evidence.
                lastObservation = Task.FromException<PeriodEntryHistory>(exception);
                break;
            }
        }

        HashSet<TimeEntryId> lostToTransport = [];
        var final = await ReconcileOperationAsync(context, journal, admission, written, ObserveFinalAsync, token).ConfigureAwait(false);
        List<TimeEntryId> retained = [];
        foreach (var id in lostToTransport)
        {
            try
            {
                var known = postWrite[id];
                var effect = admission.Entries.Single(item => item.EntryId == id);
                if (await CheckEntryAsync(admission, effect, known, token).ConfigureAwait(false) == TimesheetPeriodOperationStatus.Completed
                    && (intent.DecisionId is null || journal.Submission is { } submission && journal.SubmissionWritten
                        && await CheckEntryAsync(submission, submission.Entries.Single(item => item.EntryId == id), known, token)
                            .ConfigureAwait(false) == TimesheetPeriodOperationStatus.Completed))
                {
                    retained.Add(id);
                }
            }
            catch (Exception exception) when (!token.IsCancellationRequested)
            {
                PeriodRecoveryDiagnostics.Observe(_logger, "entry-disclosure",
                    PeriodRecoveryDiagnostics.IsMalformedReplay(exception) ? "malformed" : "unavailable");
            }
        }

        return final.Proof with { RetainedEffectIds = retained };

        async Task<PeriodEntryHistory> ObserveFinalAsync(TimeEntryId entry)
        {
            try
            {
                return await (entry == lastId && lastObservation is not null ? lastObservation : observe(entry)).ConfigureAwait(false);
            }
            catch (Exception exception) when (postWrite.ContainsKey(entry) && IsTransientReadbackFailure(exception, token))
            {
                // This earlier receipt may still be safe partial evidence, but it does not
                // substitute for the failed final read or change the operation status.
                lostToTransport.Add(entry);
                throw;
            }
        }

        async Task<bool> IsAuthorizedReadbackLagAsync(PeriodEntryHistory shortOwner, PeriodEntryHistory known,
            CancellationToken readToken)
        {
            // The previous authorized cut can classify an unchanged prefix as lag,
            // but only a new observation can supply the missing evidence.
            if (shortOwner.Events.Length >= known.Events.Length || !shortOwner.Events.Zip(known.Events).All(pair =>
                    pair.First.Payload.AsSpan().SequenceEqual(pair.Second.Payload)
                    && (pair.First with { Payload = pair.Second.Payload }) == pair.Second))
            {
                return false;
            }

            var observedScope = shortOwner.State.IsRecorded ? shortOwner.State : known.State;
            return (await _recovery.AuthorizeEntryAsync(context, intent.Contributor, observedScope, TimesheetsOperation.Command, readToken)
                    .ConfigureAwait(false)).IsAuthorized
                && await _recovery.AuthorizeCurrentEntryAsync(context, observedScope, known.State, TimesheetsOperation.Command, readToken)
                    .ConfigureAwait(false);
        }

        async ValueTask<TimesheetPeriodOperationStatus> CheckEntryAsync(TimesheetPeriodOperationAdmitted operation,
            PeriodEntryEffect effect, PeriodEntryHistory owner, CancellationToken readToken)
        {
            var matched = TimesheetPeriodRecovery.MatchEntry(operation, effect, owner, out var cut);
            if (cut is null
                || !(await _recovery.AuthorizeEntryAsync(context, intent.Contributor, cut, TimesheetsOperation.Command, readToken)
                    .ConfigureAwait(false)).IsAuthorized
                || !await _recovery.AuthorizeCurrentEntryAsync(context, cut, owner.State, TimesheetsOperation.Command, readToken)
                    .ConfigureAwait(false))
            {
                return TimesheetPeriodOperationStatus.Unavailable;
            }

            return matched;
        }
    }

    private async Task<T> PollReadbackAsync<T>(Func<CancellationToken, Task<T>> read, Func<T, bool> retry, CancellationToken token)
    {
        var polling = _transport.PollingOptions;
        using CancellationTokenSource timeout = new(polling.Timeout, _transport.Clock);
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, token);
        T? latest = default;
        bool observed = false;
        try
        {
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                try
                {
                    latest = await read(deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    observed = true;
                    if (!retry(latest))
                    {
                        return latest;
                    }
                }
                catch (Exception exception) when (IsTransientReadbackFailure(exception, deadline.Token))
                {
                    PeriodRecoveryDiagnostics.Observe(_logger, "post-dispatch-readback", "transient");
                }

                await Task.Delay(polling.PollInterval, _transport.Clock, deadline.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
        {
            return observed ? latest! : throw new TimeoutException("The post-dispatch owner readback expired.");
        }
    }

    private static bool IsTransientReadbackFailure(Exception exception, CancellationToken token)
        => !PeriodRecoveryDiagnostics.IsMalformedReplay(exception)
            && MagicLinkDurableSubmissionService.IsRetryableGatewayFailure(exception, token, includeAllServerErrors: true);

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
