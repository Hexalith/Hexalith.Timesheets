using Hexalith.Timesheets.Contracts.Commands.ExternalContributions;
using Hexalith.Timesheets.Contracts.Commands.MagicLinks;
using Hexalith.Timesheets.Contracts.Commands.TimeEntries;
using Hexalith.Timesheets.Contracts.Events.Rejections;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Policies;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.ActivityTypes;

namespace Hexalith.Timesheets.Server.TimeEntries;

public static class TimeEntry
{
    /// <summary>Confirmation adds contributor evidence independently of approval, correction, or edit locks.</summary>
    internal static bool CanConfirmExternally(TimeEntryState? state)
        => state?.IsRecorded == true && state.ContributorCategory == ContributorCategory.ExternalContributor;

    public static TimesheetsDomainResult Handle(
        RecordTimeEntry command,
        TimeEntryState? state,
        ActivityTypeScope activityTypeScope)
    {
        ArgumentNullException.ThrowIfNull(command);

        List<TimesheetsFieldError> errors = [];
        ValidateRequiredFields(command, activityTypeScope, errors);
        ValidateAiMetrics(command.AiMetrics, command.ContributorCategory, errors);
        ValidateComment(command.Comment, errors);

        if (state?.IsLockedFromDirectEdit == true)
        {
            return RejectLocked(command.TimeEntryId, state.LockState);
        }

        if (state?.IsRecorded == true)
        {
            errors.Add(new("timeEntryId", "duplicate", "Time Entry ID already exists."));
        }

        if (errors.Count > 0)
        {
            return Reject(TimesheetsRejectionCode.ValidationFailed, "Time Entry capture failed validation.", errors);
        }

        return TimesheetsDomainResult.Success([
            new TimeEntryRecorded(
                command.TimeEntryId,
                command.Target,
                command.Contributor,
                command.ActivityTypeId,
                activityTypeScope,
                command.ServiceDate,
                command.DurationMinutes,
                command.BillableState,
                TimeEntryApprovalState.Draft,
                command.ContributorCategory,
                command.AiMetrics)
            {
                Comment = command.Comment,
                ExternalSource = command.ExternalSource
            }
        ]);
    }

    public static TimesheetsDomainResult Handle(
        SubmitTimeEntriesForApproval command,
        TimeEntryId timeEntryId,
        TimeEntryState? state,
        PartyReference? submitter,
        TenantReference? tenant,
        DateTimeOffset submittedAtUtc,
        ActivityTypeScope activityTypeScope)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(timeEntryId);

        List<TimesheetsFieldError> errors = [];
        ValidateSubmission(command, timeEntryId, state, submitter, tenant, submittedAtUtc, activityTypeScope, errors);

        if (state?.ApprovalState == TimeEntryApprovalState.Submitted
            && state.TimeEntrySubmissionId == command.TimeEntrySubmissionId
            && errors.Count == 0)
        {
            return TimesheetsDomainResult.NoOp();
        }

        if (state?.IsLockedFromDirectEdit == true)
        {
            return RejectLocked(timeEntryId, state.LockState);
        }

        if (errors.Count > 0)
        {
            return Reject(TimesheetsRejectionCode.ValidationFailed, "Time Entry submission failed validation.", errors);
        }

