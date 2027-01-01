using System.Diagnostics;
using System.Net;
using System.Text.Json;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.Timesheets.Contracts.Commands.MagicLinks;
using Hexalith.Timesheets.Contracts.Events.MagicLinks;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Models.MagicLinks;
using Hexalith.Timesheets.Contracts.Policies;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.MagicLinks.Commands;
using Hexalith.Timesheets.Tests;

using Microsoft.Extensions.Options;

using NSubstitute;

using Shouldly;

using ServerMagicLinkCapabilityState = Hexalith.Timesheets.Server.MagicLinks.MagicLinkCapabilityState;

namespace Hexalith.Timesheets.Server.Tests;

public sealed class MagicLinkDurableSubmissionServiceTests
{
    /// <summary>Stops immediately on a definitive 403 submit refusal without polling or readback.</summary>
    [Theory]
    [InlineData("issue")]
    [InlineData("confirm")]
    [InlineData("adjust")]
    public async Task DefinitiveForbiddenSubmitRefusalStopsImmediatelyWithoutPolling(string operation)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(null));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SubmitCommandResponse>(
                new EventStoreGatewayException(403, "gateway-refusal", retryable: false)));
        var clock = new PollingTestTimeProvider();
        long started = clock.GetTimestamp();
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromSeconds(5),
            PollInterval = TimeSpan.FromMilliseconds(10)
        }), null, clock);
        CancellationToken testToken = TestContext.Current.CancellationToken;
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        Task<bool> submitted = SubmitObservedOperationAsync(service, operation, guard.Token);
        try
        {
            (await submitted.WaitAsync(TimeSpan.FromMilliseconds(500), testToken)).ShouldBeFalse();
        }
        finally
        {
            await guard.CancelAsync();
        }

        clock.GetElapsedTime(started).ShouldBe(TimeSpan.Zero);
        await gateway.Received(1).GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>());
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Supplies every definitive refusal and ambiguous gateway fault case for observed submissions.</summary>
    public static TheoryData<string, int, string?, bool?, bool> ObservedGatewaySubmitMatrix()
    {
        var data = new TheoryData<string, int, string?, bool?, bool>();
        (int StatusCode, string? RetryAfter, bool? Retryable, bool Definitive)[] cases =
        [
            (400, null, null, true),
            (401, null, null, true),
            (403, null, null, true),
            (404, null, null, true),
            (405, null, null, true),
            (409, null, null, true),
            (409, null, false, true),
            (413, null, null, true),
            (415, null, null, true),
            (422, null, null, true),
            (202, null, null, false),
            (408, null, null, false),
            (409, "1", null, false),
            (409, null, true, false),
            (429, null, null, false),
            (500, null, null, false),
            (503, null, false, false),
            (504, null, null, false)
        ];
        foreach (string operation in new[] { "issue", "confirm", "adjust" })
        {
            foreach ((int statusCode, string? retryAfter, bool? retryable, bool definitive) in cases)
            {
                data.Add(operation, statusCode, retryAfter, retryable, definitive);
            }
        }

        return data;
    }

    /// <summary>Stops immediately on definitive submit refusals and continues observing ambiguous gateway faults.</summary>
    [Theory]
    [MemberData(nameof(ObservedGatewaySubmitMatrix))]
    public async Task ImmediateSubmitFailureMatrixSeparatesDefinitiveRefusalsFromAmbiguousFaults(
        string operation, int statusCode, string? retryAfter, bool? retryable, bool definitive)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        string? submittedMessageId = null;
        int statusReads = 0;
        var probedMessageIds = new List<string>();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string messageId = call.ArgAt<string>(1);
                probedMessageIds.Add(messageId);
                return Task.FromResult<CommandStatusQueryResponse?>(Interlocked.Increment(ref statusReads) == 1
                    ? null
                    : ObservedOperationStatus(operation, messageId));
            });
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                submittedMessageId = call.ArgAt<SubmitCommandRequest>(0).MessageId;
                return Task.FromException<SubmitCommandResponse>(
                    new EventStoreGatewayException(statusCode, "fixture-refusal", retryAfter: retryAfter, retryable: retryable));
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(ObservedReceiptPage(operation, submittedMessageId!)));

        var clock = new PollingTestTimeProvider();
        long started = clock.GetTimestamp();
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromSeconds(5),
            PollInterval = TimeSpan.FromMilliseconds(10)
        }), null, clock);

        bool succeeded = await SubmitObservedOperationAsync(service, operation, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        succeeded.ShouldBe(!definitive);
        clock.GetElapsedTime(started).ShouldBe(TimeSpan.Zero);
        submittedMessageId.ShouldNotBeNullOrWhiteSpace();
        probedMessageIds.Distinct().ShouldHaveSingleItem().ShouldBe(submittedMessageId);
        statusReads.ShouldBe(definitive ? 1 : 2);
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.Received(definitive ? 0 : 1).ReadWorkloadStreamAsync(
            Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Continues observing the original identity on non-gateway ambiguous submit exceptions.</summary>
    [Theory]
    [InlineData("issue", "http")]
    [InlineData("confirm", "timeout")]
    [InlineData("adjust", "internal-cancel")]
    public async Task AmbiguousTransportSubmitFaultsObserveOriginalIdentityToVerifiedCompletion(
        string operation, string faultKind)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        string? submittedMessageId = null;
        int statusReads = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string messageId = call.ArgAt<string>(1);
                return Task.FromResult<CommandStatusQueryResponse?>(Interlocked.Increment(ref statusReads) switch
                {
                    1 => null,
                    2 => ObservedOperationStatus(operation, messageId, CommandStatus.Processing),
                    _ => ObservedOperationStatus(operation, messageId, CommandStatus.Completed)
                });
            });
        Exception fault = faultKind switch
        {
            "http" => new HttpRequestException("connection reset"),
            "timeout" => new TimeoutException("gateway timeout"),
            _ => new TaskCanceledException("http client timeout")
        };
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                submittedMessageId = call.ArgAt<SubmitCommandRequest>(0).MessageId;
                return Task.FromException<SubmitCommandResponse>(fault);
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(ObservedReceiptPage(operation, submittedMessageId!)));

        var clock = new PollingTestTimeProvider();
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromMilliseconds(200),
            PollInterval = TimeSpan.FromMilliseconds(10)
        }), null, clock);
        CancellationToken testToken = TestContext.Current.CancellationToken;
        Task<bool> submitted = SubmitObservedOperationAsync(service, operation, testToken);

        await clock.WaitForPollAsync(testToken);
        submitted.IsCompleted.ShouldBeFalse();
        clock.Advance(TimeSpan.FromMilliseconds(10));

        (await submitted.WaitAsync(TimeSpan.FromSeconds(2), testToken)).ShouldBeTrue();
        statusReads.ShouldBe(3);
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.Received(1).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Cancels an in-flight status probe and stops immediately when a raced submit refusal or mismatch arrives.</summary>
    [Theory]
    [InlineData("issue", false)]
    [InlineData("confirm", false)]
    [InlineData("adjust", false)]
    [InlineData("confirm", true)]
    public async Task RacedDefinitiveRefusalOrMismatchDuringActiveProbeCancelsProbeAndStopsImmediately(
        string operation, bool messageIdMismatch)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        var submitTcs = new TaskCompletionSource<SubmitCommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeTcs = new TaskCompletionSource<CommandStatusQueryResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        int statusReads = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                if (Interlocked.Increment(ref statusReads) == 1)
                {
                    return Task.FromResult<CommandStatusQueryResponse?>(null);
                }

                probeStarted.TrySetResult(call.ArgAt<CancellationToken>(2));
                return probeTcs.Task;
            });
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(submitTcs.Task);

        var clock = new PollingTestTimeProvider();
        long started = clock.GetTimestamp();
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromSeconds(5),
            PollInterval = TimeSpan.FromMilliseconds(10)
        }), null, clock);
        CancellationToken testToken = TestContext.Current.CancellationToken;
        Task<bool> submitted = SubmitObservedOperationAsync(service, operation, testToken);

        CancellationToken probeToken = await probeStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), testToken);
        submitted.IsCompleted.ShouldBeFalse();
        probeToken.IsCancellationRequested.ShouldBeFalse();

        if (messageIdMismatch)
        {
            submitTcs.SetResult(new SubmitCommandResponse("forged-id", MessageId: "forged-id"));
        }
        else
        {
            submitTcs.SetException(new EventStoreGatewayException(403, "late-refusal", retryable: false));
        }

        (await submitted.WaitAsync(TimeSpan.FromSeconds(2), testToken)).ShouldBeFalse();
        clock.GetElapsedTime(started).ShouldBe(TimeSpan.Zero);
        probeToken.IsCancellationRequested.ShouldBeTrue();
        statusReads.ShouldBe(2);
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Cancels the poll delay timer and stops immediately when a raced definitive refusal arrives during delay.</summary>
    [Theory]
    [InlineData("issue")]
    [InlineData("confirm")]
    [InlineData("adjust")]
    public async Task RacedDefinitiveRefusalDuringPollDelayCancelsDelayAndStopsImmediately(string operation)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        var submitTcs = new TaskCompletionSource<SubmitCommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        int statusReads = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<CommandStatusQueryResponse?>(Interlocked.Increment(ref statusReads) == 1
                ? null
                : ObservedOperationStatus(operation, call.ArgAt<string>(1), CommandStatus.Processing)));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(submitTcs.Task);

        var clock = new PollingTestTimeProvider();
        long started = clock.GetTimestamp();
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromSeconds(5),
            PollInterval = TimeSpan.FromMilliseconds(10)
        }), null, clock);
        CancellationToken testToken = TestContext.Current.CancellationToken;
        Task<bool> submitted = SubmitObservedOperationAsync(service, operation, testToken);

        await clock.WaitForPollAsync(testToken);
        submitted.IsCompleted.ShouldBeFalse();
        submitTcs.SetException(new EventStoreGatewayException(422, "late-refusal-during-delay", retryable: false));

        (await submitted.WaitAsync(TimeSpan.FromSeconds(2), testToken)).ShouldBeFalse();
        clock.GetElapsedTime(started).ShouldBe(TimeSpan.Zero);
        statusReads.ShouldBe(2);
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Keeps a completed status probe when a definitive submit refusal completes at the same time.</summary>
    [Theory]
    [InlineData("issue")]
    [InlineData("confirm")]
    [InlineData("adjust")]
    public async Task CompletedProbeWinsOverSimultaneousDefinitiveSubmitRefusal(string operation)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        var submitTcs = new TaskCompletionSource<SubmitCommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? submittedMessageId = null;
        int statusReads = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                if (Interlocked.Increment(ref statusReads) == 1)
                {
                    return Task.FromResult<CommandStatusQueryResponse?>(null);
                }

                string messageId = call.ArgAt<string>(1);
                submitTcs.TrySetException(new EventStoreGatewayException(409, "late-conflict", retryable: false));
                return Task.FromResult<CommandStatusQueryResponse?>(
                    ObservedOperationStatus(operation, messageId, CommandStatus.Completed));
            });
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                submittedMessageId = call.ArgAt<SubmitCommandRequest>(0).MessageId;
                return submitTcs.Task;
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(ObservedReceiptPage(operation, submittedMessageId!)));

        var service = Service(gateway, 500, 10);
        (await SubmitObservedOperationAsync(service, operation, TestContext.Current.CancellationToken)).ShouldBeTrue();
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.Received(1).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Permits status checks while acknowledgement is pending and cancels the pending submit after proof.</summary>
    [Theory]
    [InlineData("issue")]
    [InlineData("confirm")]
    [InlineData("adjust")]
    public async Task PendingSubmitAcknowledgementSucceedsOnVerifiedCompletionAndCancelsPendingSubmit(string operation)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        var pendingSubmit = new TaskCompletionSource<SubmitCommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken submitToken = default;
        string? submittedMessageId = null;
        int statusReads = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string messageId = call.ArgAt<string>(1);
                return Task.FromResult<CommandStatusQueryResponse?>(Interlocked.Increment(ref statusReads) switch
                {
                    1 => null,
                    2 => ObservedOperationStatus(operation, messageId, CommandStatus.Processing),
                    _ => ObservedOperationStatus(operation, messageId, CommandStatus.Completed)
                });
            });
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                submittedMessageId = call.ArgAt<SubmitCommandRequest>(0).MessageId;
                submitToken = call.ArgAt<CancellationToken>(1);
                return pendingSubmit.Task;
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(ObservedReceiptPage(operation, submittedMessageId!)));

        var clock = new PollingTestTimeProvider();
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromMilliseconds(200),
            PollInterval = TimeSpan.FromMilliseconds(10)
        }), null, clock);
        CancellationToken testToken = TestContext.Current.CancellationToken;
        Task<bool> submitted = SubmitObservedOperationAsync(service, operation, testToken);

        await clock.WaitForPollAsync(testToken);
        submitToken.IsCancellationRequested.ShouldBeFalse();
        clock.Advance(TimeSpan.FromMilliseconds(10));

        (await submitted.WaitAsync(TimeSpan.FromSeconds(2), testToken)).ShouldBeTrue();
        submitToken.IsCancellationRequested.ShouldBeTrue();
        statusReads.ShouldBe(3);
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.Received(1).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Keeps awaiting active probe or poll delay when an ambiguous submit fault arrives mid-observation.</summary>
    [Theory]
    [InlineData("issue", true)]
    [InlineData("confirm", false)]
    [InlineData("adjust", true)]
    public async Task RacedAmbiguousSubmitFaultKeepsPollingUnderOriginalDeadline(string operation, bool duringProbe)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        var submitTcs = new TaskCompletionSource<SubmitCommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeTcs = new TaskCompletionSource<CommandStatusQueryResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? submittedMessageId = null;
        int statusReads = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string messageId = call.ArgAt<string>(1);
                int read = Interlocked.Increment(ref statusReads);
                if (read == 1)
                {
                    return Task.FromResult<CommandStatusQueryResponse?>(null);
                }

                if (duringProbe && read == 2)
                {
                    probeStarted.TrySetResult(call.ArgAt<CancellationToken>(2));
                    return probeTcs.Task;
                }

                return Task.FromResult<CommandStatusQueryResponse?>(
                    ObservedOperationStatus(operation, messageId,
                        !duringProbe && read == 2 ? CommandStatus.Processing : CommandStatus.Completed));
            });
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                submittedMessageId = call.ArgAt<SubmitCommandRequest>(0).MessageId;
                return submitTcs.Task;
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(ObservedReceiptPage(operation, submittedMessageId!)));

        var clock = new PollingTestTimeProvider();
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromMilliseconds(200),
            PollInterval = TimeSpan.FromMilliseconds(10)
        }), null, clock);
        CancellationToken testToken = TestContext.Current.CancellationToken;
        Task<bool> submitted = SubmitObservedOperationAsync(service, operation, testToken);

        if (duringProbe)
        {
            CancellationToken probeToken = await probeStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), testToken);
            submitTcs.SetException(new TaskCanceledException("internal transport timeout"));
            await Task.Delay(20, testToken);
            submitted.IsCompleted.ShouldBeFalse();
            probeToken.IsCancellationRequested.ShouldBeFalse();
            probeTcs.SetResult(ObservedOperationStatus(operation, submittedMessageId!, CommandStatus.Completed));
        }
        else
        {
            await clock.WaitForPollAsync(testToken);
            submitTcs.SetException(new EventStoreGatewayException(409, "retry-guided", retryAfter: "1"));
            await Task.Delay(20, testToken);
            submitted.IsCompleted.ShouldBeFalse();
            clock.Advance(TimeSpan.FromMilliseconds(10));
        }

        (await submitted.WaitAsync(TimeSpan.FromSeconds(2), testToken)).ShouldBeTrue();
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Stops at the original deadline when an ambiguous submit fault never reaches terminal status.</summary>
    [Theory]
    [InlineData("issue", HttpStatusCode.ServiceUnavailable, """{"status":403}""", false)]
    [InlineData("confirm", HttpStatusCode.ServiceUnavailable, """{"status":403}""", false)]
    [InlineData("adjust", HttpStatusCode.ServiceUnavailable, """{"status":403}""", false)]
    [InlineData("issue", HttpStatusCode.Conflict, """{"status":409,"retryable":true}""", false)]
    [InlineData("confirm", HttpStatusCode.Conflict, """{"status":409,"retryable":true}""", false)]
    [InlineData("adjust", HttpStatusCode.Conflict, """{"status":409,"retryable":true}""", false)]
    [InlineData("confirm", HttpStatusCode.Forbidden, """{"status":403}""", true)]
    [InlineData("adjust", HttpStatusCode.Forbidden, "{", true)]
    public async Task AmbiguousSubmitFaultExpiresAtOriginalDeadline(
        string operation, HttpStatusCode status, string problem, bool retryAfter)
    {
        using var failure = new GatewaySubmitFailure(status, problem, retryAfter);
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(null));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => failure.SubmitAsync(call.Arg<SubmitCommandRequest>(), call.Arg<CancellationToken>()));
        var clock = new PollingTestTimeProvider();
        long started = clock.GetTimestamp();
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromMilliseconds(40),
            PollInterval = TimeSpan.FromMilliseconds(10)
        }), null, clock);
        CancellationToken testToken = TestContext.Current.CancellationToken;
        Task<bool> submitted = SubmitObservedOperationAsync(service, operation, testToken);

        submitted.IsCompleted.ShouldBeFalse();
        for (int poll = 0; poll < 3; poll++)
        {
            await clock.WaitForPollAsync(testToken);
            submitted.IsCompleted.ShouldBeFalse();
            clock.Advance(TimeSpan.FromMilliseconds(10));
        }

        await clock.WaitForPollAsync(testToken);
        submitted.IsCompleted.ShouldBeFalse();
        clock.Advance(TimeSpan.FromMilliseconds(10));

        (await submitted.WaitAsync(TimeSpan.FromSeconds(2), testToken)).ShouldBeFalse();
        failure.Error.ShouldNotBeNull().StatusCode.ShouldBe((int)status);
        failure.Error.RetryAfter.ShouldBe(retryAfter ? "60" : null);
        failure.Error.Retryable.ShouldBe(status == HttpStatusCode.Conflict ? true : (bool?)null);
        clock.GetElapsedTime(started).ShouldBe(TimeSpan.FromMilliseconds(40));
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Terminal non-Completed status cancels an in-flight pending submit without reading the stream.</summary>
    [Theory]
    [InlineData("issue", CommandStatus.Rejected)]
    [InlineData("confirm", CommandStatus.PublishFailed)]
    [InlineData("adjust", CommandStatus.TimedOut)]
    public async Task TerminalNonCompletedStatusCancelsPendingSubmitWithoutReadback(
        string operation, CommandStatus terminalStatus)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        CancellationToken submitToken = default;
        var pendingSubmit = new TaskCompletionSource<SubmitCommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        int statusReads = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<CommandStatusQueryResponse?>(Interlocked.Increment(ref statusReads) == 1
                ? null
                : ObservedOperationStatus(operation, call.ArgAt<string>(1), terminalStatus)));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                submitToken = call.ArgAt<CancellationToken>(1);
                return pendingSubmit.Task;
            });

        (await SubmitObservedOperationAsync(Service(gateway, 500, 10), operation, TestContext.Current.CancellationToken))
            .ShouldBeFalse();

        submitToken.IsCancellationRequested.ShouldBeTrue();
        statusReads.ShouldBe(2);
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Status-read refusal stops observation and cancels pending submit without classifying it as a submit refusal.</summary>
    [Theory]
    [InlineData("issue")]
    [InlineData("confirm")]
    [InlineData("adjust")]
    public async Task RefusedStatusReadDuringPendingSubmitStopsAndCancelsPendingSubmit(string operation)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        CancellationToken submitToken = default;
        var pendingSubmit = new TaskCompletionSource<SubmitCommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        int statusReads = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Interlocked.Increment(ref statusReads) == 1
                ? Task.FromResult<CommandStatusQueryResponse?>(null)
                : Task.FromException<CommandStatusQueryResponse?>(new EventStoreGatewayException(403, "status-denied")));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                submitToken = call.ArgAt<CancellationToken>(1);
                return pendingSubmit.Task;
            });

        (await SubmitObservedOperationAsync(Service(gateway, 500, 10), operation, TestContext.Current.CancellationToken))
            .ShouldBeFalse();

        submitToken.IsCancellationRequested.ShouldBeTrue();
        statusReads.ShouldBe(2);
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Propagates pre-cancelled caller tokens before invoking any gateway operation.</summary>
    [Theory]
    [InlineData("issue")]
    [InlineData("confirm")]
    [InlineData("adjust")]
    public async Task PreCancelledCallerTokenPropagatesWithoutCallingGateway(string operation)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        using var caller = new CancellationTokenSource();
        caller.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() =>
            SubmitObservedOperationAsync(Service(gateway, 500, 10), operation, caller.Token));

        await gateway.DidNotReceive().GetWorkloadCommandStatusAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(
            Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Propagates caller cancellation while submit and probe are in flight and cancels both transport tokens.</summary>
    [Theory]
    [InlineData("issue")]
    [InlineData("confirm")]
    [InlineData("adjust")]
    public async Task CallerCancellationDuringInFlightSubmitAndProbePropagatesAndCancelsAllTransportTokens(string operation)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        var submitTcs = new TaskCompletionSource<SubmitCommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeTcs = new TaskCompletionSource<CommandStatusQueryResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken submitToken = default;
        int statusReads = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                if (Interlocked.Increment(ref statusReads) == 1)
                {
                    return Task.FromResult<CommandStatusQueryResponse?>(null);
                }

                probeStarted.TrySetResult(call.ArgAt<CancellationToken>(2));
                return probeTcs.Task;
            });
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                submitToken = call.ArgAt<CancellationToken>(1);
                return submitTcs.Task;
            });

        CancellationToken testToken = TestContext.Current.CancellationToken;
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        Task<bool> submitted = SubmitObservedOperationAsync(Service(gateway, 5_000, 10), operation, caller.Token);

        CancellationToken probeToken = await probeStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), testToken);
        await caller.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => submitted.WaitAsync(TimeSpan.FromSeconds(2), testToken));
        submitToken.IsCancellationRequested.ShouldBeTrue();
        probeToken.IsCancellationRequested.ShouldBeTrue();
        statusReads.ShouldBe(2);
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Stops keyed confirm and adjust submissions immediately on definitive refusal without polling.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KeyedUseStopsImmediatelyOnDefinitiveRefusalWithoutPolling(bool adjust)
    {
        CommitMagicLinkUse intent = adjust ? AdjustmentIntent() : Intent();
        ServerMagicLinkCapabilityState capability = ResolvedCapability(intent);
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(null));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SubmitCommandResponse>(
                new EventStoreGatewayException(403, "keyed-refusal", retryable: false)));
        var clock = new PollingTestTimeProvider();
        long started = clock.GetTimestamp();
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromSeconds(5),
            PollInterval = TimeSpan.FromMilliseconds(10)
        }), null, clock);

        bool accepted = await service.SubmitKeyedResolvedUseAsync(capability, intent.Action, intent.Adjustment,
            intent.UsedAtUtc, "keyed-refusal-key", true, TestContext.Current.CancellationToken,
            adjust ? PriorValues() : null).WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        accepted.ShouldBeFalse();
        clock.GetElapsedTime(started).ShouldBe(TimeSpan.Zero);
        await gateway.Received(1).GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>());
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Retries stale stream readback within the original deadline before verifying exact stored evidence.</summary>
    [Theory]
    [InlineData("issue")]
    [InlineData("confirm")]
    [InlineData("adjust")]
    public async Task StaleReadbackRetriesWithinOriginalDeadlineBeforeSucceeding(string operation)
    {
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        string? submittedMessageId = null;
        int statusReads = 0;
        int streamReads = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<CommandStatusQueryResponse?>(Interlocked.Increment(ref statusReads) == 1
                ? null
                : ObservedOperationStatus(operation, call.ArgAt<string>(1), CommandStatus.Completed)));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                submittedMessageId = call.ArgAt<SubmitCommandRequest>(0).MessageId;
                return Task.FromResult(new SubmitCommandResponse(submittedMessageId, MessageId: submittedMessageId));
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                StreamReadPage valid = ObservedReceiptPage(operation, submittedMessageId!);
                return Task.FromResult(Interlocked.Increment(ref streamReads) == 1
                    ? valid with { Events = [] }
                    : valid);
            });

        var clock = new PollingTestTimeProvider();
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromMilliseconds(200),
            PollInterval = TimeSpan.FromMilliseconds(10)
        }), null, clock);
        CancellationToken testToken = TestContext.Current.CancellationToken;
        Task<bool> submitted = SubmitObservedOperationAsync(service, operation, testToken);

        await clock.WaitForPollAsync(testToken);
        submitted.IsCompleted.ShouldBeFalse();
        clock.Advance(TimeSpan.FromMilliseconds(10));

        (await submitted.WaitAsync(TimeSpan.FromSeconds(2), testToken)).ShouldBeTrue();
        streamReads.ShouldBe(2);
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Prevents command submission when caller cancellation or deadline expiration occurs during preflight.</summary>
    [Theory]
    [InlineData("issue", true)]
    [InlineData("issue", false)]
    [InlineData("confirm", true)]
    [InlineData("confirm", false)]
    [InlineData("adjust", true)]
    [InlineData("adjust", false)]
    public async Task PreflightCancellationOrDeadlineExpiryPreventsCommandSubmission(string operation, bool cancelCaller)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        var clock = new PollingTestTimeProvider();
        TimeSpan timeout = TimeSpan.FromMilliseconds(80);
        CancellationToken testToken = TestContext.Current.CancellationToken;
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                if (cancelCaller)
                {
                    caller.Cancel();
                }
                else
                {
                    clock.Advance(timeout);
                }

                return Task.FromResult<CommandStatusQueryResponse?>(null);
            });
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        {
            Timeout = timeout,
            PollInterval = TimeSpan.FromMilliseconds(10)
        }), null, clock);

        if (cancelCaller)
        {
            await Should.ThrowAsync<OperationCanceledException>(() =>
                SubmitObservedOperationAsync(service, operation, caller.Token));
        }
        else
        {
            (await SubmitObservedOperationAsync(service, operation, caller.Token)).ShouldBeFalse();
        }

        await gateway.Received(1).GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Propagates caller cancellation when submission simultaneously completes with a definitive refusal.</summary>
    [Theory]
    [InlineData("issue")]
    [InlineData("confirm")]
    [InlineData("adjust")]
    public async Task CallerCancellationTakesPrecedenceOverDefinitiveSubmitRefusal(string operation)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        CancellationToken testToken = TestContext.Current.CancellationToken;
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(null));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                caller.Cancel();
                return Task.FromException<SubmitCommandResponse>(
                    new EventStoreGatewayException(403, "refused-after-cancel", retryable: false));
            });

        await Should.ThrowAsync<OperationCanceledException>(() =>
            SubmitObservedOperationAsync(Service(gateway, 5_000, 10), operation, caller.Token)
                .WaitAsync(TimeSpan.FromSeconds(2), testToken));

        await gateway.Received(1).GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>());
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Rejects incomplete or altered stored proof even after matching Completed status.</summary>
    [Theory]
    [InlineData("issue")]
    [InlineData("confirm")]
    [InlineData("adjust")]
    public async Task BadStoredEvidenceAfterCompletedStatusReturnsFalse(string operation)
    {
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        string? submittedMessageId = null;
        int statusReads = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<CommandStatusQueryResponse?>(Interlocked.Increment(ref statusReads) == 1
                ? null
                : ObservedOperationStatus(operation, call.ArgAt<string>(1), CommandStatus.Completed)));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                submittedMessageId = call.ArgAt<SubmitCommandRequest>(0).MessageId;
                return Task.FromResult(new SubmitCommandResponse(submittedMessageId, MessageId: submittedMessageId));
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                StreamReadPage valid = ObservedReceiptPage(operation, submittedMessageId!);
                StreamReadEvent[] tampered = operation == "issue"
                    ? [valid.Events[0] with { CausationId = "foreign-command" }]
                    : [valid.Events[0], valid.Events[1] with { MessageId = valid.Events[0].MessageId }];
                return Task.FromResult(valid with { Events = tampered });
            });

        (await SubmitObservedOperationAsync(Service(gateway, 500, 10), operation, TestContext.Current.CancellationToken))
            .ShouldBeFalse();
        await gateway.Received(1).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Stops on an explicit refusal and observes ambiguous failures using the original identity.</summary>
    [Theory]
    [InlineData(400, null, null, true)]
    [InlineData(401, null, null, true)]
    [InlineData(403, null, null, true)]
    [InlineData(404, null, null, true)]
    [InlineData(405, null, null, true)]
    [InlineData(409, null, false, true)]
    [InlineData(413, null, null, true)]
    [InlineData(415, null, null, true)]
    [InlineData(422, null, null, true)]
    [InlineData(202, null, null, false)]
    [InlineData(408, null, null, false)]
    [InlineData(409, "1", null, false)]
    [InlineData(409, null, true, false)]
    [InlineData(429, null, null, false)]
    [InlineData(503, null, false, false)]
    public async Task GatewaySubmitRefusalIsDistinctFromAnUncertainAcknowledgement(
        int statusCode, string? retryAfter, bool? retryable, bool refused)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        var completed = Status(CommandStatus.Completed);
        gateway.GetWorkloadCommandStatusAsync("tenant-1", "message", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(null), Task.FromResult<CommandStatusQueryResponse?>(completed));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SubmitCommandResponse>(
                new EventStoreGatewayException(statusCode, "fixture", retryAfter: retryAfter, retryable: retryable)));

        var observed = await Service(gateway, 1_000, 10).SubmitAndReadStatusWithPreflightAsync(
            "message", "tenant-1", "time-entry-1", Intent(), typeof(CommitMagicLinkUse), TestContext.Current.CancellationToken);

        observed.SubmitRefused.ShouldBe(refused);
        observed.Status.ShouldBe(refused ? null : completed);
        observed.WasPresentAtPreflight.ShouldBeFalse();
        await gateway.Received(refused ? 1 : 2).GetWorkloadCommandStatusAsync("tenant-1", "message", Arg.Any<CancellationToken>());
        await gateway.Received(1).SubmitWorkloadCommandAsync(
            Arg.Is<SubmitCommandRequest>(request => request.MessageId == "message"), Arg.Any<CancellationToken>());
    }

    /// <summary>Retains status observation when the transport or acknowledgement body fails after dispatch.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LostOrMalformedSubmitAcknowledgementCanRecoverFromStatus(bool malformed)
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        var completed = Status(CommandStatus.Completed);
        gateway.GetWorkloadCommandStatusAsync("tenant-1", "message", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(null), Task.FromResult<CommandStatusQueryResponse?>(completed));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SubmitCommandResponse>(
                malformed ? new JsonException("fixture") : new HttpRequestException("fixture")));

        var observed = await Service(gateway, 1_000, 10).SubmitAndReadStatusWithPreflightAsync(
            "message", "tenant-1", "time-entry-1", Intent(), typeof(CommitMagicLinkUse), TestContext.Current.CancellationToken);

        observed.SubmitRefused.ShouldBeFalse();
        observed.Status.ShouldBe(completed);
        await gateway.Received(2).GetWorkloadCommandStatusAsync("tenant-1", "message", Arg.Any<CancellationToken>());
        await gateway.Received(1).SubmitWorkloadCommandAsync(
            Arg.Is<SubmitCommandRequest>(request => request.MessageId == "message"), Arg.Any<CancellationToken>());
    }

    /// <summary>Propagates serializer errors before starting a submission or polling its status.</summary>
    [Fact]
    public async Task LocalSerializationFailureStopsBeforeDispatch()
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", "message", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(null));

        await Should.ThrowAsync<ArgumentException>(() => Service(gateway, 1_000, 10).SubmitAndReadStatusWithPreflightAsync(
            "message", "tenant-1", "time-entry-1", new object(), typeof(CommitMagicLinkUse), TestContext.Current.CancellationToken));

        await gateway.Received(1).GetWorkloadCommandStatusAsync("tenant-1", "message", Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Keeps a status lookup refusal separate from a submit refusal after dispatch.</summary>
    [Fact]
    public async Task RefusedStatusReadAfterDispatchDoesNotProveSubmitWasRefused()
    {
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        var failure = new EventStoreGatewayException(403, "fixture");
        gateway.GetWorkloadCommandStatusAsync("tenant-1", "message", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(null),
                Task.FromException<CommandStatusQueryResponse?>(failure));

        var exception = await Should.ThrowAsync<EventStoreGatewayException>(() => Service(gateway, 1_000, 10)
            .SubmitAndReadStatusWithPreflightAsync(
                "message", "tenant-1", "time-entry-1", Intent(), typeof(CommitMagicLinkUse), TestContext.Current.CancellationToken));

        exception.ShouldBeSameAs(failure);
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Retries transient observations for the same transport attempt and never dispatches it again.</summary>
    [Theory]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task ScopedDispatchRetriesTransientStatusReadsWithoutRedispatch(int statusCode)
    {
        const string Correlation = "scoped-period-step";
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        var statusMessageIds = new List<string>();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string messageId = call.ArgAt<string>(1);
                statusMessageIds.Add(messageId);
                return statusMessageIds.Count switch
                {
                    1 => Task.FromException<CommandStatusQueryResponse?>(new EventStoreGatewayException(statusCode, "fixture")),
                    2 => Task.FromResult<CommandStatusQueryResponse?>(null),
                    _ => Task.FromResult<CommandStatusQueryResponse?>(new(Correlation, nameof(CommandStatus.Completed),
                        (int)CommandStatus.Completed, null, messageId))
                };
            });
        var clock = new PollingTestTimeProvider();
        var service = new MagicLinkDurableSubmissionService(gateway,
            Options.Create(new MagicLinkSubmissionPollingOptions
            {
                Timeout = TimeSpan.FromMilliseconds(80), PollInterval = TimeSpan.FromMilliseconds(10)
            }), null, clock);
        CancellationToken token = TestContext.Current.CancellationToken;
        Task dispatch = service.DispatchScopedStepAsync(Correlation, "tenant-1", "time-entry-1", Intent(), token);

        for (int poll = 0; poll < 2; poll++)
        {
            dispatch.IsCompleted.ShouldBeFalse();
            await clock.WaitForPollAsync(token);
            clock.Advance(TimeSpan.FromMilliseconds(10));
        }

        await dispatch.WaitAsync(TimeSpan.FromSeconds(2), token);
        statusMessageIds.Count.ShouldBe(3);
        string attemptedId = statusMessageIds.Distinct().ShouldHaveSingleItem();
        attemptedId.ShouldNotBe(Correlation);
        await gateway.Received(1).SubmitWorkloadCommandAsync(
            Arg.Is<SubmitCommandRequest>(request => request.MessageId == attemptedId && request.CorrelationId == Correlation),
            Arg.Any<CancellationToken>());
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A stalled scoped status read cannot extend the operation deadline or trigger another submission.</summary>
    [Fact]
    public async Task ScopedDispatchStopsStatusReadAtOriginalDeadline()
    {
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        var stalled = new TaskCompletionSource<CommandStatusQueryResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken statusToken = default;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                statusToken = call.ArgAt<CancellationToken>(2);
                return stalled.Task;
            });
        var clock = new PollingTestTimeProvider();
        TimeSpan timeout = TimeSpan.FromMilliseconds(80);
        var service = new MagicLinkDurableSubmissionService(gateway,
            Options.Create(new MagicLinkSubmissionPollingOptions { Timeout = timeout, PollInterval = TimeSpan.FromMilliseconds(10) }),
            null, clock);
        CancellationToken token = TestContext.Current.CancellationToken;
        Task dispatch = service.DispatchScopedStepAsync("scoped-period-step", "tenant-1", "time-entry-1", Intent(), token);
        dispatch.IsCompleted.ShouldBeFalse();

        clock.Advance(timeout);
        await dispatch.WaitAsync(TimeSpan.FromSeconds(2), token);

        statusToken.IsCancellationRequested.ShouldBeTrue();
        await gateway.Received(1).GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>());
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClientRetryUsesOriginalCommittedTimeAndPriorValuesWithoutResubmitting(bool adjust)
    {
        CommitMagicLinkUse intent = adjust ? AdjustmentIntent() : Intent();
        IEventStoreGatewayClient gateway = ReceiptGateway(intent);
        var service = Service(gateway, 500, 10);
        ServerMagicLinkCapabilityState capability = ResolvedCapability(intent);
        (await service.SubmitKeyedResolvedUseAsync(capability, intent.Action, intent.Adjustment,
            intent.UsedAtUtc, "client-key", true, TestContext.Current.CancellationToken, PriorValues())).ShouldBeTrue();
        var coldService = Service(gateway, 500, 10);
        (await coldService.SubmitKeyedResolvedUseAsync(capability, intent.Action, intent.Adjustment,
            intent.UsedAtUtc.AddDays(1), "client-key", false, TestContext.Current.CancellationToken,
            PriorValues() with { DurationMinutes = 999 })).ShouldBeTrue();
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void PollingOptionsAreBoundedAndDefaultToFiveSeconds()
    {
        var defaults = new MagicLinkSubmissionPollingOptions();
        defaults.Timeout.ShouldBe(TimeSpan.FromSeconds(5));
        defaults.PollInterval.ShouldBe(TimeSpan.FromMilliseconds(100));
        defaults.ReadbackTimeout.ShouldBe(TimeSpan.FromSeconds(2));
        new MagicLinkSubmissionPollingOptions { ReadbackTimeout = TimeSpan.Zero }.IsValid().ShouldBeFalse();
        new MagicLinkSubmissionPollingOptions { ReadbackTimeout = TimeSpan.FromSeconds(31) }.IsValid().ShouldBeFalse();
        defaults.IsValid().ShouldBeTrue();
        new MagicLinkSubmissionPollingOptions { Timeout = TimeSpan.Zero }.IsValid().ShouldBeFalse();
        new MagicLinkSubmissionPollingOptions { Timeout = TimeSpan.FromMinutes(1) }.IsValid().ShouldBeFalse();
        new MagicLinkSubmissionPollingOptions { PollInterval = TimeSpan.Zero }.IsValid().ShouldBeFalse();
        new MagicLinkSubmissionPollingOptions { PollInterval = TimeSpan.FromTicks(1) }.IsValid().ShouldBeFalse();
        new MagicLinkSubmissionPollingOptions { PollInterval = TimeSpan.FromMilliseconds(9) }.IsValid().ShouldBeFalse();
        new MagicLinkSubmissionPollingOptions { PollInterval = TimeSpan.FromMilliseconds(10) }.IsValid().ShouldBeTrue();
        new MagicLinkSubmissionPollingOptions { PollInterval = TimeSpan.FromSeconds(6) }.IsValid().ShouldBeFalse();
    }

    [Fact]
    public async Task ProcessingStatusIsPolledToTheConfiguredDeadlineAndDenied()
    {
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        int reads = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<CommandStatusQueryResponse?>(Interlocked.Increment(ref reads) == 1
                ? null
                : Status(CommandStatus.Processing)));
        var clock = new PollingTestTimeProvider();
        var service = new MagicLinkDurableSubmissionService(gateway,
            Options.Create(new MagicLinkSubmissionPollingOptions
            {
                Timeout = TimeSpan.FromMilliseconds(80), PollInterval = TimeSpan.FromMilliseconds(10),
            }), null, clock);
        long started = clock.GetTimestamp();
        Task<bool> submitted = service.SubmitUseAsync(Intent(), "request-1", TestContext.Current.CancellationToken);

        for (int poll = 0; poll < 7; poll++)
        {
            await clock.WaitForPollAsync(TestContext.Current.CancellationToken);
            submitted.IsCompleted.ShouldBeFalse();
            clock.Advance(TimeSpan.FromMilliseconds(10));
        }

        await clock.WaitForPollAsync(TestContext.Current.CancellationToken);
        submitted.IsCompleted.ShouldBeFalse();
        clock.GetElapsedTime(started).ShouldBe(TimeSpan.FromMilliseconds(70));
        clock.Advance(TimeSpan.FromMilliseconds(10));
        (await submitted.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBeFalse();
        clock.GetElapsedTime(started).ShouldBe(TimeSpan.FromMilliseconds(80));
        reads.ShouldBeGreaterThan(5);
        await gateway.Received(1).SubmitWorkloadCommandAsync(
            Arg.Is<SubmitCommandRequest>(request => request.IdempotencyKey == null),
            Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(
            Arg.Any<Hexalith.EventStore.Contracts.Streams.StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StalledStatusTransportSubmitsOnceWithinThePollingDeadline()
    {
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        var stalled = new TaskCompletionSource<CommandStatusQueryResponse?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken transportToken = default;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                transportToken = call.ArgAt<CancellationToken>(2);
                return stalled.Task;
            });
        Stopwatch elapsed = Stopwatch.StartNew();

        (await Service(gateway, 40, 10).SubmitUseAsync(
            Intent(), "request-1", TestContext.Current.CancellationToken)).ShouldBeFalse();

        elapsed.Elapsed.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(30));
        elapsed.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(2));
        transportToken.IsCancellationRequested.ShouldBeTrue();
        await gateway.Received(1).SubmitWorkloadCommandAsync(
            Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StalledSubmissionReceivesTheDeadlineCancellationToken()
    {
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(null));
        CancellationToken transportToken = default;
        var stalled = new TaskCompletionSource<SubmitCommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                transportToken = call.ArgAt<CancellationToken>(1);
                return stalled.Task;
            });

        (await Service(gateway, 40, 10).SubmitUseAsync(
            Intent(), "request-1", TestContext.Current.CancellationToken)).ShouldBeFalse();

        transportToken.IsCancellationRequested.ShouldBeTrue();
    }

    [Theory]
    [InlineData(CommandStatus.Rejected)]
    [InlineData(CommandStatus.PublishFailed)]
    [InlineData(CommandStatus.TimedOut)]
    public async Task TerminalNonCompletedStatusDeniesWithoutReadback(CommandStatus status)
    {
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        int reads = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<CommandStatusQueryResponse?>(Interlocked.Increment(ref reads) == 1
                ? null : Status(status)));

        (await Service(gateway, 100, 10).SubmitUseAsync(
            Intent(), "request-1", TestContext.Current.CancellationToken)).ShouldBeFalse();

        reads.ShouldBe(2);
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(
            Arg.Any<Hexalith.EventStore.Contracts.Streams.StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExistingTerminalStatusIsReadWithoutResubmitting()
    {
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(Status(CommandStatus.Rejected)));

        (await Service(gateway, 100, 10).SubmitUseAsync(
            Intent(), "request-1", TestContext.Current.CancellationToken)).ShouldBeFalse();

        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(
            Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancellationDuringPollingPropagates()
    {
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(Status(CommandStatus.Processing)));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));

        await Should.ThrowAsync<OperationCanceledException>(() => Service(gateway, 500, 10)
            .SubmitUseAsync(Intent(), "request-1", cancellation.Token));
    }

    [Fact]
    public async Task GatewayFaultDeniesAndRetryKeepsTheSameMessageIdentity()
    {
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        var submitted = new List<string>();
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                SubmitCommandRequest request = call.ArgAt<SubmitCommandRequest>(0);
                submitted.Add(request.MessageId);
                return Task.FromResult(new SubmitCommandResponse(request.MessageId, MessageId: request.MessageId));
            });
        int reads = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Interlocked.Increment(ref reads) % 2 == 1
                ? Task.FromResult<CommandStatusQueryResponse?>(null)
                : Task.FromException<CommandStatusQueryResponse?>(new InvalidOperationException("gateway fault")));
        reads = 0;

        var service = Service(gateway, 500, 10);
        (await service.SubmitUseAsync(Intent(), "request-1", TestContext.Current.CancellationToken)).ShouldBeFalse();
        (await service.SubmitUseAsync(Intent(), "request-1", TestContext.Current.CancellationToken)).ShouldBeFalse();

        submitted.Count.ShouldBe(2);
        reads.ShouldBe(4);
        submitted[0].ShouldBe(submitted[1]);
        submitted[0].ShouldNotBeNullOrWhiteSpace();
        submitted[0].Length.ShouldBe(26);
        submitted[0].ShouldNotContain("hash-1");
    }

    [Theory]
    [InlineData("correlation", null)]
    [InlineData("correlation", "foreign-command")]
    [InlineData("causation", null)]
    [InlineData("causation", "foreign-command")]
    public async Task UseReceiptRejectsMissingOrForeignCommandAttribution(string field, string? value)
    {
        CommitMagicLinkUse intent = Intent();
        IEventStoreGatewayClient gateway = ReceiptGateway(intent, stored => field == "correlation"
            ? stored with { CorrelationId = value! } : stored with { CausationId = value });
        (await Service(gateway, 500, 10).SubmitUseAsync(intent, "request", TestContext.Current.CancellationToken)).ShouldBeFalse();
    }

    [Fact]
    public async Task ValidConfirmationReceiptRetainsSuccess()
    {
        CommitMagicLinkUse intent = Intent();
        (await Service(ReceiptGateway(intent), 500, 10).SubmitUseAsync(intent, "request", TestContext.Current.CancellationToken))
            .ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdjustmentWithoutTrustedPriorValuesIsRefusedBeforeSubmission(bool resolved)
    {
        CommitMagicLinkUse intent = AdjustmentIntent();
        IEventStoreGatewayClient gateway = ReceiptGateway(intent);
        MagicLinkDurableSubmissionService service = Service(gateway, 500, 10);
        bool accepted = resolved
            ? await service.SubmitResolvedUseAsync(ResolvedCapability(intent), intent.Action, intent.Adjustment,
                intent.UsedAtUtc, "request", TestContext.Current.CancellationToken)
            : await service.SubmitUseAsync(intent, "request", TestContext.Current.CancellationToken);
        accepted.ShouldBeFalse();
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CommentedAdjustmentWithoutResolvedCapabilityIsRefusedBeforeSubmission()
    {
        CommitMagicLinkUse intent = AdjustmentIntent() with
        {
            Adjustment = AdjustmentIntent().Adjustment! with { Comment = new("private adjustment", TimeEntryCommentPolicy.SensitiveDefault) }
        };
        IEventStoreGatewayClient gateway = ReceiptGateway(intent);
        (await Service(gateway, 500, 10).SubmitUseAsync(intent, "request", TestContext.Current.CancellationToken, PriorValues()))
            .ShouldBeFalse();
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnsupportedAdjustmentPreservesCallerCancellation(bool missingPrior)
    {
        CommitMagicLinkUse intent = AdjustmentIntent() with
        {
            Adjustment = AdjustmentIntent().Adjustment! with { Comment = new("private adjustment", TimeEntryCommentPolicy.SensitiveDefault) }
        };
        IEventStoreGatewayClient gateway = ReceiptGateway(intent);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => Service(gateway, 500, 10).SubmitUseAsync(
            intent, "request", cancellation.Token, missingPrior ? null : PriorValues()));
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdjustmentReceiptUsesCapturedCompletePriorSnapshot(bool changedPrior)
    {
        CommitMagicLinkUse intent = AdjustmentIntent();
        IEventStoreGatewayClient gateway = ReceiptGateway(intent);
        TimeEntryCorrectionValues trusted = changedPrior ? PriorValues() with { DurationMinutes = 61 } : PriorValues();
        (await Service(gateway, 500, 10).SubmitUseAsync(intent, "request", TestContext.Current.CancellationToken, trusted))
            .ShouldBe(!changedPrior);
    }

    [Theory]
    [InlineData("issue", false)]
    [InlineData("transition", false)]
    [InlineData("use", false)]
    [InlineData("issue", true)]
    [InlineData("transition", true)]
    [InlineData("use", true)]
    public async Task StoredEventReadDeadlineBoundsNonCooperativeTransportAndPropagatesCallerCancellation(string operation, bool cancelCaller)
    {
        IEventStoreGatewayClient gateway = ReceiptGateway(Intent());
        string aggregate = operation == "issue" ? "capability-1" : "time-entry-1";
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<CommandStatusQueryResponse?>(new(
                call.ArgAt<string>(1), nameof(CommandStatus.Completed), (int)CommandStatus.Completed, MessageId: call.ArgAt<string>(1))
                { CommittedEventSequence = 3, EventCount = operation == "use" ? 2 : 1,
                    TenantId = "tenant-1", Domain = "timesheets", AggregateId = aggregate }));
        var stalled = new TaskCompletionSource<StreamReadPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken transportToken = default;
        int reads = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                if (++reads > 1)
                    return Task.FromException<StreamReadPage>(new InvalidOperationException("Stop after proving the first read budget."));
                transportToken = call.ArgAt<CancellationToken>(1);
                started.TrySetResult();
                return stalled.Task;
            });
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromSeconds(5), PollInterval = TimeSpan.FromMilliseconds(10),
            ReadbackTimeout = TimeSpan.FromMilliseconds(35)
        }));
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Stopwatch elapsed = Stopwatch.StartNew();
        Task<bool> submission = SubmitOperationAsync(service, operation, caller.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        if (cancelCaller)
        {
            caller.Cancel();
            await Should.ThrowAsync<OperationCanceledException>(() => submission.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        }
        else
        {
            (await submission.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBeFalse();
            elapsed.Elapsed.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(25));
            elapsed.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(1));
            reads.ShouldBe(operation == "transition" ? 1 : 2);
        }
        transportToken.IsCancellationRequested.ShouldBeTrue();
    }

    [Theory]
    [InlineData("issue")]
    [InlineData("use")]
    public async Task RepeatedStoredEventReadTimeoutsExhaustTheOriginalSubmissionDeadline(string operation)
    {
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        int statuses = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<CommandStatusQueryResponse?>(++statuses == 1
                ? null : OperationStatus(operation, call.ArgAt<string>(1))));
        var readTokens = new List<CancellationToken>();
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            readTokens.Add(call.ArgAt<CancellationToken>(1));
            return new TaskCompletionSource<StreamReadPage>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
        });
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromMilliseconds(200), PollInterval = TimeSpan.FromMilliseconds(10),
            ReadbackTimeout = TimeSpan.FromMilliseconds(35)
        }));
        Stopwatch elapsed = Stopwatch.StartNew();

        (await SubmitOperationAsync(service, operation, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBeFalse();

        readTokens.Count.ShouldBeGreaterThanOrEqualTo(2);
        readTokens.ShouldAllBe(token => token.IsCancellationRequested);
        elapsed.Elapsed.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(160));
        elapsed.Elapsed.ShouldBeLessThan(TimeSpan.FromMilliseconds(800));
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("issue")]
    [InlineData("use")]
    public async Task StoredEventReadTimeoutRecoversExactEvidenceWithoutResubmitting(string operation)
    {
        CommitMagicLinkUse intent = Intent();
        int reads = 0;
        CancellationToken firstReadToken = default;
        Task<StreamReadPage> Read(StreamReadPage page, CancellationToken token)
        {
            if (++reads != 1) return Task.FromResult(page);
            firstReadToken = token;
            return new TaskCompletionSource<StreamReadPage>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
        }
        IEventStoreGatewayClient gateway = operation == "issue" ? IssueReceiptGateway(Read) : ReceiptGateway(intent, readback: Read);
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromMilliseconds(500), PollInterval = TimeSpan.FromMilliseconds(10),
            ReadbackTimeout = TimeSpan.FromMilliseconds(35)
        }));
        Stopwatch elapsed = Stopwatch.StartNew();
        Task<bool> submission = operation == "issue"
            ? service.SubmitIssueAsync(IssueIntent(), "request", TestContext.Current.CancellationToken)
            : service.SubmitUseAsync(intent, "request", TestContext.Current.CancellationToken);

        (await submission.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBeTrue();

        reads.ShouldBe(2);
        firstReadToken.IsCancellationRequested.ShouldBeTrue();
        elapsed.Elapsed.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(25));
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("issue")]
    [InlineData("transition")]
    [InlineData("use")]
    public async Task StatusPollingLeavesOnlyTheOriginalRemainingBudgetForStoredReadback(string operation)
    {
        var clock = new PollingTestTimeProvider();
        TimeSpan pollingWindow = TimeSpan.FromMilliseconds(400);
        TimeSpan pollInterval = TimeSpan.FromMilliseconds(10);
        TimeSpan timeout = TimeSpan.FromMilliseconds(600);
        long started = clock.GetTimestamp();
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        int statuses = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<CommandStatusQueryResponse?>(++statuses == 1 ? null
                : OperationStatus(operation, call.ArgAt<string>(1), clock.GetElapsedTime(started) < pollingWindow
                    ? CommandStatus.Processing : CommandStatus.Completed)));
        var readStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = new TaskCompletionSource<StreamReadPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            readStarted.TrySetResult(call.ArgAt<CancellationToken>(1));
            return read.Task;
        });
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        { Timeout = timeout, PollInterval = pollInterval, ReadbackTimeout = TimeSpan.FromSeconds(2) }), null, clock);
        CancellationToken testCancellationToken = TestContext.Current.CancellationToken;
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(testCancellationToken);
        Task<bool> submission = SubmitOperationAsync(service, operation, caller.Token);
        try
        {
            for (TimeSpan elapsed = TimeSpan.Zero; elapsed < pollingWindow; elapsed += pollInterval)
            {
                await clock.WaitForPollAsync(testCancellationToken);
                clock.Advance(pollInterval);
            }

            CancellationToken readToken = await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), testCancellationToken);
            clock.GetElapsedTime(started).ShouldBe(pollingWindow);
            TimeSpan finalTick = TimeSpan.FromMilliseconds(1);
            clock.Advance(timeout - pollingWindow - finalTick);
            submission.IsCompleted.ShouldBeFalse();
            readToken.IsCancellationRequested.ShouldBeFalse();

            clock.Advance(finalTick);
            (await submission.WaitAsync(TimeSpan.FromSeconds(5), testCancellationToken)).ShouldBeFalse();
            readToken.IsCancellationRequested.ShouldBeTrue();
            read.Task.IsCompleted.ShouldBeFalse();
        }
        finally
        {
            await caller.CancelAsync();
        }

        await gateway.Received(1).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("issue")]
    [InlineData("transition")]
    [InlineData("use")]
    public async Task StoredEventReadPreservesAShorterSubmissionDeadline(string operation)
    {
        IEventStoreGatewayClient gateway = ReceiptGateway(Intent());
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<CommandStatusQueryResponse?>(new(
                call.ArgAt<string>(1), nameof(CommandStatus.Completed), (int)CommandStatus.Completed, MessageId: call.ArgAt<string>(1))
                { CommittedEventSequence = 3, EventCount = operation == "use" ? 2 : 1,
                    TenantId = "tenant-1", Domain = "timesheets", AggregateId = operation == "issue" ? "capability-1" : "time-entry-1" }));
        CancellationToken transportToken = default;
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            transportToken = call.ArgAt<CancellationToken>(1);
            return new TaskCompletionSource<StreamReadPage>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
        });
        var service = new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        { Timeout = TimeSpan.FromMilliseconds(40), PollInterval = TimeSpan.FromMilliseconds(10), ReadbackTimeout = TimeSpan.FromSeconds(2) }));
        Stopwatch elapsed = Stopwatch.StartNew();
        (await SubmitOperationAsync(service, operation, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBeFalse();
        elapsed.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(1));
        transportToken.IsCancellationRequested.ShouldBeTrue();
    }

    [Theory]
    [InlineData("issue")]
    [InlineData("transition")]
    public async Task ValidIssueAndTransitionStoredEvidenceRetainsSuccess(string operation)
    {
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        string aggregate = operation == "issue" ? "capability-1" : "time-entry-1";
        string messageId = string.Empty;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            messageId = call.ArgAt<string>(1);
            return Task.FromResult<CommandStatusQueryResponse?>(new(messageId, nameof(CommandStatus.Completed),
                (int)CommandStatus.Completed, MessageId: messageId)
                { CommittedEventSequence = 1, EventCount = 1, TenantId = "tenant-1", Domain = "timesheets", AggregateId = aggregate });
        });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            CommitMagicLinkIssue issue = IssueIntent();
            CommitMagicLinkTransition transition = TransitionIntent();
            object evidence = operation == "issue"
                ? new MagicLinkConfirmationCapabilityIssued(issue.Command.CapabilityId, issue.Tenant, issue.Command.Scope.Contributor,
                    issue.Command.Scope.Target, issue.Command.Scope.ActivityTypeId, issue.Command.Scope.TimeEntryId,
                    issue.Command.Scope.TargetKind, issue.Command.AllowedAction, issue.TokenHash, issue.Command.ExpiresAtUtc,
                    issue.Issuer, issue.IssuedAtUtc, issue.Command.Source, true)
                : new MagicLinkConfirmationCapabilityRevoked(transition.CapabilityId, transition.Tenant,
                    transition.Actor!, transition.AtUtc, transition.Source) { TimeEntryId = transition.TimeEntryId };
            var stored = new StreamReadEvent(1, evidence.GetType().FullName!,
                JsonSerializer.SerializeToUtf8Bytes(evidence, evidence.GetType(), new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                "json", 1, "event-1", messageId, messageId, issue.IssuedAtUtc, "fixture");
            return Task.FromResult(new StreamReadPage("tenant-1", "timesheets", aggregate, [stored], new(0, null, 1, 1, 1, false, null)));
        });
        (await SubmitOperationAsync(Service(gateway, 500, 10), operation, TestContext.Current.CancellationToken)).ShouldBeTrue();
    }

    private static CommandStatusQueryResponse ObservedOperationStatus(
        string operation, string messageId, CommandStatus status = CommandStatus.Completed)
        => OperationStatus(operation == "issue" ? "issue" : "use", messageId, status);

    private static CommitMagicLinkUse ObservedUseIntent(string operation)
        => (operation == "adjust" ? AdjustmentIntent() : Intent()) with { UsedAtUtc = _intentTime };

    private static StreamReadPage ObservedReceiptPage(string operation, string messageId)
    {
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        if (operation == "issue")
        {
            CommitMagicLinkIssue issue = IssueIntent();
            var evidence = new MagicLinkConfirmationCapabilityIssued(issue.Command.CapabilityId, issue.Tenant,
                issue.Command.Scope.Contributor, issue.Command.Scope.Target, issue.Command.Scope.ActivityTypeId,
                issue.Command.Scope.TimeEntryId, issue.Command.Scope.TargetKind, issue.Command.AllowedAction,
                issue.TokenHash, issue.Command.ExpiresAtUtc, issue.Issuer, issue.IssuedAtUtc, issue.Command.Source, true);
            var stored = new StreamReadEvent(3, evidence.GetType().FullName!,
                JsonSerializer.SerializeToUtf8Bytes(evidence, jsonOptions),
                "json", 1, $"{messageId}-0", messageId, messageId, issue.IssuedAtUtc, "fixture");
            return new StreamReadPage("tenant-1", "timesheets", issue.Command.CapabilityId.Value, [stored],
                new StreamReadMetadata(1, null, 3, 3, 1, false, null));
        }

        CommitMagicLinkUse intent = ObservedUseIntent(operation);
        var contributor = new PartyReference("contributor-1");
        var used = new MagicLinkConfirmationCapabilityUsed(intent.CapabilityId, intent.Tenant, contributor,
            intent.TimeEntryId, intent.UsedAtUtc, new("magic-link", intent.CapabilityId.Value))
            { OutcomeCategory = intent.Action == MagicLinkUseAction.Confirm ? "confirmed" : "adjusted" };
        object effect = intent.Action == MagicLinkUseAction.Confirm
            ? new TimeEntryContributorConfirmed(intent.TimeEntryId, contributor, intent.Tenant, intent.UsedAtUtc,
                new("magic-link", intent.CapabilityId.Value))
            : new TimeEntryAdjustedThroughMagicLink(intent.TimeEntryId, intent.Tenant, contributor,
                intent.UsedAtUtc, ActivityTypeScope.Tenant, PriorValues(), PriorValues() with
                {
                    ActivityTypeId = intent.Adjustment!.ActivityTypeId,
                    ServiceDate = intent.Adjustment.ServiceDate,
                    DurationMinutes = intent.Adjustment.DurationMinutes,
                    BillableState = intent.Adjustment.BillableState
                }, new("magic-link", intent.CapabilityId.Value));
        StreamReadEvent[] events = new object[] { used, effect }.Select((payload, index) => new StreamReadEvent(
            index + 2, payload.GetType().FullName!,
            JsonSerializer.SerializeToUtf8Bytes(payload, payload.GetType(), jsonOptions),
            "json", 1, $"{messageId}-{index}", messageId, messageId, intent.UsedAtUtc, "fixture")).ToArray();
        return new StreamReadPage("tenant-1", "timesheets", intent.TimeEntryId.Value, events,
            new StreamReadMetadata(1, null, 3, 3, 2, false, null));
    }

    private static Task<bool> SubmitObservedOperationAsync(
        MagicLinkDurableSubmissionService service, string operation, CancellationToken token)
        => operation switch
        {
            "issue" => service.SubmitIssueAsync(IssueIntent(), "request", token),
            "adjust" => service.SubmitUseAsync(ObservedUseIntent("adjust"), "request", token, PriorValues()),
            _ => service.SubmitUseAsync(ObservedUseIntent("confirm"), "request", token)
        };

    private static Task<bool> SubmitOperationAsync(MagicLinkDurableSubmissionService service, string operation, CancellationToken token)
        => operation switch
        {
            "issue" => service.SubmitIssueAsync(IssueIntent(), "request", token),
            "transition" => service.SubmitTransitionAsync(TransitionIntent(), "request", token),
            _ => service.SubmitUseAsync(Intent(), "request", token)
        };

    private static readonly DateTimeOffset _intentTime = new(2026, 10, 23, 8, 0, 0, TimeSpan.Zero);

    private static CommitMagicLinkIssue IssueIntent() => new(new(new("capability-1"),
        new(new("contributor-1"), TimeEntryTargetReference.ForProject(new("project-1")), new("activity-1"),
            new("time-entry-1"), MagicLinkTargetKind.ProposedTimeEntry), MagicLinkAllowedAction.Confirm,
        _intentTime.AddDays(1), new("timesheets", "issue")), new("tenant-1"), new("issuer-1"), new("hash-1"), _intentTime);

    private static CommitMagicLinkTransition TransitionIntent() => new(new("capability-1"), new("tenant-1"), new("time-entry-1"),
        new("issuer-1"), MagicLinkTransitionAction.Revoke, new("timesheets", "revoke"), _intentTime);

    private static ServerMagicLinkCapabilityState ResolvedCapability(CommitMagicLinkUse intent)
    {
        var state = new ServerMagicLinkCapabilityState();
        state.Apply(new MagicLinkConfirmationCapabilityIssued(intent.CapabilityId, intent.Tenant,
            PriorValues().Contributor, PriorValues().Target, PriorValues().ActivityTypeId, intent.TimeEntryId,
            MagicLinkTargetKind.ProposedTimeEntry, MagicLinkAllowedAction.Adjust, intent.TokenHash,
            intent.UsedAtUtc.AddDays(1), new("issuer-1"), intent.UsedAtUtc.AddHours(-1), new("timesheets", "issue"), true));
        return state;
    }

    private static CommitMagicLinkUse AdjustmentIntent() => Intent() with
    {
        Action = MagicLinkUseAction.Adjust,
        Adjustment = new AdjustTimeThroughMagicLink(new(2026, 6, 20), 75, new("activity-2"), BillableState.NonBillable)
    };

    private static TimeEntryCorrectionValues PriorValues() => new(
        TimeEntryTargetReference.ForProject(new("project-1")), new("contributor-1"), new("activity-1"),
        new(2026, 6, 19), 60, BillableState.Billable, ContributorCategory.ExternalContributor, null)
        { ActivityTypeScope = ActivityTypeScope.Tenant };

    private static IEventStoreGatewayClient ReceiptGateway(CommitMagicLinkUse intent,
        Func<StreamReadEvent, StreamReadEvent>? transform = null,
        Func<StreamReadPage, CancellationToken, Task<StreamReadPage>>? readback = null)
    {
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        string? messageId = null;
        StreamReadEvent[] events = [];
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<CommandStatusQueryResponse?>(messageId is null ? null
                : new(messageId, nameof(CommandStatus.Completed), (int)CommandStatus.Completed, MessageId: messageId)
                { CommittedEventSequence = 3, EventCount = 2, TenantId = "tenant-1", Domain = "timesheets", AggregateId = intent.TimeEntryId.Value }));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                messageId = call.ArgAt<SubmitCommandRequest>(0).MessageId;
                var contributor = new PartyReference("contributor-1");
                var used = new MagicLinkConfirmationCapabilityUsed(intent.CapabilityId, intent.Tenant, contributor,
                    intent.TimeEntryId, intent.UsedAtUtc, new("magic-link", intent.CapabilityId.Value))
                    { OutcomeCategory = intent.Action == MagicLinkUseAction.Confirm ? "confirmed" : "adjusted" };
                object effect = intent.Action == MagicLinkUseAction.Confirm
                    ? new TimeEntryContributorConfirmed(intent.TimeEntryId, contributor, intent.Tenant, intent.UsedAtUtc,
                        new("magic-link", intent.CapabilityId.Value))
                    : new TimeEntryAdjustedThroughMagicLink(intent.TimeEntryId, intent.Tenant, contributor,
                        intent.UsedAtUtc, ActivityTypeScope.Tenant, PriorValues(), PriorValues() with
                        {
                            ActivityTypeId = intent.Adjustment!.ActivityTypeId, ServiceDate = intent.Adjustment.ServiceDate,
                            DurationMinutes = intent.Adjustment.DurationMinutes, BillableState = intent.Adjustment.BillableState
                        }, new("magic-link", intent.CapabilityId.Value));
                events = new object[] { used, effect }.Select((payload, index) => new StreamReadEvent(index + 2,
                    payload.GetType().FullName!, JsonSerializer.SerializeToUtf8Bytes(payload, payload.GetType(), new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                    "json", 1, $"{messageId}-{index}", messageId, messageId, intent.UsedAtUtc, "fixture"))
                    .Select(stored => transform?.Invoke(stored) ?? stored).ToArray();
                return Task.FromResult(new SubmitCommandResponse(messageId, MessageId: messageId));
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var page = new StreamReadPage("tenant-1", "timesheets", intent.TimeEntryId.Value,
                    events, new StreamReadMetadata(1, null, 3, 3, 2, false, null));
                return readback?.Invoke(page, call.ArgAt<CancellationToken>(1)) ?? Task.FromResult(page);
            });
        return gateway;
    }

    private static CommandStatusQueryResponse OperationStatus(string operation, string messageId,
        CommandStatus status = CommandStatus.Completed)
        => new(messageId, status.ToString(), (int)status, MessageId: messageId)
        {
            CommittedEventSequence = 3, EventCount = operation == "use" ? 2 : 1,
            TenantId = "tenant-1", Domain = "timesheets", AggregateId = operation == "issue" ? "capability-1" : "time-entry-1"
        };

    private static IEventStoreGatewayClient IssueReceiptGateway(Func<StreamReadPage, CancellationToken, Task<StreamReadPage>> readback)
    {
        IEventStoreGatewayClient gateway = GatewayWithAcceptedSubmission();
        string? messageId = null;
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            messageId = call.ArgAt<SubmitCommandRequest>(0).MessageId;
            return Task.FromResult(new SubmitCommandResponse(messageId, MessageId: messageId));
        });
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<CommandStatusQueryResponse?>(messageId is null ? null : OperationStatus("issue", messageId)));
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            CommitMagicLinkIssue issue = IssueIntent();
            var evidence = new MagicLinkConfirmationCapabilityIssued(issue.Command.CapabilityId, issue.Tenant, issue.Command.Scope.Contributor,
                issue.Command.Scope.Target, issue.Command.Scope.ActivityTypeId, issue.Command.Scope.TimeEntryId,
                issue.Command.Scope.TargetKind, issue.Command.AllowedAction, issue.TokenHash, issue.Command.ExpiresAtUtc,
                issue.Issuer, issue.IssuedAtUtc, issue.Command.Source, true);
            var stored = new StreamReadEvent(3, evidence.GetType().FullName!,
                JsonSerializer.SerializeToUtf8Bytes(evidence, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                "json", 1, "issued-event", messageId!, messageId, issue.IssuedAtUtc, "fixture");
            return readback(new StreamReadPage("tenant-1", "timesheets", issue.Command.CapabilityId.Value, [stored],
                new(1, null, 3, 3, 1, false, null)), call.ArgAt<CancellationToken>(1));
        });
        return gateway;
    }

    private static MagicLinkDurableSubmissionService Service(IEventStoreGatewayClient gateway, int timeoutMs, int intervalMs)
        => new(gateway, Options.Create(new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromMilliseconds(timeoutMs),
            PollInterval = TimeSpan.FromMilliseconds(intervalMs)
        }));

    private static IEventStoreGatewayClient GatewayWithAcceptedSubmission()
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                SubmitCommandRequest request = call.ArgAt<SubmitCommandRequest>(0);
                return Task.FromResult(new SubmitCommandResponse(request.MessageId, MessageId: request.MessageId));
            });
        return gateway;
    }

    private static CommitMagicLinkUse Intent() => new(
        new MagicLinkCapabilityId("capability-1"), new TenantReference("tenant-1"),
        new TimeEntryId("time-entry-1"), new MagicLinkTokenHash("hash-1"),
        MagicLinkUseAction.Confirm, null, DateTimeOffset.UtcNow);

    private static CommandStatusQueryResponse Status(CommandStatus status)
        => new("correlation", status.ToString(), (int)status, null, "message");
}
