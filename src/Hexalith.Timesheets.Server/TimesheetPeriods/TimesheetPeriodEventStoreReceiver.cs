using System.Text.Json;

using Hexalith.EventStore.Client.Handlers;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Results;
using Hexalith.Timesheets.Contracts.Commands.TimeEntries;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.ReadModels.TimeEntries;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.Runtime;
using Hexalith.Timesheets.Server.TimeEntries;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Revalidates and serializes whole-period admissions and owner effects inside the keyed EventStore processor.</summary>
public sealed class TimesheetPeriodEventStoreReceiver
{
    private readonly ITimesheetsAccessGuard _guard;
    private readonly TimesheetPeriodRecovery _recovery;
    private readonly TimesheetPeriodAdmissionPlanner _planner;
    private readonly ILogger _logger;

    /// <summary>Creates the receiver using the same planning and recovery path as the caller.</summary>
    internal TimesheetPeriodEventStoreReceiver(ITimesheetsAccessGuard guard, TimesheetPeriodRecovery recovery,
        TimesheetPeriodAdmissionPlanner planner, ILogger<TimesheetPeriodEventStoreReceiver>? logger = null)
        => (_guard, _recovery, _planner, _logger) = (guard, recovery, planner, (ILogger?)logger ?? NullLogger.Instance);

    /// <summary>Gets the types accepted by the period receiver.</summary>
    internal static IReadOnlyList<Type> PayloadTypes { get; } =
        [typeof(AdmitTimesheetPeriodOperation), typeof(CommitTimesheetPeriodEffect)];

    /// <summary>Checks whether the payload belongs to the period receiver.</summary>
    internal static bool Accepts(string type) => PayloadTypes.Any(payload => payload.FullName == type);

    /// <summary>Processes only exact owner-bound, authorized intents at the actor's current sequence.</summary>
    internal async Task<DomainResult> ProcessAsync(CommandEnvelope envelope, object? currentState, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (envelope is null || envelope.Domain != TimesheetsEventStoreIntegration.DomainName
            || string.IsNullOrWhiteSpace(envelope.MessageId) || !Accepts(envelope.CommandType)
            || envelope.Payload is not { Length: > 0 })
        {
            return DomainResult.NoOp();
        }

        try
        {
            var state = DomainStateReplay.SnapshotAware(currentState);
            if (currentState is not null && state is null)
            {
                return DomainResult.NoOp();
            }
            bool admission = envelope.CommandType == typeof(AdmitTimesheetPeriodOperation).FullName;
            DomainResult result = admission
                ? await AdmitAsync(envelope, state,
                    JsonSerializer.Deserialize<AdmitTimesheetPeriodOperation>(envelope.Payload, TimeEntryOwnerReplay.StrictJsonOptions), token)
                    .ConfigureAwait(false)
                : await CommitAsync(envelope, state,
                    JsonSerializer.Deserialize<CommitTimesheetPeriodEffect>(envelope.Payload, TimeEntryOwnerReplay.StrictJsonOptions), token)
                    .ConfigureAwait(false);
            if (result.Events.Count == 0)
            {
                PeriodRecoveryDiagnostics.Observe(_logger, admission ? "receiver-admit" : "receiver-effect", "no-op");
            }

            return result;
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            // Refusals must not occupy either owner stream. Recovery never infers success from a no-op.
            PeriodRecoveryDiagnostics.Observe(_logger, "receiver", PeriodRecoveryDiagnostics.IsMalformedReplay(exception)
                ? "malformed" : "unavailable");
            return DomainResult.NoOp();
        }
    }

