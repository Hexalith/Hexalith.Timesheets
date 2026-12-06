using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.TimeEntries;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Shares exact owner-history reconciliation between writers, summary readers, and review admission.</summary>
public sealed class TimesheetPeriodRecovery(
    MagicLinkDurableSubmissionService transport, ITimesheetsAccessGuard accessGuard,
    ILogger<TimesheetPeriodRecovery>? logger = null)
{
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <summary>Creates a recovery reader without a diagnostic logger.</summary>
    public TimesheetPeriodRecovery(MagicLinkDurableSubmissionService transport, ITimesheetsAccessGuard accessGuard)
        : this(transport, accessGuard, null)
    {
    }

    /// <summary>Reads the period journal. The caller must pass the tenant gate before calling.</summary>
    internal async Task<TimesheetPeriodJournal> ReadPeriodAsync(TenantReference tenant, TimesheetPeriodId id, CancellationToken token)
        => TimesheetPeriodJournal.Fold(await AuthoritativeStreamReplay.ReadAsync(tenant, TimesheetPeriodLineage.Owner(id),
            transport.ReadStoredEventsAsync, token, requireExactEvidence: true).ConfigureAwait(false), tenant, id);

    /// <summary>Reads an entry stream scoped to the authorized tenant.</summary>
    internal async Task<PeriodEntryHistory> ReadEntryAsync(TenantReference tenant, TimeEntryId id, CancellationToken token)
    {
        if (!TimesheetPeriodLineage.IsEntryOwner(id))
        {
            throw new InvalidOperationException("The Time Entry ID is not a valid owner address.");
        }

        StreamReadEvent[] events = await AuthoritativeStreamReplay.ReadAsync(tenant, id.Value,
            transport.ReadStoredEventsAsync, token, requireExactEvidence: true).ConfigureAwait(false);
        return FoldEntry(events, tenant, id);
    }

    /// <summary>Reads exact local evidence without calling back into the active entry actor.</summary>
    internal static PeriodEntryHistory FoldCurrentEntry(DomainServiceCurrentState? current, TenantReference tenant, TimeEntryId id)
        => FoldEntry(TimesheetPeriodActorCut.Read(current, tenant, id.Value), tenant, id);

    /// <summary>Shares the same successful or failed read between checks in one read-only phase.</summary>
    internal Func<TimeEntryId, Task<PeriodEntryHistory>> ObserveEntries(TenantReference tenant, CancellationToken token)
    {
        Dictionary<TimeEntryId, Task<PeriodEntryHistory>> observations = [];
        return id =>
        {
            if (!observations.TryGetValue(id, out var owner))
            {
                owner = ReadEntryAsync(tenant, id, token);
                observations.Add(id, owner);
            }

            return owner;
        };
    }

    private static PeriodEntryHistory FoldEntry(StreamReadEvent[] events, TenantReference tenant, TimeEntryId id)
    {
        var state = TimeEntryOwnerReplay.Fold(events, tenant, id, requireExactEvidence: true);
        if (state.HasAmbiguousMagicLinkTerminalHistory
            || state.IsRecorded && (!state.MatchesConfirmationTenant(tenant) || state.TimeEntryId != id))
        {
            throw new InvalidOperationException("Incompatible Time Entry owner history.");
        }

        return new(events, state);
    }

    /// <summary>Combines independent evidence without downgrading an authorized conflict or uncertainty.</summary>
    internal static TimesheetPeriodOperationStatus RequireSubmission(
        TimesheetPeriodOperationStatus submission, TimesheetPeriodOperationStatus review)
        => (submission, review) switch
        {
            (TimesheetPeriodOperationStatus.Conflict, _) or (_, TimesheetPeriodOperationStatus.Conflict)
                => TimesheetPeriodOperationStatus.Conflict,
            (TimesheetPeriodOperationStatus.Unavailable, _) or (_, TimesheetPeriodOperationStatus.Unavailable)
                => TimesheetPeriodOperationStatus.Unavailable,
            (TimesheetPeriodOperationStatus.Completed, _) => review,
            _ => submission
        };

    /// <summary>Rechecks contributor and target authorization for a reconstructed owner.</summary>
    internal ValueTask<TimesheetsAuthorizationDecision> AuthorizeEntryAsync(TimesheetsRequestContext context,
        PartyReference contributor, TimeEntryState state, TimesheetsOperation operation, CancellationToken token)
    {
        if (!state.IsRecorded || state.Contributor != contributor || string.IsNullOrWhiteSpace(state.Target?.TargetId))
        {
            return ValueTask.FromResult(TimesheetsAuthorizationDecision.Denied("Time Entry owner scope is unavailable."));
        }

        var request = new TimesheetsAuthorizationRequest(context, operation) { Contributor = contributor };
        return state.Target?.TargetKind switch
        {
            TimeEntryTargetKind.Project => accessGuard.AuthorizeAsync(request with
            {
                Project = new ProjectReference(state.Target.TargetId)
            }, token),
            TimeEntryTargetKind.Work => accessGuard.AuthorizeAsync(request with
            {
                Work = new WorkReference(state.Target.TargetId)
            }, token),
            _ => ValueTask.FromResult(TimesheetsAuthorizationDecision.Denied("Time Entry owner scope is unavailable."))
        };
    }

    /// <summary>Reads each owner, checks the admitted cut and effect lineage, and retains only verified entry evidence.</summary>
    internal async Task<PeriodOperationReconciliation> ReconcileAsync(TimesheetsRequestContext context,
        TimesheetPeriodOperationAdmitted admission, bool periodWritten, TimesheetsOperation operation, CancellationToken token,
        Func<TimeEntryId, Task<PeriodEntryHistory>>? observe = null,
        Func<PeriodEntryEffect, PeriodEntryHistory, Task<bool>>? isReadbackLag = null)
    {
        List<TimeEntryId> missing = [];
        List<TimesheetPeriodEntrySummary> entries = [];
        bool unavailable = false;
        bool onlyTransientUnavailability = true;
        bool conflict = false;
        foreach (PeriodEntryEffect effect in admission.Entries)
        {
            try
            {
                PeriodEntryHistory owner = await (observe?.Invoke(effect.EntryId)
                    ?? ReadEntryAsync(admission.Intent.Tenant, effect.EntryId, token)).ConfigureAwait(false);
                var result = MatchEntry(admission, effect, owner, out var cut);
                if (cut is null && owner.Events.LongLength < effect.ExpectedSequence && isReadbackLag is not null
                    && await isReadbackLag(effect, owner).ConfigureAwait(false))
                {
                    unavailable = true;
                    continue;
                }

                if (cut is null
                    || !(await AuthorizeEntryAsync(context, admission.Intent.Contributor, cut, operation, token)
                        .ConfigureAwait(false)).IsAuthorized)
                {
                    PeriodRecoveryDiagnostics.Observe(_logger, "entry-scope", "opaque");
                    unavailable = true;
                    onlyTransientUnavailability = false;
                    continue;
                }

                var current = owner.State;
                bool canDisclose = await AuthorizeCurrentEntryAsync(context, cut, current, operation, token).ConfigureAwait(false);
                if (!canDisclose && (operation != TimesheetsOperation.ProjectionRead
                    || result == TimesheetPeriodOperationStatus.Conflict))
                {
                    PeriodRecoveryDiagnostics.Observe(_logger, "current-entry-scope", "opaque");
                    unavailable = true;
                    onlyTransientUnavailability = false;
                    continue;
                }

                if (result == TimesheetPeriodOperationStatus.Conflict)
                {
                    PeriodRecoveryDiagnostics.Observe(_logger, "entry-match", "conflict");
                    conflict = true;
                    continue;
                }

                if (result == TimesheetPeriodOperationStatus.Pending)
                {
                    missing.Add(effect.EntryId);
                }

                if (canDisclose)
                {
                    entries.Add(new(effect.EntryId, current.ApprovalState, current.CorrectionState, current.LockState,
                        ProjectionFreshnessMetadata.Fresh with
                        {
                            Cursor = "entry:" + owner.Events.LongLength.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        }));
                }
                else
                {
                    PeriodRecoveryDiagnostics.Observe(_logger, "current-entry-scope", "opaque");
                }
            }
            catch (Exception exception) when (!token.IsCancellationRequested)
            {
                bool malformed = PeriodRecoveryDiagnostics.IsMalformedReplay(exception);
                PeriodRecoveryDiagnostics.Observe(_logger, "entry-replay", malformed ? "malformed" : "unavailable");
                unavailable = true;
                onlyTransientUnavailability &= !malformed
                    && MagicLinkDurableSubmissionService.IsRetryableGatewayFailure(exception, token, includeAllServerErrors: true);
            }
        }

        return new(conflict ? TimesheetPeriodOperationStatus.Conflict
            : unavailable ? TimesheetPeriodOperationStatus.Unavailable
            : !periodWritten || missing.Count > 0 ? TimesheetPeriodOperationStatus.Pending
            : TimesheetPeriodOperationStatus.Completed, periodWritten, missing, entries)
        {
            HasOnlyTransientUnavailability = unavailable && onlyTransientUnavailability && !conflict
        };
    }

    /// <summary>Rechecks a changed owner scope before disclosing evidence about it.</summary>
    internal async ValueTask<bool> AuthorizeCurrentEntryAsync(TimesheetsRequestContext context, TimeEntryState cut,
        TimeEntryState current, TimesheetsOperation operation, CancellationToken token)
        => current.Contributor == cut.Contributor && current.Target == cut.Target
            || current.Contributor is { } currentContributor
            && (await AuthorizeEntryAsync(context, currentContributor, current, operation, token).ConfigureAwait(false)).IsAuthorized;

    /// <summary>Proves an effect at its exact sequence or a pre-submitted member at the admitted history cut.</summary>
    internal static TimesheetPeriodOperationStatus MatchEntry(
        TimesheetPeriodOperationAdmitted admission, PeriodEntryEffect effect, PeriodEntryHistory owner, out TimeEntryState? cut)
    {
        cut = null;
        var intent = admission.Intent;
        StreamReadEvent[] history = owner.Events;
        if (effect.ExpectedSequence < 1 || effect.ExpectedSequence > history.LongLength || !owner.State.IsRecorded)
        {
            return TimesheetPeriodOperationStatus.Conflict;
        }

        cut = TimeEntryOwnerReplay.Fold(history[..(int)effect.ExpectedSequence], intent.Tenant,
            effect.EntryId, requireExactEvidence: true);
        if (!cut.IsRecorded || cut.Contributor != intent.Contributor || cut.HasAmbiguousMagicLinkTerminalHistory
            || !cut.MatchesConfirmationTenant(intent.Tenant))
        {
            return TimesheetPeriodOperationStatus.Conflict;
        }

        string step = TimesheetPeriodLineage.Step(intent.Tenant, intent.PeriodId, intent.DecisionId, "entry", effect.EntryId);
        if (effect.Event is null && history.Any(item => item.CorrelationId == step))
        {
            // Pre-submitted and unaffected members must never acquire a transition for this operation.
            return TimesheetPeriodOperationStatus.Conflict;
        }

        if (effect.PreSubmitted is { } preSubmitted)
        {
            if (intent.Submission is null || effect.Event is not null || cut.ApprovalState != TimeEntryApprovalState.Submitted
                || preSubmitted.Sequence < 1 || preSubmitted.Sequence > effect.ExpectedSequence)
            {
                return TimesheetPeriodOperationStatus.Conflict;
            }

            return PreSubmitted(intent.Tenant, effect.EntryId, history, (int)effect.ExpectedSequence) == preSubmitted
                ? TimesheetPeriodOperationStatus.Completed : TimesheetPeriodOperationStatus.Conflict;
        }

        if (effect.Event is not { } expected)
        {
            return intent.Rejection is { } rejection && !rejection.RejectedEntries.Any(item => item.TimeEntryId == effect.EntryId)
                ? TimesheetPeriodOperationStatus.Completed : TimesheetPeriodOperationStatus.Conflict;
        }

        if (history.LongLength == effect.ExpectedSequence)
        {
            return history.Any(item => item.CorrelationId == step)
                ? TimesheetPeriodOperationStatus.Conflict : TimesheetPeriodOperationStatus.Pending;
        }

        StreamReadEvent committed = history[effect.ExpectedSequence];
        object? actual = TimeEntryOwnerReplay.ReadOwnerEvent(committed, intent.Tenant, effect.EntryId, true);
        return Equals(actual, expected) && TimesheetPeriodLineage.IsStep(committed, step, intent.Actor)
            && history.Count(item => item.CorrelationId == step) == 1
            ? TimesheetPeriodOperationStatus.Completed : TimesheetPeriodOperationStatus.Conflict;
    }

    /// <summary>Gets the last submission transition which established the current admitted entry state.</summary>
    internal static PeriodEntrySubmissionEvidence? PreSubmitted(TenantReference tenant, TimeEntryId id, PeriodEntryHistory owner)
        => PreSubmitted(tenant, id, owner.Events, owner.Events.Length);

    private static PeriodEntrySubmissionEvidence? PreSubmitted(TenantReference tenant, TimeEntryId id,
        StreamReadEvent[] history, int cutSequence)
    {
        for (int i = cutSequence - 1; i >= 0; i--)
        {
            var item = history[i];
            if (TimeEntryOwnerReplay.ReadOwnerEvent(item, tenant, id, true) is TimeEntrySubmitted submitted)
            {
                return submitted.ApprovalState == TimeEntryApprovalState.Submitted
                    ? new(item.SequenceNumber, item.MessageId, item.CorrelationId, item.CausationId, item.UserId, submitted)
                    : null;
            }
        }

        return null;
    }
}
