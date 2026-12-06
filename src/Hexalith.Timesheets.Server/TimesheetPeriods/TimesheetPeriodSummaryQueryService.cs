using Hexalith.Timesheets.Contracts.Events.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.Authorization;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Authorizes the summary and overlays its projected evidence with authoritative operation state.</summary>
public sealed class TimesheetPeriodSummaryQueryService
{
    private readonly ITimesheetsAccessGuard _accessGuard;
    private readonly ITimesheetPeriodSummaryProjectionReader _projectionReader;
    private readonly TimesheetPeriodRecovery? _recovery;
    private readonly ILogger _logger;

    /// <summary>Creates a projection-only reader that withholds unverified completion.</summary>
    public TimesheetPeriodSummaryQueryService(
        ITimesheetsAccessGuard accessGuard,
        ITimesheetPeriodSummaryProjectionReader projectionReader)
        : this(accessGuard, projectionReader, null)
    {
    }

    /// <summary>Creates a reader with authoritative whole-period verification.</summary>
    public TimesheetPeriodSummaryQueryService(
        ITimesheetsAccessGuard accessGuard,
        ITimesheetPeriodSummaryProjectionReader projectionReader,
        TimesheetPeriodRecovery? recovery)
        : this(accessGuard, projectionReader, recovery, null)
    {
    }

