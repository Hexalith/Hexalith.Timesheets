using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Events;
using Hexalith.EventStore.Contracts.Results;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.EventStore.Server.Commands;
using Hexalith.EventStore.Server.DomainServices;
using Hexalith.EventStore.Server.Events;
using Hexalith.EventStore.Testing.Fakes;
using Hexalith.Timesheets.Contracts.Commands.ExternalContributions;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Policies;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.Policies;
using Hexalith.Timesheets.Server.TimeEntries;
using Hexalith.Timesheets.Server.TimeEntries.Commands;

using NSubstitute;

using Shouldly;

using ComposedConfirmationHost = Hexalith.Timesheets.IntegrationTests.ExternalContributionConfirmationPersistenceTests.ComposedConfirmationHost;
using EventEnvelope = Hexalith.EventStore.Server.Events.EventEnvelope;

namespace Hexalith.Timesheets.IntegrationTests;

public sealed class ExternalContributionRecordingPersistenceTests(ComposedConfirmationHostPool hostPool)
    : IClassFixture<ComposedConfirmationHostPool>
{
    private const string Route = "/api/timesheets/external-contributions/";
    private const string Tenant = "tenant-1";
    private const string Actor = "party-1";
    private const string PrivateNote = "confidential work description";
    private static readonly DateTimeOffset _firstUtc = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Revoked access denies a retained recording before either a cached receipt or a repair can be observed.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeniedRetryCannotReadOrSubmitRetainedRecordingAsync(bool cached)
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        SubmitExternalTimeEntry command = RecordCommand("denied-retry");
        string messageId = CreateMessageId(command);
        ExternalContributionPolicyOptions policy = ExternalContributionPolicyOptions.Default;
        EventEnvelope[] original = await SeedHistoricalBatchAsync(storage, policy, command, messageId);
        using var restarted = new ComposedConfirmationHost(storage, policy, pool: hostPool) { UseSubmitHandler = true };
        restarted.Clock.UtcNow = _firstUtc.AddDays(1);
        using HttpClient client = restarted.CreateClient();
        if (cached)
        {
            using HttpResponseMessage allowed = await restarted.PostWorkloadAsync(client, Route, command);
            allowed.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        restarted.AllowAuthorization = false;
        var before = restarted.BoundaryCalls;
        int queries = 0;
        restarted.ScriptCommandStatusAsync = (_, _, status, _) =>
        {
            Interlocked.Increment(ref queries);
            return Task.FromResult(status);
        };

        using HttpResponseMessage denied = await restarted.PostWorkloadAsync(client, Route, command);

        await AssertOpaqueRefusalAsync(denied, command, messageId);
        queries.ShouldBe(0);
        restarted.BoundaryCalls.ShouldBe((before.GuardChecks + 1, before.StreamReads, before.Submissions));
        AssertOutcomes(restarted, command, messageId, cached ? ["committed", "policy-refusal"] : ["policy-refusal"]);
        restarted.Publisher.PublishCalls.ShouldBeEmpty();
        AssertUnchanged(original, await restarted.ActorEventsAsync(Tenant, command.TimeEntryId.Value));
    }

    /// <summary>Races two missing-status retries and then verifies the repaired preflight receipt.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, false)]
    [InlineData(TimeEntryApprovalState.Submitted, false)]
    [InlineData(TimeEntryApprovalState.Draft, true)]
    [InlineData(TimeEntryApprovalState.Submitted, true)]
    public async Task ConcurrentRetriesKeepPublishedV2RecordingAfterRestartAsync(TimeEntryApprovalState initialState, bool hasSequence)
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        SubmitExternalTimeEntry command = RecordCommand("historical-recording");
        string messageId = CreateMessageId(command);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        EventEnvelope[] original = await SeedHistoricalBatchAsync(storage, policy, command, messageId);
        var bothPreflights = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatches = new ConcurrentQueue<ActivitySpanId>();
        int queries = 0;
        using var restarted = new ComposedConfirmationHost(storage, policy, pool: hostPool)
        {
            UseSubmitHandler = true,
            OnDispatch = dispatches.Enqueue,
            ScriptCommandStatusAsync = async (_, _, status, token) =>
            {
                int query = Interlocked.Increment(ref queries);
                if (query <= 2)
                {
                    if (query == 2)
                    {
                        bothPreflights.TrySetResult();
                    }

                    await bothPreflights.Task.WaitAsync(token);
                    return status;
                }

                // EventStore repairs without a sequence. Also exercise a gateway that supplies it.
                return hasSequence && status is not null ? status with { CommittedEventSequence = original[^1].SequenceNumber } : status;
            }
        };
        restarted.Clock.UtcNow = _firstUtc.AddDays(1);
        using HttpClient client = restarted.CreateClient();
        (await restarted.ReadStatusAsync(Tenant, messageId)).ShouldBeNull();

        HttpResponseMessage[] retries = await Task.WhenAll(
            restarted.PostWorkloadAsync(client, Route, command), restarted.PostWorkloadAsync(client, Route, command));

        foreach (HttpResponseMessage response in retries)
        {
            using (response)
            {
                response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
                (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
            }
        }

        restarted.BoundaryCalls.ShouldBe((2, 4, 2));
        dispatches.ShouldNotContain(default(ActivitySpanId));
        dispatches.Distinct().Count().ShouldBe(2);
        CommandStatusRecord repaired = (await restarted.ReadStatusAsync(Tenant, messageId)).ShouldNotBeNull();
        repaired.Status.ShouldBe(CommandStatus.Completed);
        repaired.EventCount.ShouldBe(original.Length);
        repaired.CommittedEventSequence.ShouldBeNull();
        using HttpResponseMessage preflight = await restarted.PostWorkloadAsync(client, Route, command);
        preflight.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await preflight.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
        restarted.BoundaryCalls.ShouldBe((3, 5, 2));
        restarted.Publisher.PublishCalls.ShouldBeEmpty();
        EventEnvelope[] retained = await restarted.ActorEventsAsync(Tenant, command.TimeEntryId.Value);
        AssertRecordingBatch(retained, initialState, command, messageId);
        AssertUnchanged(original, retained);
        AssertOutcomes(restarted, command, messageId, "committed", "committed", "already-recorded");
    }

    /// <summary>Even verified completion cannot establish that a v2 comment first seen after dispatch was retained.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft)]
    [InlineData(TimeEntryApprovalState.Submitted)]
    [InlineData(TimeEntryApprovalState.Draft, true)]
    [InlineData(TimeEntryApprovalState.Submitted, true)]
    public async Task HistoricalRecordingWithoutPriorProofIsOpaqueAsync(TimeEntryApprovalState initialState, bool callerClaimsV2 = false)
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        SubmitExternalTimeEntry command = RecordCommand("unproven-recording");
        if (callerClaimsV2)
        {
            command = command with
            {
                Comment = new TimeEntryComment(PrivateNote, TimeEntryCommentPolicy.SensitiveDefault with
                {
                    ServerPublicationVersion = 2,
                    ServerExternalConfirmationDisplay = TimesheetsCommentPolicyDecision.Excluded
                })
            };
        }
        string messageId = CreateMessageId(command);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        EventEnvelope[] original = await SeedHistoricalBatchAsync(storage, policy, command, messageId);
        using var restarted = new ComposedConfirmationHost(storage, policy, pool: hostPool) { UseSubmitHandler = true };
        restarted.Clock.UtcNow = _firstUtc.AddDays(1);
        restarted.BeforeStreamReadAsync = _ => restarted.BoundaryCalls.Submissions == 0
            ? throw new EventStoreGatewayException(404, "Not Found", reasonCode: StreamReplayReasonCodes.MissingStream)
            : Task.CompletedTask;
        using HttpClient client = restarted.CreateClient();

        using HttpResponseMessage response = await restarted.PostWorkloadAsync(client, Route, command);

        await AssertOpaqueRefusalAsync(response, command, messageId);
        restarted.BoundaryCalls.ShouldBe((1, 2, 1));
        (await restarted.ReadStatusAsync(Tenant, messageId)).ShouldNotBeNull().Status.ShouldBe(CommandStatus.Completed);
        restarted.Publisher.PublishCalls.ShouldBeEmpty();
        AssertUnchanged(original, await restarted.ActorEventsAsync(Tenant, command.TimeEntryId.Value));
        AssertOutcomes(restarted, command, messageId, "indeterminate-commit");
    }

    private async Task<EventEnvelope[]> SeedHistoricalBatchAsync(
        ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager> storage,
        ExternalContributionPolicyOptions policy, SubmitExternalTimeEntry command, string messageId)
    {
        using var seed = new ComposedConfirmationHost(storage, policy, pool: hostPool);
        seed.Clock.UtcNow = _firstUtc;
        var intent = new CommitTimeEntryRecord(command, new(Tenant), new(Actor), _firstUtc);
        var envelope = new CommandEnvelope(messageId, Tenant, "timesheets", command.TimeEntryId.Value,
            typeof(CommitTimeEntryRecord).FullName!, JsonSerializer.SerializeToUtf8Bytes(intent, _jsonOptions),
            messageId, messageId, Actor, new Dictionary<string, string>
            {
                [EventStoreGatewayVerifiedOrigin.ExtensionKey] = "timesheets",
                [EventStoreGatewayVerifiedOrigin.ActorExtensionKey] = Actor
            });
        TimeEntryComment issued = new TimeEntryCommentPublicationIssuer()
            .Issue(new(intent.Tenant, intent.Actor, messageId), command.Comment).ShouldNotBeNull();
        var historical = new TimeEntryComment(issued.Text, issued.Policy with
        {
            ServerPublicationVersion = 2,
            ServerExportInclusion = null
        });
        var recorded = new TimeEntryRecorded(command.TimeEntryId, command.Target, command.Contributor,
            command.ActivityTypeId, ActivityTypeScope.Tenant, command.ServiceDate, command.DurationMinutes,
            command.BillableState, TimeEntryApprovalState.Draft, ContributorCategory.ExternalContributor, null)
        {
            Comment = historical, ExternalSource = command.Source
        };
        List<IEventPayload> events = [Serialize(new StoredTimeEntryRecorded(recorded))];
        if (policy.InitialApprovalState == TimeEntryApprovalState.Submitted)
        {
            events.Add(Serialize(new StoredTimeEntrySubmitted(new TimeEntrySubmitted(
                command.TimeEntryId, intent.Actor, intent.Tenant, _firstUtc, new(command.Source.ExternalRequestId),
                TimeEntrySubmissionScope.SelectedEntries, TimeEntryApprovalState.Submitted))));
        }

        var invoker = Substitute.For<IDomainServiceInvoker>();
        invoker.InvokeAsync(envelope, Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(DomainResult.Success(events));
        (await seed.ProcessThroughActorAsync(envelope, invoker)).Accepted.ShouldBeTrue();
        seed.Publisher.TotalEventsPublished.ShouldBe(events.Count);
        EventEnvelope[] original = await seed.ActorEventsAsync(Tenant, command.TimeEntryId.Value);
        AssertRecordingBatch(original, policy.InitialApprovalState, command, messageId);
        JsonSerializer.Deserialize<StoredTimeEntryRecorded>(original[0].Payload, _jsonOptions).ShouldNotBeNull()
            .Event.Comment.ShouldBe(historical);
        return [.. original.Select(item => item with
        {
            Payload = [.. item.Payload],
            Extensions = item.Extensions?.ToDictionary()
        })];

        static SerializedDomainEventPayload Serialize<T>(T payload) => new(
            typeof(T).FullName!, JsonSerializer.SerializeToUtf8Bytes(payload, _jsonOptions), "json", 1, null, null);
    }

    /// <summary>Checks that a timed-out readback stays opaque until a restart repairs completion and verifies the original batch.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, false)]
    [InlineData(TimeEntryApprovalState.Draft, true)]
    [InlineData(TimeEntryApprovalState.Submitted, false)]
    [InlineData(TimeEntryApprovalState.Submitted, true)]
    public async Task RecordingReadbackTimeoutIsOpaqueAndRestartRecoversOneBatchAsync(
        TimeEntryApprovalState initialState, bool emitPlaceholder)
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        SubmitExternalTimeEntry command = RecordCommand("delayed-recording");
        string messageId = CreateMessageId(command);
        SubmitExternalTimeEntry rejectedCommand = command with
        {
            Source = new("supplier-api", "private-rejected-request"),
            ActivityTypeId = new("unavailable-activity")
        };
        string rejectedMessageId = CreateMessageId(rejectedCommand);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        var polling = new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromSeconds(2),
            ReadbackTimeout = TimeSpan.FromMilliseconds(100),
            PollInterval = TimeSpan.FromMilliseconds(20)
        };
        // The stopwatch includes TestServer request dispatch, authentication, and response serialization.
        TimeSpan transportTolerance = TimeSpan.FromMilliseconds(750);
        EventEnvelope[] original;
        using (var host = new ComposedConfirmationHost(storage, policy, polling, hostPool))
        using (HttpClient client = host.CreateClient())
        {
            host.Clock.UtcNow = _firstUtc;
            await host.SeedFreshCatalogAsync(client, Tenant);
            host.SetSignedBindings("timesheets", actor: null);

            using HttpResponseMessage refusal = await host.PostWorkloadAsync(client, Route, command);
            await AssertOpaqueRefusalAsync(refusal, command, messageId);
            host.BoundaryCalls.ShouldBe((0, 0, 0));
            storage.ShouldBeEmpty();
            host.SetSignedBindings("timesheets", Actor);
            using HttpResponseMessage rejected = await host.PostWorkloadAsync(client, Route, rejectedCommand);
            await AssertOpaqueRefusalAsync(rejected, rejectedCommand, rejectedMessageId);
            (await host.ReadStatusAsync(Tenant, rejectedMessageId)).ShouldNotBeNull().Status.ShouldBe(CommandStatus.Rejected);
            EventEnvelope rejection = (await host.ActorEventsAsync(Tenant, command.TimeEntryId.Value)).ShouldHaveSingleItem();
            rejection.EventTypeName.ShouldBe(typeof(MagicLinkCommitRejected).FullName);
            rejection.CausationId.ShouldBe(rejectedMessageId);
            host.BoundaryCalls.GuardChecks.ShouldBe(2);

            var pendingRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var readTokens = new ConcurrentQueue<CancellationToken>();
            host.BeforeStreamReadAsync = token =>
            {
                if (host.BoundaryCalls.Submissions == 1)
                {
                    // Allow observation of the previous rejection before the recording is submitted.
                    return Task.CompletedTask;
                }

                readTokens.Enqueue(token);
                return pendingRead.Task;
            };
            try
            {
                Stopwatch elapsed = Stopwatch.StartNew();
                using HttpResponseMessage timedOut = await host.PostWorkloadAsync(client, Route, command)
                    .WaitAsync(polling.Timeout + transportTolerance, TestContext.Current.CancellationToken);
                elapsed.Elapsed.ShouldBeInRange(polling.Timeout - TimeSpan.FromMilliseconds(25), polling.Timeout + transportTolerance);
                await AssertOpaqueRefusalAsync(timedOut, command, messageId);
                readTokens.ShouldNotBeEmpty();
                readTokens.ShouldAllBe(token => token.IsCancellationRequested);
                host.BoundaryCalls.Submissions.ShouldBe(2);
                (await host.ReadStatusAsync(Tenant, messageId)).ShouldNotBeNull().Status.ShouldBe(CommandStatus.Completed);
                original = await host.ActorEventsAsync(Tenant, command.TimeEntryId.Value);
                AssertRecordingBatch(original[1..], initialState, command, messageId, firstSequence: 2);
                host.Publisher.PublishCalls.ShouldContain(call => call.CorrelationId == messageId
                    && call.Events.Select(item => item.MessageId).SequenceEqual(original.Skip(1).Select(item => item.MessageId)));
                host.Publisher.TotalEventsPublished.ShouldBe(original.Length);
                AssertOutcomes(host, command, messageId, "policy-refusal", "policy-refusal", "indeterminate-commit");
            }
            finally
            {
                pendingRead.TrySetCanceled(TestContext.Current.CancellationToken);
            }
        }

        using var restarted = new ComposedConfirmationHost(storage, policy, pool: hostPool) { UseSubmitHandler = true };
        using HttpClient restartedClient = restarted.CreateClient();
        restarted.Clock.UtcNow = _firstUtc.AddHours(3);
        restarted.EmitMissingStatusPlaceholder = emitPlaceholder;
        (await restarted.ReadStatusAsync(Tenant, messageId)).ShouldBeNull();

        using HttpResponseMessage recovered = await restarted.PostWorkloadAsync(restartedClient, Route, command);

        recovered.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await recovered.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
        restarted.BoundaryCalls.ShouldBe((1, 2, 1));
        CommandStatusRecord repaired = (await restarted.ReadStatusAsync(Tenant, messageId)).ShouldNotBeNull();
        repaired.Status.ShouldBe(CommandStatus.Completed);
        repaired.MessageId.ShouldBe(messageId);
        repaired.CorrelationId.ShouldBe(messageId);
        repaired.Domain.ShouldBe("timesheets");
        repaired.AggregateId.ShouldBe(command.TimeEntryId.Value);
        repaired.EventCount.ShouldBe(original.Length - 1);
        repaired.CommittedEventSequence.ShouldBeNull();
        restarted.Publisher.PublishCalls.ShouldBeEmpty();
        EventEnvelope[] afterRestart = await restarted.ActorEventsAsync(Tenant, command.TimeEntryId.Value);
        AssertRecordingBatch(afterRestart[1..], initialState, command, messageId, firstSequence: 2);
        AssertUnchanged(original, afterRestart);
        AssertOutcomes(restarted, command, messageId, "committed");
    }

    /// <summary>Checks the gateway fallback after an exact published duplicate cannot restore status.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft)]
    [InlineData(TimeEntryApprovalState.Submitted)]
    public async Task GatewayFallbackCannotProvePublicationAfterFailedRepairAsync(TimeEntryApprovalState initialState)
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        SubmitExternalTimeEntry command = RecordCommand("gateway-repair");
        string messageId = CreateMessageId(command);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        EventEnvelope[] original;
        using (var seed = new ComposedConfirmationHost(storage, policy, pool: hostPool))
        using (HttpClient client = seed.CreateClient())
        {
            seed.Clock.UtcNow = _firstUtc;
            await seed.SeedFreshCatalogAsync(client, Tenant);
            using HttpResponseMessage response = await seed.PostWorkloadAsync(client, Route, command);
            response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            original = await seed.ActorEventsAsync(Tenant, command.TimeEntryId.Value);
            AssertRecordingBatch(original, initialState, command, messageId);
            seed.Publisher.TotalEventsPublished.ShouldBe(original.Length);
        }

        var unavailable = Substitute.For<IConditionalCommandStatusStore>();
        unavailable.ObserveStatusAsync(Tenant, messageId, Arg.Any<CancellationToken>())
            .Returns(CommandStatusObservation.NotFound());
        unavailable.TryWriteStatusAsync(Tenant, messageId, Arg.Any<CommandStatusRecord>(), null, Arg.Any<CancellationToken>())
            .Returns(false);
        var polling = new MagicLinkSubmissionPollingOptions { Timeout = TimeSpan.FromSeconds(1) };
        using var restarted = new ComposedConfirmationHost(storage, policy, polling, hostPool)
        {
            UseSubmitHandler = true, ActorStatusOverride = unavailable
        };
        restarted.Clock.UtcNow = _firstUtc.AddHours(3);
        using HttpClient retryClient = restarted.CreateClient();
        using HttpResponseMessage first = await restarted.PostWorkloadAsync(retryClient, Route, command);

        await AssertOpaqueRefusalAsync(first, command, messageId);
        await unavailable.Received(1).TryWriteStatusAsync(Tenant, messageId,
            Arg.Is<CommandStatusRecord>(record => record.Status == CommandStatus.Completed && record.CommittedEventSequence == null),
            null, Arg.Any<CancellationToken>());
        CommandStatusRecord fallback = (await restarted.ReadStatusAsync(Tenant, messageId)).ShouldNotBeNull();
        fallback.Status.ShouldBe(CommandStatus.Received);
        fallback.MessageId.ShouldBe(messageId);
        fallback.CorrelationId.ShouldBe(messageId);
        fallback.AggregateId.ShouldBe(command.TimeEntryId.Value);
        restarted.BoundaryCalls.ShouldBe((1, 1, 1));
        AssertOutcomes(restarted, command, messageId, "indeterminate-commit");

        restarted.ActorStatusOverride = null;
        using HttpResponseMessage second = await restarted.PostWorkloadAsync(retryClient, Route, command);
        CommandStatusRecord observed = (await restarted.ReadStatusAsync(Tenant, messageId)).ShouldNotBeNull();
        if (fallback.Domain is null)
        {
            // EventStore 7.5.0 hides the advisory row and can conditionally repair it on the next dispatch.
            second.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            (await second.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
            observed.Status.ShouldBe(CommandStatus.Completed);
            observed.Domain.ShouldBe("timesheets");
            observed.CommittedEventSequence.ShouldBeNull();
            restarted.BoundaryCalls.ShouldBe((2, 3, 2));
            AssertOutcomes(restarted, command, messageId, "indeterminate-commit", "committed");
        }
        else
        {
            // A scoped Received is visible to preflight and cannot authorize a receipt.
            fallback.Domain.ShouldBe("timesheets");
            await AssertOpaqueRefusalAsync(second, command, messageId);
            observed.ShouldBe(fallback);
            restarted.BoundaryCalls.ShouldBe((2, 1, 1));
            AssertOutcomes(restarted, command, messageId, "indeterminate-commit", "indeterminate-commit");
        }

        restarted.Publisher.PublishCalls.ShouldBeEmpty();
        AssertUnchanged(original, await restarted.ActorEventsAsync(Tenant, command.TimeEntryId.Value));
    }

    /// <summary>Checks that a retry after status loss refuses an unpublished batch without republishing it.</summary>
    [Theory]
    [MemberData(nameof(FailedPublicationCases))]
    public async Task RecordingWithFailedPublicationRefusesAfterRestartWhenStatusIsLostAsync(
        TimeEntryApprovalState initialState, bool emitPlaceholder, ResultPayloadOmissionReason? reason)
    {
        SubmitExternalTimeEntry command = RecordCommand("unpublished-recording");
        string messageId = CreateMessageId(command);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        var polling = new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromMilliseconds(500),
            ReadbackTimeout = TimeSpan.FromMilliseconds(150),
            PollInterval = TimeSpan.FromMilliseconds(20)
        };
        var (storage, original) = await SeedUnpublishedBatchAsync(initialState, command, messageId, policy, polling);
        int statusReads = 0;
        using var restarted = new ComposedConfirmationHost(storage, policy, polling, hostPool)
        {
            EmitMissingStatusPlaceholder = emitPlaceholder,
            ScriptCommandStatusAsync = (_, _, status, _) =>
            {
                Interlocked.Increment(ref statusReads);
                return Task.FromResult(status);
            }
        };
        if (reason is not null)
        {
            restarted.ScriptSubmitResponse = (_, response) => response with { ResultPayloadOmissionReason = reason };
        }

        using HttpClient client = restarted.CreateClient();
        restarted.Clock.UtcNow = _firstUtc.AddHours(3);
        (await restarted.ReadStatusAsync(Tenant, messageId)).ShouldBeNull();

        using HttpResponseMessage retry = await restarted.PostWorkloadAsync(client, Route, command);

        await AssertOpaqueRefusalAsync(retry, command, messageId);
        restarted.BoundaryCalls.ShouldBe((1, 1, 1));
        if (reason == ResultPayloadOmissionReason.PublishFailed)
        {
            statusReads.ShouldBe(1);
        }
        else
        {
            statusReads.ShouldBeGreaterThan(2);
        }

        CommandStatusRecord? advisory = await restarted.ReadStatusAsync(Tenant, messageId);
        (advisory?.Status).ShouldBe(emitPlaceholder ? CommandStatus.Received : null);
        (advisory?.Domain).ShouldBeNull();
        EventEnvelope[] afterRestart = await restarted.ActorEventsAsync(Tenant, command.TimeEntryId.Value);
        AssertRecordingBatch(afterRestart, initialState, command, messageId);
        AssertUnchanged(original, afterRestart);
        restarted.Publisher.PublishCalls.ShouldBeEmpty();
        AssertOutcomes(restarted, command, messageId, "indeterminate-commit");
    }

    /// <summary>Lists each independently seeded restart, placeholder and acknowledgement combination.</summary>
    public static IEnumerable<TheoryDataRow<TimeEntryApprovalState, bool, ResultPayloadOmissionReason?>> FailedPublicationCases()
    {
        ResultPayloadOmissionReason?[] reasons =
            [null, ResultPayloadOmissionReason.InFlight, (ResultPayloadOmissionReason)99, ResultPayloadOmissionReason.PublishFailed];
        foreach (TimeEntryApprovalState state in new[] { TimeEntryApprovalState.Draft, TimeEntryApprovalState.Submitted })
        {
            foreach (bool placeholder in new[] { false, true })
            {
                foreach (ResultPayloadOmissionReason? reason in reasons)
                {
                    yield return new(state, placeholder, reason);
                }
            }
        }
    }

    private static void AssertUnchanged(EventEnvelope[] original, EventEnvelope[] retained)
    {
        retained.Select(item => item.MessageId).ShouldBe(original.Select(item => item.MessageId));
        for (int index = 0; index < original.Length; index++)
        {
            retained[index].Payload.ShouldBe(original[index].Payload);
            retained[index].Timestamp.EqualsExact(original[index].Timestamp).ShouldBeTrue();
            retained[index].Extensions.ShouldBeEquivalentTo(original[index].Extensions);
            (retained[index] with { Payload = original[index].Payload, Extensions = original[index].Extensions })
                .ShouldBe(original[index]);
        }
    }

    [Fact]
    public async Task CallerCancellationCancelsComposedReadbackWithoutLoggingAnIndeterminateCommit()
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        SubmitExternalTimeEntry command = RecordCommand("canceled-recording");
        string messageId = CreateMessageId(command);
        var requestCompleted = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = new ComposedConfirmationHost(storage, pool: hostPool)
        {
            RecordingRequestCompleted = failure => requestCompleted.TrySetResult(failure)
        };
        using HttpClient client = host.CreateClient();
        await host.SeedFreshCatalogAsync(client, Tenant);
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var readStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var readEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.BeforeStreamReadAsync = async token =>
        {
            if (host.BoundaryCalls.Submissions == 0)
            {
                return;
            }

            readStarted.TrySetResult(token);
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            finally
            {
                readEnded.TrySetResult();
            }
        };

        Task<HttpResponseMessage> pending = host.PostWorkloadAsync(client, Route, command, caller.Token);
        CancellationToken transport = await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        caller.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => pending);
        await readEnded.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Exception? serverFailure = await requestCompleted.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        serverFailure.ShouldBeAssignableTo<OperationCanceledException>();
        transport.IsCancellationRequested.ShouldBeTrue();
        AssertOutcomes(host, command, messageId);
        AssertRecordingBatch(await host.ActorEventsAsync(Tenant, command.TimeEntryId.Value),
            TimeEntryApprovalState.Draft, command, messageId);
    }

    [Theory]
    [InlineData("null-source-id")]
    [InlineData("blank-source-id")]
    [InlineData("missing-service-date")]
    [InlineData("null-service-date")]
    [InlineData("default-service-date")]
    [InlineData("missing-duration")]
    [InlineData("null-duration")]
    [InlineData("zero-duration")]
    [InlineData("negative-duration")]
    [InlineData("missing-billable-state")]
    [InlineData("null-billable-state")]
    [InlineData("unknown-billable-state")]
    [InlineData("undefined-billable-state")]
    public async Task InvalidRequiredRecordingValuesAreOpaquePolicyRefusals(string scenario)
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        var command = RecordCommand("invalid-recording");
        string messageId = CreateMessageId(command);
        JsonObject body = JsonSerializer.SerializeToNode(command, _jsonOptions).ShouldBeOfType<JsonObject>();
        switch (scenario)
        {
            case "null-source-id": body["source"]!["externalRequestId"] = null; break;
            case "blank-source-id": body["source"]!["externalRequestId"] = " "; break;
            case "missing-service-date": body.Remove("serviceDate"); break;
            case "null-service-date": body["serviceDate"] = null; break;
            case "default-service-date": body["serviceDate"] = "0001-01-01"; break;
            case "missing-duration": body.Remove("durationMinutes"); break;
            case "null-duration": body["durationMinutes"] = null; break;
            case "zero-duration": body["durationMinutes"] = 0; break;
            case "negative-duration": body["durationMinutes"] = -1; break;
            case "missing-billable-state": body.Remove("billableState"); break;
            case "null-billable-state": body["billableState"] = null; break;
            case "unknown-billable-state": body["billableState"] = "unknown"; break;
            case "undefined-billable-state": body["billableState"] = 99; break;
        }
        using var host = new ComposedConfirmationHost(storage, pool: hostPool);
        using HttpClient client = host.CreateClient();

        using HttpResponseMessage refusal = await host.PostWorkloadRawJsonAsync(client, Route, body.ToJsonString());

        await AssertOpaqueRefusalAsync(refusal, command, messageId);
        AssertOutcomes(host, command, messageId, "policy-refusal");
        host.BoundaryCalls.ShouldBe((0, 0, 0));
        storage.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("null", "application/json")]
    [InlineData("[]", "application/json")]
    [InlineData("{", "application/json")]
    [InlineData("{", "application/vnd.timesheets+json")]
    [InlineData("""{"source":{"sourceSystem":"supplier-api","externalRequestId":""},""", "application/json")]
    [InlineData("""{"serviceDate":"2026-11-20","serviceDate":"2026-11-21"}""", "application/json")]
    [InlineData("""{"source":{"sourceSystem":"supplier-api","sourceSystem":"supplier-api"}}""", "application/json")]
    public async Task AuthenticatedMalformedRecordingBodyReturnsOpaqueBadRequest(string body, string mediaType)
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        SubmitExternalTimeEntry command = RecordCommand("invalid-recording");
        string messageId = CreateMessageId(command);
        using var host = new ComposedConfirmationHost(storage, pool: hostPool);
        using HttpClient client = host.CreateClient();

        using HttpResponseMessage response = await host.PostWorkloadRawJsonAsync(client, Route, body, mediaType);

        await AssertOpaqueRefusalAsync(response, command, messageId, HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        AssertOutcomes(host, command, messageId);
        host.BoundaryCalls.ShouldBe((0, 0, 0));
        storage.ShouldBeEmpty();
    }

    [Fact]
    public async Task AuthenticatedBodylessAndUnsupportedMediaTypeRecordingRequestsFailClosed()
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        SubmitExternalTimeEntry command = RecordCommand("invalid-recording");
        string messageId = CreateMessageId(command);
        using var host = new ComposedConfirmationHost(storage, pool: hostPool);
        using HttpClient client = host.CreateClient();

        using HttpResponseMessage bodyless = await host.PostWorkloadWithoutBodyAsync(client, Route);
        await AssertOpaqueRefusalAsync(bodyless, command, messageId, HttpStatusCode.BadRequest);
        bodyless.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");

        using HttpResponseMessage unsupported = await host.PostWorkloadRawJsonAsync(client, Route, "{}", "text/plain");
        unsupported.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        (await unsupported.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();

        AssertOutcomes(host, command, messageId);
        host.BoundaryCalls.ShouldBe((0, 0, 0));
        storage.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{")]
    public async Task MissingRecordingIdentityTakesPrecedenceOverBodyDeserialization(string body)
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        SubmitExternalTimeEntry command = RecordCommand("invalid-recording");
        string messageId = CreateMessageId(command);
        using var host = new ComposedConfirmationHost(storage, pool: hostPool);
        using HttpClient client = host.CreateClient();
        host.SetSignedBindings("timesheets", actor: null);

        using HttpResponseMessage response = await host.PostWorkloadRawJsonAsync(client, Route, body);

        await AssertOpaqueRefusalAsync(response, command, messageId);
        AssertOutcomes(host, command, messageId, "policy-refusal");
        host.BoundaryCalls.ShouldBe((0, 0, 0));
        storage.ShouldBeEmpty();
    }

    /// <summary>Checks that delayed and preflight completion both require readback and only the first request submits.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, "in-flight")]
    [InlineData(TimeEntryApprovalState.Submitted, "in-flight")]
    [InlineData(TimeEntryApprovalState.Draft, "bare")]
    [InlineData(TimeEntryApprovalState.Submitted, "bare")]
    [InlineData(TimeEntryApprovalState.Draft, "lost")]
    [InlineData(TimeEntryApprovalState.Submitted, "lost")]
    public async Task DelayedCompletionRequiresReadbackAndPreflightCompletedSkipsSubmitAsync(
        TimeEntryApprovalState initialState, string acknowledgement)
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        SubmitExternalTimeEntry command = RecordCommand($"inflight-completed-{initialState.ToString().ToLowerInvariant()}");
        string messageId = CreateMessageId(command);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        var polling = new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromSeconds(2),
            ReadbackTimeout = TimeSpan.FromMilliseconds(200),
            PollInterval = TimeSpan.FromMilliseconds(20)
        };
        int statusReads = 0;
        int streamReads = 0;
        using var host = new ComposedConfirmationHost(storage, policy, polling, hostPool)
        {
            LoseNextSubmitAck = acknowledgement == "lost",
            ScriptSubmitResponse = (_, response) => response with
            {
                ResultPayloadOmissionReason = acknowledgement == "in-flight" ? ResultPayloadOmissionReason.InFlight : null
            },
            ScriptCommandStatusAsync = (_, _, defaultStatus, _) =>
            {
                int current = Interlocked.Increment(ref statusReads);
                return Task.FromResult(current <= 2 ? null : defaultStatus);
            },
            BeforeStreamReadAsync = _ =>
            {
                // The first read observes the missing owner before dispatch. Fault the first readback.
                if (Interlocked.Increment(ref streamReads) == 2)
                {
                    throw new EventStoreGatewayException(404, "Not Found", reasonCode: StreamReplayReasonCodes.MissingStream);
                }

                return Task.CompletedTask;
            }
        };
        using HttpClient client = host.CreateClient();
        host.Clock.UtcNow = _firstUtc;
        await host.SeedFreshCatalogAsync(client, Tenant);

        using HttpResponseMessage first = await host.PostWorkloadAsync(client, Route, command);

        first.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
        host.BoundaryCalls.Submissions.ShouldBe(1);
        statusReads.ShouldBe(3);
        host.BoundaryCalls.StreamReads.ShouldBe(3);
        EventEnvelope[] firstEvents = await host.ActorEventsAsync(Tenant, command.TimeEntryId.Value);
        AssertRecordingBatch(firstEvents, initialState, command, messageId);
        AssertOutcomes(host, command, messageId, "committed");

        host.ScriptCommandStatusAsync = null;
        host.BeforeStreamReadAsync = null;
        host.Clock.UtcNow = _firstUtc.AddMinutes(5);

        using HttpResponseMessage preflight = await host.PostWorkloadAsync(client, Route, command);

        preflight.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await preflight.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
        host.BoundaryCalls.Submissions.ShouldBe(1);
        host.BoundaryCalls.StreamReads.ShouldBe(4);
        EventEnvelope[] secondEvents = await host.ActorEventsAsync(Tenant, command.TimeEntryId.Value);
        AssertRecordingBatch(secondEvents, initialState, command, messageId);
        secondEvents.Select(item => item.MessageId).ShouldBe(firstEvents.Select(item => item.MessageId));
        AssertOutcomes(host, command, messageId, "committed", "already-recorded");
    }

    /// <summary>Checks that terminal failure or a foreign acknowledgement yields an opaque refusal without readback.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, "publish-failed", 2)]
    [InlineData(TimeEntryApprovalState.Submitted, "publish-failed", 2)]
    [InlineData(TimeEntryApprovalState.Draft, "late-publish-failed", 3)]
    [InlineData(TimeEntryApprovalState.Submitted, "late-publish-failed", 3)]
    [InlineData(TimeEntryApprovalState.Draft, "foreign-ack-correlation", 1)]
    [InlineData(TimeEntryApprovalState.Submitted, "foreign-ack-correlation", 1)]
    [InlineData(TimeEntryApprovalState.Draft, "foreign-ack-message", 1)]
    [InlineData(TimeEntryApprovalState.Submitted, "foreign-ack-message", 1)]
    [InlineData(TimeEntryApprovalState.Draft, "timed-out", 3)]
    [InlineData(TimeEntryApprovalState.Submitted, "timed-out", 3)]
    public async Task InFlightComposedRecordingHonorsTerminalFailureAndRejectsForeignAckIdsAsync(
        TimeEntryApprovalState initialState, string scenario, int expectedStatusReads)
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        SubmitExternalTimeEntry command = RecordCommand($"inflight-guard-{initialState.ToString().ToLowerInvariant()}");
        string messageId = CreateMessageId(command);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        var polling = new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromSeconds(2),
            ReadbackTimeout = TimeSpan.FromMilliseconds(200),
            PollInterval = TimeSpan.FromMilliseconds(20)
        };
        int statusReads = 0;
        CommandStatus terminal = scenario == "timed-out" ? CommandStatus.TimedOut : CommandStatus.PublishFailed;
        CommandStatusQueryResponse failure = new(
            messageId,
            terminal.ToString(),
            (int)terminal,
            null,
            messageId)
        {
            TenantId = Tenant,
            Domain = "timesheets",
            AggregateId = command.TimeEntryId.Value
        };
        using var host = new ComposedConfirmationHost(storage, policy, polling, hostPool)
        {
            ScriptSubmitResponse = (_, response) => scenario switch
            {
                "foreign-ack-correlation" => response with
                {
                    CorrelationId = "foreign-correlation",
                    ResultPayloadOmissionReason = ResultPayloadOmissionReason.InFlight
                },
                "foreign-ack-message" => response with
                {
                    MessageId = "foreign-message",
                    ResultPayloadOmissionReason = ResultPayloadOmissionReason.InFlight
                },
                _ => response with { ResultPayloadOmissionReason = ResultPayloadOmissionReason.InFlight }
            },
            ScriptCommandStatusAsync = (_, _, _, _) =>
            {
                int current = Interlocked.Increment(ref statusReads);
                return scenario switch
                {
                    "publish-failed" when current >= 2 => Task.FromResult<CommandStatusQueryResponse?>(failure),
                    "late-publish-failed" or "timed-out" when current >= 3 => Task.FromResult<CommandStatusQueryResponse?>(failure),
                    _ => Task.FromResult<CommandStatusQueryResponse?>(null)
                };
            }
        };
        using HttpClient client = host.CreateClient();
        host.Clock.UtcNow = _firstUtc;
        await host.SeedFreshCatalogAsync(client, Tenant);

        using HttpResponseMessage response = await host.PostWorkloadAsync(client, Route, command);

        await AssertOpaqueRefusalAsync(response, command, messageId);
        host.BoundaryCalls.Submissions.ShouldBe(1);
        statusReads.ShouldBe(expectedStatusReads);
        host.BoundaryCalls.StreamReads.ShouldBe(1);
        AssertRecordingBatch(await host.ActorEventsAsync(Tenant, command.TimeEntryId.Value), initialState, command, messageId);
        AssertOutcomes(host, command, messageId, "indeterminate-commit");
    }

    [Theory]
    [InlineData(TimeEntryApprovalState.Draft)]
    [InlineData(TimeEntryApprovalState.Submitted)]
    public async Task InFlightComposedWithoutOwnerProofWithholdsSuccess(TimeEntryApprovalState initialState)
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        SubmitExternalTimeEntry command = RecordCommand($"inflight-missing-{initialState.ToString().ToLowerInvariant()}");
        string messageId = CreateMessageId(command);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        var polling = new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromSeconds(2),
            ReadbackTimeout = TimeSpan.FromMilliseconds(80),
            PollInterval = TimeSpan.FromMilliseconds(20)
        };
        using var host = new ComposedConfirmationHost(storage, policy, polling, hostPool)
        {
            ScriptSubmitResponse = (_, response) => response with
            {
                ResultPayloadOmissionReason = ResultPayloadOmissionReason.InFlight
            },
            BeforeStreamReadAsync = _ => throw new EventStoreGatewayException(
                404, "Not Found", reasonCode: StreamReplayReasonCodes.MissingStream)
        };
        using HttpClient client = host.CreateClient();
        host.Clock.UtcNow = _firstUtc;
        await host.SeedFreshCatalogAsync(client, Tenant);

        using HttpResponseMessage response = await host.PostWorkloadAsync(client, Route, command);

        await AssertOpaqueRefusalAsync(response, command, messageId);
        host.BoundaryCalls.Submissions.ShouldBe(1);
        host.BoundaryCalls.StreamReads.ShouldBeGreaterThanOrEqualTo(2);
        AssertRecordingBatch(await host.ActorEventsAsync(Tenant, command.TimeEntryId.Value), initialState, command, messageId);
        AssertOutcomes(host, command, messageId, "indeterminate-commit");
    }

    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, "wrong-correlation")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-correlation")]
    [InlineData(TimeEntryApprovalState.Draft, "wrong-event-count")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-event-count")]
    [InlineData(TimeEntryApprovalState.Draft, "wrong-aggregate-id")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-aggregate-id")]
    public async Task InFlightComposedTransitionToMismatchedCompletedReceiptWithholdsSuccess(
        TimeEntryApprovalState initialState, string scenario)
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        SubmitExternalTimeEntry command = RecordCommand($"inflight-mismatch-{initialState.ToString().ToLowerInvariant()}");
        string messageId = CreateMessageId(command);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        var polling = new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromSeconds(2),
            ReadbackTimeout = TimeSpan.FromMilliseconds(200),
            PollInterval = TimeSpan.FromMilliseconds(20)
        };
        int statusReads = 0;
        using var host = new ComposedConfirmationHost(storage, policy, polling, hostPool)
        {
            ScriptSubmitResponse = (_, response) => response with
            {
                ResultPayloadOmissionReason = ResultPayloadOmissionReason.InFlight
            },
            ScriptCommandStatusAsync = (_, _, defaultStatus, _) =>
            {
                int current = Interlocked.Increment(ref statusReads);
                if (current <= 2)
                {
                    return Task.FromResult<CommandStatusQueryResponse?>(null);
                }

                CommandStatusQueryResponse completed = defaultStatus.ShouldNotBeNull();
                CommandStatusQueryResponse mismatched = scenario switch
                {
                    "wrong-correlation" => completed with { CorrelationId = "other-correlation" },
                    "wrong-event-count" => completed with
                    {
                        EventCount = (completed.EventCount ?? 1) + 1,
                        CommittedEventSequence = (completed.CommittedEventSequence ?? 1) + 1
                    },
                    _ => completed with { AggregateId = "other-entry" }
                };
                return Task.FromResult<CommandStatusQueryResponse?>(mismatched);
            }
        };
        using HttpClient client = host.CreateClient();
        host.Clock.UtcNow = _firstUtc;
        await host.SeedFreshCatalogAsync(client, Tenant);

        using HttpResponseMessage response = await host.PostWorkloadAsync(client, Route, command);

        await AssertOpaqueRefusalAsync(response, command, messageId);
        host.BoundaryCalls.Submissions.ShouldBe(1);
        statusReads.ShouldBe(3);
        host.BoundaryCalls.StreamReads.ShouldBe(1);
        AssertRecordingBatch(await host.ActorEventsAsync(Tenant, command.TimeEntryId.Value), initialState, command, messageId);
        AssertOutcomes(host, command, messageId, "indeterminate-commit");
    }

    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, false)]
    [InlineData(TimeEntryApprovalState.Submitted, false)]
    [InlineData(TimeEntryApprovalState.Draft, true)]
    [InlineData(TimeEntryApprovalState.Submitted, true)]
    public async Task InFlightComposedStallHonorsSingleDeadlineAndCallerCancellationPropagatesWithoutLogging(
        TimeEntryApprovalState initialState, bool cancelCaller)
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        SubmitExternalTimeEntry command = RecordCommand($"inflight-stall-{initialState.ToString().ToLowerInvariant()}");
        string messageId = CreateMessageId(command);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        var polling = new MagicLinkSubmissionPollingOptions
        {
            Timeout = cancelCaller ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(2),
            ReadbackTimeout = cancelCaller ? TimeSpan.FromSeconds(2) : TimeSpan.FromMilliseconds(80),
            PollInterval = TimeSpan.FromMilliseconds(20)
        };
        var requestCompleted = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var readStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var readEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readTokens = new ConcurrentQueue<CancellationToken>();
        int streamReads = 0;
        using var host = new ComposedConfirmationHost(storage, policy, polling, hostPool)
        {
            RecordingRequestCompleted = failure => requestCompleted.TrySetResult(failure),
            ScriptSubmitResponse = (_, response) => response with
            {
                ResultPayloadOmissionReason = ResultPayloadOmissionReason.InFlight
            },
            BeforeStreamReadAsync = async token =>
            {
                if (Interlocked.Increment(ref streamReads) == 1)
                {
                    return;
                }

                readTokens.Enqueue(token);
                readStarted.TrySetResult(token);
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                finally
                {
                    readEnded.TrySetResult();
                }
            }
        };
        using HttpClient client = host.CreateClient();
        host.Clock.UtcNow = _firstUtc;
        await host.SeedFreshCatalogAsync(client, Tenant);

        if (cancelCaller)
        {
            using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            Task<HttpResponseMessage> pending = host.PostWorkloadAsync(client, Route, command, caller.Token);
            CancellationToken transport = await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            caller.Cancel();

            await Should.ThrowAsync<OperationCanceledException>(() => pending);
            await readEnded.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            Exception? serverFailure = await requestCompleted.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            serverFailure.ShouldBeAssignableTo<OperationCanceledException>();
            transport.IsCancellationRequested.ShouldBeTrue();
            host.BoundaryCalls.Submissions.ShouldBe(1);
            AssertOutcomes(host, command, messageId);
            AssertRecordingBatch(await host.ActorEventsAsync(Tenant, command.TimeEntryId.Value), initialState, command, messageId);
        }
        else
        {
            TimeSpan transportTolerance = TimeSpan.FromMilliseconds(750);
            Stopwatch elapsed = Stopwatch.StartNew();
            using HttpResponseMessage timedOut = await host.PostWorkloadAsync(client, Route, command)
                .WaitAsync(polling.Timeout + transportTolerance, TestContext.Current.CancellationToken);
            elapsed.Elapsed.ShouldBeInRange(polling.Timeout - TimeSpan.FromMilliseconds(25), polling.Timeout + transportTolerance);

            await AssertOpaqueRefusalAsync(timedOut, command, messageId);
            readTokens.ShouldNotBeEmpty();
            readTokens.ShouldAllBe(token => token.IsCancellationRequested);
            host.BoundaryCalls.Submissions.ShouldBe(1);
            AssertOutcomes(host, command, messageId, "indeterminate-commit");
            AssertRecordingBatch(await host.ActorEventsAsync(Tenant, command.TimeEntryId.Value), initialState, command, messageId);
        }
    }

    private async Task<(ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager> Storage, EventEnvelope[] Original)>
        SeedUnpublishedBatchAsync(
            TimeEntryApprovalState initialState,
            SubmitExternalTimeEntry command,
            string messageId,
            ExternalContributionPolicyOptions policy,
            MagicLinkSubmissionPollingOptions? polling = null)
    {
        var storage = new ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>();
        using var seedHost = new ComposedConfirmationHost(storage, policy, polling, hostPool);
        using HttpClient seedClient = seedHost.CreateClient();
        seedHost.Clock.UtcNow = _firstUtc;
        await seedHost.SeedFreshCatalogAsync(seedClient, Tenant);
        seedHost.Publisher.SetupFailure();

        using HttpResponseMessage failed = await seedHost.PostWorkloadAsync(seedClient, Route, command);

        await AssertOpaqueRefusalAsync(failed, command, messageId);
        (await seedHost.ReadStatusAsync(Tenant, messageId)).ShouldNotBeNull().Status
            .ShouldBeOneOf(CommandStatus.PublishFailed, CommandStatus.Processing);
        EventEnvelope[] original = await seedHost.ActorEventsAsync(Tenant, command.TimeEntryId.Value);
        AssertRecordingBatch(original, initialState, command, messageId);
        seedHost.Publisher.PublishCalls.ShouldContain(call => call.CorrelationId == messageId
            && call.Events.Select(item => item.MessageId).SequenceEqual(original.Select(item => item.MessageId)));
        seedHost.Publisher.TotalEventsPublished.ShouldBe(0);
        AssertOutcomes(seedHost, command, messageId, "indeterminate-commit");
        return (storage, original);
    }

    private static SubmitExternalTimeEntry RecordCommand(string entryId)
        => new(new TimeEntryId(entryId),
            TimeEntryTargetReference.ForProject(new ProjectReference("project-1")),
            new PartyReference(Actor), new ActivityTypeId("activity-1"), new DateOnly(2026, 11, 20),
            60, BillableState.Billable, new ExternalContributionSource("supplier-api", "private-record-request"))
        {
            Comment = new TimeEntryComment(PrivateNote, TimeEntryCommentPolicy.SensitiveDefault)
        };

    private static string CreateMessageId(SubmitExternalTimeEntry command)
        => ExternalContributionConfirmationPersistenceTests.ExpectedMessageId(JsonSerializer.Serialize(new[]
        {
            "record", Tenant, Actor, command.TimeEntryId.Value, command.Source.SourceSystem, command.Source.ExternalRequestId
        }));

    private static void AssertRecordingBatch(
        EventEnvelope[] events, TimeEntryApprovalState initialState, SubmitExternalTimeEntry command, string messageId,
        long firstSequence = 1)
    {
        bool submitted = initialState == TimeEntryApprovalState.Submitted;
        events.Select(item => item.EventTypeName).ShouldBe(submitted
            ? [typeof(StoredTimeEntryRecorded).FullName!, typeof(StoredTimeEntrySubmitted).FullName!]
            : [typeof(StoredTimeEntryRecorded).FullName!]);
        events.Select(item => item.SequenceNumber).ShouldBe(submitted ? [firstSequence, firstSequence + 1] : [firstSequence]);
        events.ShouldAllBe(item => item.UserId == Actor && !string.IsNullOrWhiteSpace(item.MessageId));
        events.Select(item => item.MessageId).Distinct().Count().ShouldBe(events.Length);
        events.ShouldAllBe(item => item.CorrelationId == messageId && item.CausationId == messageId);
        var recorded = JsonSerializer.Deserialize<StoredTimeEntryRecorded>(events[0].Payload, _jsonOptions).ShouldNotBeNull().Event;
        recorded.TimeEntryId.ShouldBe(command.TimeEntryId);
        recorded.ExternalSource.ShouldBe(command.Source);
        recorded.ApprovalState.ShouldBe(TimeEntryApprovalState.Draft);
        if (submitted)
        {
            var receipt = JsonSerializer.Deserialize<StoredTimeEntrySubmitted>(events[1].Payload, _jsonOptions).ShouldNotBeNull().Event;
            receipt.SubmittedAtUtc.ShouldBe(_firstUtc);
            receipt.SubmittedAtUtc.Offset.ShouldBe(TimeSpan.Zero);
            receipt.ApprovalState.ShouldBe(TimeEntryApprovalState.Submitted);
            receipt.Submitter.ShouldBe(new PartyReference(Actor));
            receipt.Tenant.ShouldBe(new TenantReference(Tenant));
        }
    }

    private static async Task AssertOpaqueRefusalAsync(
        HttpResponseMessage response, SubmitExternalTimeEntry command, string messageId,
        HttpStatusCode statusCode = HttpStatusCode.Forbidden)
    {
        response.StatusCode.ShouldBe(statusCode);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("External contribution request was not accepted.");
        body.ShouldNotContain("policy-refusal");
        body.ShouldNotContain("indeterminate-commit");
        AssertNoSensitiveData(body, command, messageId);
    }

    private static void AssertOutcomes(ComposedConfirmationHost host, SubmitExternalTimeEntry command, string messageId, params string[] outcomes)
    {
        string[] logs = host.Logs.MessagesFor(typeof(TimeEntryRecordSubmissionService).FullName!);
        logs.Length.ShouldBe(outcomes.Length);
        for (int index = 0; index < logs.Length; index++)
        {
            logs[index].ShouldContain($"outcome={outcomes[index]}");
            Regex.IsMatch(logs[index], @"trace=[0-9a-f]{32}\b").ShouldBeTrue(logs[index]);
            AssertNoSensitiveData(logs[index], command, messageId);
        }
    }

    private static void AssertNoSensitiveData(string text, SubmitExternalTimeEntry command, string messageId)
    {
        foreach (string sensitive in new[]
        {
            Tenant, Actor, command.TimeEntryId.Value, command.Target.TargetId,
            command.Source.SourceSystem, command.Source.ExternalRequestId, PrivateNote, messageId,
            nameof(ResultPayloadOmissionReason.PublishFailed), nameof(ResultPayloadOmissionReason.InFlight),
            nameof(SubmitCommandResponse.ResultPayloadOmissionReason), "EventStore",
            "token", "bearer", "secret"
        })
        {
            text.ShouldNotContain(sensitive, Case.Insensitive);
        }
    }
}
