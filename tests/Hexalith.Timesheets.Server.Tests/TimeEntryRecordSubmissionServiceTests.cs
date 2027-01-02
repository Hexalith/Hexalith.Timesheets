using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Security;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.Timesheets.Contracts.Commands.ExternalContributions;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Policies;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.Policies;
using Hexalith.Timesheets.Server.TimeEntries;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using NSubstitute;

using Shouldly;

namespace Hexalith.Timesheets.Server.Tests;

public sealed class TimeEntryRecordSubmissionServiceTests
{
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task CompletedStatusRequiresMatchingStoredRecording(bool corruptReceipt, bool expected)
    {
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        string? messageId = null;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                messageId = call.ArgAt<string>(1);
                return Task.FromResult<CommandStatusQueryResponse?>(Status(messageId));
            });
        TimeEntryRecorded recorded = Recorded(command) with
        {
            DurationMinutes = corruptReceipt ? 99 : command.DurationMinutes
        };
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Page(recorded, messageId!)));

        (await Service(gateway).SubmitAsync(Context(), command, DateTimeOffset.UtcNow,
            TestContext.Current.CancellationToken)).ShouldBe(expected);
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(
            Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CompletedRecordingRejectsCommentDecisionNotIssuedByServer()
    {
        SubmitExternalTimeEntry command = Command() with
        {
            Comment = new TimeEntryComment("private note", TimeEntryCommentPolicy.SensitiveDefault)
        };
        string? messageId = null;
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                messageId = call.ArgAt<string>(1);
                return Task.FromResult<CommandStatusQueryResponse?>(Status(messageId));
            });
        TimeEntryComment expected = new TimeEntryCommentPublicationIssuer()
            .Issue(Context(), command.Comment).ShouldNotBeNull();
        TimeEntryComment forged = new(expected.Text, expected.Policy with
        {
            ProjectionInclusion = TimesheetsCommentPolicyDecision.Allowed,
            ServerProjectionInclusion = TimesheetsCommentPolicyDecision.Allowed
        });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Page(Recorded(command) with { Comment = forged }, messageId!)));

        (await Service(gateway).SubmitAsync(Context(), command, DateTimeOffset.UtcNow,
            TestContext.Current.CancellationToken)).ShouldBeFalse();
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Page(Recorded(command) with { Comment = expected }, messageId!)));
        (await Service(gateway).SubmitAsync(Context(), command, DateTimeOffset.UtcNow,
            TestContext.Current.CancellationToken)).ShouldBeTrue();
    }

    [Fact]
    public async Task CompletedRecordingUsesPreSubmitCommentDecisionWhenAuthorityChanges()
    {
        SubmitExternalTimeEntry command = Command() with
        {
            Comment = new TimeEntryComment("private note", TimeEntryCommentPolicy.SensitiveDefault)
        };
        bool allowPublication = false;
        ITimeEntryCommentPublicationAuthority authority = Substitute.For<ITimeEntryCommentPublicationAuthority>();
        authority.MayPublish(Arg.Any<TimesheetsRequestContext>(), Arg.Any<TimeEntryComment>())
            .Returns(_ => allowPublication);
        var issuer = new TimeEntryCommentPublicationIssuer(authority);
        TimeEntryComment expected = issuer.Issue(Context(), command.Comment).ShouldNotBeNull();
        string? messageId = null;
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                allowPublication = true;
                messageId = call.ArgAt<string>(1);
                return Task.FromResult<CommandStatusQueryResponse?>(Status(messageId));
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Page(Recorded(command) with { Comment = expected }, messageId!)));
        var service = Service(gateway, issuer: issuer);

        (await service.SubmitAsync(Context(), command, DateTimeOffset.UtcNow,
            TestContext.Current.CancellationToken)).ShouldBeTrue();
    }

    [Theory]
    [InlineData(null, false, true)]
    [InlineData(TimesheetsCommentPolicyDecision.Allowed, false, true)]
    [InlineData(TimesheetsCommentPolicyDecision.Allowed, true, false)]
    [InlineData(TimesheetsCommentPolicyDecision.PolicyRequired, false, false)]
    public async Task ExistingRecordingUsesOnlyValidRetainedFinanceDecisions(
        TimesheetsCommentPolicyDecision? retainedDecision, bool requiresExportRedaction, bool expected)
    {
        SubmitExternalTimeEntry command = Command() with
        {
            Comment = new TimeEntryComment("private note", TimeEntryCommentPolicy.SensitiveDefault with
            {
                ExportInclusion = TimesheetsCommentPolicyDecision.Allowed,
                RedactionRequirement = requiresExportRedaction ? TimesheetsCommentRedactionRequirement.RequiredBeforeExport
                    : TimesheetsCommentRedactionRequirement.RequiredBeforeExternalDisclosure
            })
        };
        var issued = new TimeEntryCommentPublicationIssuer().Issue(Context(), command.Comment).ShouldNotBeNull();
        var stored = new TimeEntryComment(issued.Text, issued.Policy with
        {
            ServerPublicationVersion = retainedDecision is null ? 2 : 3,
            ServerExportInclusion = retainedDecision
        });
        string? messageId = null;
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                messageId = call.ArgAt<string>(1);
                return Task.FromResult<CommandStatusQueryResponse?>(Status(messageId));
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Page(Recorded(command) with { Comment = stored }, messageId!)));

        var authority = Substitute.For<ITimeEntryCommentPublicationAuthority>();
        authority.MayExportUnredacted(Arg.Any<TimesheetsRequestContext>(), Arg.Any<string>())
            .Returns(_ => throw new InvalidOperationException("Finance authority is unavailable."));
        var service = Service(gateway, issuer: new TimeEntryCommentPublicationIssuer(authority));
        (await service.SubmitAsync(Context(), command, DateTimeOffset.UtcNow,
            TestContext.Current.CancellationToken)).ShouldBe(expected);
        authority.DidNotReceive().MayExportUnredacted(Arg.Any<TimesheetsRequestContext>(), Arg.Any<string>());
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(
            Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Verifies the same historical comment at a later clock with either form of completion.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, false, false)]
    [InlineData(TimeEntryApprovalState.Draft, false, true)]
    [InlineData(TimeEntryApprovalState.Submitted, false, false)]
    [InlineData(TimeEntryApprovalState.Submitted, false, true)]
    [InlineData(TimeEntryApprovalState.Draft, true, true)]
    [InlineData(TimeEntryApprovalState.Submitted, true, true)]
    public async Task RetainedV2RecordingRequiresOriginalBatchAsync(
        TimeEntryApprovalState initialState, bool preflight, bool hasSequence)
    {
        SubmitExternalTimeEntry command = CommentedCommand();
        int count = initialState == TimeEntryApprovalState.Submitted ? 2 : 1;
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId, preflight, count);
        CommandStatusQueryResponse completed = Status(messageId) with
        {
            EventCount = count, CommittedEventSequence = hasSequence ? count : null
        };
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(preflight ? completed : null),
                Task.FromResult<CommandStatusQueryResponse?>(completed));
        StreamReadPage original = RecoveryPage(command, messageId, initialState, storedComment: LegacyComment(command));
        bool submitted = false;
        var reads = new List<bool>();
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            submitted = true;
            return new SubmitCommandResponse(messageId, MessageId: messageId);
        });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            reads.Add(submitted);
            return original with { Events = [.. original.Events.Select(e => e with { Payload = [.. e.Payload] })] };
        });
        var logger = new RecordingOutcomeTestLogger();
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };

        bool accepted = await Service(gateway, policy, logger: logger).SubmitAsync(
            Context(), command, DateTimeOffset.UnixEpoch.AddDays(1), TestContext.Current.CancellationToken);

        accepted.ShouldBeTrue();
        reads.ShouldBe(preflight ? [false] : [false, true]);
        await gateway.Received(preflight ? 0 : 1).SubmitWorkloadCommandAsync(
            Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        logger.Messages.ShouldHaveSingleItem().ShouldContain(preflight ? "outcome=already-recorded" : "outcome=committed");
    }

    /// <summary>A placeholder or nonterminal status alone cannot establish that a v2 comment already existed.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NonterminalPreflightCannotProveHistoricalCommentAsync(bool foreign, bool hasSequence)
    {
        SubmitExternalTimeEntry command = CommentedCommand();
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId);
        CommandStatusQueryResponse completed = Status(messageId) with { CommittedEventSequence = hasSequence ? 1 : null };
        CommandStatusQueryResponse received = completed with
        {
            MessageId = foreign ? "other-command" : messageId,
            Status = nameof(CommandStatus.Received), StatusCode = (int)CommandStatus.Received,
            EventCount = null, CommittedEventSequence = null
        };
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
            .Returns(received, completed);
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(RecoveryPage(command, messageId, storedComment: LegacyComment(command)));
        var logger = new RecordingOutcomeTestLogger();

        (await Service(gateway, polling: Polling(1_000, 100), logger: logger).SubmitAsync(Context(), command,
            DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken)).ShouldBeFalse();

        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Both completion forms must match every envelope and the original bytes, including reused buffers.</summary>
    [Theory]
    [InlineData("record-id", true)]
    [InlineData("record-id", false)]
    [InlineData("submission-id", true)]
    [InlineData("submission-id", false)]
    [InlineData("submission-time", true)]
    [InlineData("submission-time", false)]
    [InlineData("submission-actor", true)]
    [InlineData("submission-actor", false)]
    [InlineData("record-actor", true)]
    [InlineData("record-correlation", false)]
    [InlineData("submission-causation", true)]
    [InlineData("offset", false)]
    [InlineData("global-position", true)]
    [InlineData("modified-buffer", true)]
    [InlineData("modified-buffer", false)]
    [InlineData("upgrade", true)]
    [InlineData("upgrade", false)]
    [InlineData("v3-finance", true)]
    [InlineData("v3-finance", false)]
    public async Task RepairedCompletionRefusesChangedHistoricalBatchAsync(string change, bool hasSequence)
    {
        const TimeEntryApprovalState State = TimeEntryApprovalState.Submitted;
        SubmitExternalTimeEntry command = CommentedCommand();
        IEventStoreGatewayClient gateway = hasSequence
            ? GatewayWithCompletedStatus(out string messageId, preflight: false, count: 2)
            : GatewayWithRecoveryStatus(true, out messageId, State);
        TimeEntryComment current = new TimeEntryCommentPublicationIssuer().Issue(Context(), command.Comment).ShouldNotBeNull();
        StreamReadPage page = RecoveryPage(command, messageId, State,
            storedComment: change == "v3-finance" ? current : LegacyComment(command));
        StreamReadEvent first = page.Events[0];
        StreamReadEvent second = page.Events[1];
        byte[] buffer = [.. first.Payload, (byte)' '];
        if (change == "modified-buffer")
        {
            first = first with { Payload = buffer };
            page = page with { Events = [first, second] };
        }

        var exportable = new TimeEntryComment(current.Text, current.Policy with
        {
            ServerExportInclusion = TimesheetsCommentPolicyDecision.Allowed
        });
        StreamReadEvent[] changed = change switch
        {
            "record-id" => [first with { MessageId = "another-record" }, second],
            "submission-id" => [first, second with { MessageId = "another-submission" }],
            "submission-time" => [first, second with
            {
                Payload = JsonSerializer.SerializeToUtf8Bytes(
                    new StoredTimeEntrySubmitted(Submitted(command, DateTimeOffset.UnixEpoch.AddHours(1))), _jsonOptions)
            }],
            "record-actor" => [first with { UserId = "other-actor" }, second],
            "submission-actor" => [first, second with { UserId = "other-actor" }],
            "record-correlation" => [first with { CorrelationId = "other" }, second],
            "submission-causation" => [first, second with { CausationId = "other" }],
            "offset" => [first with { Timestamp = first.Timestamp.ToOffset(TimeSpan.FromHours(1)) }, second],
            "global-position" => [first, second with { GlobalPosition = 100 }],
            "upgrade" => [first with { Payload = RecoveryPage(command, messageId, storedComment: current).Events[0].Payload }, second],
            "v3-finance" => [first with { Payload = RecoveryPage(command, messageId, storedComment: exportable).Events[0].Payload }, second],
            _ => [first, second]
        };
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(page, page with { Events = changed });
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            buffer[^1] = (byte)'\n';
            return new SubmitCommandResponse(messageId, MessageId: messageId);
        });
        var logger = new RecordingOutcomeTestLogger();
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = State };

        (await Service(gateway, policy, logger: logger).SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch.AddDays(1),
            TestContext.Current.CancellationToken)).ShouldBeFalse();

        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.Received(2).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
    }

    /// <summary>Checks both forms of repaired completion against the entire retained history, including a prefix.</summary>
    [Theory]
    [InlineData("unchanged", true)]
    [InlineData("unchanged", false)]
    [InlineData("wrong-sequence", true)]
    [InlineData("regression", true)]
    [InlineData("regression", false)]
    [InlineData("later-lineage", true)]
    [InlineData("later-lineage", false)]
    [InlineData("later-id", true)]
    [InlineData("later-id", false)]
    [InlineData("prior-id", false)]
    [InlineData("prefix-id", true)]
    public async Task RetainedHistoryMustRemainUnambiguousAsync(string scenario, bool hasSequence)
    {
        SubmitExternalTimeEntry command = CommentedCommand();
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId, preflight: false);
        CommandStatusQueryResponse completed = Status(messageId) with
        {
            CommittedEventSequence = hasSequence ? scenario == "wrong-sequence" ? 3 : 2 : null
        };
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(null), Task.FromResult<CommandStatusQueryResponse?>(completed));
        StreamReadPage page = RecoveryPage(command, messageId, storedComment: LegacyComment(command));
        StreamReadEvent recording = page.Events[0] with { SequenceNumber = 2 };
        StreamReadEvent prefix = recording with
        {
            SequenceNumber = 1, MessageId = scenario == "prefix-id" ? recording.MessageId : "prefix",
            CorrelationId = "unrelated", CausationId = "unrelated"
        };
        StreamReadEvent suffix = prefix with { SequenceNumber = 3, MessageId = "suffix" };
        StreamReadEvent reused = suffix with { SequenceNumber = 4, MessageId = recording.MessageId };
        StreamReadEvent[] before = scenario == "prior-id" ? [prefix, recording, suffix, reused] : [prefix, recording, suffix];
        StreamReadEvent[] after = scenario switch
        {
            "regression" => [prefix, recording],
            "later-lineage" => [prefix, recording, suffix, recording with { SequenceNumber = 4, MessageId = "extra" }],
            "later-id" => [prefix, recording, suffix, reused],
            _ => before
        };
        bool submitted = false;
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            submitted = true;
            return new SubmitCommandResponse(messageId, MessageId: messageId);
        });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            StreamReadRequest request = call.ArgAt<StreamReadRequest>(0);
            StreamReadEvent[] history = submitted ? after : before;
            int limit = submitted && scenario == "later-lineage" ? 3 : request.PageSize;
            StreamReadEvent[] events = [.. history.Skip((int)request.FromSequence).Take(Math.Min(limit, request.PageSize))];
            long last = events[^1].SequenceNumber;
            return page with
            {
                Events = events,
                Metadata = new(request.FromSequence, null, last, history.Length, events.Length, last < history.Length, null)
            };
        });
        var logger = new RecordingOutcomeTestLogger();

        bool accepted = await Service(gateway, logger: logger).SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch,
            TestContext.Current.CancellationToken);

        accepted.ShouldBe(scenario == "unchanged");
        await gateway.Received(scenario is "prior-id" or "prefix-id" ? 0 : 1)
            .SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        logger.Messages.ShouldHaveSingleItem().ShouldContain(accepted ? "outcome=committed" : "outcome=indeterminate-commit");
    }

    /// <summary>A missing continuation must retry at the saved cursor before dispatching a duplicate.</summary>
    [Fact]
    public async Task RetainedSubmissionRetriesMissingContinuationBeforeDispatchAsync()
    {
        const TimeEntryApprovalState State = TimeEntryApprovalState.Submitted;
        SubmitExternalTimeEntry command = CommentedCommand();
        IEventStoreGatewayClient gateway = GatewayWithRecoveryStatus(true, out string messageId, State);
        StreamReadPage page = RecoveryPage(command, messageId, State, storedComment: LegacyComment(command));
        var calls = new List<string>();
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            calls.Add($"read-{call.ArgAt<StreamReadRequest>(0).FromSequence}");
            return calls.Count switch
            {
                1 => page with { Events = [page.Events[0]], Metadata = new(0, null, 1, 2, 1, true, null) },
                2 => throw new EventStoreGatewayException(404, "Not Found", reasonCode: StreamReplayReasonCodes.MissingStream),
                3 => page with { Events = [page.Events[1]], Metadata = new(1, null, 2, 2, 1, false, null) },
                _ => page
            };
        });
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            calls.Add("submit");
            return new SubmitCommandResponse(messageId, MessageId: messageId);
        });
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = State };

        (await Service(gateway, policy, polling: Polling(2_000, 250)).SubmitAsync(
            Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken)).ShouldBeTrue();
        calls.ShouldBe(["read-0", "read-1", "read-1", "submit", "read-0"]);
    }

    /// <summary>Unproven v2 cannot authorize recovery, while an absent stream allows a valid fresh v3.</summary>
    [Theory]
    [InlineData("empty", false)]
    [InlineData("missing", false)]
    [InlineData("unrelated", false)]
    [InlineData("partial", false)]
    [InlineData("ambiguous", false)]
    [InlineData("wrong-tenant", false)]
    [InlineData("wrong-actor", false)]
    [InlineData("wrong-lineage", false)]
    [InlineData("unreadable", false)]
    [InlineData("missing", true)]
    [InlineData("empty", true)]
    [InlineData("unrelated", true)]
    [InlineData("missing", false, true)]
    [InlineData("empty", false, true)]
    [InlineData("unrelated", false, true)]
    [InlineData("missing", true, true)]
    [InlineData("empty", true, true)]
    [InlineData("unrelated", true, true)]
    public async Task RecoveryRequiresPriorEvidenceForLegacyOnlyAsync(string scenario, bool freshV3, bool hasSequence = false)
    {
        const TimeEntryApprovalState State = TimeEntryApprovalState.Submitted;
        SubmitExternalTimeEntry command = CommentedCommand();
        IEventStoreGatewayClient gateway = hasSequence
            ? GatewayWithCompletedStatus(out string messageId, preflight: false, count: 2)
            : GatewayWithRecoveryStatus(true, out messageId, State);
        TimeEntryComment? stored = freshV3
            ? new TimeEntryCommentPublicationIssuer().Issue(Context(), command.Comment)
            : LegacyComment(command);
        StreamReadPage page = RecoveryPage(command, messageId, State, storedComment: stored);
        StreamReadEvent first = page.Events[0];
        StreamReadEvent second = page.Events[1];
        StreamReadEvent unrelated = first with { CorrelationId = "other", CausationId = "other", MessageId = "unrelated" };
        StreamReadEvent[] before = scenario switch
        {
            "empty" => [],
            "unrelated" => [unrelated],
            "partial" => [first],
            "wrong-actor" => [first, second with { UserId = "other-actor" }],
            "wrong-lineage" => [first with { CausationId = "other" }, second],
            "ambiguous" => [first, second, unrelated with { SequenceNumber = 3 }, first with { SequenceNumber = 4 }],
            _ => [first, second]
        };
        Task<StreamReadPage> prior = scenario switch
        {
            "missing" => Task.FromException<StreamReadPage>(new EventStoreGatewayException(
                404, "Not Found", reasonCode: StreamReplayReasonCodes.MissingStream)),
            "unreadable" => Task.FromException<StreamReadPage>(new EventStoreGatewayException(403, "Denied")),
            _ => Task.FromResult(page with
            {
                Tenant = scenario == "wrong-tenant" ? "other" : page.Tenant,
                Events = before,
                Metadata = new StreamReadMetadata(0, null, before.LastOrDefault()?.SequenceNumber,
                    before.Length, before.Length, false, null)
            })
        };
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(prior, Task.FromResult(page));
        var logger = new RecordingOutcomeTestLogger();
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = State };

        (await Service(gateway, policy, logger: logger).SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch,
            TestContext.Current.CancellationToken)).ShouldBe(freshV3);

        int submits = scenario is "missing" or "empty" or "unrelated" ? 1 : 0;
        await gateway.Received(submits).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        logger.Messages.ShouldHaveSingleItem().ShouldContain(freshV3 ? "outcome=committed" : "outcome=indeterminate-commit");
    }

    /// <summary>Historical proof must carry only valid server decisions even if the caller requests greater disclosure.</summary>
    [Theory]
    [InlineData("projection")]
    [InlineData("external-display")]
    [InlineData("redaction")]
    [InlineData("finance-allowed")]
    [InlineData("finance-excluded")]
    [InlineData("unsupported")]
    [InlineData("changed-text")]
    public async Task HistoricalProofRejectsUnissuedCommentPolicyAsync(string scenario)
    {
        SubmitExternalTimeEntry command = Command() with
        {
            Comment = new TimeEntryComment("private note", TimeEntryCommentPolicy.SensitiveDefault with
            {
                ProjectionInclusion = TimesheetsCommentPolicyDecision.Allowed,
                ServerProjectionInclusion = TimesheetsCommentPolicyDecision.Allowed,
                ExternalConfirmationDisplay = TimesheetsCommentPolicyDecision.Allowed,
                ServerExternalConfirmationDisplay = TimesheetsCommentPolicyDecision.Allowed,
                ServerPublicationVersion = 2,
                ServerExportInclusion = TimesheetsCommentPolicyDecision.Allowed
            })
        };
        TimeEntryComment historical = LegacyComment(command);
        TimeEntryCommentPolicy policy = historical.Policy;
        TimesheetsCommentPolicyDecision allowed = TimesheetsCommentPolicyDecision.Allowed;
        TimeEntryCommentPolicy forged = scenario switch
        {
            "projection" => policy with { ProjectionInclusion = allowed, ServerProjectionInclusion = allowed },
            "external-display" => policy with
            {
                ExternalConfirmationDisplay = allowed, ServerExternalConfirmationDisplay = allowed,
                RedactionRequirement = TimesheetsCommentRedactionRequirement.NotRequired
            },
            "redaction" => policy with { RedactionRequirement = TimesheetsCommentRedactionRequirement.NotRequired },
            "finance-allowed" => policy with { ServerExportInclusion = allowed },
            "finance-excluded" => policy with { ServerExportInclusion = TimesheetsCommentPolicyDecision.Excluded },
            "unsupported" => policy with { ServerPublicationVersion = 4 },
            _ => policy
        };
        var stored = new TimeEntryComment(scenario == "changed-text" ? "changed" : historical.Text, forged);
        IEventStoreGatewayClient gateway = GatewayWithRecoveryStatus(true, out string messageId);
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(RecoveryPage(command, messageId, storedComment: stored));
        var logger = new RecordingOutcomeTestLogger();

        (await Service(gateway, logger: logger).SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch,
            TestContext.Current.CancellationToken)).ShouldBeFalse();

        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
    }

    /// <summary>Compares both Completed read paths with identical event lineage and payloads.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, "contributor-1", null, true)]
    [InlineData(TimeEntryApprovalState.Draft, null, null, false)]
    [InlineData(TimeEntryApprovalState.Draft, "other-party", null, false)]
    [InlineData(TimeEntryApprovalState.Submitted, "contributor-1", "contributor-1", true)]
    [InlineData(TimeEntryApprovalState.Submitted, null, "contributor-1", false)]
    [InlineData(TimeEntryApprovalState.Submitted, "other-party", "contributor-1", false)]
    [InlineData(TimeEntryApprovalState.Submitted, "contributor-1", null, false)]
    [InlineData(TimeEntryApprovalState.Submitted, "contributor-1", "other-party", false)]
    [InlineData(TimeEntryApprovalState.Submitted, null, null, false)]
    [InlineData(TimeEntryApprovalState.Submitted, null, "other-party", false)]
    [InlineData(TimeEntryApprovalState.Submitted, "other-party", null, false)]
    [InlineData(TimeEntryApprovalState.Submitted, "other-party", "other-party", false)]
    public async Task CompletedRecordingComparesEnvelopeActorsWithAndWithoutSequenceAsync(
        TimeEntryApprovalState initialState, string? recordedUserId, string? submittedUserId, bool ownerScanAccepts)
    {
        // Keep the intended actor distinct from the contributor, even when the latter appears in UserId.
        SubmitExternalTimeEntry command = Command() with { Contributor = new PartyReference("other-party") };
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId);
        StreamReadPage page = RecoveryPage(command, messageId, initialState);
        page = page with
        {
            Events = [.. page.Events.Select((item, index) => item with { UserId = index == 0 ? recordedUserId : submittedUserId })]
        };

        await AssertCompletedReadbackAsync(gateway, command, page, messageId, initialState, sequencedAccepts: true, ownerScanAccepts);
    }

    /// <summary>Matching envelope actors cannot compensate for a different submitter in the payload.</summary>
    [Fact]
    public async Task CompletedRecordingRejectsWrongSubmitterWithAndWithoutSequenceAsync()
    {
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId);
        TimeEntrySubmitted submitted = Submitted(command, DateTimeOffset.UnixEpoch) with { Submitter = new PartyReference("other-party") };
        StreamReadPage page = Page(Recorded(command), messageId, submitted);
        page = page with { Events = [.. page.Events.Select(item => item with { UserId = Context().Actor!.PartyId })] };

        await AssertCompletedReadbackAsync(gateway, command, page, messageId, TimeEntryApprovalState.Submitted,
            sequencedAccepts: false, ownerScanAccepts: false);
    }

    private static async Task AssertCompletedReadbackAsync(
        IEventStoreGatewayClient gateway, SubmitExternalTimeEntry command, StreamReadPage page, string messageId,
        TimeEntryApprovalState initialState, bool sequencedAccepts, bool ownerScanAccepts)
    {
        int count = page.Events.Count;
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(page);

        await VerifyAsync(count, sequencedAccepts);
        await VerifyAsync(null, ownerScanAccepts);

        async Task VerifyAsync(long? sequence, bool expected)
        {
            gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
                .Returns(Status(messageId) with { EventCount = count, CommittedEventSequence = sequence });
            var logger = new RecordingOutcomeTestLogger();
            bool accepted = await Service(gateway, policy, logger: logger).SubmitAsync(
                Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);

            accepted.ShouldBe(expected);
            logger.Messages.ShouldHaveSingleItem().ShouldContain(expected ? "outcome=already-recorded" : "outcome=indeterminate-commit");
            await gateway.Received(1).ReadWorkloadStreamAsync(
                new StreamReadRequest("tenant-1", "timesheets", "entry-1", PageSize: sequence.HasValue ? count : 100),
                Arg.Any<CancellationToken>());
            await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        }
    }

    [Theory]
    [InlineData("", "event-message-2")]
    [InlineData("event-message-1", "event-message-1")]
    [InlineData("event-message-1", " ")]
    public async Task CompletedTwoEventRecordingRequiresDistinctNonblankEventIds(
        string firstId, string secondId)
    {
        SubmitExternalTimeEntry command = Command();
        string? messageId = null;
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                messageId = call.ArgAt<string>(1);
                return Task.FromResult<CommandStatusQueryResponse?>(Status(messageId) with
                {
                    EventCount = 2,
                    CommittedEventSequence = 2
                });
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Page(Recorded(command), messageId!,
                Submitted(command, DateTimeOffset.UnixEpoch), recordedMessageId: firstId,
                submittedMessageId: secondId)));

        (await Service(gateway, new ExternalContributionPolicyOptions
        {
            InitialApprovalState = TimeEntryApprovalState.Submitted
        }).SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch,
            TestContext.Current.CancellationToken)).ShouldBeFalse();
    }

    [Theory]
    [InlineData("scope")]
    [InlineData("record-correlation")]
    [InlineData("submitted-at")]
    [InlineData("submission-correlation")]
    public async Task CompletedStatusRequiresExactRecordAndSubmissionReceipt(string mismatch)
    {
        SubmitExternalTimeEntry command = Command();
        DateTimeOffset submittedAtUtc = new(2026, 10, 10, 12, 0, 0, TimeSpan.Zero);
        string? messageId = null;
        int statusQueries = 0;
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                messageId = call.ArgAt<string>(1);
                return Task.FromResult<CommandStatusQueryResponse?>(++statusQueries == 1 ? null : Status(messageId) with
                {
                    EventCount = 2,
                    CommittedEventSequence = 2
                });
            });
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                SubmitCommandRequest request = call.ArgAt<SubmitCommandRequest>(0);
                return Task.FromResult(new SubmitCommandResponse(request.CorrelationId!, MessageId: request.MessageId));
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Page(
                Recorded(command) with
                {
                    ActivityTypeScope = mismatch == "scope" ? ActivityTypeScope.Project : ActivityTypeScope.Tenant
                },
                messageId!,
                Submitted(command, submittedAtUtc.AddMinutes(mismatch == "submitted-at" ? 1 : 0)),
                mismatch == "record-correlation" ? "other-command" : null,
                mismatch == "submission-correlation" ? "other-command" : null)));

        (await Service(gateway, new ExternalContributionPolicyOptions
        {
            InitialApprovalState = TimeEntryApprovalState.Submitted
        }).SubmitAsync(Context(), command, submittedAtUtc, TestContext.Current.CancellationToken)).ShouldBeFalse();
        await gateway.Received(1).SubmitWorkloadCommandAsync(
            Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DistinctTrustedActorRetryHasDistinctCommandIdentity()
    {
        SubmitExternalTimeEntry command = Command();
        List<string> queriedIds = [];
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string id = call.ArgAt<string>(1);
                queriedIds.Add(id);
                return Task.FromResult<CommandStatusQueryResponse?>(queriedIds.Count == 1
                    ? Status(id)
                    : Status(id) with { Status = nameof(CommandStatus.Rejected), StatusCode = (int)CommandStatus.Rejected });
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Page(Recorded(command), queriedIds[0])));

        (await Service(gateway).SubmitAsync(Context(), command, DateTimeOffset.UtcNow,
            TestContext.Current.CancellationToken)).ShouldBeTrue();
        TimesheetsRequestContext otherActor = new(Context().Tenant, new PartyReference("contributor-2"), "correlation-2");
        (await Service(gateway).SubmitAsync(otherActor, command, DateTimeOffset.UtcNow,
            TestContext.Current.CancellationToken)).ShouldBeFalse();
        queriedIds.Count.ShouldBe(2);
        queriedIds[0].ShouldNotBe(queriedIds[1]);
    }

    [Fact]
    public async Task NewlineBearingSourceFieldsHaveDistinctCommandIdentities()
    {
        List<string> queriedIds = [];
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string id = call.ArgAt<string>(1);
                queriedIds.Add(id);
                return Task.FromResult<CommandStatusQueryResponse?>(Status(id) with
                {
                    Status = nameof(CommandStatus.Rejected), StatusCode = (int)CommandStatus.Rejected
                });
            });

        (await Service(gateway).SubmitAsync(Context(), Command() with
        {
            Source = new ExternalContributionSource("a\nb", "c")
        }, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken)).ShouldBeFalse();
        (await Service(gateway).SubmitAsync(Context(), Command() with
        {
            Source = new ExternalContributionSource("a", "b\nc")
        }, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken)).ShouldBeFalse();
        queriedIds.Count.ShouldBe(2);
        queriedIds[0].ShouldNotBe(queriedIds[1]);
    }

    [Fact]
    public async Task UncertainStatusDeniesWithoutReadbackOrDuplicateSubmission()
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<CommandStatusQueryResponse?>(Status(call.ArgAt<string>(1)) with
            {
                Status = nameof(CommandStatus.PublishFailed),
                StatusCode = (int)CommandStatus.PublishFailed
            }));

        (await Service(gateway).SubmitAsync(Context(), Command(), DateTimeOffset.UtcNow,
            TestContext.Current.CancellationToken)).ShouldBeFalse();
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(
            Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(
            Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false, "completed", true)]
    [InlineData(true, "completed", true)]
    [InlineData(false, "receipt-mismatch", false)]
    [InlineData(true, "timestamp-mismatch", false)]
    [InlineData(false, "rejected", false)]
    [InlineData(false, "publish-failed", false)]
    [InlineData(false, "transient-status", true)]
    [InlineData(false, "status-denied", false)]
    [InlineData(false, "delayed", true)]
    [InlineData(false, "transport-timeout", true)]
    public async Task LostSubmitResponseRequiresCompletedStatusAndExactStoredRecording(
        bool submitForApproval, string outcome, bool expected)
    {
        SubmitExternalTimeEntry command = Command();
        DateTimeOffset submittedAtUtc = DateTimeOffset.UnixEpoch;
        string? messageId = null;
        int statusQueries = 0;
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        CommandStatus terminalStatus = outcome switch
        {
            "rejected" => CommandStatus.Rejected,
            "publish-failed" => CommandStatus.PublishFailed,
            _ => CommandStatus.Completed
        };
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                messageId = call.ArgAt<string>(1);
                statusQueries++;
                if (statusQueries == 2 && outcome is "transient-status" or "status-denied")
                {
                    return Task.FromException<CommandStatusQueryResponse?>(new EventStoreGatewayException(
                        outcome == "transient-status" ? 503 : 403, "Status query unavailable"));
                }

                if (statusQueries == 1 || (outcome == "delayed" && statusQueries == 2))
                {
                    return Task.FromResult<CommandStatusQueryResponse?>(null);
                }

                CommandStatus observedStatus = outcome == "delayed" && statusQueries == 3
                    ? CommandStatus.Processing : terminalStatus;
                return Task.FromResult<CommandStatusQueryResponse?>(Status(messageId) with
                {
                    Status = observedStatus.ToString(),
                    StatusCode = (int)observedStatus,
                    EventCount = submitForApproval ? 2 : 1,
                    CommittedEventSequence = submitForApproval ? 2 : 1
                });
            });
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(outcome == "transport-timeout"
                ? Task.FromCanceled<SubmitCommandResponse>(new CancellationToken(true))
                : Task.FromException<SubmitCommandResponse>(new HttpRequestException("submit response lost")));
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Page(Recorded(command) with
            {
                DurationMinutes = outcome == "receipt-mismatch" ? 99 : command.DurationMinutes
            }, messageId!, submitForApproval
                ? Submitted(command, submittedAtUtc.AddMinutes(outcome == "timestamp-mismatch" ? 1 : 0))
                : null)));

        (await Service(gateway, new ExternalContributionPolicyOptions
        {
            InitialApprovalState = submitForApproval ? TimeEntryApprovalState.Submitted : TimeEntryApprovalState.Draft
        }).SubmitAsync(Context(), command, submittedAtUtc, TestContext.Current.CancellationToken)).ShouldBe(expected);
        statusQueries.ShouldBe(outcome switch
        {
            "transient-status" => 3,
            "delayed" => 4,
            _ => 2
        });
        await gateway.Received(1).SubmitWorkloadCommandAsync(
            Arg.Is<SubmitCommandRequest>(request => request.MessageId == messageId && request.CorrelationId == messageId),
            Arg.Any<CancellationToken>());
        await gateway.Received(terminalStatus == CommandStatus.Completed && outcome != "status-denied" ? 1 : 0).ReadWorkloadStreamAsync(
            Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LostSubmitResponseWithoutTerminalStatusDeniesWithinPollingDeadline()
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        CancellationToken submissionToken = default;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(null));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                submissionToken = call.ArgAt<CancellationToken>(1);
                await Task.Delay(TimeSpan.FromMilliseconds(800), submissionToken);
                throw new HttpRequestException("submit response lost");
            });

        Stopwatch elapsed = Stopwatch.StartNew();
        Task<bool> outcome = Service(gateway, polling: new MagicLinkSubmissionPollingOptions
        {
            Timeout = TimeSpan.FromSeconds(1),
            PollInterval = TimeSpan.FromMilliseconds(10)
        }).SubmitAsync(Context(), Command(), DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);

        (await outcome.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).ShouldBeFalse();
        elapsed.Elapsed.ShouldBeLessThan(TimeSpan.FromMilliseconds(1_500));
        submissionToken.IsCancellationRequested.ShouldBeTrue();
        await gateway.Received(1).SubmitWorkloadCommandAsync(
            Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(
            Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RecordingSubmitCallerCancellationPropagatesWithoutReadback()
    {
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        var logger = new RecordingOutcomeTestLogger();
        CancellationToken transportToken = default;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(null));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                transportToken = call.ArgAt<CancellationToken>(1);
                caller.Cancel();
                return Task.FromCanceled<SubmitCommandResponse>(caller.Token);
            });

        await Should.ThrowAsync<OperationCanceledException>(() => Service(gateway, logger: logger).SubmitAsync(
            Context(), Command(), DateTimeOffset.UnixEpoch, caller.Token));
        transportToken.IsCancellationRequested.ShouldBeTrue();
        logger.Messages.ShouldBeEmpty();
        await gateway.Received(1).GetWorkloadCommandStatusAsync(
            "tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(
            Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RecordingSubmitMismatchedAcceptedIdentityDeniesWithoutReadback()
    {
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        gateway.GetWorkloadCommandStatusAsync("tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<CommandStatusQueryResponse?>(null),
                call => Task.FromResult<CommandStatusQueryResponse?>(Status(call.ArgAt<string>(1))));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new SubmitCommandResponse("other-command", MessageId: "other-command")));

        (await Service(gateway).SubmitAsync(Context(), Command(), DateTimeOffset.UnixEpoch,
            TestContext.Current.CancellationToken)).ShouldBeFalse();
        await gateway.Received(1).GetWorkloadCommandStatusAsync(
            "tenant-1", Arg.Any<string>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(
            Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("stalled")]
    [InlineData("stale")]
    [InlineData("408")]
    [InlineData("429")]
    [InlineData("missing-stream")]
    [InlineData("501")]
    [InlineData("503")]
    [InlineData("http")]
    [InlineData("timeout")]
    [InlineData("canceled")]
    public async Task TransientReadbackRetriesAtPollIntervalWithoutResubmitting(string scenario)
    {
        var clock = new PollingTestTimeProvider();
        var logger = new RecordingOutcomeTestLogger();
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId, preflight: false);
        StreamReadPage committed = Page(Recorded(command), messageId);
        var stalled = new TaskCompletionSource<StreamReadPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken firstReadToken = default;
        int readCount = 0;
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                if (++readCount > 1)
                {
                    return Task.FromResult(committed);
                }

                firstReadToken = call.ArgAt<CancellationToken>(1);
                return scenario switch
                {
                    "stalled" => stalled.Task,
                    "stale" => Task.FromResult(committed with
                    {
                        Events = [],
                        Metadata = new StreamReadMetadata(0, null, null, 0, 0, false, null)
                    }),
                    "http" => Task.FromException<StreamReadPage>(new HttpRequestException("transient")),
                    "timeout" => Task.FromException<StreamReadPage>(new TimeoutException("transient")),
                    "canceled" => Task.FromCanceled<StreamReadPage>(new CancellationToken(true)),
                    "missing-stream" => Task.FromException<StreamReadPage>(new EventStoreGatewayException(404, "Not Found",
                        reasonCode: StreamReplayReasonCodes.MissingStream)),
                    _ => Task.FromException<StreamReadPage>(new EventStoreGatewayException(int.Parse(scenario), "transient"))
                };
            });

        Task<bool> pending = Service(gateway, polling: Polling(100, 25), logger: logger, clock: clock).SubmitAsync(
            Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);

        readCount.ShouldBe(1);
        if (scenario == "stalled")
        {
            firstReadToken.IsCancellationRequested.ShouldBeFalse();
            clock.Advance(TimeSpan.FromMilliseconds(25));
            firstReadToken.IsCancellationRequested.ShouldBeTrue();
        }

        await clock.WaitForPollAsync(TestContext.Current.CancellationToken);
        readCount.ShouldBe(1);
        clock.Advance(TimeSpan.FromMilliseconds(10));
        (await pending.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBeTrue();
        stalled.TrySetResult(committed);
        readCount.ShouldBe(2);
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=committed");
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReadbackStopsAtTheDeadlineStartedBeforeSubmissionAndUsesSnapshottedLimits()
    {
        var clock = new PollingTestTimeProvider();
        var logger = new RecordingOutcomeTestLogger();
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId, preflight: false);
        var accepted = new TaskCompletionSource<SubmitCommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>()).Returns(accepted.Task);
        var stalled = new TaskCompletionSource<StreamReadPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var readStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                readStarted.TrySetResult(call.ArgAt<CancellationToken>(1));
                return stalled.Task;
            });

        MagicLinkSubmissionPollingOptions limits = Polling(100, 250);
        TimeEntryRecordSubmissionService service = Service(gateway, polling: limits, logger: logger, clock: clock);
        limits.Timeout = TimeSpan.FromSeconds(5);
        limits.ReadbackTimeout = TimeSpan.FromMilliseconds(10);
        Task<bool> pending = service.SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMilliseconds(70));
        accepted.SetResult(new SubmitCommandResponse(messageId, MessageId: messageId));
        CancellationToken readToken = await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMilliseconds(29));
        pending.IsCompleted.ShouldBeFalse();
        readToken.IsCancellationRequested.ShouldBeFalse();
        clock.Advance(TimeSpan.FromMilliseconds(1));

        (await pending.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBeFalse();
        readToken.IsCancellationRequested.ShouldBeTrue();
        stalled.TrySetResult(Page(Recorded(command), messageId));
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A slow proof cannot extend the operation deadline or allow dispatch after timeout.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PriorReadSharesTheRecordingDeadlineAsync(bool finishProof)
    {
        var clock = new PollingTestTimeProvider();
        var logger = new RecordingOutcomeTestLogger();
        SubmitExternalTimeEntry command = CommentedCommand();
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId, preflight: false);
        StreamReadPage page = RecoveryPage(command, messageId, storedComment: LegacyComment(command));
        var proof = new TaskCompletionSource<StreamReadPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var readback = new TaskCompletionSource<StreamReadPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken proofToken = default;
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                proofToken = call.ArgAt<CancellationToken>(1);
                return proof.Task;
            }, call =>
            {
                started.TrySetResult(call.ArgAt<CancellationToken>(1));
                return readback.Task;
            });

        Task<bool> pending = Service(gateway, polling: Polling(100, 250), logger: logger, clock: clock)
            .SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMilliseconds(90));
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        if (finishProof)
        {
            proof.SetResult(page);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        }

        clock.Advance(TimeSpan.FromMilliseconds(10));
        (await pending.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBeFalse();
        (finishProof ? await started.Task : proofToken).IsCancellationRequested.ShouldBeTrue();
        proof.TrySetResult(page);
        readback.TrySetResult(page);
        await gateway.Received(finishProof ? 1 : 0).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
    }

    [Theory]
    [InlineData("prior-proof")]
    [InlineData("submit")]
    [InlineData("status")]
    [InlineData("readback")]
    public async Task CallerCancellationDuringGatewayWorkCancelsTransportWithoutLogging(string stage)
    {
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var logger = new RecordingOutcomeTestLogger();
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId, preflight: false);
        var transport = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalledSubmit = new TaskCompletionSource<SubmitCommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalledStatus = new TaskCompletionSource<CommandStatusQueryResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalledRead = new TaskCompletionSource<StreamReadPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (stage == "submit")
        {
            gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    transport.TrySetResult(call.ArgAt<CancellationToken>(1));
                    return stalledSubmit.Task;
                });
        }
        else if (stage is "readback" or "prior-proof")
        {
            gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    transport.TrySetResult(call.ArgAt<CancellationToken>(1));
                    return stalledRead.Task;
                });
        }
        else
        {
            gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
                .Returns(_ => Task.FromResult<CommandStatusQueryResponse?>(null), call =>
                {
                    transport.TrySetResult(call.ArgAt<CancellationToken>(2));
                    return stalledStatus.Task;
                });
        }

        SubmitExternalTimeEntry command = stage == "prior-proof" ? CommentedCommand() : Command();
        Task<bool> pending = Service(gateway, logger: logger).SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch, caller.Token);
        CancellationToken transportToken = await transport.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        caller.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        transportToken.IsCancellationRequested.ShouldBeTrue();
        stalledSubmit.TrySetResult(new SubmitCommandResponse(messageId, MessageId: messageId));
        stalledStatus.TrySetResult(null);
        stalledRead.TrySetResult(Page(Recorded(Command()), messageId));
        await gateway.Received(stage == "prior-proof" ? 0 : 1)
            .SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        logger.Messages.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("missing-tenant")]
    [InlineData("missing-actor")]
    [InlineData("missing-entry")]
    [InlineData("missing-target")]
    [InlineData("missing-contributor")]
    [InlineData("missing-activity")]
    [InlineData("missing-source")]
    [InlineData("default-service-date")]
    [InlineData("zero-duration")]
    [InlineData("negative-duration")]
    [InlineData("unknown-billable-state")]
    [InlineData("undefined-billable-state")]
    [InlineData("default-instant")]
    [InlineData("non-utc-instant")]
    public async Task MissingIdentityAndInvalidInputLogARefusalWithoutGatewayCalls(string scenario)
    {
        TimesheetsRequestContext context = Context();
        SubmitExternalTimeEntry command = Command();
        DateTimeOffset utc = DateTimeOffset.UnixEpoch;
        switch (scenario)
        {
            case "missing-tenant": context = context with { Tenant = null }; break;
            case "missing-actor": context = context with { Actor = null }; break;
            case "missing-entry": command = command with { TimeEntryId = null! }; break;
            case "missing-target": command = command with { Target = null! }; break;
            case "missing-contributor": command = command with { Contributor = null! }; break;
            case "missing-activity": command = command with { ActivityTypeId = null! }; break;
            case "missing-source": command = command with { Source = null! }; break;
            case "default-service-date": command = command with { ServiceDate = default }; break;
            case "zero-duration": command = command with { DurationMinutes = 0 }; break;
            case "negative-duration": command = command with { DurationMinutes = -1 }; break;
            case "unknown-billable-state": command = command with { BillableState = BillableState.Unknown }; break;
            case "undefined-billable-state": command = command with { BillableState = (BillableState)99 }; break;
            case "default-instant": utc = default; break;
            case "non-utc-instant": utc = utc.ToOffset(TimeSpan.FromHours(1)); break;
        }

        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        var logger = new RecordingOutcomeTestLogger();
        using Activity activity = new Activity("recording").Start();

        (await Service(gateway, logger: logger).SubmitAsync(context, command, utc, TestContext.Current.CancellationToken)).ShouldBeFalse();

        string message = logger.Messages.ShouldHaveSingleItem();
        message.ShouldContain("outcome=policy-refusal");
        message.ShouldContain($"trace={activity.TraceId.ToHexString()}");
        gateway.ReceivedCalls().ShouldBeEmpty();
    }

    /// <summary>Checks current tenant, contributor and target before revealing any gateway evidence.</summary>
    [Theory]
    [InlineData(TimeEntryTargetKind.Project)]
    [InlineData(TimeEntryTargetKind.Work)]
    public async Task DeniedRecordingStopsAtTheBoundTargetAsync(TimeEntryTargetKind targetKind)
    {
        TimesheetsRequestContext context = Context();
        SubmitExternalTimeEntry command = CommentedCommand() with
        {
            Contributor = new("another-contributor"), Target = new(targetKind, "target-1")
        };
        var guard = Substitute.For<ITimesheetsAccessGuard>();
        guard.AuthorizeAsync(Arg.Any<TimesheetsAuthorizationRequest>(), Arg.Any<CancellationToken>())
            .Returns(TimesheetsAuthorizationDecision.Denied("denied"));
        var logger = new RecordingOutcomeTestLogger();
        var gateway = Substitute.For<IEventStoreGatewayClient>();

        (await Service(gateway, logger: logger, guard: guard).SubmitAsync(context, command, DateTimeOffset.UnixEpoch,
            TestContext.Current.CancellationToken)).ShouldBeFalse();

        var expected = new TimesheetsAuthorizationRequest(context, TimesheetsOperation.Command)
        {
            Contributor = command.Contributor,
            Project = targetKind == TimeEntryTargetKind.Project ? new("target-1") : null,
            Work = targetKind == TimeEntryTargetKind.Work ? new("target-1") : null
        };
        await guard.Received(1).AuthorizeAsync(expected, Arg.Any<CancellationToken>());
        gateway.ReceivedCalls().ShouldBeEmpty();
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=policy-refusal");
    }

    /// <summary>Without the server guard a manually constructed recording service cannot release evidence.</summary>
    [Fact]
    public async Task UnconfiguredAccessGuardRefusesRecordingAsync()
    {
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        var logger = new RecordingOutcomeTestLogger();
        var service = new TimeEntryRecordSubmissionService(gateway,
            new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions())),
            ExternalContributionPolicyOptions.Default, logger: logger);

        (await service.SubmitAsync(Context(), Command(), DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken))
            .ShouldBeFalse();

        gateway.ReceivedCalls().ShouldBeEmpty();
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=policy-refusal");
    }

    /// <summary>The recording deadline and caller cancellation cover even an unresponsive access guard.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StalledAccessGuardCannotReachGatewayAsync(bool cancelCaller)
    {
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var clock = new PollingTestTimeProvider();
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        var logger = new RecordingOutcomeTestLogger();
        var guard = Substitute.For<ITimesheetsAccessGuard>();
        var stalled = new TaskCompletionSource<TimesheetsAuthorizationDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken guardToken = default;
        guard.AuthorizeAsync(Arg.Any<TimesheetsAuthorizationRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                guardToken = call.ArgAt<CancellationToken>(1);
                return new ValueTask<TimesheetsAuthorizationDecision>(stalled.Task);
            });
        Task<bool> pending = Service(gateway, polling: Polling(100, 50), logger: logger, clock: clock, guard: guard)
            .SubmitAsync(Context(), Command(), DateTimeOffset.UnixEpoch, caller.Token);

        if (cancelCaller)
        {
            caller.Cancel();
            await Should.ThrowAsync<OperationCanceledException>(() => pending.WaitAsync(
                TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
            logger.Messages.ShouldBeEmpty();
        }
        else
        {
            clock.Advance(TimeSpan.FromMilliseconds(100));
            (await pending.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBeFalse();
            logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=policy-refusal");
        }

        guardToken.IsCancellationRequested.ShouldBeTrue();
        stalled.SetResult(TimesheetsAuthorizationDecision.Allowed());
        gateway.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task PublicationAuthorityFailureIsAPolicyRefusalBeforeGatewayWork()
    {
        SubmitExternalTimeEntry command = Command() with
        {
            Comment = new TimeEntryComment("private note", TimeEntryCommentPolicy.SensitiveDefault)
        };
        ITimeEntryCommentPublicationAuthority authority = Substitute.For<ITimeEntryCommentPublicationAuthority>();
        authority.MayPublish(Arg.Any<TimesheetsRequestContext>(), Arg.Any<TimeEntryComment>())
            .Returns(_ => throw new InvalidOperationException("Private authority failure"));
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        var logger = new RecordingOutcomeTestLogger();
        var service = Service(gateway, issuer: new TimeEntryCommentPublicationIssuer(authority), logger: logger);

        (await service.SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch,
            TestContext.Current.CancellationToken)).ShouldBeFalse();

        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=policy-refusal");
        logger.Entries.ShouldHaveSingleItem().Exception.ShouldBeNull();
        gateway.ReceivedCalls().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("domain-rejection", "policy-refusal")]
    [InlineData("infra-rejection", "indeterminate-commit")]
    [InlineData("wrong-message", "indeterminate-commit")]
    [InlineData("wrong-correlation", "indeterminate-commit")]
    [InlineData("wrong-tenant", "indeterminate-commit")]
    [InlineData("wrong-domain", "indeterminate-commit")]
    [InlineData("wrong-owner", "indeterminate-commit")]
    [InlineData("publish-failed", "indeterminate-commit")]
    [InlineData("timed-out", "indeterminate-commit")]
    public async Task RejectedStatusIsAPolicyRefusalOnlyWhenAuthoritative(string scenario, string outcome)
    {
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId);
        CommandStatus terminal = scenario switch
        {
            "publish-failed" => CommandStatus.PublishFailed,
            "timed-out" => CommandStatus.TimedOut,
            _ => CommandStatus.Rejected
        };
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
            .Returns(Status(messageId) with
            {
                Status = terminal.ToString(),
                StatusCode = (int)terminal,
                RejectionEventType = scenario == "infra-rejection" ? null : "private-domain-failure",
                FailureReason = scenario == "infra-rejection" ? "private-infra-failure" : null,
                MessageId = scenario == "wrong-message" ? "other-message" : messageId,
                CorrelationId = scenario == "wrong-correlation" ? "other-correlation" : messageId,
                TenantId = scenario == "wrong-tenant" ? "other-tenant" : "tenant-1",
                Domain = scenario == "wrong-domain" ? "other-domain" : "timesheets",
                AggregateId = scenario == "wrong-owner" ? "other-owner" : "entry-1"
            });
        var logger = new RecordingOutcomeTestLogger();
        using Activity activity = new Activity("recording").Start();

        (await Service(gateway, logger: logger).SubmitAsync(Context(), Command(), DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken))
            .ShouldBeFalse();

        string message = logger.Messages.ShouldHaveSingleItem();
        message.ShouldContain($"outcome={outcome} trace={activity.TraceId.ToHexString()}");
        foreach (string sensitive in new[] { "tenant-1", "contributor-1", "entry-1", "request-1", "supplier", "private-", messageId })
        {
            message.ShouldNotContain(sensitive);
        }

        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("missing-page-metadata")]
    [InlineData("wrong-page-range")]
    [InlineData("wrong-page-count")]
    [InlineData("wrong-latest-sequence")]
    [InlineData("wrong-truncation")]
    [InlineData("premature-end-of-stream")]
    [InlineData("unexpected-continuation")]
    [InlineData("unexpected-truncated-continuation")]
    [InlineData("wrong-causation")]
    [InlineData("wrong-metadata-version")]
    [InlineData("wrong-payload-version")]
    [InlineData("wrong-protection")]
    [InlineData("noncanonical-unprotected")]
    [InlineData("duplicate-json")]
    [InlineData("missing-required-json")]
    public async Task PreflightCompletedRequiresStrictVerifiedEvidenceAndDoesNotSubmit(string scenario)
    {
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId);
        StreamReadPage page = Page(Recorded(command), messageId);
        StreamReadEvent stored = page.Events[0];
        string json = Encoding.UTF8.GetString(stored.Payload);
        stored = scenario switch
        {
            "wrong-causation" => stored with { CausationId = "other-command" },
            "wrong-metadata-version" => stored with { MetadataVersion = 2 },
            "wrong-payload-version" => stored with { PayloadVersion = 2 },
            "wrong-protection" => stored with { ProtectionMetadata = EventStorePayloadProtectionMetadata.ProviderOpaque("test") },
            "noncanonical-unprotected" => stored with { ProtectionMetadata = EventStorePayloadProtectionMetadata.Unprotected() with { Scheme = "test" } },
            "duplicate-json" => stored with { Payload = Encoding.UTF8.GetBytes(json.Replace("\"durationMinutes\":60", "\"durationMinutes\":60,\"durationMinutes\":60", StringComparison.Ordinal)) },
            "missing-required-json" => stored with { Payload = Encoding.UTF8.GetBytes(json.Replace(",\"aiMetrics\":null", "", StringComparison.Ordinal)) },
            _ => stored with { PayloadVersion = 1, ProtectionMetadata = EventStorePayloadProtectionMetadata.Unprotected() }
        };
        page = page with
        {
            Events = [stored],
            Metadata = scenario switch
            {
                "missing-page-metadata" => null!,
                "wrong-page-range" => page.Metadata with { FromSequence = 1 },
                "wrong-page-count" => page.Metadata with { EventCount = 0 },
                "wrong-latest-sequence" => page.Metadata with { LatestSequence = 0 },
                "wrong-truncation" => page.Metadata with { IsTruncated = true },
                "premature-end-of-stream" => page.Metadata with { LatestSequence = 2 },
                "unexpected-continuation" => page.Metadata with { NextContinuationToken = new("unexpected") },
                "unexpected-truncated-continuation" => page.Metadata with
                {
                    IsTruncated = true, LatestSequence = 2, NextContinuationToken = new("unexpected")
                },
                _ => page.Metadata
            }
        };
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(page);
        var logger = new RecordingOutcomeTestLogger();

        bool accepted = await Service(gateway, logger: logger).SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);

        accepted.ShouldBe(scenario == "valid");
        logger.Messages.ShouldHaveSingleItem().ShouldContain(accepted ? "outcome=already-recorded" : "outcome=indeterminate-commit");
        await gateway.Received(1).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("restored-status", true, true)]
    [InlineData("missing-status", false, false)]
    [InlineData("unrelated-later-event", true, true)]
    [InlineData("lost-acknowledgement", false, false)]
    [InlineData("wrong-acknowledgement-correlation", false, false)]
    [InlineData("wrong-stored-actor", false, true)]
    [InlineData("extra-event-from-command", false, true)]
    [InlineData("extra-event-causation-only", false, true)]
    [InlineData("extra-event-correlation-only", false, true)]
    [InlineData("status-fault", false, false)]
    [InlineData("observed-processing", false, false)]
    [InlineData("processing-then-restored", true, true)]
    [InlineData("observed-received", false, false)]
    [InlineData("publish-failed-status", false, false)]
    [InlineData("delayed-publish-failed-status", false, false)]
    public async Task RecoveryRequiresExactOwnerEvidenceAndRespectsObservedStatus(
        string scenario, bool expected, bool shouldRead)
    {
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId, preflight: false);
        if (scenario == "lost-acknowledgement")
        {
            gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException<SubmitCommandResponse>(new HttpRequestException("acknowledgement lost")));
        }
        else if (scenario == "wrong-acknowledgement-correlation")
        {
            gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
                .Returns(new SubmitCommandResponse("other-correlation", MessageId: messageId));
        }
        CommandStatusQueryResponse inProgress = Status(messageId) with
        {
            Status = nameof(CommandStatus.Received), StatusCode = (int)CommandStatus.Received,
            EventCount = null, CommittedEventSequence = null
        };
        int statusChecks = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                if (++statusChecks == 1)
                {
                    return Task.FromResult<CommandStatusQueryResponse?>(null);
                }

                return scenario switch
                {
                    "status-fault" => Task.FromException<CommandStatusQueryResponse?>(new EventStoreGatewayException(503, "status unavailable")),
                    "observed-received" => Task.FromResult<CommandStatusQueryResponse?>(inProgress),
                    "observed-processing" or "processing-then-restored" when statusChecks == 2 => Task.FromResult<CommandStatusQueryResponse?>(inProgress with
                    {
                        Status = nameof(CommandStatus.Processing), StatusCode = (int)CommandStatus.Processing, Domain = "timesheets"
                    }),
                    "missing-status" => Task.FromResult<CommandStatusQueryResponse?>(null),
                    "delayed-publish-failed-status" when statusChecks == 2 => Task.FromResult<CommandStatusQueryResponse?>(null),
                    "publish-failed-status" or "delayed-publish-failed-status" => Task.FromResult<CommandStatusQueryResponse?>(inProgress with
                    {
                        Status = nameof(CommandStatus.PublishFailed), StatusCode = (int)CommandStatus.PublishFailed, Domain = "timesheets"
                    }),
                    _ when shouldRead => Task.FromResult<CommandStatusQueryResponse?>(Status(messageId) with { CommittedEventSequence = null }),
                    _ => Task.FromResult<CommandStatusQueryResponse?>(null)
                };
            });
        StreamReadEvent first = Page(Recorded(command), messageId).Events[0] with
        {
            UserId = scenario == "wrong-stored-actor" ? "another-actor" : Context().Actor!.PartyId
        };
        StreamReadEvent[] events = scenario switch
        {
            "extra-event-from-command" => [first, first with { SequenceNumber = 2, MessageId = "extra-event" }],
            "extra-event-causation-only" => [first, first with { SequenceNumber = 2, MessageId = "extra-event", CorrelationId = "another-command" }],
            "extra-event-correlation-only" => [first, first with { SequenceNumber = 2, MessageId = "extra-event", CausationId = "another-command" }],
            "unrelated-later-event" => [first, first with
            {
                SequenceNumber = 2, MessageId = "later-event", CausationId = "another-command", CorrelationId = "another-command"
            }],
            _ => [first]
        };
        StreamReadPage page = new("tenant-1", "timesheets", "entry-1", events,
            new StreamReadMetadata(0, null, events.Length, events.Length, events.Length, false, null));
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(page);
        var logger = new RecordingOutcomeTestLogger();

        bool accepted = await Service(gateway, polling: Polling(150, 50), logger: logger).SubmitAsync(
            Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);

        accepted.ShouldBe(expected);
        logger.Messages.ShouldHaveSingleItem().ShouldContain(expected ? "outcome=committed" : "outcome=indeterminate-commit");
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        if (scenario == "delayed-publish-failed-status")
        {
            statusChecks.ShouldBe(3);
        }

        if (shouldRead)
        {
            await gateway.Received().ReadWorkloadStreamAsync(
                Arg.Is<StreamReadRequest>(request => request.FromSequence == 0 && request.ToSequence == null && request.PageSize == 100),
                Arg.Any<CancellationToken>());
        }
        else
        {
            await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        }
    }

    /// <summary>Checks that recovery retries transient owner reads without submitting the recording again.</summary>
    [Theory]
    [InlineData("stalled", TimeEntryApprovalState.Draft)]
    [InlineData("503", TimeEntryApprovalState.Draft)]
    [InlineData("missing-stream", TimeEntryApprovalState.Draft)]
    [InlineData("stale", TimeEntryApprovalState.Draft)]
    [InlineData("stalled", TimeEntryApprovalState.Submitted)]
    [InlineData("503", TimeEntryApprovalState.Submitted)]
    [InlineData("missing-stream", TimeEntryApprovalState.Submitted)]
    [InlineData("stale", TimeEntryApprovalState.Submitted)]
    public async Task RecoveryRetriesTransientOwnerReadsWithoutResubmittingAsync(string scenario, TimeEntryApprovalState initialState)
    {
        var clock = new PollingTestTimeProvider();
        var logger = new RecordingOutcomeTestLogger();
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithRecoveryStatus(restoredStatus: true, out string messageId, initialState);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        StreamReadPage committed = RecoveryPage(command, messageId, initialState);
        var stalled = new TaskCompletionSource<StreamReadPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken firstReadToken = default;
        int readCount = 0;
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (++readCount > 1)
            {
                return Task.FromResult(committed);
            }

            firstReadToken = call.ArgAt<CancellationToken>(1);
            return scenario switch
            {
                "stalled" => stalled.Task,
                "503" => Task.FromException<StreamReadPage>(new EventStoreGatewayException(503, "Unavailable")),
                "missing-stream" => Task.FromException<StreamReadPage>(new EventStoreGatewayException(404, "Not Found",
                    reasonCode: StreamReplayReasonCodes.MissingStream)),
                _ => Task.FromResult(committed with
                {
                    Events = [],
                    Metadata = new StreamReadMetadata(0, null, null, 0, 0, false, null)
                })
            };
        });

        CancellationToken caller = TestContext.Current.CancellationToken;
        Task<bool> pending = Service(gateway, policy, polling: Polling(100, 25), logger: logger, clock: clock).SubmitAsync(
            Context(), command, DateTimeOffset.UnixEpoch, caller);

        readCount.ShouldBe(1);
        if (scenario == "stalled")
        {
            clock.Advance(TimeSpan.FromMilliseconds(24));
            firstReadToken.IsCancellationRequested.ShouldBeFalse();
            clock.Advance(TimeSpan.FromMilliseconds(1));
            firstReadToken.IsCancellationRequested.ShouldBeTrue();
        }

        await clock.WaitForPollAsync(caller);
        readCount.ShouldBe(1);
        clock.Advance(TimeSpan.FromMilliseconds(10));

        (await pending.WaitAsync(TimeSpan.FromSeconds(2), caller)).ShouldBeTrue();
        stalled.TrySetResult(committed);
        readCount.ShouldBe(2);
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=committed");
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Checks that missing metadata, a premature stream end or a sequence gap prevents recovery.</summary>
    [Theory]
    [InlineData("missing-metadata", TimeEntryApprovalState.Draft)]
    [InlineData("premature-end-of-stream", TimeEntryApprovalState.Draft)]
    [InlineData("sequence-gap", TimeEntryApprovalState.Draft)]
    [InlineData("missing-metadata", TimeEntryApprovalState.Submitted)]
    [InlineData("premature-end-of-stream", TimeEntryApprovalState.Submitted)]
    [InlineData("sequence-gap", TimeEntryApprovalState.Submitted)]
    public async Task RecoveryRefusesMalformedOwnerPagesAsync(string scenario, TimeEntryApprovalState initialState)
    {
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithRecoveryStatus(restoredStatus: true, out string messageId, initialState);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        StreamReadPage page = RecoveryPage(command, messageId, initialState);
        page = scenario switch
        {
            "missing-metadata" => page with { Metadata = null! },
            "sequence-gap" => page with
            {
                Events = [.. page.Events.Select(item => item with { SequenceNumber = item.SequenceNumber + 1 })],
                Metadata = page.Metadata with
                {
                    LastSequenceReturned = page.Metadata.LastSequenceReturned + 1,
                    LatestSequence = page.Metadata.LatestSequence + 1
                }
            },
            _ => page with { Metadata = page.Metadata with { LatestSequence = page.Metadata.LatestSequence + 1 } }
        };
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(page);
        var logger = new RecordingOutcomeTestLogger();

        (await Service(gateway, policy, logger: logger).SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch,
            TestContext.Current.CancellationToken)).ShouldBeFalse();

        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
        await gateway.Received(1).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Checks that an actor mismatch ends recovery after the first owner read.</summary>
    [Fact]
    public async Task RestoredStatusRecoveryStopsImmediatelyOnDefinitiveOwnerMismatchAsync()
    {
        var clock = new PollingTestTimeProvider();
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithRecoveryStatus(restoredStatus: true, out string messageId);
        StreamReadPage page = RecoveryPage(command, messageId);
        page = page with { Events = [page.Events[0] with { UserId = "another-actor" }] };
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(page);
        var logger = new RecordingOutcomeTestLogger();

        Task<bool> pending = Service(gateway, polling: Polling(5_000, 50), logger: logger, clock: clock)
            .SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);

        (await pending.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBeFalse();
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
        await gateway.Received(1).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CompletedSequenceReadbackFailsFastOnGappedNonTruncatedPage()
    {
        var clock = new PollingTestTimeProvider();
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId);
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
            .Returns(Status(messageId) with { EventCount = 2, CommittedEventSequence = 2 });
        StreamReadEvent secondOnly = Page(Recorded(command), messageId, Submitted(command, DateTimeOffset.UnixEpoch)).Events[1];
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(new StreamReadPage("tenant-1", "timesheets", "entry-1", [secondOnly],
                new StreamReadMetadata(0, null, 2, 2, 1, false, null)));
        var logger = new RecordingOutcomeTestLogger();
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = TimeEntryApprovalState.Submitted };

        Task<bool> pending = Service(gateway, policy: policy, polling: Polling(5_000, 50), logger: logger, clock: clock)
            .SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);

        (await pending.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBeFalse();
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
        await gateway.Received(1).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Checks the recording and its batch boundary when the next event is on another page.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, "unrelated")]
    [InlineData(TimeEntryApprovalState.Submitted, "unrelated")]
    [InlineData(TimeEntryApprovalState.Draft, "extra")]
    [InlineData(TimeEntryApprovalState.Submitted, "extra")]
    [InlineData(TimeEntryApprovalState.Draft, "regressed")]
    [InlineData(TimeEntryApprovalState.Submitted, "regressed")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-submission-actor")]
    public async Task RestoredStatusRecoveryVerifiesBatchAndLookaheadAcrossPagesAsync(
        TimeEntryApprovalState initialState, string scenario)
    {
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithRecoveryStatus(restoredStatus: true, out string messageId, initialState);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        var logger = new RecordingOutcomeTestLogger();
        StreamReadPage batch = RecoveryPage(command, messageId, initialState);
        StreamReadEvent recorded = batch.Events[0];
        StreamReadEvent LaterOrRejectedEvent(int sequence) => recorded with
        {
            SequenceNumber = sequence, EventTypeName = typeof(MagicLinkCommitRejected).FullName!,
            MessageId = $"event-{sequence}", CorrelationId = $"command-{sequence}", CausationId = $"command-{sequence}"
        };
        StreamReadEvent[] firstPage = [.. Enumerable.Range(1, 99).Select(LaterOrRejectedEvent), recorded with { SequenceNumber = 100 }];

        int lastSequence = 100 + batch.Events.Count;
        StreamReadEvent lookahead = scenario == "extra"
            ? recorded with { SequenceNumber = lastSequence, MessageId = "extra-event" }
            : LaterOrRejectedEvent(lastSequence);
        StreamReadEvent[] secondPage = initialState == TimeEntryApprovalState.Draft
            ? [lookahead]
            : [batch.Events[1] with
            {
                SequenceNumber = 101,
                UserId = scenario == "wrong-submission-actor" ? "another-actor" : recorded.UserId
            }, lookahead];

        gateway.ReadWorkloadStreamAsync(Arg.Is<StreamReadRequest>(request => request.FromSequence == 0), Arg.Any<CancellationToken>())
            .Returns(new StreamReadPage("tenant-1", "timesheets", "entry-1", firstPage,
                new StreamReadMetadata(0, null, 100, lastSequence, 100, true, null)));
        gateway.ReadWorkloadStreamAsync(Arg.Is<StreamReadRequest>(request => request.FromSequence == 100), Arg.Any<CancellationToken>())
            .Returns(scenario == "regressed"
                ? new StreamReadPage("tenant-1", "timesheets", "entry-1", [],
                    new StreamReadMetadata(100, null, null, 100, 0, false, null))
                : new StreamReadPage("tenant-1", "timesheets", "entry-1", secondPage,
                    new StreamReadMetadata(100, null, lastSequence, lastSequence, secondPage.Length, false, null)));

        bool accepted = await Service(gateway, policy, logger: logger).SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch,
            TestContext.Current.CancellationToken);

        accepted.ShouldBe(scenario == "unrelated");
        logger.Messages.ShouldHaveSingleItem().ShouldContain(accepted ? "outcome=committed" : "outcome=indeterminate-commit");
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.Received(1).ReadWorkloadStreamAsync(
            Arg.Is<StreamReadRequest>(request => request.FromSequence == 100 && request.PageSize == 100), Arg.Any<CancellationToken>());
    }

    /// <summary>A transient failure cannot erase an advertised continuation or restart the page allowance.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryPreservesProgressAcrossTransientLookaheadFailureAsync(bool regressed)
    {
        IEventStoreGatewayClient gateway = GatewayWithRecoveryStatus(true, out string messageId);
        StreamReadPage batch = RecoveryPage(Command(), messageId);
        int reads = 0;
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            long start = call.ArgAt<StreamReadRequest>(0).FromSequence;
            if (++reads == 2)
            {
                return Task.FromException<StreamReadPage>(new EventStoreGatewayException(503, "Unavailable"));
            }

            if (reads == 1)
            {
                return Task.FromResult(batch with { Metadata = batch.Metadata with { LatestSequence = 2, IsTruncated = true } });
            }

            if (start == 0)
            {
                return Task.FromResult(batch);
            }

            StreamReadEvent[] next = regressed ? [] : [batch.Events[0] with
            {
                SequenceNumber = 2, MessageId = "next", CorrelationId = "other", CausationId = "other"
            }];
            return Task.FromResult(batch with
            {
                Events = next,
                Metadata = new StreamReadMetadata(1, null, regressed ? null : 2, regressed ? 1 : 2, next.Length, false, null)
            });
        });

        var logger = new RecordingOutcomeTestLogger();
        bool accepted = await Service(gateway, polling: Polling(2000, 500), logger: logger)
            .SubmitAsync(Context(), Command(), DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);

        accepted.ShouldBe(!regressed);
        logger.Messages.ShouldHaveSingleItem().ShouldContain(regressed ? "outcome=indeterminate-commit" : "outcome=committed");
        await gateway.Received(2).ReadWorkloadStreamAsync(
            Arg.Is<StreamReadRequest>(request => request.FromSequence == 1), Arg.Any<CancellationToken>());
    }

    /// <summary>Checks a matching batch and its boundary at and beyond both owner evidence limits.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, false, false)]
    [InlineData(TimeEntryApprovalState.Submitted, false, false)]
    [InlineData(TimeEntryApprovalState.Draft, true, false)]
    [InlineData(TimeEntryApprovalState.Submitted, true, false)]
    [InlineData(TimeEntryApprovalState.Draft, false, true)]
    [InlineData(TimeEntryApprovalState.Submitted, false, true)]
    [InlineData(TimeEntryApprovalState.Draft, true, true)]
    [InlineData(TimeEntryApprovalState.Submitted, true, true)]
    [InlineData(TimeEntryApprovalState.Draft, false, false, true)]
    [InlineData(TimeEntryApprovalState.Submitted, false, false, true)]
    [InlineData(TimeEntryApprovalState.Submitted, false, true, true)]
    [InlineData(TimeEntryApprovalState.Draft, true, false, true)]
    [InlineData(TimeEntryApprovalState.Submitted, true, false, true)]
    [InlineData(TimeEntryApprovalState.Submitted, true, true, true)]
    public async Task RecoveryChecksAllowanceBeforeAcceptingMatchingBatchAsync(
        TimeEntryApprovalState initialState, bool byteLimit, bool overLimit, bool historical = false)
    {
        IEventStoreGatewayClient gateway = GatewayWithRecoveryStatus(true, out string messageId, initialState);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        var logger = new RecordingOutcomeTestLogger();
        SubmitExternalTimeEntry command = historical ? CommentedCommand() : Command();
        StreamReadPage batch = RecoveryPage(command, messageId, initialState,
            storedComment: historical ? LegacyComment(command) : null);
        int excess = overLimit ? 1 : 0;
        int total = byteLimit ? batch.Events.Count + 2 : 5000 + excess;
        int prefix = total - batch.Events.Count - 1;
        int padding = byteLimit ? (16 * 1024 * 1024) + excess - batch.Events.Sum(e => e.Payload.Length) : 0;
        StreamReadEvent unrelated = batch.Events[0] with { CausationId = "other", CorrelationId = "other", Payload = [] };
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            StreamReadRequest request = call.ArgAt<StreamReadRequest>(0);
            int start = (int)request.FromSequence;
            int end = Math.Min(total, start + request.PageSize);
            StreamReadEvent[] events = [.. Enumerable.Range(start + 1, end - start).Select(sequence =>
                sequence > prefix && sequence < total
                    ? batch.Events[sequence - prefix - 1] with { SequenceNumber = sequence }
                    : unrelated with { SequenceNumber = sequence, MessageId = $"other-{sequence}",
                        Payload = sequence == 1 ? new byte[padding] : [] })];
            return Task.FromResult(batch with
            {
                Events = events, Metadata = new StreamReadMetadata(start, null, end, total, events.Length, end < total, null)
            });
        });

        bool accepted = await Service(gateway, policy, logger: logger).SubmitAsync(
            Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);

        accepted.ShouldBe(!overLimit);
        await gateway.Received(historical && overLimit ? 0 : 1)
            .SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        logger.Messages.ShouldHaveSingleItem().ShouldContain(overLimit ? "outcome=indeterminate-commit" : "outcome=committed");
    }

    /// <summary>Automatic publication recovery may complete before the original deadline.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft)]
    [InlineData(TimeEntryApprovalState.Submitted)]
    public async Task RecordingWaitsForAutomaticPublicationRetryAsync(TimeEntryApprovalState initialState)
    {
        IEventStoreGatewayClient gateway = GatewayWithRecoveryStatus(true, out string messageId, initialState);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        var logger = new RecordingOutcomeTestLogger();
        StreamReadPage batch = RecoveryPage(Command(), messageId, initialState);
        CommandStatusQueryResponse completed = Status(messageId) with { EventCount = batch.Events.Count, CommittedEventSequence = null };
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>()).Returns(
            Task.FromResult<CommandStatusQueryResponse?>(null),
            Task.FromResult<CommandStatusQueryResponse?>(completed with
            {
                Status = nameof(CommandStatus.PublishFailed), StatusCode = (int)CommandStatus.PublishFailed, Retryable = true
            }),
            Task.FromResult<CommandStatusQueryResponse?>(completed));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(new SubmitCommandResponse(messageId, MessageId: messageId)
            {
                ResultPayloadOmissionReason = ResultPayloadOmissionReason.InFlight
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(batch);

        (await Service(gateway, policy, polling: Polling(2000, 500), logger: logger).SubmitAsync(
            Context(), Command(), DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken)).ShouldBeTrue();

        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.Received(3).GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>());
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=committed");
    }

    /// <summary>Checks that recovery stops scanning the owner stream at the page, event or payload limit.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, 1, 0, 64)]
    [InlineData(TimeEntryApprovalState.Submitted, 1, 0, 64)]
    [InlineData(TimeEntryApprovalState.Draft, 100, 0, 50)]
    [InlineData(TimeEntryApprovalState.Submitted, 100, 0, 50)]
    [InlineData(TimeEntryApprovalState.Draft, 1, 8 * 1024 * 1024, 2)]
    [InlineData(TimeEntryApprovalState.Submitted, 1, 8 * 1024 * 1024, 2)]
    [InlineData(TimeEntryApprovalState.Draft, 1, 0, 64, true)]
    [InlineData(TimeEntryApprovalState.Submitted, 100, 0, 50, true)]
    [InlineData(TimeEntryApprovalState.Submitted, 1, 8 * 1024 * 1024, 2, true)]
    public async Task RecoveryRefusesReadsBeyondPageEventOrPayloadAllowanceAsync(
        TimeEntryApprovalState initialState, int eventsPerPage, int bytesPerEvent, int reads, bool beforeSubmit = false)
    {
        SubmitExternalTimeEntry command = beforeSubmit ? CommentedCommand() : Command();
        IEventStoreGatewayClient gateway = GatewayWithRecoveryStatus(restoredStatus: true, out string messageId, initialState);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        StreamReadEvent unrelated = RecoveryPage(command, messageId).Events[0] with
        {
            CorrelationId = "previous-command",
            CausationId = "previous-command",
            Payload = new byte[bytesPerEvent]
        };
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            long start = call.ArgAt<StreamReadRequest>(0).FromSequence;
            StreamReadEvent[] events = [.. Enumerable.Range(1, eventsPerPage).Select(offset => unrelated with
            {
                SequenceNumber = start + offset
            })];
            return Task.FromResult(new StreamReadPage("tenant-1", "timesheets", "entry-1", events,
                new StreamReadMetadata(start, null, start + events.Length, 10_001, events.Length, true, null)));
        });
        var logger = new RecordingOutcomeTestLogger();

        (await Service(gateway, policy, logger: logger, clock: new PollingTestTimeProvider()).SubmitAsync(
            Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken)).ShouldBeFalse();

        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
        await gateway.Received(reads).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        await gateway.Received(beforeSubmit ? 0 : 1)
            .SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("completed", true, 0)]
    [InlineData("missing", true, 1)]
    [InlineData("unavailable", false, 0)]
    public async Task RecordingRetriesTransientPreflightBeforeDecidingToSubmit(string scenario, bool accepted, int submits)
    {
        var clock = new PollingTestTimeProvider();
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId, preflight: false);
        int statusChecks = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
            .Returns(_ => ++statusChecks == 1 || scenario == "unavailable"
                ? Task.FromException<CommandStatusQueryResponse?>(new EventStoreGatewayException(503, "status unavailable"))
                : Task.FromResult<CommandStatusQueryResponse?>(scenario == "missing" && statusChecks == 2 ? null : Status(messageId)));
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(Page(Recorded(command), messageId));

        Task<bool> pending = Service(gateway, polling: Polling(100, 50), clock: clock).SubmitAsync(
            Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);
        await clock.WaitForPollAsync(TestContext.Current.CancellationToken);
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        clock.Advance(TimeSpan.FromMilliseconds(scenario == "unavailable" ? 100 : 10));

        (await pending.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBe(accepted);
        await gateway.Received(submits).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CompletedStatusWithWrongCorrelationCannotAuthorizeReadback()
    {
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId);
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
            .Returns(Status(messageId) with { CorrelationId = "other-correlation" });
        var logger = new RecordingOutcomeTestLogger();

        (await Service(gateway, logger: logger).SubmitAsync(Context(), Command(), DateTimeOffset.UnixEpoch,
            TestContext.Current.CancellationToken)).ShouldBeFalse();

        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TransportFailureIsOmittedFromStructuredRecordingDiagnostics()
    {
        const string sensitive = "private provider credential and command body";
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out _);
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<StreamReadPage>(new EventStoreGatewayException(404, sensitive,
                reasonCode: "unrelated", innerException: new HttpRequestException(sensitive))));
        var logger = new RecordingOutcomeTestLogger();
        using Activity activity = new Activity("recording-transport").Start();

        (await Service(gateway, logger: logger).SubmitAsync(Context(), Command(), DateTimeOffset.UnixEpoch,
            TestContext.Current.CancellationToken)).ShouldBeFalse();

        var entry = logger.Entries.ShouldHaveSingleItem();
        entry.Exception.ShouldBeNull();
        entry.EventId.Id.ShouldBe(1404);
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Fields.Select(field => field.Key).ShouldBe(["Outcome", "TraceId", "{OriginalFormat}"], ignoreOrder: true);
        entry.Fields.Single(field => field.Key == "Outcome").Value.ShouldBe("indeterminate-commit");
        entry.Fields.Single(field => field.Key == "TraceId").Value.ShouldBe(activity.TraceId.ToHexString());
        entry.Fields.ShouldAllBe(field => !field.Value!.ToString()!.Contains(sensitive, StringComparison.Ordinal));
        logger.Messages.ShouldHaveSingleItem().ShouldNotContain(sensitive);
        await gateway.Received(1).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("original", true)]
    [InlineData("same", true)]
    [InlineData("future", false)]
    [InlineData("default", false)]
    [InlineData("non-utc", false)]
    [InlineData("wrong-causation", false)]
    public async Task SubmittedReceiptWeighsItsOriginalUtcInstantAndIdentityAgainstTheRetry(string scenario, bool expected)
    {
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId, preflight: false, count: 2);
        DateTimeOffset requestedAt = DateTimeOffset.UnixEpoch.AddHours(1);
        DateTimeOffset storedAt = scenario switch
        {
            "original" => DateTimeOffset.UnixEpoch,
            "future" => requestedAt.AddMinutes(1),
            "default" => default,
            "non-utc" => requestedAt.ToOffset(TimeSpan.FromHours(1)),
            _ => requestedAt
        };
        StreamReadPage page = Page(Recorded(command), messageId, Submitted(command, storedAt));
        if (scenario == "wrong-causation")
        {
            page = page with { Events = [page.Events[0], page.Events[1] with { CausationId = "other-command" }] };
        }

        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(page);
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = TimeEntryApprovalState.Submitted };

        (await Service(gateway, policy).SubmitAsync(Context(), command, requestedAt, TestContext.Current.CancellationToken)).ShouldBe(expected);
    }

    [Fact]
    public async Task LoggingFailureDoesNotReplaceOutcome()
    {
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId);
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(Page(Recorded(Command()), messageId));
        var logger = new RecordingOutcomeTestLogger { ThrowOnWrite = true };
        TimeEntryRecordSubmissionService service = Service(gateway, logger: logger);

        (await service.SubmitAsync(Context(), Command(), DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken)).ShouldBeTrue();
        (await service.SubmitAsync(Context(), Command(), default, TestContext.Current.CancellationToken)).ShouldBeFalse();
    }

    /// <summary>Checks that a definitive gateway refusal ends observation with a single policy refusal.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft)]
    [InlineData(TimeEntryApprovalState.Submitted)]
    public async Task DefinitiveSubmitRefusalIsAPolicyRefusalWithoutPollingAsync(TimeEntryApprovalState initialState)
    {
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId, preflight: false);
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SubmitCommandResponse>(new EventStoreGatewayException(403, "Forbidden")));
        var logger = new RecordingOutcomeTestLogger();
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };

        (await Service(gateway, policy, logger: logger).SubmitAsync(Context(), Command(), DateTimeOffset.UnixEpoch,
            TestContext.Current.CancellationToken)).ShouldBeFalse();

        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.Received(1).GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=policy-refusal");
    }

    [Theory]
    [InlineData(TimeEntryApprovalState.Draft)]
    [InlineData(TimeEntryApprovalState.Submitted)]
    public async Task ExplicitPublishFailedOmissionWithholdsSuccessEvenWithMatchingOwnerBatch(TimeEntryApprovalState initialState)
    {
        const string privateNote = "confidential-publication-failure-comment";
        var clock = new PollingTestTimeProvider();
        var logger = new RecordingOutcomeTestLogger();
        SubmitExternalTimeEntry command = Command() with
        {
            Comment = new TimeEntryComment(privateNote, TimeEntryCommentPolicy.SensitiveDefault)
        };
        TimeEntryComment expectedComment = new TimeEntryCommentPublicationIssuer()
            .Issue(Context(), command.Comment, evaluateFinance: false).ShouldNotBeNull();
        IEventStoreGatewayClient gateway = GatewayWithRecoveryStatus(restoredStatus: false, out string messageId);
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(new SubmitCommandResponse(messageId, MessageId: messageId)
            {
                ResultPayloadOmissionReason = ResultPayloadOmissionReason.PublishFailed
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(RecoveryPage(command, messageId, initialState, DateTimeOffset.UnixEpoch, expectedComment));
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        using Activity activity = new Activity("recording-publish-failed-omission").Start();

        Task<bool> pending = Service(gateway, policy: policy, polling: Polling(5_000, 50), logger: logger, clock: clock)
            .SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);

        (await pending.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBeFalse();
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.Received(1).GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>());
        // Only the pre-submit proof read is allowed after an explicit publication failure.
        await gateway.Received(1).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());

        var entry = logger.Entries.ShouldHaveSingleItem();
        entry.Exception.ShouldBeNull();
        entry.EventId.Id.ShouldBe(1404);
        string message = logger.Messages.ShouldHaveSingleItem();
        message.ShouldContain($"outcome=indeterminate-commit trace={activity.TraceId.ToHexString()}");
        message.ShouldNotContain("outcome=committed");
        message.ShouldNotContain("outcome=already-recorded");
        message.ShouldNotContain("outcome=policy-refusal");
        foreach (string sensitive in new[]
        {
            "tenant-1", "contributor-1", "entry-1", "project-1", "supplier", "request-1",
            messageId, privateNote, nameof(ResultPayloadOmissionReason.PublishFailed), "token", "bearer", "secret"
        })
        {
            message.ShouldNotContain(sensitive, Case.Insensitive);
        }
    }

    /// <summary>Checks that an acknowledgement and a matching owner batch cannot establish publication without completion.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, null)]
    [InlineData(TimeEntryApprovalState.Draft, ResultPayloadOmissionReason.InFlight)]
    [InlineData(TimeEntryApprovalState.Submitted, null)]
    [InlineData(TimeEntryApprovalState.Submitted, ResultPayloadOmissionReason.InFlight)]
    public async Task InFlightAndOmittedReasonCannotProvePublicationEvenWithMatchingOwnerBatchAsync(
        TimeEntryApprovalState initialState, ResultPayloadOmissionReason? omissionReason)
    {
        var clock = new PollingTestTimeProvider();
        var logger = new RecordingOutcomeTestLogger();
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithRecoveryStatus(restoredStatus: false, out string messageId);
        int statusChecks = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                statusChecks++;
                return Task.FromResult<CommandStatusQueryResponse?>(null);
            });
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(new SubmitCommandResponse(messageId, MessageId: messageId)
            {
                ResultPayloadOmissionReason = omissionReason
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(RecoveryPage(command, messageId, initialState, DateTimeOffset.UnixEpoch));
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };

        Task<bool> pending = Service(gateway, policy: policy, polling: Polling(100, 50), logger: logger, clock: clock)
            .SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);

        clock.Advance(TimeSpan.FromMilliseconds(100));
        (await pending.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBeFalse();
        statusChecks.ShouldBeGreaterThanOrEqualTo(2);
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
    }

    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, "missing-stream")]
    [InlineData(TimeEntryApprovalState.Submitted, "missing-stream")]
    [InlineData(TimeEntryApprovalState.Draft, "wrong-actor")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-actor")]
    [InlineData(TimeEntryApprovalState.Draft, "wrong-payload")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-payload")]
    [InlineData(TimeEntryApprovalState.Draft, "wrong-sequence")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-sequence")]
    [InlineData(TimeEntryApprovalState.Draft, "wrong-lineage")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-lineage")]
    [InlineData(TimeEntryApprovalState.Submitted, "reversed")]
    public async Task InFlightWithoutOwnerProofWithholdsSuccess(TimeEntryApprovalState initialState, string scenario)
    {
        var clock = new PollingTestTimeProvider();
        var logger = new RecordingOutcomeTestLogger();
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithRecoveryStatus(restoredStatus: true, out string messageId, initialState);
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(new SubmitCommandResponse(messageId, MessageId: messageId)
            {
                ResultPayloadOmissionReason = ResultPayloadOmissionReason.InFlight
            });
        StreamReadPage page = RecoveryPage(command, messageId, initialState, DateTimeOffset.UnixEpoch);
        if (scenario == "missing-stream")
        {
            gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
                .Returns(_ => Task.FromException<StreamReadPage>(new EventStoreGatewayException(
                    404, "Not Found", reasonCode: StreamReplayReasonCodes.MissingStream)));
        }
        else
        {
            page = scenario switch
            {
                "reversed" => page with
                {
                    Events = [page.Events[1] with { SequenceNumber = 1 }, page.Events[0] with { SequenceNumber = 2 }]
                },
                "wrong-lineage" => page with
                {
                    Events = [.. page.Events.Select(item => item with { CausationId = "other-command" })]
                },
                "wrong-actor" => page with { Events = [.. page.Events.Select(item => item with { UserId = "another-actor" })] },
                "wrong-payload" => RecoveryPage(command with { DurationMinutes = 99 }, messageId, initialState, DateTimeOffset.UnixEpoch),
                _ => page with
                {
                    Events = [.. page.Events.Select(item => item with { SequenceNumber = item.SequenceNumber + 1 })],
                    Metadata = page.Metadata with
                    {
                        LastSequenceReturned = page.Metadata.LastSequenceReturned + 1,
                        LatestSequence = page.Metadata.LatestSequence + 1
                    }
                }
            };
            gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>()).Returns(page);
        }

        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        MagicLinkSubmissionPollingOptions polling = scenario == "missing-stream" ? Polling(30, 15) : Polling(5_000, 50);
        CancellationToken caller = TestContext.Current.CancellationToken;
        Task<bool> pending = Service(gateway, policy: policy, polling: polling, logger: logger, clock: clock)
            .SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch, caller);

        if (scenario == "missing-stream")
        {
            await clock.WaitForPollAsync(caller);
            clock.Advance(TimeSpan.FromMilliseconds(30));
        }

        (await pending.WaitAsync(TimeSpan.FromSeconds(2), caller)).ShouldBeFalse();
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        if (scenario == "missing-stream")
        {
            await gateway.Received().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        }
        else
        {
            await gateway.Received(1).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        }

        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
    }

    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, false)]
    [InlineData(TimeEntryApprovalState.Submitted, false)]
    [InlineData(TimeEntryApprovalState.Draft, true)]
    [InlineData(TimeEntryApprovalState.Submitted, true)]
    public async Task InFlightRetriesWithoutResubmitUntilCompletedStatus(
        TimeEntryApprovalState initialState, bool restoredWithoutSequence)
    {
        var clock = new PollingTestTimeProvider();
        var logger = new RecordingOutcomeTestLogger();
        SubmitExternalTimeEntry command = Command();
        int count = initialState == TimeEntryApprovalState.Submitted ? 2 : 1;
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId, preflight: false, count: count);
        int statusChecks = 0;
        CommandStatusQueryResponse completed = Status(messageId) with
        {
            EventCount = count,
            CommittedEventSequence = restoredWithoutSequence ? null : count
        };
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<CommandStatusQueryResponse?>(++statusChecks <= 3 ? null : completed));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(new SubmitCommandResponse(messageId, MessageId: messageId)
            {
                ResultPayloadOmissionReason = ResultPayloadOmissionReason.InFlight
            });
        StreamReadPage committed = RecoveryPage(command, messageId, initialState, DateTimeOffset.UnixEpoch);
        int reads = 0;
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => ++reads == 1
                ? Task.FromException<StreamReadPage>(new EventStoreGatewayException(
                    404, "Not Found", reasonCode: StreamReplayReasonCodes.MissingStream))
                : Task.FromResult(committed));
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        CancellationToken caller = TestContext.Current.CancellationToken;

        Task<bool> pending = Service(gateway, policy: policy, polling: Polling(100, 25), logger: logger, clock: clock)
            .SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch, caller);

        await clock.WaitForPollAsync(caller);
        reads.ShouldBe(0);
        clock.Advance(TimeSpan.FromMilliseconds(10));
        await clock.WaitForPollAsync(caller);
        statusChecks.ShouldBe(3);
        pending.IsCompleted.ShouldBeFalse();
        reads.ShouldBe(0);
        clock.Advance(TimeSpan.FromMilliseconds(10));
        await clock.WaitForPollAsync(caller);
        statusChecks.ShouldBe(4);
        reads.ShouldBe(1);
        clock.Advance(TimeSpan.FromMilliseconds(10));

        (await pending.WaitAsync(TimeSpan.FromSeconds(2), caller)).ShouldBeTrue();
        reads.ShouldBe(2);
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=committed");
    }

    [Theory]
    [InlineData(TimeEntryApprovalState.Draft)]
    [InlineData(TimeEntryApprovalState.Submitted)]
    public async Task PreflightCompletedSkipsSubmitForDraftAndSubmitted(TimeEntryApprovalState initialState)
    {
        var logger = new RecordingOutcomeTestLogger();
        SubmitExternalTimeEntry command = Command();
        int count = initialState == TimeEntryApprovalState.Submitted ? 2 : 1;
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId, preflight: true, count: count);
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(RecoveryPage(command, messageId, initialState, DateTimeOffset.UnixEpoch));
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };

        bool accepted = await Service(gateway, policy: policy, logger: logger)
            .SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);

        accepted.ShouldBeTrue();
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.Received(1).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=already-recorded");
    }

    /// <summary>Checks that terminal failures and mismatched acknowledgements stop polling before readback.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, "publish-failed", 2)]
    [InlineData(TimeEntryApprovalState.Submitted, "publish-failed", 2)]
    [InlineData(TimeEntryApprovalState.Draft, "late-publish-failed", 3)]
    [InlineData(TimeEntryApprovalState.Submitted, "late-publish-failed", 3)]
    [InlineData(TimeEntryApprovalState.Draft, "foreign-message-id", 1)]
    [InlineData(TimeEntryApprovalState.Submitted, "foreign-message-id", 1)]
    [InlineData(TimeEntryApprovalState.Draft, "foreign-correlation-id", 1)]
    [InlineData(TimeEntryApprovalState.Submitted, "foreign-correlation-id", 1)]
    [InlineData(TimeEntryApprovalState.Draft, "timed-out", 3)]
    [InlineData(TimeEntryApprovalState.Submitted, "timed-out", 3)]
    public async Task InFlightHonorsTerminalFailureAndRejectsForeignAckIdsAsync(
        TimeEntryApprovalState initialState, string scenario, int expectedStatusChecks)
    {
        var clock = new PollingTestTimeProvider();
        var logger = new RecordingOutcomeTestLogger();
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithRecoveryStatus(restoredStatus: false, out string messageId);
        CommandStatus terminal = scenario == "timed-out" ? CommandStatus.TimedOut : CommandStatus.PublishFailed;
        CommandStatusQueryResponse failure = Status(messageId) with
        {
            Status = terminal.ToString(),
            StatusCode = (int)terminal,
            EventCount = null,
            CommittedEventSequence = null
        };
        int statusChecks = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                statusChecks++;
                return scenario switch
                {
                    "publish-failed" when statusChecks >= 2 => Task.FromResult<CommandStatusQueryResponse?>(failure),
                    "late-publish-failed" or "timed-out" when statusChecks >= 3 => Task.FromResult<CommandStatusQueryResponse?>(failure),
                    _ => Task.FromResult<CommandStatusQueryResponse?>(null)
                };
            });
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(new SubmitCommandResponse(
                scenario == "foreign-correlation-id" ? "foreign-correlation" : messageId,
                MessageId: scenario == "foreign-message-id" ? "foreign-message" : messageId)
            {
                ResultPayloadOmissionReason = ResultPayloadOmissionReason.InFlight
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(RecoveryPage(command, messageId, initialState, DateTimeOffset.UnixEpoch));
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };

        Task<bool> pending = Service(gateway, policy: policy, polling: Polling(5_000, 50), logger: logger, clock: clock)
            .SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);

        if (expectedStatusChecks == 3)
        {
            await clock.WaitForPollAsync(TestContext.Current.CancellationToken);
            clock.Advance(TimeSpan.FromMilliseconds(10));
        }

        (await pending.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBeFalse();
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        statusChecks.ShouldBe(expectedStatusChecks);
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
    }

    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, false)]
    [InlineData(TimeEntryApprovalState.Submitted, false)]
    [InlineData(TimeEntryApprovalState.Draft, true)]
    [InlineData(TimeEntryApprovalState.Submitted, true)]
    public async Task UnknownOmissionReasonDisablesRecoveryAndRequiresCompletedStatus(
        TimeEntryApprovalState initialState, bool transitionsToCompleted)
    {
        var clock = new PollingTestTimeProvider();
        var logger = new RecordingOutcomeTestLogger();
        SubmitExternalTimeEntry command = Command();
        int count = initialState == TimeEntryApprovalState.Submitted ? 2 : 1;
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId, preflight: false, count: count);
        int statusChecks = 0;
        CommandStatusQueryResponse completed = Status(messageId) with { EventCount = count, CommittedEventSequence = count };
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                statusChecks++;
                return Task.FromResult<CommandStatusQueryResponse?>(
                    transitionsToCompleted && statusChecks >= 3 ? completed : null);
            });
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(new SubmitCommandResponse(messageId, MessageId: messageId)
            {
                ResultPayloadOmissionReason = (ResultPayloadOmissionReason)99
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(RecoveryPage(command, messageId, initialState, DateTimeOffset.UnixEpoch));
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        CancellationToken caller = TestContext.Current.CancellationToken;

        Task<bool> pending = Service(gateway, policy: policy, polling: Polling(30, 15), logger: logger, clock: clock)
            .SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch, caller);

        await clock.WaitForPollAsync(caller);
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        clock.Advance(TimeSpan.FromMilliseconds(transitionsToCompleted ? 10 : 30));

        (await pending.WaitAsync(TimeSpan.FromSeconds(2), caller)).ShouldBe(transitionsToCompleted);
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        if (transitionsToCompleted)
        {
            await gateway.Received(1).ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
            logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=committed");
        }
        else
        {
            await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
            logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
        }
    }

    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, "wrong-correlation")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-correlation")]
    [InlineData(TimeEntryApprovalState.Draft, "wrong-event-count")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-event-count")]
    [InlineData(TimeEntryApprovalState.Draft, "wrong-aggregate-id")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-aggregate-id")]
    [InlineData(TimeEntryApprovalState.Draft, "wrong-message")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-message")]
    [InlineData(TimeEntryApprovalState.Draft, "wrong-tenant")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-tenant")]
    [InlineData(TimeEntryApprovalState.Draft, "wrong-domain")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-domain")]
    [InlineData(TimeEntryApprovalState.Draft, "wrong-code")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-code")]
    [InlineData(TimeEntryApprovalState.Draft, "wrong-sequence")]
    [InlineData(TimeEntryApprovalState.Submitted, "wrong-sequence")]
    [InlineData(TimeEntryApprovalState.Draft, "rejection")]
    [InlineData(TimeEntryApprovalState.Submitted, "rejection")]
    [InlineData(TimeEntryApprovalState.Draft, "failure")]
    [InlineData(TimeEntryApprovalState.Submitted, "failure")]
    [InlineData(TimeEntryApprovalState.Draft, "retryable")]
    [InlineData(TimeEntryApprovalState.Submitted, "retryable")]
    [InlineData(TimeEntryApprovalState.Draft, "foreign-repair")]
    [InlineData(TimeEntryApprovalState.Submitted, "foreign-repair")]
    public async Task InFlightTransitionToMismatchedCompletedReceiptWithholdsSuccess(
        TimeEntryApprovalState initialState, string scenario)
    {
        var clock = new PollingTestTimeProvider();
        var logger = new RecordingOutcomeTestLogger();
        SubmitExternalTimeEntry command = Command();
        int count = initialState == TimeEntryApprovalState.Submitted ? 2 : 1;
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out string messageId, preflight: false, count: count);
        CommandStatusQueryResponse baseCompleted = Status(messageId) with { EventCount = count, CommittedEventSequence = count };
        CommandStatusQueryResponse mismatched = scenario switch
        {
            "wrong-message" => baseCompleted with { MessageId = "other-command" },
            "foreign-repair" => baseCompleted with { TenantId = "other-tenant", CommittedEventSequence = null },
            "wrong-tenant" => baseCompleted with { TenantId = "other-tenant" },
            "wrong-domain" => baseCompleted with { Domain = "other-domain" },
            "wrong-code" => baseCompleted with { StatusCode = (int)CommandStatus.Received },
            "wrong-sequence" => baseCompleted with { CommittedEventSequence = count - 1 },
            "rejection" => baseCompleted with { RejectionEventType = "rejected" },
            "failure" => baseCompleted with { FailureReason = "failed" },
            "retryable" => baseCompleted with { Retryable = true },
            "wrong-correlation" => baseCompleted with { CorrelationId = "other-correlation" },
            "wrong-event-count" => baseCompleted with { EventCount = count + 1, CommittedEventSequence = count + 1 },
            _ => baseCompleted with { AggregateId = "other-entry" }
        };
        int statusChecks = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<CommandStatusQueryResponse?>(++statusChecks <= 2 ? null : mismatched));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(new SubmitCommandResponse(messageId, MessageId: messageId)
            {
                ResultPayloadOmissionReason = ResultPayloadOmissionReason.InFlight
            });
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(RecoveryPage(command, messageId, initialState));
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        CancellationToken caller = TestContext.Current.CancellationToken;

        Task<bool> pending = Service(gateway, policy: policy, polling: Polling(100, 25), logger: logger, clock: clock)
            .SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch, caller);

        await clock.WaitForPollAsync(caller);
        clock.Advance(TimeSpan.FromMilliseconds(10));

        (await pending.WaitAsync(TimeSpan.FromSeconds(2), caller)).ShouldBeFalse();
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>());
        logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
    }

    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, false)]
    [InlineData(TimeEntryApprovalState.Submitted, false)]
    [InlineData(TimeEntryApprovalState.Draft, true)]
    [InlineData(TimeEntryApprovalState.Submitted, true)]
    public async Task InFlightStallHonorsSingleDeadlineAndCallerCancellationPropagatesWithoutLogging(
        TimeEntryApprovalState initialState, bool cancelCaller)
    {
        var clock = new PollingTestTimeProvider();
        var logger = new RecordingOutcomeTestLogger();
        SubmitExternalTimeEntry command = Command();
        IEventStoreGatewayClient gateway = GatewayWithRecoveryStatus(restoredStatus: true, out string messageId, initialState);
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(new SubmitCommandResponse(messageId, MessageId: messageId)
            {
                ResultPayloadOmissionReason = ResultPayloadOmissionReason.InFlight
            });
        var stalledRead = new TaskCompletionSource<StreamReadPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstReadStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondReadStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var readTokens = new ConcurrentQueue<CancellationToken>();
        int readCount = 0;
        gateway.ReadWorkloadStreamAsync(Arg.Any<StreamReadRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                CancellationToken token = call.ArgAt<CancellationToken>(1);
                readTokens.Enqueue(token);
                if (Interlocked.Increment(ref readCount) == 1)
                {
                    firstReadStarted.TrySetResult(token);
                }
                else
                {
                    secondReadStarted.TrySetResult(token);
                }

                return stalledRead.Task;
            });
        var policy = new ExternalContributionPolicyOptions { InitialApprovalState = initialState };
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        Task<bool> pending = Service(gateway, policy: policy, polling: Polling(65, 40), logger: logger, clock: clock)
            .SubmitAsync(Context(), command, DateTimeOffset.UnixEpoch, caller.Token);

        CancellationToken firstToken = await firstReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        if (cancelCaller)
        {
            caller.Cancel();
            await Should.ThrowAsync<OperationCanceledException>(() =>
                pending.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
            firstToken.IsCancellationRequested.ShouldBeTrue();
            logger.Messages.ShouldBeEmpty();
        }
        else
        {
            clock.Advance(TimeSpan.FromMilliseconds(39));
            firstToken.IsCancellationRequested.ShouldBeFalse();
            pending.IsCompleted.ShouldBeFalse();
            clock.Advance(TimeSpan.FromMilliseconds(1));
            firstToken.IsCancellationRequested.ShouldBeTrue();
            await clock.WaitForPollAsync(TestContext.Current.CancellationToken);
            clock.Advance(TimeSpan.FromMilliseconds(10));

            CancellationToken secondToken = await secondReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            clock.Advance(TimeSpan.FromMilliseconds(14));
            secondToken.IsCancellationRequested.ShouldBeFalse();
            pending.IsCompleted.ShouldBeFalse();
            clock.Advance(TimeSpan.FromMilliseconds(1));
            secondToken.IsCancellationRequested.ShouldBeTrue();

            (await pending.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)).ShouldBeFalse();
            readTokens.Count.ShouldBe(2);
            readTokens.ShouldAllBe(token => token.IsCancellationRequested);
            logger.Messages.ShouldHaveSingleItem().ShouldContain("outcome=indeterminate-commit");
        }

        stalledRead.TrySetResult(RecoveryPage(command, messageId, initialState, DateTimeOffset.UnixEpoch));
        await gateway.Received(1).SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
    }

    private static IEventStoreGatewayClient GatewayWithCompletedStatus(out string identity, bool preflight = true, int count = 1)
    {
        SubmitExternalTimeEntry command = Command();
        string messageId = MagicLinkDurableSubmissionService.CreateMessageId(JsonSerializer.Serialize(new[]
        {
            "record", "tenant-1", "contributor-1", command.TimeEntryId.Value, command.Source.SourceSystem, command.Source.ExternalRequestId
        }));
        identity = messageId;
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        CommandStatusQueryResponse status = Status(messageId) with { EventCount = count, CommittedEventSequence = count };
        int queries = 0;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<CommandStatusQueryResponse?>(!preflight && ++queries == 1 ? null : status));
        gateway.SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(new SubmitCommandResponse(messageId, MessageId: messageId));
        return gateway;
    }

    private static IEventStoreGatewayClient GatewayWithRecoveryStatus(
        bool restoredStatus, out string messageId, TimeEntryApprovalState initialState = TimeEntryApprovalState.Draft)
    {
        IEventStoreGatewayClient gateway = GatewayWithCompletedStatus(out messageId, preflight: false);
        CommandStatusQueryResponse? restored = restoredStatus ? Status(messageId) with
        {
            EventCount = initialState == TimeEntryApprovalState.Submitted ? 2 : 1,
            CommittedEventSequence = null
        } : null;
        gateway.GetWorkloadCommandStatusAsync("tenant-1", messageId, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<CommandStatusQueryResponse?>(null), Task.FromResult(restored));
        return gateway;
    }

    private static StreamReadPage RecoveryPage(
        SubmitExternalTimeEntry command, string messageId,
        TimeEntryApprovalState initialState = TimeEntryApprovalState.Draft,
        DateTimeOffset? submittedAtUtc = null,
        TimeEntryComment? storedComment = null)
    {
        TimeEntryRecorded recorded = Recorded(command) with { Comment = storedComment };
        TimeEntrySubmitted? submitted = initialState == TimeEntryApprovalState.Submitted
            ? Submitted(command, submittedAtUtc ?? DateTimeOffset.UnixEpoch)
            : null;
        StreamReadPage page = Page(recorded, messageId, submitted);
        return page with { Events = [.. page.Events.Select(item => item with { UserId = Context().Actor!.PartyId })] };
    }

    private static MagicLinkSubmissionPollingOptions Polling(int timeoutMs, int readbackMs)
        => new()
        {
            Timeout = TimeSpan.FromMilliseconds(timeoutMs),
            ReadbackTimeout = TimeSpan.FromMilliseconds(readbackMs),
            PollInterval = TimeSpan.FromMilliseconds(10)
        };

    private static TimeEntryRecordSubmissionService Service(
        IEventStoreGatewayClient gateway, ExternalContributionPolicyOptions? policy = null,
        MagicLinkSubmissionPollingOptions? polling = null, ILogger<TimeEntryRecordSubmissionService>? logger = null,
        TimeProvider? clock = null, ITimesheetsAccessGuard? guard = null, TimeEntryCommentPublicationIssuer? issuer = null)
    {
        if (guard is null)
        {
            guard = Substitute.For<ITimesheetsAccessGuard>();
            guard.AuthorizeAsync(Arg.Any<TimesheetsAuthorizationRequest>(), Arg.Any<CancellationToken>())
                .Returns(TimesheetsAuthorizationDecision.Allowed());
        }

        return new(gateway, new MagicLinkDurableSubmissionService(
            gateway, Options.Create(new MagicLinkSubmissionPollingOptions())),
            policy ?? ExternalContributionPolicyOptions.Default, issuer,
            pollingOptions: polling is null ? null : Options.Create(polling), logger: logger, clock: clock)
        {
            AccessGuard = guard
        };
    }

    private static TimesheetsRequestContext Context()
        => new(new TenantReference("tenant-1"), new PartyReference("contributor-1"), "correlation-1");

    private static SubmitExternalTimeEntry Command()
        => new(new TimeEntryId("entry-1"),
            TimeEntryTargetReference.ForProject(new ProjectReference("project-1")),
            new PartyReference("contributor-1"), new ActivityTypeId("activity-1"),
            new DateOnly(2026, 10, 10), 60, BillableState.Billable,
            new ExternalContributionSource("supplier", "request-1"));

    private static SubmitExternalTimeEntry CommentedCommand() => Command() with
    {
        Comment = new TimeEntryComment("private note", TimeEntryCommentPolicy.SensitiveDefault)
    };

    private static TimeEntryComment LegacyComment(SubmitExternalTimeEntry command)
    {
        TimeEntryComment issued = new TimeEntryCommentPublicationIssuer().Issue(Context(), command.Comment).ShouldNotBeNull();
        return new TimeEntryComment(issued.Text, issued.Policy with { ServerPublicationVersion = 2, ServerExportInclusion = null });
    }

    private static TimeEntryRecorded Recorded(SubmitExternalTimeEntry command)
        => new(command.TimeEntryId, command.Target, command.Contributor, command.ActivityTypeId,
            ActivityTypeScope.Tenant, command.ServiceDate, command.DurationMinutes,
            command.BillableState, TimeEntryApprovalState.Draft, ContributorCategory.ExternalContributor, null)
        {
            ExternalSource = command.Source
        };

    private static CommandStatusQueryResponse Status(string messageId)
        => new(messageId, nameof(CommandStatus.Completed), (int)CommandStatus.Completed, null, messageId)
        {
            EventCount = 1,
            CommittedEventSequence = 1,
            TenantId = "tenant-1",
            Domain = "timesheets",
            AggregateId = "entry-1"
        };

    private static TimeEntrySubmitted Submitted(SubmitExternalTimeEntry command, DateTimeOffset submittedAtUtc)
        => new(command.TimeEntryId, Context().Actor!, Context().Tenant!, submittedAtUtc,
            new TimeEntrySubmissionId(command.Source.ExternalRequestId),
            TimeEntrySubmissionScope.SelectedEntries, TimeEntryApprovalState.Submitted);

    private static StreamReadPage Page(
        TimeEntryRecorded recorded, string messageId, TimeEntrySubmitted? submitted = null,
        string? recordedCorrelation = null, string? submittedCorrelation = null,
        string? recordedMessageId = null, string? submittedMessageId = null)
    {
        StoredTimeEntryRecorded stored = new(recorded);
        List<StreamReadEvent> events =
        [
            new(1, typeof(StoredTimeEntryRecorded).FullName!,
                JsonSerializer.SerializeToUtf8Bytes(stored, _jsonOptions), "json", 1,
                recordedMessageId ?? "event-message-1", recordedCorrelation ?? messageId, messageId, DateTimeOffset.UtcNow, "actor-1")
        ];
        if (submitted is not null)
        {
            events.Add(new StreamReadEvent(2, typeof(StoredTimeEntrySubmitted).FullName!,
                JsonSerializer.SerializeToUtf8Bytes(new StoredTimeEntrySubmitted(submitted), _jsonOptions), "json", 1,
                submittedMessageId ?? "event-message-2", submittedCorrelation ?? messageId, messageId, DateTimeOffset.UtcNow, "actor-1"));
        }
        return new StreamReadPage("tenant-1", "timesheets", "entry-1",
            events, new StreamReadMetadata(0, null, events.Count, events.Count, events.Count, false, null));
    }
}