    /// <summary>Creates a reader with authoritative verification and safe operational diagnostics.</summary>
    public TimesheetPeriodSummaryQueryService(
        ITimesheetsAccessGuard accessGuard,
        ITimesheetPeriodSummaryProjectionReader projectionReader,
        TimesheetPeriodRecovery? recovery,
        ILogger<TimesheetPeriodSummaryQueryService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(accessGuard);
        ArgumentNullException.ThrowIfNull(projectionReader);

        _accessGuard = accessGuard;
        _projectionReader = projectionReader;
        _recovery = recovery;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    public async ValueTask<TimesheetPeriodSummaryQueryResult> ReadAsync(
        TimesheetsRequestContext context,
        TimesheetPeriodId timesheetPeriodId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(timesheetPeriodId);

        TimesheetsAuthorizationDecision tenantDecision = await _accessGuard.AuthorizeAsync(
            new(context, TimesheetsOperation.ProjectionRead),
            cancellationToken).ConfigureAwait(false);
        if (!tenantDecision.IsAuthorized || context.Tenant is not { } tenant)
        {
            return TimesheetPeriodSummaryQueryResult.NotFoundOrDenied(tenantDecision);
        }

        TimesheetPeriodJournal? journal = null;
        if (_recovery is not null)
        {
            try
            {
                journal = await _recovery.ReadPeriodAsync(tenant, timesheetPeriodId, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                bool malformed = PeriodRecoveryDiagnostics.IsMalformedReplay(exception);
                PeriodRecoveryDiagnostics.Observe(_logger, "summary-owner", malformed ? "malformed" : "unavailable");
                return malformed ? TimesheetPeriodSummaryQueryResult.NotFoundOrDenied(tenantDecision)
                    : TimesheetPeriodSummaryQueryResult.Unavailable(tenantDecision);
            }

            if (journal.Contributor is not { } contributor
                || !(await _accessGuard.AuthorizeAsync(
                    new(context, TimesheetsOperation.ProjectionRead) { Contributor = contributor },
                    cancellationToken).ConfigureAwait(false)).IsAuthorized)
            {
                return TimesheetPeriodSummaryQueryResult.NotFoundOrDenied(tenantDecision);
            }
        }

        TimesheetPeriodSummaryReadModel? projected = null;
        try
        {
            projected = await _projectionReader.ReadAsync(context, timesheetPeriodId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A missing projection cannot erase an admitted operation.
            PeriodRecoveryDiagnostics.Observe(_logger, "summary-projection", "unavailable");
        }

        if (projected is not null && (projected.Tenant != tenant || projected.TimesheetPeriodId != timesheetPeriodId
            || projected.ProjectionFreshness is null || projected.IncludedTimeEntryIds is null
            || projected.IncludedTimeEntryIds.Any(id => !TimesheetPeriodLineage.IsEntryOwner(id))))
        {
            projected = null;
        }

        if (_recovery is null)
        {
            if (projected?.Contributor is not { } projectedContributor
                || !(await _accessGuard.AuthorizeAsync(
                    new(context, TimesheetsOperation.ProjectionRead) { Contributor = projectedContributor },
                    cancellationToken).ConfigureAwait(false)).IsAuthorized)
            {
                return TimesheetPeriodSummaryQueryResult.NotFoundOrDenied(tenantDecision);
            }

            return TimesheetPeriodSummaryQueryResult.Disclosed(Withhold(projected));
        }

        var submission = journal!.Submission!;
        TimesheetPeriodSubmitted header = submission.PeriodDecision.Submitted!;
        bool matchesHeader = MatchesHeader(projected, header);
        TimesheetPeriodSummaryReadModel summary = matchesHeader
            ? Withhold(projected!)
            : new(header.TimesheetPeriodId, header.Tenant, header.Contributor, header.Submitter, header.SubmittedAtUtc,
                header.PeriodKind, header.PeriodKey, header.LocalStartDate, header.LocalEndDate,
                header.TenantTimeZoneId, header.IncludedTimeEntryIds, TimesheetPeriodApprovalState.Unknown,
                ProjectionFreshnessMetadata.Unavailable());

        // Cache successful and failed observations alike, for this request only. Each
        // admission still independently checks its historical cut and disclosure scope.
        Dictionary<TimeEntryId, Task<PeriodEntryHistory>> observations = [];
        Task<PeriodEntryHistory> Observe(TimeEntryId id)
        {
            if (!observations.TryGetValue(id, out var owner))
            {
                owner = _recovery.ReadEntryAsync(tenant, id, cancellationToken);
                observations.Add(id, owner);
            }

            return owner;
        }

        var submitted = await _recovery.ReconcileAsync(context, submission, journal.SubmissionWritten,
            TimesheetsOperation.ProjectionRead, cancellationToken, Observe).ConfigureAwait(false);
        PeriodOperationReconciliation? reviewed = journal.Review is { } review
            ? await _recovery.ReconcileAsync(context, review, journal.ReviewWritten,
                TimesheetsOperation.ProjectionRead, cancellationToken, Observe).ConfigureAwait(false)
            : null;

        int rosterCount = header.IncludedTimeEntryIds.Count;
        var submissionStatus = DisclosableStatus(submitted, rosterCount);
        bool submissionCompleted = submissionStatus == TimesheetPeriodOperationStatus.Completed;
        var reviewStatus = reviewed is null ? TimesheetPeriodOperationStatus.NotAdmitted
            : reviewed.Status == TimesheetPeriodOperationStatus.Conflict ? reviewed.Status
            : !submissionCompleted ? submissionStatus : DisclosableStatus(reviewed, rosterCount);
        bool reviewCompleted = reviewStatus == TimesheetPeriodOperationStatus.Completed;
        var disclosableSubmissions = submitted.VerifiedEntries.Select(item => item.TimeEntryId).ToHashSet();
        var verifiedEntries = reviewed is null ? submitted.VerifiedEntries
            : reviewed.VerifiedEntries.Where(item => disclosableSubmissions.Contains(item.TimeEntryId)).ToArray();
        var decision = reviewCompleted
            ? journal.Review!.PeriodDecision.ToReviewEvidence() : null;
        var projectedDecision = matchesHeader ? projected!.ProjectedPeriodDecision ?? projected.PeriodDecision : null;
        var projectedState = projected?.ProjectedPeriodState ?? TimesheetPeriodApprovalState.Unknown;
        if (matchesHeader && projectedState == TimesheetPeriodApprovalState.Unknown)
        {
            projectedState = projected!.PeriodState;
        }
        return TimesheetPeriodSummaryQueryResult.Disclosed(summary with
        {
            SubmissionStatus = submissionStatus,
            ReviewStatus = reviewStatus,
            ProjectedPeriodState = matchesHeader && (projectedState == TimesheetPeriodApprovalState.Submitted
                || decision is not null && projectedState == decision.PeriodState)
                ? projectedState : TimesheetPeriodApprovalState.Unknown,
            PeriodState = reviewCompleted ? journal.State.PeriodState
                : submissionCompleted ? TimesheetPeriodApprovalState.Submitted : TimesheetPeriodApprovalState.Unknown,
            PeriodDecision = decision,
            ProjectedPeriodDecision = decision is not null && TimesheetPeriodLineage.Same(projectedDecision, decision)
                ? decision : null,
            AffectedEntryIds = decision?.AffectedTimeEntryIds ?? [],
            EntrySummaries = verifiedEntries,
            IncompleteEntryEvidenceIds = header.IncludedTimeEntryIds.Except(verifiedEntries.Select(item => item.TimeEntryId)).ToArray()
        });
    }

    private static TimesheetPeriodOperationStatus DisclosableStatus(PeriodOperationReconciliation proof, int rosterCount)
        => proof.Status == TimesheetPeriodOperationStatus.Completed && proof.VerifiedEntries.Count != rosterCount
            ? TimesheetPeriodOperationStatus.Unavailable : proof.Status;

    private static TimesheetPeriodSummaryReadModel Withhold(TimesheetPeriodSummaryReadModel projected) => projected with
    {
        ProjectedPeriodState = TimesheetPeriodApprovalState.Unknown,
        ProjectedPeriodDecision = null,
        PeriodState = TimesheetPeriodApprovalState.Unknown,
        SubmissionStatus = TimesheetPeriodOperationStatus.Unavailable,
        ReviewStatus = TimesheetPeriodOperationStatus.Unavailable,
        PeriodDecision = null,
        BlockingGuidance = [],
        AffectedEntryIds = [],
        EntrySummaries = [],
        IncompleteEntryEvidenceIds = projected.IncludedTimeEntryIds
    };

    private static bool MatchesHeader(TimesheetPeriodSummaryReadModel? projected, TimesheetPeriodSubmitted header)
        => projected is not null && projected.TimesheetPeriodId == header.TimesheetPeriodId && projected.Tenant == header.Tenant
            && projected.Contributor == header.Contributor && projected.Submitter == header.Submitter
            && projected.SubmittedAtUtc == header.SubmittedAtUtc && projected.PeriodKind == header.PeriodKind
            && projected.PeriodKey == header.PeriodKey && projected.LocalStartDate == header.LocalStartDate
            && projected.LocalEndDate == header.LocalEndDate && projected.TenantTimeZoneId == header.TenantTimeZoneId
            && projected.IncludedTimeEntryIds.Count == header.IncludedTimeEntryIds.Count
            && header.IncludedTimeEntryIds.ToHashSet().SetEquals(projected.IncludedTimeEntryIds);
}