        return TimesheetsDomainResult.Success([
            new TimeEntrySubmitted(
                timeEntryId,
                submitter!,
                tenant!,
                submittedAtUtc.ToUniversalTime(),
                command.TimeEntrySubmissionId,
                command.SubmissionScope,
                TimeEntryApprovalState.Submitted)
        ]);
    }

    public static TimesheetsDomainResult Handle(
        ConfirmExternalTimeEntry command,
        TimeEntryState? state,
        TenantReference? tenant,
        DateTimeOffset confirmedAtUtc)
        => Confirm(command, state, tenant, confirmedAtUtc, allowMagicLinkReconfirmation: false);

    /// <summary>Records confirmation for a separately authorized, single-use magic-link capability.</summary>
    internal static TimesheetsDomainResult HandleMagicLinkConfirmation(
        ConfirmExternalTimeEntry command,
        TimeEntryState? state,
        TenantReference? tenant,
        DateTimeOffset confirmedAtUtc)
        => Confirm(command, state, tenant, confirmedAtUtc, allowMagicLinkReconfirmation: true);

    private static TimesheetsDomainResult Confirm(
        ConfirmExternalTimeEntry command,
        TimeEntryState? state,
        TenantReference? tenant,
        DateTimeOffset confirmedAtUtc,
        bool allowMagicLinkReconfirmation)
    {
        ArgumentNullException.ThrowIfNull(command);

        List<TimesheetsFieldError> errors = [];
        ValidateExternalConfirmation(command, state, tenant, confirmedAtUtc, errors);
        if (state?.IsRecorded == true)
        {
            ValidatePriorConfirmation(command, state, tenant, allowMagicLinkReconfirmation, errors);
        }

        if (errors.Count > 0)
        {
            return Reject(TimesheetsRejectionCode.ValidationFailed, "External contributor confirmation failed validation.", errors);
        }

        if (state!.ContributorConfirmationSource == command.Source)
        {
            return TimesheetsDomainResult.NoOp();
        }

        return TimesheetsDomainResult.Success([
            new TimeEntryContributorConfirmed(
                command.TimeEntryId,
                command.Contributor,
                tenant!,
                confirmedAtUtc.ToUniversalTime(),
                command.Source)
        ]);
    }

    public static TimesheetsDomainResult Handle(
        AdjustTimeThroughMagicLink command,
        TimeEntryState? state,
        TenantReference? tenant,
        PartyReference? contributor,
        TimeEntryId? timeEntryId,
        TimeEntryTargetReference? target,
        DateTimeOffset adjustedAtUtc,
        ActivityTypeScope activityTypeScope,
        ExternalContributionSource? source)
    {
        ArgumentNullException.ThrowIfNull(command);

        List<TimesheetsFieldError> errors = [];
        ValidateExternalAdjustment(
            command,
            state,
            tenant,
            contributor,
            timeEntryId,
            target,
            adjustedAtUtc,
            activityTypeScope,
            source,
            errors);

        if (errors.Count > 0)
        {
            return Reject(TimesheetsRejectionCode.ValidationFailed, "External contributor adjustment failed validation.", errors);
        }

        return TimesheetsDomainResult.Success([
            new TimeEntryAdjustedThroughMagicLink(
                timeEntryId!,
                tenant!,
                contributor!,
                adjustedAtUtc.ToUniversalTime(),
                activityTypeScope,
                ToCorrectionValues(state!),
                ToAdjustmentValues(command, state!, target!, contributor!, activityTypeScope),
                source!)
        ]);
    }

    public static TimesheetsDomainResult Handle(
        ApproveTimeEntry command,
        TimeEntryId timeEntryId,
        TimeEntryState? state,
        PartyReference? approver,
        TenantReference? tenant,
        DateTimeOffset decidedAtUtc,
        ApprovalAuthoritySourceAttribution? authoritySource,
        TimeEntryApprovalScope approvalScope)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(timeEntryId);

        List<TimesheetsFieldError> errors = [];
        ValidateApprovalDecision(
            command.TimeEntryApprovalDecisionId,
            timeEntryId,
            state,
            approver,
            tenant,
            decidedAtUtc,
            authoritySource,
            approvalScope,
            approvalScope == TimeEntryApprovalScope.TimesheetPeriod
                ? ApprovalAuthorityAction.PeriodApproval
                : ApprovalAuthorityAction.EntryApproval,
            null,
            errors);

        if (IsDuplicateDecision(state, command.TimeEntryApprovalDecisionId, TimeEntryApprovalState.Approved)
            && errors.Count == 0)
        {
            return TimesheetsDomainResult.NoOp();
        }

        if (state?.IsLockedFromDirectEdit == true)
        {
            return RejectLocked(timeEntryId, state.LockState);
        }

        if (errors.Count > 0)
        {
            return Reject(TimesheetsRejectionCode.ValidationFailed, "Time Entry approval failed validation.", errors);
        }

        return TimesheetsDomainResult.Success([
            new TimeEntryApproved(
                timeEntryId,
                approver!,
                tenant!,
                decidedAtUtc.ToUniversalTime(),
                command.TimeEntryApprovalDecisionId,
                TimeEntryApprovalState.Approved,
                authoritySource!,
                approvalScope)
        ]);
    }

    public static TimesheetsDomainResult Handle(
        RejectTimeEntry command,
        TimeEntryId timeEntryId,
        TimeEntryState? state,
        PartyReference? approver,
        TenantReference? tenant,
        DateTimeOffset decidedAtUtc,
        ApprovalAuthoritySourceAttribution? authoritySource,
        TimeEntryApprovalScope approvalScope)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(timeEntryId);

        List<TimesheetsFieldError> errors = [];
        ValidateApprovalDecision(
            command.TimeEntryApprovalDecisionId,
            timeEntryId,
            state,
            approver,
            tenant,
            decidedAtUtc,
            authoritySource,
            approvalScope,
            approvalScope == TimeEntryApprovalScope.TimesheetPeriod
                ? ApprovalAuthorityAction.PeriodRejection
                : ApprovalAuthorityAction.EntryRejection,
            command.Reason,
            errors);

        if (IsDuplicateDecision(state, command.TimeEntryApprovalDecisionId, TimeEntryApprovalState.Rejected)
            && errors.Count == 0)
        {
            return TimesheetsDomainResult.NoOp();
        }

        if (state?.IsLockedFromDirectEdit == true)
        {
            return RejectLocked(timeEntryId, state.LockState);
        }

        if (errors.Count > 0)
        {
            return Reject(TimesheetsRejectionCode.ValidationFailed, "Time Entry rejection failed validation.", errors);
        }

        return TimesheetsDomainResult.Success([
            new TimeEntryRejected(
                timeEntryId,
                approver!,
                tenant!,
                decidedAtUtc.ToUniversalTime(),
                command.TimeEntryApprovalDecisionId,
                TimeEntryApprovalState.Rejected,
                authoritySource!,
                approvalScope,
                command.Reason)
        ]);
    }

    public static TimesheetsDomainResult Handle(
        CorrectRejectedTimeEntry command,
        TimeEntryId timeEntryId,
        TimeEntryState? state,
        PartyReference? correctedBy,
        TenantReference? tenant,
        DateTimeOffset correctedAtUtc,
        ActivityTypeScope activityTypeScope)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(timeEntryId);

        if (state?.CorrectionState == TimeEntryCorrectionState.Corrected
            && state.TimeEntryCorrectionId == command.TimeEntryCorrectionId
            && MatchesCorrectionValues(state, ToCorrectionValues(command, activityTypeScope)))
        {
            return TimesheetsDomainResult.NoOp();
        }

        if (state?.IsLockedFromDirectEdit == true)
        {
            return RejectLocked(timeEntryId, state.LockState);
        }

        List<TimesheetsFieldError> errors = [];
        ValidateCorrection(command, timeEntryId, state, correctedBy, tenant, correctedAtUtc, activityTypeScope, errors);

        if (errors.Count > 0)
        {
            return Reject(TimesheetsRejectionCode.ValidationFailed, "Time Entry correction failed validation.", errors);
        }

        return TimesheetsDomainResult.Success([
            new TimeEntryCorrected(
                timeEntryId,
                command.TimeEntryCorrectionId,
                tenant!,
                correctedBy!,
                correctedAtUtc.ToUniversalTime(),
                ToCorrectionValues(state!),
                ToCorrectionValues(command, activityTypeScope),
                state!.RejectionReason!,
                state!.RejectionDecisionId ?? state.TimeEntryApprovalDecisionId!,
                TimeEntryApprovalState.Draft,
                TimeEntryCorrectionState.Corrected)
        ]);
    }

    public static TimesheetsDomainResult Handle(
        CorrectApprovedTimeEntry command,
        TimeEntryId timeEntryId,
        TimeEntryState? state,
        PartyReference? correctedBy,
        TenantReference? tenant,
        DateTimeOffset correctedAtUtc,
        ActivityTypeScope activityTypeScope)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(timeEntryId);

        if (state?.CorrectionState == TimeEntryCorrectionState.Corrected
            && state.TimeEntryCorrectionId == command.TimeEntryCorrectionId
            && MatchesCorrectionValues(state, ToCorrectionValues(command, activityTypeScope))
            && state.CorrectionReason == command.Reason)
        {
            return TimesheetsDomainResult.NoOp();
        }

        if (state?.IsLockedFromDirectEdit == true
            && state.LockState != TimeEntryLockState.LockedFromDirectEdit)
        {
            return RejectLocked(timeEntryId, state.LockState);
        }

        List<TimesheetsFieldError> errors = [];
        ValidateApprovedCorrection(command, timeEntryId, state, correctedBy, tenant, correctedAtUtc, activityTypeScope, errors);

        if (errors.Count > 0)
        {
            return Reject(TimesheetsRejectionCode.ValidationFailed, "Approved Time Entry correction failed validation.", errors);
        }

        return TimesheetsDomainResult.Success([
            new TimeEntryApprovedCorrected(
                timeEntryId,
                command.TimeEntryCorrectionId,
                tenant!,
                correctedBy!,
                correctedAtUtc.ToUniversalTime(),
                ToCorrectionValues(state!),
                ToCorrectionValues(command, activityTypeScope),
                command.Reason,
                state!.TimeEntryApprovalDecisionId!,
                state.ApprovalScope,
                TimeEntryApprovalState.Approved,
                TimeEntryCorrectionState.Corrected)
        ]);
    }

    private static void ValidateRequiredFields(
        RecordTimeEntry command,
        ActivityTypeScope activityTypeScope,
        List<TimesheetsFieldError> errors)
    {
        if (command.TimeEntryId is null || string.IsNullOrWhiteSpace(command.TimeEntryId.Value))
        {
            errors.Add(new("timeEntryId", "required", "Time Entry ID is required."));
        }

        if (command.Target is null)
        {
            errors.Add(new("target", "required", "Target reference is required."));
        }
        else
        {
            if (command.Target.TargetKind is not (TimeEntryTargetKind.Project or TimeEntryTargetKind.Work))
            {
                errors.Add(new("target.targetKind", "invalid", "Target kind must be Project or Work."));
            }

            if (string.IsNullOrWhiteSpace(command.Target.TargetId))
            {
                errors.Add(new("target.targetId", "required", "Target ID is required."));
            }
        }

        if (command.Contributor is null || string.IsNullOrWhiteSpace(command.Contributor.PartyId))
        {
            errors.Add(new("contributor", "required", "Contributor Party reference is required."));
        }

        if (command.ActivityTypeId is null || string.IsNullOrWhiteSpace(command.ActivityTypeId.Value))
        {
            errors.Add(new("activityTypeId", "required", "Activity Type ID is required."));
        }

        if (activityTypeScope == ActivityTypeScope.Unknown)
        {
            errors.Add(new("activityTypeScope", "unknown", "Activity Type scope is required."));
        }

        if (command.DurationMinutes <= 0)
        {
            errors.Add(new("durationMinutes", "positive", "Duration must be a positive whole-minute value."));
        }

        if (command.BillableState == BillableState.Unknown)
        {
            errors.Add(new("billableState", "unknown", "Billable state is required."));
        }

        if (command.ContributorCategory == ContributorCategory.Unknown)
        {
            errors.Add(new("contributorCategory", "unknown", "Contributor category is required."));
        }
    }

    private static void ValidateAiMetrics(
        AiEffortMetrics? metrics,
        ContributorCategory contributorCategory,
        List<TimesheetsFieldError> errors)
    {
        if (metrics is null)
        {
            return;
        }

        if (metrics.Availability == AiMetricAvailability.Unknown)
        {
            errors.Add(new("aiMetrics.availability", "unknown", "AI metric availability is required when metrics are supplied."));
        }

        ValidateAiMetricSource(metrics, errors);
        ValidateAiTokenAvailability(metrics, errors);
        ValidateUnavailableMetricsCarryNoValues(metrics, errors);
        ValidateAiContributorCategory(metrics, contributorCategory, errors);

        AddNonNegativeError(metrics.WallClockDurationMilliseconds, "aiMetrics.wallClockDurationMilliseconds", errors);
        AddNonNegativeError(metrics.ModelRuntimeMilliseconds, "aiMetrics.modelRuntimeMilliseconds", errors);
        AddNonNegativeError(metrics.BillableEffortMinutes, "aiMetrics.billableEffortMinutes", errors);
        AddNonNegativeError(metrics.ProviderInputTokenCount, "aiMetrics.providerInputTokenCount", errors);
        AddNonNegativeError(metrics.ProviderOutputTokenCount, "aiMetrics.providerOutputTokenCount", errors);
        AddNonNegativeError(metrics.ProviderTotalTokenCount, "aiMetrics.providerTotalTokenCount", errors);
    }

    private static void ValidateAiMetricSource(AiEffortMetrics metrics, List<TimesheetsFieldError> errors)
    {
        AiEffortMetricSourceMetadata? source = metrics.Source;
        if (source is null)
        {
            errors.Add(new("aiMetrics.source", "required", "AI metric source metadata is required when metrics are supplied."));
            return;
        }

        if (source.SourceCategory == AiEffortMetricSourceCategory.Unknown)
        {
            errors.Add(new("aiMetrics.source.sourceCategory", "unknown", "AI metric source category is required when metrics are supplied."));
        }

        if (metrics.Availability is AiMetricAvailability.ProviderReported or AiMetricAvailability.Estimated
            && source.SourceCategory == AiEffortMetricSourceCategory.Unavailable)
        {
            errors.Add(new("aiMetrics.source.sourceCategory", "required", "Reported or estimated AI metrics require source metadata."));
        }

        if (source.SourceCategory == AiEffortMetricSourceCategory.Provider
            && string.IsNullOrWhiteSpace(source.ProviderName))
        {
            errors.Add(new("aiMetrics.source.providerName", "required", "Provider source metadata requires a provider name."));
        }

        if (source.SourceCategory == AiEffortMetricSourceCategory.Tool
            && string.IsNullOrWhiteSpace(source.ToolName))
        {
            errors.Add(new("aiMetrics.source.toolName", "required", "Tool source metadata requires a tool name."));
        }

        if (source.SourceCategory == AiEffortMetricSourceCategory.WorkExecution
            && string.IsNullOrWhiteSpace(source.WorkExecutionId))
        {
            errors.Add(new("aiMetrics.source.workExecutionId", "required", "Work execution source metadata requires a work execution ID."));
        }
    }

    private static void ValidateAiTokenAvailability(AiEffortMetrics metrics, List<TimesheetsFieldError> errors)
    {
        if (metrics.TokenAvailability == AiTokenMetricAvailability.Unknown)
        {
            errors.Add(new("aiMetrics.tokenAvailability", "unknown", "AI token metric availability is required when metrics are supplied."));
            return;
        }

        bool anyTokenCountSupplied = metrics.ProviderInputTokenCount is not null
            || metrics.ProviderOutputTokenCount is not null
            || metrics.ProviderTotalTokenCount is not null;

        if (metrics.TokenAvailability is AiTokenMetricAvailability.NotReported or AiTokenMetricAvailability.Unavailable
            && anyTokenCountSupplied)
        {
            errors.Add(new("aiMetrics.providerTokenCounts", "must-be-null", "Provider token counts must be null when tokens were not reported."));
        }

        if (metrics.TokenAvailability == AiTokenMetricAvailability.ProviderReported
            && (metrics.ProviderInputTokenCount is null
                || metrics.ProviderOutputTokenCount is null
                || metrics.ProviderTotalTokenCount is null))
        {
            errors.Add(new("aiMetrics.providerTokenCounts", "required", "Provider-reported token metrics require input, output, and total counts."));
        }
    }

    private static void ValidateUnavailableMetricsCarryNoValues(AiEffortMetrics metrics, List<TimesheetsFieldError> errors)
    {
        if (metrics.Availability != AiMetricAvailability.Unavailable)
        {
            return;
        }

        bool anyValueSupplied = metrics.WallClockDurationMilliseconds is not null
            || metrics.ModelRuntimeMilliseconds is not null
            || metrics.BillableEffortMinutes is not null
            || metrics.ProviderInputTokenCount is not null
            || metrics.ProviderOutputTokenCount is not null
            || metrics.ProviderTotalTokenCount is not null;

        if (anyValueSupplied)
        {
            errors.Add(new("aiMetrics", "unavailable-values-must-be-null", "Unavailable AI metrics must not carry numeric values."));
        }
    }

    private static void ValidateAiContributorCategory(
        AiEffortMetrics metrics,
        ContributorCategory contributorCategory,
        List<TimesheetsFieldError> errors)
    {
        if (contributorCategory == ContributorCategory.AutomatedAgent)
        {
            return;
        }

        if (metrics.Availability is AiMetricAvailability.ProviderReported or AiMetricAvailability.Estimated
            || metrics.TokenAvailability == AiTokenMetricAvailability.ProviderReported)
        {
            errors.Add(new("aiMetrics", "automated-agent-required", "Provider-reported or estimated AI metrics require an automated-agent contributor."));
        }
    }

    private static void AddNonNegativeError(long? value, string field, List<TimesheetsFieldError> errors)
    {
        if (value < 0)
        {
            errors.Add(new(field, "non-negative", "AI metric values must be non-negative when provided."));
        }
    }

    private static void ValidateComment(TimeEntryComment? comment, List<TimesheetsFieldError> errors)
    {
        if (comment is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(comment.Text))
        {
            errors.Add(new("comment.text", "blank", "Comment text cannot be blank when supplied."));
        }

        if (comment.Text.Length > TimeEntryComment.MaxLength)
        {
            errors.Add(new("comment.text", "too-long", "Comment text exceeds the maximum supported length."));
        }

        TimeEntryCommentPolicy? policy = comment.Policy;
        if (policy is null)
        {
            errors.Add(new("comment.policy", "required", "Comment policy is required when a comment is supplied."));
            return;
        }

        if (policy.InternalDisplay == TimesheetsCommentPolicyDecision.Unknown
            || policy.ExternalConfirmationDisplay == TimesheetsCommentPolicyDecision.Unknown
            || policy.ProjectionInclusion == TimesheetsCommentPolicyDecision.Unknown
            || policy.ExportInclusion == TimesheetsCommentPolicyDecision.Unknown
            || policy.SupportDiagnostics == TimesheetsCommentPolicyDecision.Unknown)
        {
            errors.Add(new("comment.policy", "unknown", "Comment policy decisions must be explicit."));
        }

        if (policy.RedactionRequirement == TimesheetsCommentRedactionRequirement.Unknown)
        {
            errors.Add(new("comment.policy.redactionRequirement", "unknown", "Comment redaction requirement must be explicit."));
        }

        if (policy.RetentionCategory == TimesheetsEvidenceRetentionCategory.Unknown)
        {
            errors.Add(new("comment.policy.retentionCategory", "unknown", "Comment retention category must be explicit."));
        }
    }

    private static void ValidateSubmission(
        SubmitTimeEntriesForApproval command,
        TimeEntryId timeEntryId,
        TimeEntryState? state,
        PartyReference? submitter,
        TenantReference? tenant,
        DateTimeOffset submittedAtUtc,
        ActivityTypeScope activityTypeScope,
        List<TimesheetsFieldError> errors)
    {
        string prefix = EntryFieldPrefix(timeEntryId);

        if (command.TimeEntrySubmissionId is null || string.IsNullOrWhiteSpace(command.TimeEntrySubmissionId.Value))
        {
            errors.Add(new("timeEntrySubmissionId", "required", "Submission ID is required."));
        }

        if (command.TimeEntryIds is null || command.TimeEntryIds.Count == 0)
        {
            errors.Add(new("timeEntryIds", "required", "At least one Time Entry ID is required."));
        }
        else if (!command.TimeEntryIds.Contains(timeEntryId))
        {
            errors.Add(new($"{prefix}.timeEntryId", "not-in-submission", "Time Entry is not included in the submission command."));
        }

        if (command.SubmissionScope == TimeEntrySubmissionScope.Unknown)
        {
            errors.Add(new("submissionScope", "unknown", "Submission scope is required."));
        }

        if (submitter is null || string.IsNullOrWhiteSpace(submitter.PartyId))
        {
            errors.Add(new("submitter", "required", "Submitter Party reference is required."));
        }

        if (tenant is null || string.IsNullOrWhiteSpace(tenant.TenantId))
        {
            errors.Add(new("tenant", "required", "Tenant reference is required."));
        }

        if (submittedAtUtc == default || submittedAtUtc.Offset != TimeSpan.Zero)
        {
            errors.Add(new("submittedAtUtc", "utc-required", "Submission timestamp must be a valid UTC instant."));
        }

        if (state?.IsRecorded != true)
        {
            errors.Add(new($"{prefix}.timeEntryId", "not-recorded", "Time Entry must be recorded before submission."));
            return;
        }

        if (state.ApprovalState != TimeEntryApprovalState.Draft)
        {
            if (state.ApprovalState == TimeEntryApprovalState.Submitted
                && state.TimeEntrySubmissionId == command.TimeEntrySubmissionId)
            {
                return;
            }

            errors.Add(new($"{prefix}.approvalState", "invalid-transition", "Only Draft Time Entries can be submitted."));
        }

        ValidateRecordedFacts(state, activityTypeScope, prefix, errors);
        ValidateComment(state.Comment, errors);
    }

    private static void ValidateCorrection(
        CorrectRejectedTimeEntry command,
        TimeEntryId timeEntryId,
        TimeEntryState? state,
        PartyReference? correctedBy,
        TenantReference? tenant,
        DateTimeOffset correctedAtUtc,
        ActivityTypeScope activityTypeScope,
        List<TimesheetsFieldError> errors)
    {
        string prefix = EntryFieldPrefix(timeEntryId);

        if (command.TimeEntryCorrectionId is null || string.IsNullOrWhiteSpace(command.TimeEntryCorrectionId.Value))
        {
            errors.Add(new("timeEntryCorrectionId", "required", "Correction ID is required."));
        }

        if (command.TimeEntryId is null || command.TimeEntryId != timeEntryId)
        {
            errors.Add(new($"{prefix}.timeEntryId", "mismatch", "Correction command must target the handled Time Entry."));
        }

        if (correctedBy is null || string.IsNullOrWhiteSpace(correctedBy.PartyId))
        {
            errors.Add(new("correctedBy", "required", "Correction actor Party reference is required."));
        }

        if (tenant is null || string.IsNullOrWhiteSpace(tenant.TenantId))
        {
            errors.Add(new("tenant", "required", "Tenant reference is required."));
        }

        if (correctedAtUtc.Offset != TimeSpan.Zero)
        {
            errors.Add(new("correctedAtUtc", "utc-required", "Correction timestamp must be a UTC instant."));
        }

        if (state?.IsRecorded != true)
        {
            errors.Add(new($"{prefix}.timeEntryId", "not-recorded", "Time Entry must be recorded before correction."));
            return;
        }

        if (state.CorrectionState == TimeEntryCorrectionState.Corrected)
        {
            errors.Add(new($"{prefix}.correctionState", "already-corrected", "A corrected Time Entry cannot receive a different correction."));
            return;
        }

        if (state.ApprovalState != TimeEntryApprovalState.Rejected)
        {
            errors.Add(new($"{prefix}.approvalState", "invalid-transition", "Only Rejected Time Entries can be corrected."));
        }

        if (state.RejectionDecisionId is null && state.TimeEntryApprovalDecisionId is null)
        {
            errors.Add(new($"{prefix}.rejectionDecisionId", "required", "Correction requires rejection decision lineage."));
        }

        if (state.RejectionReason is null)
        {
            errors.Add(new($"{prefix}.rejectionReason", "required", "Correction requires rejection reason lineage."));
        }

        ValidateCorrectionValues(command, activityTypeScope, prefix, errors);
        ValidateAiMetrics(command.AiMetrics, command.ContributorCategory, errors);
        ValidateComment(command.Comment, errors);
    }

    private static void ValidateApprovedCorrection(
        CorrectApprovedTimeEntry command,
        TimeEntryId timeEntryId,
        TimeEntryState? state,
        PartyReference? correctedBy,
        TenantReference? tenant,
        DateTimeOffset correctedAtUtc,
        ActivityTypeScope activityTypeScope,
        List<TimesheetsFieldError> errors)
    {
        string prefix = EntryFieldPrefix(timeEntryId);

        if (command.TimeEntryCorrectionId is null || string.IsNullOrWhiteSpace(command.TimeEntryCorrectionId.Value))
        {
            errors.Add(new("timeEntryCorrectionId", "required", "Correction ID is required."));
        }

        if (command.TimeEntryId is null || command.TimeEntryId != timeEntryId)
        {
            errors.Add(new($"{prefix}.timeEntryId", "mismatch", "Correction command must target the handled Time Entry."));
        }

        if (correctedBy is null || string.IsNullOrWhiteSpace(correctedBy.PartyId))
        {
            errors.Add(new("correctedBy", "required", "Correction actor Party reference is required."));
        }

        if (tenant is null || string.IsNullOrWhiteSpace(tenant.TenantId))
        {
            errors.Add(new("tenant", "required", "Tenant reference is required."));
        }

        if (correctedAtUtc.Offset != TimeSpan.Zero)
        {
            errors.Add(new("correctedAtUtc", "utc-required", "Correction timestamp must be a UTC instant."));
        }

        ValidateCorrectionReason(command.Reason, errors);

        if (state?.IsRecorded != true)
        {
            errors.Add(new($"{prefix}.timeEntryId", "not-recorded", "Time Entry must be recorded before correction."));
            return;
        }

        if (state.CorrectionState == TimeEntryCorrectionState.Corrected)
        {
            errors.Add(new($"{prefix}.correctionState", "already-corrected", "A corrected Time Entry cannot receive a different correction."));
            return;
        }

        if (state.ApprovalState != TimeEntryApprovalState.Approved)
        {
            errors.Add(new($"{prefix}.approvalState", "invalid-transition", "Only Approved Time Entries can receive an approved correction."));
        }

        if (state.LockState != TimeEntryLockState.LockedFromDirectEdit)
        {
            errors.Add(new($"{prefix}.lockState", LockFieldCode(state.LockState), "Approved correction requires direct-edit lock lineage."));
        }

        if (state.TimeEntryApprovalDecisionId is null)
        {
            errors.Add(new($"{prefix}.approvalDecisionId", "required", "Approved correction requires approval decision lineage."));
        }

        ValidateCorrectionValues(command, activityTypeScope, prefix, errors);
        ValidateAiMetrics(command.AiMetrics, command.ContributorCategory, errors);
        ValidateComment(command.Comment, errors);
    }

    private static void ValidateApprovalDecision(
        TimeEntryApprovalDecisionId? decisionId,
        TimeEntryId timeEntryId,
        TimeEntryState? state,
        PartyReference? approver,
        TenantReference? tenant,
        DateTimeOffset decidedAtUtc,
        ApprovalAuthoritySourceAttribution? authoritySource,
        TimeEntryApprovalScope approvalScope,
        ApprovalAuthorityAction expectedAction,
        TimeEntryRejectionReason? reason,
        List<TimesheetsFieldError> errors)
    {
        string prefix = EntryFieldPrefix(timeEntryId);

        if (decisionId is null || string.IsNullOrWhiteSpace(decisionId.Value))
        {
            errors.Add(new("timeEntryApprovalDecisionId", "required", "Approval decision ID is required."));
        }

        if (approver is null || string.IsNullOrWhiteSpace(approver.PartyId))
        {
            errors.Add(new("approver", "required", "Approver Party reference is required."));
        }

        if (tenant is null || string.IsNullOrWhiteSpace(tenant.TenantId))
        {
            errors.Add(new("tenant", "required", "Tenant reference is required."));
        }

        if (decidedAtUtc.Offset != TimeSpan.Zero)
        {
            errors.Add(new("decidedAtUtc", "utc-required", "Approval decision timestamp must be a UTC instant."));
        }

        ValidateAuthoritySource(authoritySource, expectedAction, errors);

        if (approvalScope == TimeEntryApprovalScope.Unknown)
        {
            errors.Add(new("approvalScope", "unknown", "Approval scope is required."));
        }

        if (expectedAction == ApprovalAuthorityAction.EntryRejection)
        {
            ValidateRejectionReason(reason, errors);
        }

        if (state?.IsRecorded != true)
        {
            errors.Add(new($"{prefix}.timeEntryId", "not-recorded", "Time Entry must be recorded before approval."));
            return;
        }

        if (state.ApprovalState is TimeEntryApprovalState.Approved or TimeEntryApprovalState.Rejected)
        {
            if (state.TimeEntryApprovalDecisionId == decisionId
                && state.ApprovalState == ResultingApprovalState(expectedAction))
            {
                return;
            }

            errors.Add(new($"{prefix}.approvalState", "terminal-state", "Approved or Rejected Time Entries cannot receive another approval decision."));
            return;
        }

        if (state.ApprovalState != TimeEntryApprovalState.Submitted)
        {
            errors.Add(new($"{prefix}.approvalState", "invalid-transition", "Only Submitted Time Entries can be approved or rejected."));
        }

        ValidateRecordedFacts(state, state.ActivityTypeScope, prefix, errors);
        ValidateComment(state.Comment, errors);
    }

    private static void ValidateAuthoritySource(
        ApprovalAuthoritySourceAttribution? authoritySource,
        ApprovalAuthorityAction expectedAction,
        List<TimesheetsFieldError> errors)
    {
        if (authoritySource is null)
        {
            errors.Add(new("authoritySource", "required", "Approval authority source is required."));
            return;
        }

        if (authoritySource.Action == ApprovalAuthorityAction.Unknown)
        {
            errors.Add(new("authoritySource.action", "unknown", "Approval authority action is required."));
        }
        else if (authoritySource.Action != expectedAction)
        {
            errors.Add(new("authoritySource.action", "mismatch", "Approval authority action does not match the decision."));
        }

        if (authoritySource.Source == ApprovalAuthoritySource.Unknown)
        {
            errors.Add(new("authoritySource.source", "unknown", "Approval authority source is required."));
        }

        if (authoritySource.DecisionState == ApprovalAuthorityDecisionState.Unknown)
        {
            errors.Add(new("authoritySource.decisionState", "unknown", "Approval authority decision state is required."));
        }
        else if (authoritySource.DecisionState != ApprovalAuthorityDecisionState.Allowed)
        {
            errors.Add(new("authoritySource.decisionState", "not-allowed", "Approval authority must allow the decision."));
        }

        if (string.IsNullOrWhiteSpace(authoritySource.PolicyKey))
        {
            errors.Add(new("authoritySource.policyKey", "required", "Approval authority policy key is required."));
        }

        if (string.IsNullOrWhiteSpace(authoritySource.PolicyVersion))
        {
            errors.Add(new("authoritySource.policyVersion", "required", "Approval authority policy version is required."));
        }

        if (authoritySource.Freshness is null)
        {
            errors.Add(new("authoritySource.freshness", "required", "Approval authority freshness is required."));
        }
    }

    private static void ValidateExternalConfirmation(
        ConfirmExternalTimeEntry command,
        TimeEntryState? state,
        TenantReference? tenant,
        DateTimeOffset confirmedAtUtc,
        List<TimesheetsFieldError> errors)
    {
        if (command.TimeEntryId is null || string.IsNullOrWhiteSpace(command.TimeEntryId.Value))
        {
            errors.Add(new("timeEntryId", "required", "Time Entry ID is required."));
        }

        if (command.Contributor is null || string.IsNullOrWhiteSpace(command.Contributor.PartyId))
        {
            errors.Add(new("contributor", "required", "Contributor Party reference is required."));
        }

        if (command.Source is null
            || string.IsNullOrWhiteSpace(command.Source.SourceSystem)
            || string.IsNullOrWhiteSpace(command.Source.ExternalRequestId))
        {
            errors.Add(new("source", "required", "External confirmation source metadata is required."));
        }

        if (tenant is null || string.IsNullOrWhiteSpace(tenant.TenantId))
        {
            errors.Add(new("tenant", "required", "Tenant reference is required."));
        }

        if (confirmedAtUtc == default || confirmedAtUtc.Offset != TimeSpan.Zero)
        {
            errors.Add(new("confirmedAtUtc", "utc-required", "Confirmation timestamp must be a valid UTC instant."));
        }

        if (state?.IsRecorded != true)
        {
            errors.Add(new("timeEntryId", "not-recorded", "Time Entry must be recorded before external confirmation."));
            return;
        }

        if (state.TimeEntryId != command.TimeEntryId)
        {
            errors.Add(new("timeEntryId", "mismatch", "Confirmation Time Entry ID must match the recorded Time Entry."));
        }

        if (state.Target is null
            || state.Target.TargetKind is not (TimeEntryTargetKind.Project or TimeEntryTargetKind.Work)
            || string.IsNullOrWhiteSpace(state.Target.TargetId))
        {
            errors.Add(new("target", "required", "Recorded Time Entry target reference is required."));
        }

        if (!CanConfirmExternally(state))
        {
            errors.Add(new("contributorCategory", "external-required", "External confirmation requires an external contributor Time Entry."));
        }

        if (state.Contributor != command.Contributor)
        {
            errors.Add(new("contributor", "mismatch", "Confirmation contributor must match the recorded Time Entry contributor."));
        }
    }

    private static void ValidatePriorConfirmation(
        ConfirmExternalTimeEntry command,
        TimeEntryState state,
        TenantReference? tenant,
        bool allowMagicLinkReconfirmation,
        List<TimesheetsFieldError> errors)
    {
        if (state.ContributorConfirmationSource is null && state.ConfirmedContributor is null
            && state.ConfirmationTenant is null && state.ConfirmedAtUtc is null)
        {
            return;
        }

        if (state.ContributorConfirmationSource is null)
        {
            errors.Add(new("source", "required", "Recorded confirmation must have an external source."));
        }
        else if (state.ContributorConfirmationSource != command.Source
            && !(allowMagicLinkReconfirmation
                && string.Equals(state.ContributorConfirmationSource.SourceSystem, "magic-link", StringComparison.Ordinal)))
        {
            errors.Add(new("source", "already-confirmed", "Time Entry is already confirmed with a different external source."));
        }

        if (state.ConfirmedContributor is null || state.ConfirmedContributor != command.Contributor)
        {
            errors.Add(new("contributor", "already-confirmed-contributor-mismatch", "Confirmation contributor must match the previously confirmed contributor."));
        }

        if (state.ConfirmationTenant is null || state.ConfirmationTenant != tenant)
        {
            errors.Add(new("tenant", "mismatch", "Confirmation tenant must match the recorded confirmation tenant."));
        }

        if (state.ConfirmedAtUtc is not { } confirmed || confirmed == default || confirmed.Offset != TimeSpan.Zero)
        {
            errors.Add(new("confirmedAtUtc", "utc-required", "Recorded confirmation must have a valid UTC instant."));
        }
    }

    private static void ValidateExternalAdjustment(
        AdjustTimeThroughMagicLink command,
        TimeEntryState? state,
        TenantReference? tenant,
        PartyReference? contributor,
        TimeEntryId? timeEntryId,
        TimeEntryTargetReference? target,
        DateTimeOffset adjustedAtUtc,
        ActivityTypeScope activityTypeScope,
        ExternalContributionSource? source,
        List<TimesheetsFieldError> errors)
    {
        if (timeEntryId is null || string.IsNullOrWhiteSpace(timeEntryId.Value))
        {
            errors.Add(new("timeEntryId", "required", "Time Entry ID is required."));
        }

        if (target is null)
        {
            errors.Add(new("target", "required", "Target reference is required."));
        }

        if (contributor is null || string.IsNullOrWhiteSpace(contributor.PartyId))
        {
            errors.Add(new("contributor", "required", "Contributor Party reference is required."));
        }

        if (tenant is null || string.IsNullOrWhiteSpace(tenant.TenantId))
        {
            errors.Add(new("tenant", "required", "Tenant reference is required."));
        }

        if (source is null
            || string.IsNullOrWhiteSpace(source.SourceSystem)
            || string.IsNullOrWhiteSpace(source.ExternalRequestId))
        {
            errors.Add(new("source", "required", "External adjustment source metadata is required."));
        }

        if (adjustedAtUtc == default || adjustedAtUtc.Offset != TimeSpan.Zero)
        {
            errors.Add(new("adjustedAtUtc", "utc-required", "Adjustment timestamp must be a valid UTC instant."));
        }

        if (command.ActivityTypeId is null || string.IsNullOrWhiteSpace(command.ActivityTypeId.Value))
        {
            errors.Add(new("activityTypeId", "required", "Activity Type ID is required."));
        }

        if (activityTypeScope == ActivityTypeScope.Unknown)
        {
            errors.Add(new("activityTypeScope", "unknown", "Activity Type scope is required."));
        }

        if (command.DurationMinutes <= 0)
        {
            errors.Add(new("durationMinutes", "positive", "Duration must be a positive whole-minute value."));
        }

        if (command.BillableState == BillableState.Unknown)
        {
            errors.Add(new("billableState", "unknown", "Billable state is required."));
        }

        ValidateComment(command.Comment, errors);

        if (state?.IsRecorded != true)
        {
            errors.Add(new("timeEntryId", "not-recorded", "Time Entry must be recorded before external adjustment."));
            return;
        }

        if (state.ApprovalState != TimeEntryApprovalState.Draft)
        {
            errors.Add(new("approvalState", "invalid-transition", "Only Draft Time Entries can be adjusted through a magic link."));
        }

        if (state.ContributorCategory != ContributorCategory.ExternalContributor)
        {
            errors.Add(new("contributorCategory", "external-required", "External adjustment requires an external contributor Time Entry."));
        }

        if (state.CorrectionState != TimeEntryCorrectionState.None)
        {
            errors.Add(new("correctionState", "already-corrected", "Corrected Time Entries cannot be adjusted through a magic link."));
        }

        if (state.IsLockedFromDirectEdit)
        {
            errors.Add(new("lockState", LockFieldCode(state.LockState), "Locked Time Entries cannot be adjusted through a magic link."));
        }

        if (state.TimeEntryId != timeEntryId)
        {
            errors.Add(new("timeEntryId", "mismatch", "Adjustment scope must match the recorded Time Entry."));
        }

        if (state.Contributor != contributor)
        {
            errors.Add(new("contributor", "mismatch", "Adjustment contributor must match the recorded Time Entry contributor."));
        }

        if (state.Target != target)
        {
            errors.Add(new("target", "mismatch", "Adjustment target must match the recorded Time Entry target."));
        }
    }

    private static void ValidateRejectionReason(
        TimeEntryRejectionReason? reason,
        List<TimesheetsFieldError> errors)
    {
        if (reason is null)
        {
            errors.Add(new("reason", "required", "Rejection reason is required."));
            return;
        }

        if (string.IsNullOrWhiteSpace(reason.Value))
        {
            errors.Add(new("reason", "blank", "Rejection reason cannot be blank."));
        }

        if (reason.Value.Length > TimeEntryRejectionReason.MaxLength)
        {
            errors.Add(new("reason", "too-long", "Rejection reason exceeds the maximum supported length."));
        }
    }

    private static void ValidateCorrectionReason(
        TimeEntryCorrectionReason? reason,
        List<TimesheetsFieldError> errors)
    {
        if (reason is null)
        {
            errors.Add(new("reason", "required", "Correction reason is required."));
            return;
        }

        if (string.IsNullOrWhiteSpace(reason.Value))
        {
            errors.Add(new("reason", "blank", "Correction reason cannot be blank."));
        }

        if (reason.Value.Length > TimeEntryCorrectionReason.MaxLength)
        {
            errors.Add(new("reason", "too-long", "Correction reason exceeds the maximum supported length."));
        }
    }

    private static bool IsDuplicateDecision(
        TimeEntryState? state,
        TimeEntryApprovalDecisionId? decisionId,
        TimeEntryApprovalState resultingState)
        => state?.ApprovalState == resultingState
            && state.TimeEntryApprovalDecisionId == decisionId;

    private static TimeEntryApprovalState ResultingApprovalState(ApprovalAuthorityAction action)
        => action == ApprovalAuthorityAction.EntryApproval
            ? TimeEntryApprovalState.Approved
            : TimeEntryApprovalState.Rejected;

    private static void ValidateRecordedFacts(
        TimeEntryState state,
        ActivityTypeScope activityTypeScope,
        string prefix,
        List<TimesheetsFieldError> errors)
    {
        if (state.TimeEntryId is null || string.IsNullOrWhiteSpace(state.TimeEntryId.Value))
        {
            errors.Add(new($"{prefix}.timeEntryId", "required", "Time Entry ID is required."));
        }

        if (state.Target is null)
        {
            errors.Add(new($"{prefix}.target", "required", "Target reference is required."));
        }

        if (state.Contributor is null || string.IsNullOrWhiteSpace(state.Contributor.PartyId))
        {
            errors.Add(new($"{prefix}.contributor", "required", "Contributor Party reference is required."));
        }

        if (state.ActivityTypeId is null || string.IsNullOrWhiteSpace(state.ActivityTypeId.Value))
        {
            errors.Add(new($"{prefix}.activityTypeId", "required", "Activity Type ID is required."));
        }

        if (activityTypeScope == ActivityTypeScope.Unknown)
        {
            errors.Add(new($"{prefix}.activityTypeScope", "unknown", "Activity Type scope is required."));
        }

        if (state.DurationMinutes <= 0)
        {
            errors.Add(new($"{prefix}.durationMinutes", "positive", "Duration must be a positive whole-minute value."));
        }

        if (state.BillableState == BillableState.Unknown)
        {
            errors.Add(new($"{prefix}.billableState", "unknown", "Billable state is required."));
        }

        if (state.ContributorCategory == ContributorCategory.Unknown)
        {
            errors.Add(new($"{prefix}.contributorCategory", "unknown", "Contributor category is required."));
        }
    }

    private static void ValidateCorrectionValues(
        CorrectRejectedTimeEntry command,
        ActivityTypeScope activityTypeScope,
        string prefix,
        List<TimesheetsFieldError> errors)
    {
        if (command.Target is null)
        {
            errors.Add(new($"{prefix}.target", "required", "Target reference is required."));
        }
        else if (command.Target.TargetKind is not (TimeEntryTargetKind.Project or TimeEntryTargetKind.Work))
        {
            errors.Add(new($"{prefix}.target.targetKind", "invalid", "Target kind must be Project or Work."));
        }

        if (command.Contributor is null || string.IsNullOrWhiteSpace(command.Contributor.PartyId))
        {
            errors.Add(new($"{prefix}.contributor", "required", "Contributor Party reference is required."));
        }

        if (command.ActivityTypeId is null || string.IsNullOrWhiteSpace(command.ActivityTypeId.Value))
        {
            errors.Add(new($"{prefix}.activityTypeId", "required", "Activity Type ID is required."));
        }

        if (activityTypeScope == ActivityTypeScope.Unknown)
        {
            errors.Add(new($"{prefix}.activityTypeScope", "unknown", "Activity Type scope is required."));
        }

        if (command.DurationMinutes <= 0)
        {
            errors.Add(new($"{prefix}.durationMinutes", "positive", "Duration must be a positive whole-minute value."));
        }

        if (command.BillableState == BillableState.Unknown)
        {
            errors.Add(new($"{prefix}.billableState", "unknown", "Billable state is required."));
        }

        if (command.ContributorCategory == ContributorCategory.Unknown)
        {
            errors.Add(new($"{prefix}.contributorCategory", "unknown", "Contributor category is required."));
        }
    }

    private static void ValidateCorrectionValues(
        CorrectApprovedTimeEntry command,
        ActivityTypeScope activityTypeScope,
        string prefix,
        List<TimesheetsFieldError> errors)
    {
        if (command.Target is null)
        {
            errors.Add(new($"{prefix}.target", "required", "Target reference is required."));
        }
        else if (command.Target.TargetKind is not (TimeEntryTargetKind.Project or TimeEntryTargetKind.Work))
        {
            errors.Add(new($"{prefix}.target.targetKind", "invalid", "Target kind must be Project or Work."));
        }

        if (command.Contributor is null || string.IsNullOrWhiteSpace(command.Contributor.PartyId))
        {
            errors.Add(new($"{prefix}.contributor", "required", "Contributor Party reference is required."));
        }

        if (command.ActivityTypeId is null || string.IsNullOrWhiteSpace(command.ActivityTypeId.Value))
        {
            errors.Add(new($"{prefix}.activityTypeId", "required", "Activity Type ID is required."));
        }

        if (activityTypeScope == ActivityTypeScope.Unknown)
        {
            errors.Add(new($"{prefix}.activityTypeScope", "unknown", "Activity Type scope is required."));
        }

        if (command.DurationMinutes <= 0)
        {
            errors.Add(new($"{prefix}.durationMinutes", "positive", "Duration must be a positive whole-minute value."));
        }

        if (command.BillableState == BillableState.Unknown)
        {
            errors.Add(new($"{prefix}.billableState", "unknown", "Billable state is required."));
        }

        if (command.ContributorCategory == ContributorCategory.Unknown)
        {
            errors.Add(new($"{prefix}.contributorCategory", "unknown", "Contributor category is required."));
        }
    }

    private static TimeEntryCorrectionValues ToCorrectionValues(TimeEntryState state)
        => new(
            state.Target!,
            state.Contributor!,
            state.ActivityTypeId!,
            state.ServiceDate,
            state.DurationMinutes,
            state.BillableState,
            state.ContributorCategory,
            state.AiMetrics)
        {
            ActivityTypeScope = state.ActivityTypeScope,
            Comment = state.Comment
        };

    private static TimeEntryCorrectionValues ToCorrectionValues(
        CorrectRejectedTimeEntry command,
        ActivityTypeScope activityTypeScope)
        => new(
            command.Target,
            command.Contributor,
            command.ActivityTypeId,
            command.ServiceDate,
            command.DurationMinutes,
            command.BillableState,
            command.ContributorCategory,
            command.AiMetrics)
        {
            ActivityTypeScope = activityTypeScope,
            Comment = command.Comment
        };

    private static TimeEntryCorrectionValues ToCorrectionValues(
        CorrectApprovedTimeEntry command,
        ActivityTypeScope activityTypeScope)
        => new(
            command.Target,
            command.Contributor,
            command.ActivityTypeId,
            command.ServiceDate,
            command.DurationMinutes,
            command.BillableState,
            command.ContributorCategory,
            command.AiMetrics)
        {
            ActivityTypeScope = activityTypeScope,
            Comment = command.Comment
        };

    private static TimeEntryCorrectionValues ToAdjustmentValues(
        AdjustTimeThroughMagicLink command,
        TimeEntryState state,
        TimeEntryTargetReference target,
        PartyReference contributor,
        ActivityTypeScope activityTypeScope)
        => new(
            target,
            contributor,
            command.ActivityTypeId,
            command.ServiceDate,
            command.DurationMinutes,
            command.BillableState,
            ContributorCategory.ExternalContributor,
            state.AiMetrics)
        {
            ActivityTypeScope = activityTypeScope,
            Comment = command.Comment
        };

    private static bool MatchesCorrectionValues(
        TimeEntryState state,
        TimeEntryCorrectionValues expected)
    {
        TimeEntryCorrectionValues? recorded = state.CorrectedValues;
        // Legacy corrections did not record scope. Treat that absence as compatible when every
        // recorded value matches so a retry remains a no-op; never infer or repair historical scope
        // from the caller's current server-resolved value.
        if (recorded is null
            || (recorded.ActivityTypeScope is { } recordedScope
                && recordedScope != expected.ActivityTypeScope))
        {
            return false;
        }

        return recorded with { ActivityTypeScope = null }
            == expected with { ActivityTypeScope = null };
    }

    private static string EntryFieldPrefix(TimeEntryId timeEntryId)
        => $"entries[{timeEntryId.Value}]";

    private static TimesheetsDomainResult Reject(
        TimesheetsRejectionCode code,
        string message,
        IReadOnlyList<TimesheetsFieldError> errors)
        => TimesheetsDomainResult.Rejection([
            new(code, message, errors)
        ]);

    private static TimesheetsDomainResult RejectLocked(TimeEntryId timeEntryId, TimeEntryLockState lockState)
        => Reject(
            TimesheetsRejectionCode.TimeEntryLocked,
            "Time Entry is locked from direct edits.",
            [
                new(
                    $"{EntryFieldPrefix(timeEntryId)}.lockState",
                    LockFieldCode(lockState),
                    "Time Entry is locked from direct edits.")
            ]);

    private static string LockFieldCode(TimeEntryLockState lockState)
        => lockState == TimeEntryLockState.SupersededLocked
            ? "superseded-locked"
            : "locked-from-direct-edit";
}
