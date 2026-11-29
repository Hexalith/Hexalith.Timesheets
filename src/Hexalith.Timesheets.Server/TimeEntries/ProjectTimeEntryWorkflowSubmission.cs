using System.Text.Json;

using Hexalith.EventStore.Contracts.Commands;
using Hexalith.Timesheets.Contracts;
using Hexalith.Timesheets.Contracts.Commands.TimeEntries;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.ApprovedTimeLedger;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.Exports;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.TimeEntries.Commands;

using Microsoft.Extensions.Logging;

namespace Hexalith.Timesheets.Server.TimeEntries;

/// <summary>Submits one authenticated Project lifecycle intent and verifies EventStore completion.</summary>
public sealed class ProjectTimeEntryWorkflowSubmission(
    ITimesheetsAccessGuard accessGuard, IApprovedTimeLedgerProjectionReader ledgerReader,
    MagicLinkDurableSubmissionService durableSubmission, ILogger<ProjectTimeEntryWorkflowSubmission>? logger = null)
{
    /// <summary>Submits a single-owner workflow command keyed by the authenticated caller and exact intent.</summary>
    public async Task<ProjectTimeEntrySubmissionOutcome> SubmitAsync(
        TimesheetsRequestContext context, TimeEntryId owner, object command, string requestKey, CancellationToken cancellationToken)
    {
        if (!context.IsProjectWorkflow || context.Tenant is null || context.Actor is null || owner is null
            || ApprovedTimeExportReceipt.IsReceiptOwner(owner.Value)
            || owner.Value.Length > 256 || !char.IsAsciiLetterOrDigit(owner.Value[0])
            || !char.IsAsciiLetterOrDigit(owner.Value[^1]) || owner.Value.Any(character => !char.IsAsciiLetterOrDigit(character)
                && character is not ('.' or '_' or '-'))
            || string.IsNullOrWhiteSpace(requestKey) || requestKey.Length > 128)
        {
            return Refuse("submission-input");
        }

        object? intent = command switch
        {
            RecordTimeEntry record when record.TimeEntryId == owner => new CommitProjectTimeEntryRecord(record, context.Tenant, context.Actor),
            SubmitTimeEntriesForApproval { TimeEntryIds: [var submitted] } submit when submitted == owner =>
                new CommitProjectTimeEntrySubmit(submit, context.Tenant, context.Actor),
            ApproveTimeEntry approve when approve.TimeEntryId == owner => new CommitProjectTimeEntryApprove(approve, context.Tenant, context.Actor),
            CorrectApprovedTimeEntry correct when correct.TimeEntryId == owner => new CommitProjectTimeEntryCorrect(correct, context.Tenant, context.Actor),
            _ => null
        };
        if (intent is null)
        {
            return Refuse("submission-intent");
        }

        try
        {
            var admission = new TimesheetsAuthorizationRequest(context, TimesheetsOperation.Command);
            if (!(await accessGuard.AuthorizeAsync(admission, cancellationToken).ConfigureAwait(false)).IsAuthorized)
            {
                return Refuse("submission-authorization");
            }

            if (!await ledgerReader.IsDeliveryAvailableAsync(context, cancellationToken).ConfigureAwait(false))
            {
                return Refuse("ledger-delivery");
            }
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return Refuse("submission-admission");
        }

        Type commandType = intent.GetType();
        string identity = JsonSerializer.Serialize(new { requestKey, owner, commandType.FullName, intent }, JsonSerializerOptions.Web);
        string messageId = MagicLinkDurableSubmissionService.CreateMessageId(identity);
        string tenant = context.Tenant.TenantId;
        try
        {
            DurableSubmissionObservation observation = await durableSubmission.SubmitAndReadStatusWithPreflightAsync(
                messageId, tenant, owner.Value, intent, commandType, cancellationToken).ConfigureAwait(false);
            if (observation.SubmitRefused)
            {
                return Refuse("submission-refused");
            }

            CommandStatusQueryResponse? status = observation.Status;
            if (MagicLinkDurableSubmissionService.HasCommittedStatus(
                status, messageId, tenant, owner.Value, 1, allowMissingSequence: true))
            {
                ProjectWorkflowLog.Accepted(logger, "committed");
                return ProjectTimeEntrySubmissionOutcome.Committed;
            }

            bool exactStatus = status is not null && status.MessageId == messageId && status.TenantId == tenant
                && status.Domain == TimesheetsDomain.Name && status.AggregateId == owner.Value;
            if (MagicLinkDurableSubmissionService.HasCommittedStatus(
                status, messageId, tenant, owner.Value, 0, allowMissingSequence: true)
                || exactStatus && status is { IsRejected: true })
            {
                return Refuse("owner-no-change");
            }

            if (exactStatus && status is
                {
                    Status: nameof(CommandStatus.PublishFailed), StatusCode: (int)CommandStatus.PublishFailed,
                    EventCount: 1, RejectionEventType: null, CommittedEventSequence: null or > 0
                })
            {
                // EventStore enters PublishFailed only after persisting this command's events.
                ProjectWorkflowLog.Withheld(logger, "committed-publication-failed");
                return ProjectTimeEntrySubmissionOutcome.Committed;
            }

            if (exactStatus && status is
                { Status: nameof(CommandStatus.PublishFailed), StatusCode: (int)CommandStatus.PublishFailed, Retryable: not true }
                or { Status: nameof(CommandStatus.Completed), StatusCode: (int)CommandStatus.Completed }
                or { Status: nameof(CommandStatus.TimedOut), StatusCode: (int)CommandStatus.TimedOut }
                or { Status: nameof(CommandStatus.Rejected), StatusCode: (int)CommandStatus.Rejected, Retryable: not true })
            {
                ProjectWorkflowLog.Withheld(logger, "terminal-outcome-unknown");
                return ProjectTimeEntrySubmissionOutcome.TerminalOutcomeUnknown;
            }

            ProjectWorkflowLog.Withheld(logger, "indeterminate-commit");
            return ProjectTimeEntrySubmissionOutcome.Indeterminate;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            ProjectWorkflowLog.Withheld(logger, "indeterminate-commit");
            return ProjectTimeEntrySubmissionOutcome.Indeterminate;
        }
    }

    private ProjectTimeEntrySubmissionOutcome Refuse(string gate)
    {
        ProjectWorkflowLog.Withheld(logger, gate);
        return ProjectTimeEntrySubmissionOutcome.Refused;
    }
}
