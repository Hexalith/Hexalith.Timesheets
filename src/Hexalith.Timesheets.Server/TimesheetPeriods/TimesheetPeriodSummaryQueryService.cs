using System.Text.Json;

using Hexalith.Timesheets.Contracts.Events.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.Authorization;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Authorizes the summary and overlays its projected evidence with authoritative operation state.</summary>
public sealed class TimesheetPeriodSummaryQueryService
{
    private readonly ITimesheetsAccessGuard _accessGuard;
    private readonly ITimesheetPeriodSummaryProjectionReader _projectionReader;
    private readonly TimesheetPeriodRecovery? _recovery;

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
    {
        ArgumentNullException.ThrowIfNull(accessGuard);
        ArgumentNullException.ThrowIfNull(projectionReader);

        _accessGuard = accessGuard;
        _projectionReader = projectionReader;
        _recovery = recovery;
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
        TimesheetPeriodOperationStatus fallback = TimesheetPeriodOperationStatus.Unavailable;
        if (_recovery is not null)
        {
            try
            {
                journal = await _recovery.ReadPeriodAsync(tenant, timesheetPeriodId, cancellationToken).ConfigureAwait(false);
                // A projection alone is never evidence of a complete operation.
                fallback = TimesheetPeriodOperationStatus.NotAdmitted;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                fallback = exception is InvalidOperationException or JsonException
                    ? TimesheetPeriodOperationStatus.Conflict : TimesheetPeriodOperationStatus.Unavailable;
            }
        }

        var contributor = journal?.Contributor;
        TimesheetsAuthorizationDecision? summaryDecision = null;
        if (contributor is not null)
        {
            summaryDecision = await _accessGuard.AuthorizeAsync(
                new(context, TimesheetsOperation.ProjectionRead) { Contributor = contributor },
                cancellationToken).ConfigureAwait(false);
            if (!summaryDecision.IsAuthorized)
            {
                return TimesheetPeriodSummaryQueryResult.NotFoundOrDenied(summaryDecision);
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
        }

        if (projected is not null && (projected.Tenant != tenant || projected.TimesheetPeriodId != timesheetPeriodId))
        {
            projected = null;
        }

        contributor ??= projected?.Contributor;
        if (contributor is null)
        {
            return TimesheetPeriodSummaryQueryResult.NotFoundOrDenied(tenantDecision);
        }

        summaryDecision ??= await _accessGuard.AuthorizeAsync(
            new TimesheetsAuthorizationRequest(context, TimesheetsOperation.ProjectionRead) { Contributor = contributor },
            cancellationToken).ConfigureAwait(false);
        if (!summaryDecision.IsAuthorized)
        {
            return TimesheetPeriodSummaryQueryResult.NotFoundOrDenied(summaryDecision);
        }

        if (journal is not { Submission: { } submission } || _recovery is null)
        {
            return TimesheetPeriodSummaryQueryResult.Disclosed(Withhold(projected!, fallback));
        }

        TimesheetPeriodSubmitted header = submission.PeriodDecision.Submitted!;
        bool matchesHeader = MatchesHeader(projected, header);
        TimesheetPeriodSummaryReadModel summary = matchesHeader
            ? Withhold(projected!, fallback)
            : new(header.TimesheetPeriodId, header.Tenant, header.Contributor, header.Submitter, header.SubmittedAtUtc,
                header.PeriodKind, header.PeriodKey, header.LocalStartDate, header.LocalEndDate,
                header.TenantTimeZoneId, header.IncludedTimeEntryIds, TimesheetPeriodApprovalState.Unknown,
                ProjectionFreshnessMetadata.Unavailable());

        var submitted = await _recovery.ReconcileAsync(context, submission, journal.SubmissionWritten,
            TimesheetsOperation.ProjectionRead, cancellationToken).ConfigureAwait(false);
        PeriodOperationReconciliation? reviewed = journal.Review is { } review
            ? await _recovery.ReconcileAsync(context, review, journal.ReviewWritten,
                TimesheetsOperation.ProjectionRead, cancellationToken).ConfigureAwait(false)
            : null;

        bool submissionCompleted = submitted.Status == TimesheetPeriodOperationStatus.Completed;
        bool reviewCompleted = submissionCompleted && reviewed?.Status == TimesheetPeriodOperationStatus.Completed;
        var verifiedEntries = reviewed?.VerifiedEntries ?? submitted.VerifiedEntries;
        var decision = reviewCompleted && verifiedEntries.Count == header.IncludedTimeEntryIds.Count
            ? journal.Review!.PeriodDecision.ToReviewEvidence() : null;
        var projectedDecision = matchesHeader ? projected!.ProjectedPeriodDecision ?? projected.PeriodDecision : null;
        return TimesheetPeriodSummaryQueryResult.Disclosed(summary with
        {
            SubmissionStatus = submitted.Status,
            ReviewStatus = reviewed is null ? TimesheetPeriodOperationStatus.NotAdmitted
                : submissionCompleted ? reviewed.Status : submitted.Status,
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

    private static TimesheetPeriodSummaryReadModel Withhold(TimesheetPeriodSummaryReadModel projected,
        TimesheetPeriodOperationStatus status) => projected with
    {
        ProjectedPeriodState = projected.ProjectedPeriodState == TimesheetPeriodApprovalState.Unknown
            ? projected.PeriodState : projected.ProjectedPeriodState,
        ProjectedPeriodDecision = null,
        PeriodState = TimesheetPeriodApprovalState.Unknown,
        SubmissionStatus = status,
        ReviewStatus = status,
        PeriodDecision = null,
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
