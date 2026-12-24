using System.Text.Json;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.Timesheets.Contracts;
using Hexalith.Timesheets.Contracts.Commands.ExternalContributions;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Policies;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.Policies;
using Hexalith.Timesheets.Server.Runtime;
using Hexalith.Timesheets.Server.TimeEntries.Commands;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hexalith.Timesheets.Server.TimeEntries;

/// <summary>Submits an external recording to its EventStore owner and verifies the stored batch.</summary>
/// <param name="gateway">The workload gateway used for recording commands and readback.</param>
/// <param name="durableSubmission">The bounded submission and readback service.</param>
/// <param name="policy">The external recording policy.</param>
/// <param name="commentIssuer">Optional issuer of server-owned publication decisions.</param>
/// <param name="pollingOptions">Optional polling and readback limits.</param>
/// <param name="logger">Optional outcome logger.</param>
/// <param name="clock">Optional clock for deadlines.</param>
public sealed class TimeEntryRecordSubmissionService(
    IEventStoreGatewayClient gateway,
    MagicLinkDurableSubmissionService durableSubmission,
    ExternalContributionPolicyOptions policy,
    TimeEntryCommentPublicationIssuer? commentIssuer = null,
    IOptions<MagicLinkSubmissionPollingOptions>? pollingOptions = null,
    ILogger<TimeEntryRecordSubmissionService>? logger = null,
    TimeProvider? clock = null)
{
    private const int RecoveryPageSize = 100;
    private const int MaxRecoveryPages = 64;
    private const int MaxRecoveryEvents = 5_000;
    private const long MaxRecoveryPayloadBytes = 16 * 1024 * 1024;

    private static readonly JsonSerializerOptions _strictJsonOptions = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true
    };

    private readonly MagicLinkSubmissionPollingOptions _polling = pollingOptions is null
        ? durableSubmission.PollingOptions
        : MagicLinkDurableSubmissionService.SnapshotPollingOptions(pollingOptions);
    private readonly TimeProvider _clock = clock ?? durableSubmission.Clock;
    private readonly TimeEntryCommentPublicationIssuer _commentIssuer = commentIssuer
        ?? new TimeEntryCommentPublicationIssuer();

    /// <summary>Gets the server guard for recording and retries. An unconfigured service refuses access.</summary>
    internal ITimesheetsAccessGuard? AccessGuard { get; init; }

    /// <summary>Creates a recording service with the existing submission coordinator's polling limits and clock.</summary>
    public TimeEntryRecordSubmissionService(
        IEventStoreGatewayClient gateway,
        MagicLinkDurableSubmissionService durableSubmission,
        ExternalContributionPolicyOptions policy,
        TimeEntryCommentPublicationIssuer? commentIssuer)
        : this(gateway, durableSubmission, policy, commentIssuer, null, null, null)
    {
    }

    /// <summary>Returns true only after verifying completion and the exact recording batch on the owner stream.</summary>
    public async Task<bool> SubmitAsync(
        TimesheetsRequestContext context,
        SubmitExternalTimeEntry? command,
        DateTimeOffset submittedAtUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        if (context.Tenant is null
            || string.IsNullOrWhiteSpace(context.Tenant.TenantId)
            || context.Actor is null
            || string.IsNullOrWhiteSpace(context.Actor.PartyId)
            || command?.TimeEntryId is null
            || string.IsNullOrWhiteSpace(command.TimeEntryId.Value)
            || command.Target is null
            || command.Target.TargetKind is not (TimeEntryTargetKind.Project or TimeEntryTargetKind.Work)
            || string.IsNullOrWhiteSpace(command.Target.TargetId)
            || command.Contributor is null
            || string.IsNullOrWhiteSpace(command.Contributor.PartyId)
            || command.ActivityTypeId is null
            || string.IsNullOrWhiteSpace(command.ActivityTypeId.Value)
            || command.ServiceDate == default
            || command.DurationMinutes <= 0
            || command.BillableState is not (BillableState.Billable or BillableState.NonBillable)
            || command.Source is null
            || string.IsNullOrWhiteSpace(command.Source.SourceSystem)
            || string.IsNullOrWhiteSpace(command.Source.ExternalRequestId)
            || submittedAtUtc == default
            || submittedAtUtc.Offset != TimeSpan.Zero)
        {
            return RecordAndReturn(false, ExternalRecordingLog.PolicyRefusal);
        }

        long started = _clock.GetTimestamp();
        using CancellationTokenSource timeout = new(_polling.Timeout, _clock);
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        TimeEntryComment? expectedComment;
        try
        {
            if (AccessGuard is null)
            {
                return RecordAndReturn(false, ExternalRecordingLog.PolicyRefusal);
            }

            var request = new TimesheetsAuthorizationRequest(context, TimesheetsOperation.Command)
            {
                Contributor = command.Contributor,
                Project = command.Target.TargetKind == TimeEntryTargetKind.Project ? new(command.Target.TargetId) : null,
                Work = command.Target.TargetKind == TimeEntryTargetKind.Work ? new(command.Target.TargetId) : null
            };
            TimesheetsAuthorizationDecision decision = await AccessGuard.AuthorizeAsync(request, deadline.Token)
                .AsTask().WaitAsync(deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            if (!decision.IsAuthorized)
            {
                return RecordAndReturn(false, ExternalRecordingLog.PolicyRefusal);
            }

            expectedComment = _commentIssuer.Issue(context, command.Comment, evaluateFinance: false);
            deadline.Token.ThrowIfCancellationRequested();
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return RecordAndReturn(false, ExternalRecordingLog.PolicyRefusal);
        }

        CommitTimeEntryRecord intent = new(command, context.Tenant, context.Actor, submittedAtUtc);
        string tenant = context.Tenant.TenantId;
        string aggregateId = command.TimeEntryId.Value;
        string messageId = MagicLinkDurableSubmissionService.CreateMessageId(
            JsonSerializer.Serialize(new[]
            {
                "record", tenant, context.Actor.PartyId, aggregateId,
                command.Source.SourceSystem, command.Source.ExternalRequestId
            }));
        int expectedCount = policy.InitialApprovalState == TimeEntryApprovalState.Submitted ? 2 : 1;
        (IReadOnlyList<StreamReadEvent>? Batch, long LatestSequence) prior = default;

        async Task<bool> ObservePriorBatchAsync(CancellationToken token)
        {
            prior = await ReadOwnerBatchAsync(intent, messageId, expectedCount, expectedComment,
                allowLegacyComment: true, beforeSubmit: true, priorHead: 0, token).ConfigureAwait(false);
            return prior.Batch is not null;
        }

        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            DurableSubmissionObservation observation =
                await durableSubmission.SubmitAndReadStatusWithPreflightAsync(
                    messageId, tenant, aggregateId, intent, typeof(CommitTimeEntryRecord), cancellationToken,
                    deadline, _polling, _clock, started, enforceRecordingStatus: true,
                    beforeRecordingSubmit: command.Comment is null ? null : ObservePriorBatchAsync)
                    .ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            CommandStatusQueryResponse? status = observation.Status;
            if (observation.SubmitRefused || IsRejectedStatus(status, messageId, tenant, aggregateId))
            {
                return RecordAndReturn(false, ExternalRecordingLog.PolicyRefusal);
            }

            if (status?.CorrelationId != messageId
                || !MagicLinkDurableSubmissionService.HasCommittedStatus(
                    status, messageId, tenant, aggregateId, expectedCount, allowMissingSequence: true))
            {
                return RecordAndReturn(false, ExternalRecordingLog.IndeterminateCommit);
            }

            bool retained = prior.Batch is { Count: > 0 };
            bool allowLegacyComment = observation.WasCompletedAtPreflight || retained;
            IReadOnlyList<StreamReadEvent>? verified;
            if (status!.CommittedEventSequence is long lastSequence && !retained)
            {
                StreamReadPage page = await ReadCommittedRecordPageAsync(
                    new StreamReadRequest(tenant, TimesheetsEventStoreIntegration.DomainName, aggregateId,
                        FromSequence: lastSequence - expectedCount, PageSize: expectedCount),
                    lastSequence, deadline.Token).ConfigureAwait(false);
                verified = MatchesCommittedBatch(page.Events, intent, messageId, lastSequence, expectedComment, allowLegacyComment)
                    ? page.Events : null;
            }
            else
            {
                // A sequence identifies the batch but cannot rule out conflicting evidence elsewhere in the history.
                (verified, _) = await ReadOwnerBatchAsync(intent, messageId, expectedCount, expectedComment,
                    allowLegacyComment, beforeSubmit: false, retained ? prior.LatestSequence : 0, deadline.Token)
                    .ConfigureAwait(false);
            }
            bool matches = verified is not null
                && (status.CommittedEventSequence is null || verified[^1].SequenceNumber == status.CommittedEventSequence)
                && (prior.Batch is not { Count: > 0 } || SameBatch(prior.Batch, verified));
            deadline.Token.ThrowIfCancellationRequested();
            if (!matches)
            {
                return RecordAndReturn(false, ExternalRecordingLog.IndeterminateCommit);
            }

            return RecordAndReturn(true, observation.WasPresentAtPreflight ? ExternalRecordingLog.AlreadyRecorded : ExternalRecordingLog.Committed);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return RecordAndReturn(false, ExternalRecordingLog.IndeterminateCommit);
        }
    }

    // An empty batch means the command was absent before dispatch. Null means the evidence could not be verified.
    private async Task<(IReadOnlyList<StreamReadEvent>? Batch, long LatestSequence)> ReadOwnerBatchAsync(
        CommitTimeEntryRecord intent, string messageId, int expectedCount, TimeEntryComment? expectedComment,
        bool allowLegacyComment, bool beforeSubmit, long priorHead, CancellationToken deadlineToken)
    {
        var request = new StreamReadRequest(intent.Tenant.TenantId, TimesheetsEventStoreIntegration.DomainName,
            intent.Command.TimeEntryId.Value, PageSize: RecoveryPageSize);
        var batch = new List<StreamReadEvent>(expectedCount);
        long latestSequence = priorHead;
        bool verifyHistory = beforeSubmit || priorHead > 0;
        HashSet<string>? prefixIds = verifyHistory ? new(StringComparer.Ordinal) : null;
        int totalEvents = 0;
        long payloadBytes = 0;
        for (int pageNumber = 0; pageNumber < MaxRecoveryPages; pageNumber++)
        {
            deadlineToken.ThrowIfCancellationRequested();
            if (totalEvents >= MaxRecoveryEvents || payloadBytes >= MaxRecoveryPayloadBytes)
            {
                return default;
            }

            // Keep the same cursor, head and allowances across transient reads.
            request = request with { PageSize = Math.Min(RecoveryPageSize, MaxRecoveryEvents - totalEvents) };
            StreamReadPage page;
            try
            {
                page = await MagicLinkDurableSubmissionService.ReadStoredEventsAsync(
                    gateway, request, _polling.ReadbackTimeout, _clock, deadlineToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (beforeSubmit && request.FromSequence == 0 && IsMissingStream(exception))
            {
                return ([], 0);
            }
            catch (Exception exception) when (IsMissingStream(exception)
                || MagicLinkDurableSubmissionService.IsRetryableGatewayFailure(exception, deadlineToken, includeAllServerErrors: true))
            {
                await Task.Delay(_polling.PollInterval, _clock, deadlineToken).ConfigureAwait(false);
                continue;
            }

            long lastRead = ValidatePage(request, page);
            if (page.Metadata.LatestSequence < latestSequence)
            {
                throw new InvalidOperationException("The owner stream page regressed.");
            }

            latestSequence = page.Metadata.LatestSequence;
            totalEvents += page.Events.Count;
            payloadBytes += page.Events.Sum(static stored => stored.Payload.LongLength);
            if (totalEvents > MaxRecoveryEvents || payloadBytes > MaxRecoveryPayloadBytes)
            {
                throw new InvalidOperationException("The owner stream recovery read allowance was exhausted.");
            }

            foreach (StreamReadEvent stored in page.Events)
            {
                bool sharesLineage = stored.CorrelationId == messageId || stored.CausationId == messageId;
                if (batch.Count == expectedCount)
                {
                    if (sharesLineage || batch.Any(item => item.MessageId == stored.MessageId))
                    {
                        return default;
                    }

                    if (!verifyHistory)
                    {
                        return (batch, latestSequence);
                    }

                    // Both scans of retained evidence must reach the end of the stream.
                    continue;
                }

                if (batch.Count == 0 && !sharesLineage)
                {
                    prefixIds?.Add(stored.MessageId);
                    continue;
                }

                if (stored.UserId != intent.Actor.PartyId
                    || prefixIds?.Contains(stored.MessageId) == true
                    || !MagicLinkDurableSubmissionService.HasStoredEventIdentity(stored, messageId))
                {
                    return default;
                }

                // A gateway can reuse its buffers across pages or across the submission.
                batch.Add(stored with { Payload = [.. stored.Payload] });
                if (batch.Count == expectedCount
                    && !MatchesCommittedBatch(batch, intent, messageId, stored.SequenceNumber, expectedComment, allowLegacyComment))
                {
                    return default;
                }
            }

            if (!page.Metadata.IsTruncated)
            {
                if (batch.Count == expectedCount || (beforeSubmit && batch.Count == 0))
                {
                    return (batch, latestSequence);
                }

                if (beforeSubmit)
                {
                    return default;
                }

                // A stale head can advance while the completed batch becomes visible.
                await Task.Delay(_polling.PollInterval, _clock, deadlineToken).ConfigureAwait(false);
            }

            request = request with { FromSequence = lastRead };
        }

        return default;
    }

    private static bool SameBatch(IReadOnlyList<StreamReadEvent> prior, IReadOnlyList<StreamReadEvent> current)
    {
        if (prior.Count != current.Count)
        {
            return false;
        }

        for (int index = 0; index < prior.Count; index++)
        {
            StreamReadEvent original = prior[index];
            StreamReadEvent stored = current[index];
            // Record equality compares arrays by reference and timestamps by instant.
            if (stored with { Payload = original.Payload } != original
                || !stored.Timestamp.EqualsExact(original.Timestamp)
                || !stored.Payload.AsSpan().SequenceEqual(original.Payload))
            {
                return false;
            }
        }

        return true;
    }

    private async Task<StreamReadPage> ReadCommittedRecordPageAsync(
        StreamReadRequest request, long lastSequence, CancellationToken deadlineToken)
    {
        while (true)
        {
            deadlineToken.ThrowIfCancellationRequested();
            try
            {
                StreamReadPage page = await MagicLinkDurableSubmissionService.ReadStoredEventsAsync(
                    gateway, request, _polling.ReadbackTimeout, _clock, deadlineToken).ConfigureAwait(false);
                long lastRead = ValidatePage(request, page);
                if (page.Events.Count == request.PageSize && lastRead >= lastSequence)
                {
                    return page;
                }
            }
            catch (Exception exception) when (IsMissingStream(exception)
                || MagicLinkDurableSubmissionService.IsRetryableGatewayFailure(exception, deadlineToken, includeAllServerErrors: true))
            {
                // A transient read failure does not justify submitting again.
            }

            await Task.Delay(_polling.PollInterval, _clock, deadlineToken).ConfigureAwait(false);
        }
    }

    private static long ValidatePage(StreamReadRequest request, StreamReadPage page)
    {
        long lastRead = StreamReadPageValidator.ValidateAndGetNextSequence(request, page);
        long expectedEnd = Math.Min(page.Metadata.LatestSequence, request.ToSequence ?? long.MaxValue);
        if (page.Metadata.NextContinuationToken is not null
            || (!page.Metadata.IsTruncated && lastRead < expectedEnd)
            || lastRead - request.FromSequence != page.Events.Count)
        {
            throw new InvalidOperationException("The owner stream page has inconsistent continuation metadata.");
        }

        return lastRead;
    }

    private static bool IsMissingStream(Exception exception)
        => exception is EventStoreGatewayException { StatusCode: 404, ReasonCode: StreamReplayReasonCodes.MissingStream };

    private static bool MatchesCommittedBatch(
        IReadOnlyList<StreamReadEvent> events, CommitTimeEntryRecord intent, string messageId, long lastSequence,
        TimeEntryComment? expectedComment, bool allowLegacyComment)
    {
        SubmitExternalTimeEntry command = intent.Command;
        if (!MatchesStoredEvent(events[0], messageId, lastSequence - events.Count + 1)
            || MagicLinkDurableSubmissionService.Deserialize<TimeEntryRecorded>(events[0], _strictJsonOptions) is not { } recorded
            || recorded.TimeEntryId != command.TimeEntryId
            || recorded.Target != command.Target
            || recorded.Contributor != command.Contributor
            || recorded.ActivityTypeId != command.ActivityTypeId
            || recorded.ActivityTypeScope != ActivityTypeScope.Tenant
            || recorded.ServiceDate != command.ServiceDate
            || recorded.DurationMinutes != command.DurationMinutes
            || recorded.BillableState != command.BillableState
            || recorded.ApprovalState != TimeEntryApprovalState.Draft
            || recorded.ContributorCategory != ContributorCategory.ExternalContributor
            || recorded.AiMetrics is not null
            || !MatchesRecordedComment(recorded.Comment, expectedComment, command.Comment, allowLegacyComment)
            || recorded.ExternalSource != command.Source)
        {
            return false;
        }

        if (events.Count == 1)
        {
            return true;
        }

        return MatchesStoredEvent(events[1], messageId, lastSequence)
            && !StringComparer.Ordinal.Equals(events[0].MessageId, events[1].MessageId)
            && MagicLinkDurableSubmissionService.Deserialize<TimeEntrySubmitted>(events[1], _strictJsonOptions) is { } submitted
            && submitted.TimeEntryId == command.TimeEntryId
            && submitted.Tenant == intent.Tenant
            && submitted.Submitter == intent.Actor
            && submitted.TimeEntrySubmissionId?.Value == command.Source.ExternalRequestId
            && submitted.SubmissionScope == TimeEntrySubmissionScope.SelectedEntries
            && submitted.ApprovalState == TimeEntryApprovalState.Submitted
            && submitted.SubmittedAtUtc != default
            && submitted.SubmittedAtUtc.Offset == TimeSpan.Zero
            && submitted.SubmittedAtUtc <= intent.SubmittedAtUtc;
    }

    private static bool MatchesStoredEvent(StreamReadEvent stored, string messageId, long sequence)
        => stored.SequenceNumber == sequence
            && MagicLinkDurableSubmissionService.HasStoredEventIdentity(stored, messageId)
            && TimeEntryConfirmationSubmissionService.HasSupportedEventMetadata(stored);

    private static bool IsRejectedStatus(CommandStatusQueryResponse? status, string messageId, string tenant, string aggregateId)
        => status?.IsRejected == true
            && status.MessageId == messageId
            && status.CorrelationId == messageId
            && status.TenantId == tenant
            && status.Domain == TimesheetsEventStoreIntegration.DomainName
            && status.AggregateId == aggregateId;

    private bool RecordAndReturn(bool accepted, string outcome)
    {
        ExternalRecordingLog.RecordOutcome(logger, outcome);
        return accepted;
    }

    private static bool MatchesRecordedComment(
        TimeEntryComment? stored, TimeEntryComment? expected, TimeEntryComment? requested, bool allowLegacyComment)
    {
        if (stored?.Policy is not { } issued || expected?.Policy is not { } publication)
        {
            return stored is null && expected is null;
        }

        if ((!allowLegacyComment && issued.ServerPublicationVersion != TimesheetsDomain.CommentPublicationVersion)
            || (issued.ServerExportInclusion == TimesheetsCommentPolicyDecision.Allowed
                && requested?.Policy.RedactionRequirement is not (TimesheetsCommentRedactionRequirement.NotRequired
                    or TimesheetsCommentRedactionRequirement.RequiredBeforeExternalDisclosure)))
        {
            return false;
        }

        // Finance authority belongs to the authorized owner that emitted the event.
        return MagicLinkDurableSubmissionService.CommentsMatchExpected(stored, new TimeEntryComment(expected.Text, publication with
        {
            ServerPublicationVersion = issued.ServerPublicationVersion,
            ServerExportInclusion = issued.ServerExportInclusion
        }));
    }
}
