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
        var state = TimeEntryOwnerReplay.Fold(events, tenant, id, requireExactEvidence: true);
        if (state.IsRecorded && (!state.MatchesConfirmationTenant(tenant) || state.TimeEntryId != id))
        {
            throw new InvalidOperationException("Incompatible Time Entry owner history.");
        }

        return new(events, state);
    }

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
        Func<TimeEntryId, Task<PeriodEntryHistory>>? observe = null)
    {
        List<TimeEntryId> missing = [];
        List<TimesheetPeriodEntrySummary> entries = [];
        bool unavailable = false;
        bool conflict = false;
        foreach (PeriodEntryEffect effect in admission.Entries)
        {
            try
            {
                PeriodEntryHistory owner = await (observe?.Invoke(effect.EntryId)
                    ?? ReadEntryAsync(admission.Intent.Tenant, effect.EntryId, token)).ConfigureAwait(false);
                var result = MatchEntry(admission, effect, owner, out var cut);
                if (cut is null
                    || !(await AuthorizeEntryAsync(context, admission.Intent.Contributor, cut, operation, token)
                        .ConfigureAwait(false)).IsAuthorized)
                {
                    PeriodRecoveryDiagnostics.Observe(_logger, "entry-scope", "opaque");
                    unavailable = true;
                    continue;
                }

                // Historical scope establishes the operation's evidence. It does not grant
                // access to a newer target or contributor, nor may conflict disclose that scope.
                var current = owner.State;
                bool canDisclose = current.Contributor == cut.Contributor && current.Target == cut.Target
                    || current.Contributor is { } currentContributor
                    && (await AuthorizeEntryAsync(context, currentContributor, current, operation, token)
                        .ConfigureAwait(false)).IsAuthorized;
                if (!canDisclose && (operation != TimesheetsOperation.ProjectionRead
                    || result == TimesheetPeriodOperationStatus.Conflict))
                {
                    PeriodRecoveryDiagnostics.Observe(_logger, "current-entry-scope", "opaque");
                    unavailable = true;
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
                PeriodRecoveryDiagnostics.Observe(_logger, "entry-replay", PeriodRecoveryDiagnostics.IsMalformedReplay(exception)
                    ? "malformed" : "unavailable");
                unavailable = true;
            }
        }

        return new(conflict ? TimesheetPeriodOperationStatus.Conflict
            : unavailable ? TimesheetPeriodOperationStatus.Unavailable
            : !periodWritten || missing.Count > 0 ? TimesheetPeriodOperationStatus.Pending
            : TimesheetPeriodOperationStatus.Completed, periodWritten, missing, entries);
    }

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
        if (!cut.IsRecorded || cut.Contributor != intent.Contributor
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

            var recorded = history[preSubmitted.Sequence - 1];
            return recorded.MessageId == preSubmitted.MessageId && recorded.CorrelationId == preSubmitted.CorrelationId
                && recorded.CausationId == preSubmitted.CausationId && recorded.UserId == preSubmitted.UserId
                && Equals(TimeEntryOwnerReplay.ReadOwnerEvent(recorded, intent.Tenant, effect.EntryId, true), preSubmitted.Event)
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
    {
        foreach (StreamReadEvent item in owner.Events.Reverse())
        {
            if (TimeEntryOwnerReplay.ReadOwnerEvent(item, tenant, id, true) is TimeEntrySubmitted submitted
                && submitted.ApprovalState == TimeEntryApprovalState.Submitted)
            {
                return new(item.SequenceNumber, item.MessageId, item.CorrelationId, item.CausationId, item.UserId, submitted);
            }
        }

        return null;
    }
}
