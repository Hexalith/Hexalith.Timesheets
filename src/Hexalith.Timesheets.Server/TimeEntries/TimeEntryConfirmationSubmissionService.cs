using System.Text.Json;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.Timesheets.Contracts.Commands.ExternalContributions;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.ReadModels.TimeEntries;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.Runtime;
using Hexalith.Timesheets.Server.TimeEntries.Commands;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hexalith.Timesheets.Server.TimeEntries;

/// <summary>Submits an external contributor confirmation to its EventStore owner and verifies exact readback.</summary>
/// <param name="durableSubmission">The bounded EventStore submission and stream readback coordinator.</param>
/// <param name="accessGuard">The server-side authorization gate.</param>
/// <param name="externalContributionService">The domain validation and resource-level authorization service.</param>
/// <param name="pollingOptions">The bounded polling and readback configuration.</param>
/// <param name="logger">Optional low-cardinality outcome logger.</param>
/// <param name="clock">Optional monotonic clock for deterministic deadline verification.</param>
public sealed class TimeEntryConfirmationSubmissionService(
    MagicLinkDurableSubmissionService durableSubmission,
    ITimesheetsAccessGuard accessGuard,
    ExternalContributionCommandService externalContributionService,
    IOptions<MagicLinkSubmissionPollingOptions> pollingOptions,
    ILogger<TimeEntryConfirmationSubmissionService>? logger = null,
    TimeProvider? clock = null)
{
    private readonly MagicLinkDurableSubmissionService _durableSubmission =
        durableSubmission ?? throw new ArgumentNullException(nameof(durableSubmission));

    private readonly ITimesheetsAccessGuard _accessGuard =
        accessGuard ?? throw new ArgumentNullException(nameof(accessGuard));

    private readonly ExternalContributionCommandService _externalContributionService =
        externalContributionService ?? throw new ArgumentNullException(nameof(externalContributionService));

    private readonly MagicLinkSubmissionPollingOptions _polling =
        SnapshotPollingOptions(pollingOptions);

    private readonly ILogger? _logger = logger;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>
    /// Verifies authority and recorded owner state, persists confirmation once via EventStore,
    /// and returns <see langword="true"/> only after bounded exact-event readback.
    /// </summary>
    /// <param name="context">The server-resolved tenant, actor, and correlation context.</param>
    /// <param name="command">The external confirmation command.</param>
    /// <param name="confirmedAtUtc">The UTC confirmation instant.</param>
    /// <param name="cancellationToken">The caller cancellation token.</param>
    /// <returns><see langword="true"/> when a matching confirmation is verified on the owner stream; otherwise <see langword="false"/>.</returns>
    public async Task<bool> ConfirmAsync(
        TimesheetsRequestContext context,
        ConfirmExternalTimeEntry command,
        DateTimeOffset confirmedAtUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        if (context.Tenant is null
            || string.IsNullOrWhiteSpace(context.Tenant.TenantId)
            || context.Actor is null
            || string.IsNullOrWhiteSpace(context.Actor.PartyId)
            || command.TimeEntryId is null
            || string.IsNullOrWhiteSpace(command.TimeEntryId.Value)
            || command.Contributor is null
            || string.IsNullOrWhiteSpace(command.Contributor.PartyId)
            || command.Source is null
            || string.IsNullOrWhiteSpace(command.Source.SourceSystem)
            || string.IsNullOrWhiteSpace(command.Source.ExternalRequestId)
            || confirmedAtUtc == default
            || confirmedAtUtc.Offset != TimeSpan.Zero)
        {
            return RecordAndReturn(false, ExternalConfirmationLog.PolicyRefusal);
        }

        string messageId = CreateMessageId(context.Tenant, context.Actor, command);

        using CancellationTokenSource timeout = new(_polling.Timeout, _clock);
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

        try
        {
            TimesheetsAuthorizationDecision coarseDecision = await AwaitWithinDeadlineAsync(
                _accessGuard.AuthorizeAsync(
                    new TimesheetsAuthorizationRequest(context, TimesheetsOperation.Confirmation)
                    {
                        Contributor = command.Contributor
                    },
                    deadline.Token),
                deadline.Token).ConfigureAwait(false);
            if (!coarseDecision.IsAuthorized)
            {
                return RecordAndReturn(false, ExternalConfirmationLog.PolicyRefusal);
            }

            (bool isMissing, TimeEntryState state, StreamReadEvent[] events) = await LoadOwnerStreamAsync(
                context.Tenant,
                command.TimeEntryId,
                deadline.Token).ConfigureAwait(false);
            if (isMissing)
            {
                return RecordAndReturn(false, ExternalConfirmationLog.PolicyRefusal);
            }

            if (state.HasAmbiguousMagicLinkTerminalHistory)
            {
                return RecordAndReturn(false, ExternalConfirmationLog.IndeterminateCommit);
            }

            if (!state.IsRecorded || state.Contributor != command.Contributor)
            {
                return RecordAndReturn(false, ExternalConfirmationLog.PolicyRefusal);
            }

            TimeEntryConfirmationCommandResult decision = await AwaitWithinDeadlineAsync(
                _externalContributionService.ConfirmAsync(
                    context,
                    command,
                    state,
                    confirmedAtUtc,
                    deadline.Token),
                deadline.Token).ConfigureAwait(false);
            if (!decision.WasDispatched || decision.DomainResult is null || decision.DomainResult.IsRejection)
            {
                return RecordAndReturn(false, ExternalConfirmationLog.PolicyRefusal);
            }

            if (decision.DomainResult.IsNoOp)
            {
                return HasVerifiedStoredConfirmation(events, context, command, messageId)
                    ? RecordAccepted(ExternalConfirmationLog.AlreadyConfirmed, deadline.Token)
                    : RecordAndReturn(false, ExternalConfirmationLog.PolicyRefusal);
            }

            CommitTimeEntryConfirmation intent = new(command, context.Tenant, context.Actor, confirmedAtUtc);
            DurableSubmissionObservation observation =
                await _durableSubmission.SubmitAndReadStatusWithPreflightAsync(
                    messageId,
                    context.Tenant.TenantId,
                    command.TimeEntryId.Value,
                    intent,
                    typeof(CommitTimeEntryConfirmation),
                    deadline.Token).ConfigureAwait(false);

            if (observation.SubmitRefused)
            {
                return RecordAndReturn(false, ExternalConfirmationLog.PolicyRefusal);
            }

            CommandStatusQueryResponse? status = observation.Status;
            if (status is null || status.CorrelationId != messageId
                || status.Status is nameof(CommandStatus.PublishFailed) or nameof(CommandStatus.TimedOut))
            {
                return RecordAndReturn(false, ExternalConfirmationLog.IndeterminateCommit);
            }

            if (IsRejectedStatus(status, messageId, context.Tenant.TenantId, command.TimeEntryId.Value))
            {
                return RecordAndReturn(false, ExternalConfirmationLog.PolicyRefusal);
            }

            if (IsCompletedNoOpStatus(status, messageId, context.Tenant.TenantId, command.TimeEntryId.Value))
            {
                (bool refreshedMissing, TimeEntryState refreshedState, StreamReadEvent[] refreshedEvents) =
                    await LoadOwnerStreamAsync(
                        context.Tenant,
                        command.TimeEntryId,
                        deadline.Token).ConfigureAwait(false);
                if (refreshedMissing)
                {
                    return RecordAndReturn(false, ExternalConfirmationLog.PolicyRefusal);
                }

                if (refreshedState.HasAmbiguousMagicLinkTerminalHistory)
                {
                    return RecordAndReturn(false, ExternalConfirmationLog.IndeterminateCommit);
                }

                if (!refreshedState.IsRecorded || refreshedState.Contributor != command.Contributor)
                {
                    return RecordAndReturn(false, ExternalConfirmationLog.PolicyRefusal);
                }

                TimeEntryConfirmationCommandResult refreshedDecision = await AwaitWithinDeadlineAsync(
                    _externalContributionService.ConfirmAsync(
                        context,
                        command,
                        refreshedState,
                        confirmedAtUtc,
                        deadline.Token),
                    deadline.Token).ConfigureAwait(false);
                if (refreshedDecision.WasDispatched && refreshedDecision.DomainResult?.IsNoOp == true
                    && HasVerifiedStoredConfirmation(refreshedEvents, context, command, messageId))
                {
                    return RecordAccepted(ExternalConfirmationLog.AlreadyConfirmed, deadline.Token);
                }

                // Never retry the first denial in the same request. A retained completion only
                // permits asking EventStore to check its immutable, receiver-issued evidence.
                if (!refreshedDecision.WasDispatched
                    || refreshedDecision.DomainResult?.Events is not [TimeEntryContributorConfirmed]
                    || !(observation.WasCompletedAtPreflight || observation.ReplayedNoOp))
                {
                    return RecordAndReturn(false, ExternalConfirmationLog.PolicyRefusal);
                }

                observation = await _durableSubmission.RetryConfirmationAsync(messageId, intent, deadline.Token).ConfigureAwait(false);
                if (observation.SubmitRefused)
                {
                    return RecordAndReturn(false, ExternalConfirmationLog.PolicyRefusal);
                }

                status = observation.Status;
                if (status?.MessageId is string execution && (IsRejectedStatus(
                        status, execution, context.Tenant.TenantId, command.TimeEntryId.Value)
                    || IsCompletedNoOpStatus(status, execution, context.Tenant.TenantId, command.TimeEntryId.Value)))
                {
                    return RecordAndReturn(false, ExternalConfirmationLog.PolicyRefusal);
                }

                if (status?.MessageId is not string successor
                    || !MagicLinkDurableSubmissionService.HasCommittedStatus(
                        status, successor, context.Tenant.TenantId, command.TimeEntryId.Value, 1))
                {
                    return RecordAndReturn(false, ExternalConfirmationLog.IndeterminateCommit);
                }

                events = refreshedEvents;
            }
            else if (!MagicLinkDurableSubmissionService.HasCommittedStatus(
                status,
                messageId,
                context.Tenant.TenantId,
                command.TimeEntryId.Value,
                1))
            {
                return RecordAndReturn(false, ExternalConfirmationLog.IndeterminateCommit);
            }

            long committedSequence = status.CommittedEventSequence!.Value;
            if (committedSequence < 2 || committedSequence <= events.Length)
            {
                return RecordAndReturn(false, ExternalConfirmationLog.IndeterminateCommit);
            }

            StreamReadPage page = await ReadCommittedEventPageAsync(
                context.Tenant.TenantId,
                command.TimeEntryId.Value,
                committedSequence,
                deadline.Token).ConfigureAwait(false);

            bool metadataValid = page.Tenant == context.Tenant.TenantId
                && page.Domain == TimesheetsEventStoreIntegration.DomainName
                && page.AggregateId == command.TimeEntryId.Value
                && page.Metadata.FromSequence == committedSequence - 1
                && page.Metadata.ToSequence is null
                && page.Metadata.EventCount == 1
                && page.Metadata.LastSequenceReturned == committedSequence
                && page.Metadata.LatestSequence >= committedSequence
                && page.Events.Count == 1
                && page.Events[0].SequenceNumber == committedSequence;

            TimeEntryContributorConfirmed? verified = metadataValid
                ? MatchStoredConfirmation(page.Events[0], context, command, messageId)
                : null;

            if (verified is null)
            {
                return RecordAndReturn(false, ExternalConfirmationLog.IndeterminateCommit);
            }

            return RecordAccepted(
                !observation.WasPresentAtPreflight && verified.ConfirmedAtUtc == confirmedAtUtc
                    ? ExternalConfirmationLog.Committed
                    : ExternalConfirmationLog.AlreadyConfirmed,
                deadline.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return RecordAndReturn(false, ExternalConfirmationLog.IndeterminateCommit);
        }
    }

    internal static string CreateMessageId(
        TenantReference tenant,
        PartyReference actor,
        ConfirmExternalTimeEntry command)
        => MagicLinkDurableSubmissionService.CreateMessageId(
            JsonSerializer.Serialize(new[]
            {
                "confirm",
                tenant.TenantId,
                actor.PartyId,
                command.TimeEntryId.Value,
                command.Contributor.PartyId,
                command.Source.SourceSystem,
                command.Source.ExternalRequestId
            }));

    private static MagicLinkSubmissionPollingOptions SnapshotPollingOptions(
        IOptions<MagicLinkSubmissionPollingOptions> pollingOptions)
    {
        ArgumentNullException.ThrowIfNull(pollingOptions);
        if (pollingOptions.Value is { } configured)
        {
            var snapshot = new MagicLinkSubmissionPollingOptions
            {
                Timeout = configured.Timeout,
                PollInterval = configured.PollInterval,
                ReadbackTimeout = configured.ReadbackTimeout
            };
            if (snapshot.IsValid())
            {
                return snapshot;
            }
        }

        throw new OptionsValidationException(
            nameof(MagicLinkSubmissionPollingOptions),
            typeof(MagicLinkSubmissionPollingOptions),
            ["Timeout and ReadbackTimeout must be positive and at most 30 seconds; PollInterval must be at least 10 ms and no greater than Timeout."]);
    }

    private bool RecordAndReturn(bool accepted, string outcome)
    {
        ExternalConfirmationLog.RecordOutcome(_logger, outcome);
        return accepted;
    }

    private bool RecordAccepted(string outcome, CancellationToken deadlineToken)
    {
        deadlineToken.ThrowIfCancellationRequested();
        return RecordAndReturn(true, outcome);
    }

    private async Task<StreamReadPage> ReadCommittedEventPageAsync(
        string tenantId,
        string aggregateId,
        long committedSequence,
        CancellationToken deadlineToken)
    {
        while (true)
        {
            deadlineToken.ThrowIfCancellationRequested();
            try
            {
                StreamReadPage page = await _durableSubmission.ReadStoredEventsAsync(
                    new StreamReadRequest(
                        tenantId,
                        TimesheetsEventStoreIntegration.DomainName,
                        aggregateId,
                        FromSequence: committedSequence - 1,
                        PageSize: 1),
                    deadlineToken).ConfigureAwait(false);
                if (page.Events.Count >= 1 && page.Events[^1].SequenceNumber >= committedSequence)
                {
                    return page;
                }
            }
            catch (Exception exception) when (IsRetryableGatewayFailure(exception, deadlineToken))
            {
                // A completed command can become visible in the stream after its status.
            }

            await Task.Delay(_polling.PollInterval, _clock, deadlineToken).ConfigureAwait(false);
        }
    }

    private async Task<(bool IsMissing, TimeEntryState State, StreamReadEvent[] Events)> LoadOwnerStreamAsync(
        TenantReference tenant,
        TimeEntryId timeEntryId,
        CancellationToken deadlineToken)
    {
        int pages = 0;
        int totalEvents = 0;
        long totalPayloadBytes = 0;
        StreamReadEvent[] events = await AuthoritativeStreamReplay.ReadAsync(
            tenant,
            timeEntryId.Value,
            ReadPageWithinAllowanceAsync,
            deadlineToken,
            requireExactEvidence: true).ConfigureAwait(false);

        return (events.Length == 0, TimeEntryOwnerReplay.Fold(events, tenant, timeEntryId, requireExactEvidence: true), events);

        async Task<StreamReadPage> ReadPageWithinAllowanceAsync(StreamReadRequest request, CancellationToken token)
        {
            if (++pages > MagicLinkStateLoadingOptions.DefaultMaxPages)
            {
                throw new InvalidOperationException("The owner stream page allowance was exhausted.");
            }

            StreamReadPage page = await ReadOwnerPageAsync(request, token).ConfigureAwait(false);
            foreach (StreamReadEvent item in page.Events)
            {
                totalEvents = checked(totalEvents + 1);
                totalPayloadBytes = checked(totalPayloadBytes + (item.Payload?.LongLength ?? 0));
                if (totalEvents > MagicLinkStateLoadingOptions.DefaultMaxEvents
                    || totalPayloadBytes > MagicLinkStateLoadingOptions.DefaultMaxPayloadBytes)
                {
                    throw new InvalidOperationException("The owner stream event allowance was exhausted.");
                }
            }

            return page;
        }
    }

    private async Task<StreamReadPage> ReadOwnerPageAsync(StreamReadRequest request, CancellationToken deadlineToken)
    {
        while (true)
        {
            deadlineToken.ThrowIfCancellationRequested();
            try
            {
                return await _durableSubmission.ReadStoredEventsAsync(request, deadlineToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsRetryableGatewayFailure(exception, deadlineToken))
            {
                await Task.Delay(_polling.PollInterval, _clock, deadlineToken).ConfigureAwait(false);
            }
        }
    }

    private static bool HasVerifiedStoredConfirmation(
        StreamReadEvent[] events,
        TimesheetsRequestContext context,
        ConfirmExternalTimeEntry command,
        string messageId)
    {
        int matchingCount = 0;
        foreach (StreamReadEvent streamEvent in events)
        {
            string eventType = streamEvent.EventTypeName.Split(',', 2)[0];
            if (StringComparer.Ordinal.Equals(eventType, typeof(StoredTimeEntryConfirmed).FullName))
            {
                if (MatchStoredConfirmation(streamEvent, context, command, messageId) is null)
                {
                    return false;
                }

                matchingCount++;
            }
            else if (StringComparer.Ordinal.Equals(eventType, nameof(StoredTimeEntryConfirmed))
                || StringComparer.Ordinal.Equals(eventType, typeof(TimeEntryContributorConfirmed).FullName)
                || StringComparer.Ordinal.Equals(eventType, nameof(TimeEntryContributorConfirmed)))
            {
                return false;
            }
        }

        return matchingCount == 1;
    }

    private static TimeEntryContributorConfirmed? MatchStoredConfirmation(
        StreamReadEvent streamEvent,
        TimesheetsRequestContext context,
        ConfirmExternalTimeEntry command,
        string messageId)
    {
        string eventType = streamEvent.EventTypeName.Split(',', 2)[0];
        if (!StringComparer.Ordinal.Equals(eventType, typeof(StoredTimeEntryConfirmed).FullName)
            || !HasSupportedEventMetadata(streamEvent)
            || string.IsNullOrWhiteSpace(streamEvent.MessageId)
            || !StringComparer.Ordinal.Equals(streamEvent.CorrelationId, messageId)
            || !StringComparer.Ordinal.Equals(streamEvent.CausationId, messageId)
            || !StringComparer.Ordinal.Equals(streamEvent.UserId, context.Actor!.PartyId))
        {
            return null;
        }

        if (!string.Equals(streamEvent.SerializationFormat, "json", StringComparison.OrdinalIgnoreCase)
            || streamEvent.Payload is not { Length: > 0 })
        {
            return null;
        }

        TimeEntryContributorConfirmed? confirmed;
        try
        {
            confirmed = JsonSerializer.Deserialize<StoredTimeEntryConfirmed>(streamEvent.Payload, TimeEntryOwnerReplay.StrictJsonOptions)?.Event;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            return null;
        }

        return confirmed is not null
            && confirmed.TimeEntryId == command.TimeEntryId
            && confirmed.Contributor == command.Contributor
            && confirmed.Tenant == context.Tenant
            && confirmed.Source == command.Source
            && confirmed.ConfirmedAtUtc != default
            && confirmed.ConfirmedAtUtc.Offset == TimeSpan.Zero
                ? confirmed
                : null;
    }

    private static Task<T> AwaitWithinDeadlineAsync<T>(ValueTask<T> operation, CancellationToken deadlineToken)
    {
        if (operation.IsCompletedSuccessfully)
        {
            T result = operation.Result;
            deadlineToken.ThrowIfCancellationRequested();
            return Task.FromResult(result);
        }

        return AwaitSlowAsync(operation.AsTask(), deadlineToken);

        static async Task<T> AwaitSlowAsync(Task<T> task, CancellationToken token)
        {
            _ = task.ContinueWith(
                static faulted => _ = faulted.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            T result = await task.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return result;
        }
    }

    private static bool IsRejectedStatus(
        CommandStatusQueryResponse status,
        string messageId,
        string tenantId,
        string aggregateId)
        => status.MessageId == messageId
            && status.IsRejected
            && status.TenantId == tenantId
            && status.Domain == TimesheetsEventStoreIntegration.DomainName
            && status.AggregateId == aggregateId;

    private static bool IsCompletedNoOpStatus(
        CommandStatusQueryResponse status,
        string messageId,
        string tenantId,
        string aggregateId)
        => status.MessageId == messageId
            && status.Status == nameof(CommandStatus.Completed)
            && status.StatusCode == (int)CommandStatus.Completed
            && status.EventCount == 0
            && status.CommittedEventSequence is null
            && status.TenantId == tenantId
            && status.Domain == TimesheetsEventStoreIntegration.DomainName
            && status.AggregateId == aggregateId
            && status.RejectionEventType is null
            && status.FailureReason is null
            && status.Retryable is not true;

    /// <summary>Checks supported event and payload versions and canonical unprotected metadata.</summary>
    internal static bool HasSupportedEventMetadata(StreamReadEvent streamEvent)
        => TimeEntryOwnerReplay.HasSupportedEventMetadata(streamEvent);

    private static bool IsRetryableGatewayFailure(Exception exception, CancellationToken deadlineToken)
        => !deadlineToken.IsCancellationRequested
            && (exception is OperationCanceledException or TimeoutException or HttpRequestException
                || exception is EventStoreGatewayException { StatusCode: 408 or 429 or 500 or 502 or 503 or 504 });
}