    private async Task<DomainResult> AdmitAsync(CommandEnvelope envelope, DomainServiceCurrentState? current,
        AdmitTimesheetPeriodOperation? requested, CancellationToken token)
    {
        if (requested is not { IsWellFormed: true })
        {
            return DomainResult.NoOp();
        }

        var intent = requested.Canonicalize();
        long sequence = current?.CurrentSequence ?? 0;
        if (intent.Tenant.TenantId != envelope.TenantId || !MagicLinkEventStoreDomainProcessor.HasVerifiedActor(envelope, intent.Actor.PartyId)
            || envelope.AggregateId != TimesheetPeriodLineage.Owner(intent.PeriodId)
            || envelope.CorrelationId != TimesheetPeriodLineage.Step(intent.Tenant, intent.PeriodId, intent.DecisionId, "admit")
            || sequence != (intent.Submission is null ? 2 : 0))
        {
            return DomainResult.NoOp();
        }

        TimesheetsRequestContext context = new(intent.Tenant, intent.Actor, envelope.CorrelationId);
        if (!(await _guard.AuthorizeAsync(new(context, TimesheetsOperation.Command) { Contributor = intent.Contributor }, token)
                .ConfigureAwait(false)).IsAuthorized)
        {
            return DomainResult.NoOp();
        }

        var journal = TimesheetPeriodJournal.FoldCurrent(current, intent.Tenant, intent.PeriodId);
        if (journal.Sequence != sequence || journal.Contributor is { } contributor && contributor != intent.Contributor)
        {
            return DomainResult.NoOp();
        }

        var plan = await _planner.PlanAsync(context, intent, journal, token).ConfigureAwait(false);
        return plan.Admission is { } admission ? DomainResult.Success([admission]) : DomainResult.NoOp();
    }

    private async Task<DomainResult> CommitAsync(CommandEnvelope envelope, DomainServiceCurrentState? current,
        CommitTimesheetPeriodEffect? step, CancellationToken token)
    {
        if (step is not { Tenant: not null, Actor: not null, Contributor: not null, PeriodId: not null, ExpectedSequence: > 0 }
            || step.EntryId is { } entry && !TimesheetPeriodLineage.IsEntryOwner(entry))
        {
            return DomainResult.NoOp();
        }

        long sequence = current?.CurrentSequence ?? 0;
        string owner = step.EntryId?.Value ?? TimesheetPeriodLineage.Owner(step.PeriodId);
        string logicalStep = TimesheetPeriodLineage.Step(step.Tenant, step.PeriodId, step.DecisionId,
            step.EntryId is null ? "period" : "entry", step.EntryId);
        if (step.Tenant.TenantId != envelope.TenantId || !MagicLinkEventStoreDomainProcessor.HasVerifiedActor(envelope, step.Actor.PartyId)
            || envelope.AggregateId != owner || envelope.CorrelationId != logicalStep || step.ExpectedSequence != sequence)
        {
            return DomainResult.NoOp();
        }

        TimesheetsRequestContext context = new(step.Tenant, step.Actor, envelope.CorrelationId);
        if (!(await _guard.AuthorizeAsync(new(context, TimesheetsOperation.Command) { Contributor = step.Contributor }, token)
                .ConfigureAwait(false)).IsAuthorized)
        {
            return DomainResult.NoOp();
        }

        var journal = step.EntryId is null
            ? TimesheetPeriodJournal.FoldCurrent(current, step.Tenant, step.PeriodId)
            : await _recovery.ReadPeriodAsync(step.Tenant, step.PeriodId, token).ConfigureAwait(false);
        var admitted = step.DecisionId is null ? journal.Submission : journal.Review;
        if (admitted is null || admitted.Intent.DecisionId != step.DecisionId || admitted.Intent.Actor != step.Actor
            || admitted.Intent.Contributor != step.Contributor)
        {
            return DomainResult.NoOp();
        }

        if (step.DecisionId is not null && !(await _planner.AuthorizeReviewAsync(context, step.Contributor,
                admitted.Intent.Rejection is not null, token).ConfigureAwait(false)).IsAllowed)
        {
            return DomainResult.NoOp();
        }

        bool periodWritten = step.DecisionId is null ? journal.SubmissionWritten : journal.ReviewWritten;
        if (step.EntryId is null)
        {
            if (periodWritten || sequence != admitted.ExpectedPeriodSequence || journal.Sequence != sequence)
            {
                return DomainResult.NoOp();
            }

            var observe = _recovery.ObserveEntries(step.Tenant, token);
            if (step.DecisionId is not null && (journal.Submission is not { } prerequisite
                || (await _recovery.ReconcileAsync(context, prerequisite, journal.SubmissionWritten,
                    TimesheetsOperation.Command, token, observe).ConfigureAwait(false)).Status != TimesheetPeriodOperationStatus.Completed))
            {
                return DomainResult.NoOp();
            }

            var proof = await _recovery.ReconcileAsync(context, admitted, false, TimesheetsOperation.Command, token, observe)
                .ConfigureAwait(false);
            return proof.Status == TimesheetPeriodOperationStatus.Pending
                ? DomainResult.Success([admitted.PeriodDecision]) : DomainResult.NoOp();
        }

        if (!periodWritten
            || admitted.Entries.SingleOrDefault(effect => effect.EntryId == step.EntryId) is not { Event: { } expected } effect
            || sequence != effect.ExpectedSequence)
        {
            return DomainResult.NoOp();
        }

        // The EventStore actor already holds this owner's turn. Reading its own stream via
        // the gateway would try to enter the same actor again. Revalidate at the actual actor cut.
        var history = TimesheetPeriodRecovery.FoldCurrentEntry(current, step.Tenant, step.EntryId);
        if (TimesheetPeriodRecovery.MatchEntry(admitted, effect, history, out var cut) != TimesheetPeriodOperationStatus.Pending
            || cut is null
            || !(await _recovery.AuthorizeEntryAsync(context, step.Contributor, cut, TimesheetsOperation.Command, token)
                .ConfigureAwait(false)).IsAuthorized)
        {
            return DomainResult.NoOp();
        }

        if (step.DecisionId is not null
            && (journal.SubmissionWritten is false
                || journal.Submission is not { } submission
                || submission.Entries.SingleOrDefault(effect => effect.EntryId == step.EntryId) is not { } prior
                || TimesheetPeriodRecovery.MatchEntry(submission, prior, history, out var priorCut) != TimesheetPeriodOperationStatus.Completed
                || priorCut is null
                || (priorCut.Target != cut.Target || priorCut.Contributor != cut.Contributor)
                && !(await _recovery.AuthorizeEntryAsync(context, step.Contributor, priorCut, TimesheetsOperation.Command, token)
                    .ConfigureAwait(false)).IsAuthorized))
        {
            return DomainResult.NoOp();
        }

        var planned = expected switch
        {
            TimeEntrySubmitted item => TimeEntry.Handle(new SubmitTimeEntriesForApproval(item.TimeEntrySubmissionId,
                admitted.Entries.Select(member => member.EntryId).ToArray(), TimeEntrySubmissionScope.TimesheetPeriod),
                step.EntryId, cut, step.Actor, step.Tenant, item.SubmittedAtUtc, cut.ActivityTypeScope),
            TimeEntryApproved item => TimeEntry.Handle(new ApproveTimeEntry(step.EntryId, item.TimeEntryApprovalDecisionId),
                step.EntryId, cut, step.Actor, step.Tenant, item.DecidedAtUtc, item.AuthoritySource, TimeEntryApprovalScope.TimesheetPeriod),
            TimeEntryRejected item => TimeEntry.Handle(new RejectTimeEntry(step.EntryId, item.TimeEntryApprovalDecisionId, item.Reason),
                step.EntryId, cut, step.Actor, step.Tenant, item.DecidedAtUtc, item.AuthoritySource, TimeEntryApprovalScope.TimesheetPeriod),
            _ => null
        };
        if (planned?.Events is not [var replayed] || !Equals(replayed, expected))
        {
            return DomainResult.NoOp();
        }

        return expected switch
        {
            TimeEntrySubmitted submitted => DomainResult.Success([new StoredTimeEntrySubmitted(submitted)]),
            TimeEntryApproved approved => DomainResult.Success([new StoredTimeEntryApproved(approved)]),
            TimeEntryRejected rejected => DomainResult.Success([new StoredTimeEntryRejected(rejected)]),
            _ => DomainResult.NoOp()
        };
    }
}
