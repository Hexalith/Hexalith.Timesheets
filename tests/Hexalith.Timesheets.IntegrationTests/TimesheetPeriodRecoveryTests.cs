using System.Security.Cryptography;
using System.Text.Json;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Server.Events;
using Hexalith.Timesheets.Contracts.Commands.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Events.Rejections;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.ReadModels.TimeEntries;
using Hexalith.Timesheets.ReadModels.TimesheetPeriods;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.TimesheetPeriods;
using Hexalith.Timesheets.Server.MagicLinks;

using NSubstitute;
using Shouldly;

using static Hexalith.Timesheets.IntegrationTests.TimesheetPeriodRecoveryFixture;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>Qualifies durable whole-period recovery against EventStore actor streams.</summary>
public sealed class TimesheetPeriodRecoveryTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task InvalidSubmissionReturnsFieldGuidanceAndNeverAdmits()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId valid = new("valid");
        TimeEntryId outsidePeriod = new("wrong-period");
        await fixture.SeedEntryAsync(valid);
        await fixture.SeedEntryAsync(outsidePeriod, invalid: true);

        var result = await fixture.Commands.SubmitAsync(Context(), Submission(valid, outsidePeriod), Token);

        result.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
        result.ValidTimeEntryIds.ShouldBe([valid]);
        result.BlockingGuidance.ShouldContain(item => item.TimeEntryId == outsidePeriod && item.Field == "serviceDate");
        fixture.Gateway.Submitted.ShouldBeNull();
        (await fixture.EventsAsync(valid.Value)).ShouldHaveSingleItem();
        (await fixture.EventsAsync(outsidePeriod.Value)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task SubmissionWithMissingMemberIdReturnsFieldGuidanceAndKeepsValidIds()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId valid = new("valid");
        await fixture.SeedEntryAsync(valid);

        var result = await fixture.Commands.SubmitAsync(Context(), Submission(valid, null!), Token);

        result.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
        result.ValidTimeEntryIds.ShouldBe([valid]);
        result.PeriodResult!.Events.ShouldHaveSingleItem().ShouldBeOfType<TimesheetsRejection>()
            .FieldErrors.ShouldContain(item => item.Field == "timeEntryIds" && item.Code == "required");
        fixture.Gateway.Submitted.ShouldBeNull();
        (await fixture.EventsAsync(valid.Value)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task SubmissionDoesNotDistinguishAnInaccessibleOwnerFromAMissingOwner()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("protected");
        fixture.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request => request.Project != null),
            Arg.Any<CancellationToken>()).Returns(TimesheetsAuthorizationDecision.Denied("private project"));

        var missing = await fixture.Commands.SubmitAsync(Context(), Submission(entry), Token);
        await fixture.SeedEntryAsync(entry);
        var inaccessible = await fixture.Commands.SubmitAsync(Context(), Submission(entry), Token);

        inaccessible.RecoveryStatus.ShouldBe(missing.RecoveryStatus);
        inaccessible.ValidTimeEntryIds.ShouldBeEmpty();
        inaccessible.BlockingGuidance.ShouldBe(missing.BlockingGuidance);
        inaccessible.PeriodResult!.Events.ShouldHaveSingleItem().ShouldBeOfType<TimesheetsRejection>()
            .FieldErrors.ShouldBe(missing.PeriodResult!.Events.ShouldHaveSingleItem().ShouldBeOfType<TimesheetsRejection>().FieldErrors);
        fixture.Gateway.Submitted.ShouldBeNull();
        (await fixture.EventsAsync(entry.Value)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task SubmissionResumesAfterAdmissionAndBetweenOwnersWithoutTransportStatus()
    {
        TimeEntryId first = new("draft-a");
        TimeEntryId second = new("draft-b");
        TimeEntryId preSubmitted = new("pre-submitted");
        var submit = Submission(second, preSubmitted, first) with
        {
            Period = new(TimesheetPeriodKind.Weekly, new DateOnly(2026, 6, 20))
        };
        string periodOwner;
        EventEnvelope admission;
        EventEnvelope[] alreadySubmitted;
        using var initial = new TimesheetPeriodRecoveryFixture();
        await initial.SeedEntryAsync(first);
        await initial.SeedEntryAsync(second);
        await initial.SeedEntryAsync(preSubmitted, preSubmitted: true);
        alreadySubmitted = await initial.EventsAsync(preSubmitted.Value);
        initial.Gateway.InterruptBeforeDispatch = request => request.CommandType == typeof(CommitTimesheetPeriodEffect).FullName;

        var interrupted = await initial.Commands.SubmitAsync(Context(), submit, Token);
        interrupted.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        interrupted.PeriodResult.ShouldBeNull();
        interrupted.EntryResults.ShouldBeEmpty();
        periodOwner = initial.Gateway.Submitted!.AggregateId;
        admission = (await initial.EventsAsync(periodOwner)).ShouldHaveSingleItem();
        admission.EventTypeName.ShouldEndWith(".TimesheetPeriodOperationAdmitted");
        using (var document = JsonDocument.Parse(admission.Payload))
        {
            var intent = document.RootElement.GetProperty("Intent").Deserialize<AdmitTimesheetPeriodOperation>(JsonSerializerOptions.Web)!;
            intent.Actor.ShouldBe(Contributor);
            intent.Contributor.ShouldBe(Contributor);
            intent.Tenant.ShouldBe(Tenant);
            intent.Submission!.TimeEntryIds.ShouldBe([first, second, preSubmitted]);
            var expected = document.RootElement.GetProperty("PeriodDecision").Deserialize<StoredTimesheetPeriodDecision>(JsonSerializerOptions.Web)!;
            expected.Submitted!.SubmittedAtUtc.ShouldBe(Start);
            var effects = document.RootElement.GetProperty("Entries").EnumerateArray().ToArray();
            effects[0].GetProperty("Submit").Deserialize<TimeEntrySubmitted>(JsonSerializerOptions.Web)!.SubmittedAtUtc.ShouldBe(Start);
            effects[0].GetProperty("ExpectedSequence").GetInt64().ShouldBe(1);
            effects[2].GetProperty("PreSubmitted").GetProperty("MessageId").GetString().ShouldBe(alreadySubmitted[^1].MessageId);
            effects[2].GetProperty("ExpectedSequence").GetInt64().ShouldBe(2);
        }

        var pending = (await initial.Reader.ReadAsync(Context(), submit.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        pending.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        pending.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Unknown);
        pending.EntrySummaries.Single(item => item.TimeEntryId == first).ApprovalState.ShouldBe(TimeEntryApprovalState.Draft);
        var premature = await initial.Commands.ApproveAsync(Context(Approver), new(submit.TimesheetPeriodId, new("review")), Token);
        premature.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        (await initial.EventsAsync(periodOwner)).ShouldHaveSingleItem();

        using var midway = new TimesheetPeriodRecoveryFixture(initial.Storage, Start.AddHours(1), hideStatuses: true);
        midway.Gateway.InterruptBeforeDispatch = request => request.AggregateId == second.Value;
        var partial = await midway.Commands.SubmitAsync(Context(), submit with { TimeEntryIds = [first, second, preSubmitted] }, Token);
        partial.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        partial.EntryResults.Select(item => item.TimeEntryId).ShouldBe([first]);
        var firstWrite = (await midway.EventsAsync(first.Value))[^1];
        var groupedWrite = (await midway.EventsAsync(periodOwner))[^1];

        using var resumed = new TimesheetPeriodRecoveryFixture(initial.Storage, Start.AddDays(1),
            periodPolicy: new("UTC", DayOfWeek.Sunday));
        EventEnvelope[] missingBeforeNoOp = await resumed.EventsAsync(second.Value);

        // Submit the already-written grouped step again to the EventStore actor using a fresh transport ID.
        string attemptId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var groupedRetry = new CommitTimesheetPeriodEffect(Tenant, Contributor, Contributor, submit.TimesheetPeriodId,
            null, null, admission.SequenceNumber);
        await resumed.Gateway.Client.SubmitWorkloadCommandAsync(new(attemptId, Tenant.TenantId, "timesheets", periodOwner,
            typeof(CommitTimesheetPeriodEffect).FullName!, JsonSerializer.SerializeToElement(groupedRetry, JsonSerializerOptions.Web),
            groupedWrite.CorrelationId), Token);
        var noOp = (await resumed.Gateway.Client.GetWorkloadCommandStatusAsync(Tenant.TenantId, attemptId, Token)).ShouldNotBeNull();
        noOp.Status.ShouldBe(nameof(CommandStatus.Completed));
        noOp.EventCount.ShouldBe(0);
        EventEnvelope[] afterNoOp = await resumed.EventsAsync(periodOwner);
        afterNoOp.Length.ShouldBe(2);
        SameEvent(afterNoOp[0], admission);
        SameEvent(afterNoOp[1], groupedWrite);
        SameEvent((await resumed.EventsAsync(first.Value))[^1], firstWrite);
        SameEvent((await resumed.EventsAsync(second.Value)).ShouldHaveSingleItem(), missingBeforeNoOp.ShouldHaveSingleItem());
        var stillPending = (await resumed.Reader.ReadAsync(Context(), submit.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        stillPending.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);

        var matching = submit with
        {
            Period = submit.Period with { LocalAnchorDate = new(2026, 6, 21) },
            TimeEntryIds = [preSubmitted, second, first]
        };
        var results = await Task.WhenAll(resumed.Commands.SubmitAsync(Context(), submit, Token),
            resumed.Commands.SubmitAsync(Context(), matching, Token));

        results.ShouldAllBe(result => result.IsCompleted);
        (await resumed.Commands.SubmitAsync(Context(), submit with { TimeEntryIds = [first, second] }, Token))
            .RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        (await resumed.Commands.SubmitAsync(Context(), submit with { Period = submit.Period with { LocalAnchorDate = new(2026, 6, 22) } }, Token))
            .RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        (await resumed.Commands.SubmitAsync(Context(), submit with { Period = submit.Period with { PeriodKind = TimesheetPeriodKind.Monthly } }, Token))
            .RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        (await resumed.Commands.SubmitAsync(Context(Approver), submit, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        (await resumed.Commands.SubmitAsync(Context(), submit with { Contributor = Approver }, Token))
            .RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        var groupedHistory = await resumed.EventsAsync(periodOwner);
        groupedHistory.Length.ShouldBe(2);
        SameEvent(groupedHistory[0], admission);
        SameEvent(groupedHistory[1], groupedWrite);
        var grouped = Decode<StoredTimesheetPeriodDecision>(groupedHistory[1]).Submitted.ShouldNotBeNull();
        grouped.SubmittedAtUtc.ShouldBe(Start);
        grouped.Submitter.ShouldBe(Contributor);
        grouped.PeriodKind.ShouldBe(TimesheetPeriodKind.Weekly);
        grouped.LocalStartDate.ShouldBe(new DateOnly(2026, 6, 15));
        grouped.LocalEndDate.ShouldBe(new DateOnly(2026, 6, 21));
        grouped.IncludedTimeEntryIds.ShouldBe([first, second, preSubmitted]);
        var firstHistory = await resumed.EventsAsync(first.Value);
        var secondHistory = await resumed.EventsAsync(second.Value);
        firstHistory.Length.ShouldBe(2);
        secondHistory.Length.ShouldBe(2);
        SameEvent(firstHistory[^1], firstWrite);
        var firstEffect = Decode<StoredTimeEntrySubmitted>(firstHistory[^1]).Event;
        var secondEffect = Decode<StoredTimeEntrySubmitted>(secondHistory[^1]).Event;
        secondEffect.ShouldBe(firstEffect with { TimeEntryId = second });
        secondEffect.SubmittedAtUtc.ShouldBe(Start);
        firstHistory[^1].CorrelationId.ShouldNotBe(secondHistory[^1].CorrelationId);
        firstHistory[^1].CausationId.ShouldNotBe(secondHistory[^1].CausationId);
        var unchanged = await resumed.EventsAsync(preSubmitted.Value);
        unchanged.Length.ShouldBe(2);
        SameEvent(unchanged[^1], alreadySubmitted[^1]);
        var completed = (await resumed.Reader.ReadAsync(Context(), submit.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        completed.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Completed);
        completed.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Submitted);
    }

    [Theory]
    [InlineData(true, TimesheetPeriodKind.Monthly)]
    [InlineData(false, TimesheetPeriodKind.Monthly)]
    [InlineData(true, TimesheetPeriodKind.Weekly)]
    [InlineData(false, TimesheetPeriodKind.Weekly)]
    public async Task ReviewChecksEntireRosterAndRecoversWithOriginalScopeAfterRestart(bool reject, TimesheetPeriodKind periodKind)
    {
        TimeEntryId first = new("entry-a");
        TimeEntryId second = new("entry-b");
        TimeEntryId untouched = new("entry-c");
        var command = Submission(first, second, untouched) with { Period = new(periodKind, new DateOnly(2026, 6, 20)) };
        var approval = new ApproveTimesheetPeriod(command.TimesheetPeriodId, new("review-1"));
        var rejection = new RejectTimesheetPeriod(command.TimesheetPeriodId, approval.TimesheetPeriodApprovalDecisionId,
            [new(second, new("second evidence")), new(first, new("first evidence"))], new("two entries need correction"));
        using var initial = new TimesheetPeriodRecoveryFixture();
        foreach (TimeEntryId entry in command.TimeEntryIds)
        {
            await initial.SeedEntryAsync(entry);
        }

        await initial.SeedAsync(untouched.Value, [new MagicLinkCommitRejected()]);
        (await initial.Commands.SubmitAsync(Context(), command, Token)).IsCompleted.ShouldBeTrue();
        // Submit's final dispatched owner is an entry. Resolve the period owner from retained streams.
        string owner = initial.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        var fresh = await initial.BuildProjectionAsync(owner, command);
        fresh.EntrySummaries.Single(item => item.TimeEntryId == untouched).ProjectionFreshness.Cursor.ShouldBe("entry:3");
        if (reject)
        {
            initial.Summary = fresh;
            var invalid = await ReviewAsync(initial, approval, rejection with { RejectedEntries = [new(null!, new("invalid ID"))] });
            invalid.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
            invalid.PeriodResult!.Events.ShouldHaveSingleItem().ShouldBeOfType<TimesheetsRejection>()
                .FieldErrors.ShouldContain(item => item.Field == "rejectedEntries[0].timeEntryId");
            (await initial.EventsAsync(owner)).Length.ShouldBe(2);
        }

        foreach (var unfit in new[]
        {
            fresh with { EntrySummaries = fresh.EntrySummaries.Where(item => item.TimeEntryId != untouched).ToArray() },
            fresh with { EntrySummaries = fresh.EntrySummaries.Select(item => item.TimeEntryId == untouched
                ? item with { ProjectionFreshness = ProjectionFreshnessMetadata.Stale() } : item).ToArray() },
            fresh with { EntrySummaries = [fresh.EntrySummaries[0], fresh.EntrySummaries[1], fresh.EntrySummaries[1]] },
            fresh with { Contributor = new("another-contributor") }
        })
        {
            initial.Summary = unfit;
            var blocked = await ReviewAsync(initial, approve: approval, reject ? rejection : null);
            blocked.IsCompleted.ShouldBeFalse();
            blocked.BlockingGuidance.ShouldNotBeEmpty();
            (await initial.EventsAsync(owner)).Length.ShouldBe(2);
        }

        // A confirmation advances the owner without changing its displayed approval, correction, or lock state.
        // For selected rejection this is precisely the member that will receive no review transition.
        await initial.ConfirmExternallyAsync(untouched);
        initial.Summary = fresh;
        var staleCut = await ReviewAsync(initial, approval, reject ? rejection : null);
        staleCut.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
        staleCut.BlockingGuidance.ShouldNotBeEmpty();
        (await initial.EventsAsync(owner)).Length.ShouldBe(2);

        await initial.SeedAsync(untouched.Value, [new MagicLinkCommitRejected()]);
        initial.Summary = await initial.BuildProjectionAsync(owner, command);
        initial.Summary.EntrySummaries.Single(item => item.TimeEntryId == untouched).ProjectionFreshness.Cursor.ShouldBe("entry:5");
        initial.Gateway.InterruptBeforeDispatch = request => request.CommandType == typeof(CommitTimesheetPeriodEffect).FullName;
        var reserved = await ReviewAsync(initial, approval, reject ? rejection : null);
        reserved.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        reserved.EntryResults.ShouldBeEmpty();
        (await initial.EventsAsync(owner)).Length.ShouldBe(3);
        var reservedSummary = (await initial.Reader.ReadAsync(Context(Approver), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        reservedSummary.ReviewStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        reservedSummary.ProjectedPeriodDecision.ShouldBeNull();
        (await initial.Commands.ApproveAsync(Context(Approver), approval with { TimesheetPeriodApprovalDecisionId = new("other-review") }, Token))
            .RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);

        initial.Gateway.InterruptBeforeDispatch = request => request.AggregateId == second.Value;
        var interrupted = await ReviewAsync(initial, approval, reject ? rejection : null);
        interrupted.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        interrupted.EntryResults.Select(item => item.TimeEntryId).ShouldBe([first]);
        var reviewHistory = await initial.EventsAsync(owner);
        reviewHistory.Length.ShouldBe(4);
        reviewHistory[2].EventTypeName.ShouldEndWith(".TimesheetPeriodOperationAdmitted");
        var firstEffect = (await initial.EventsAsync(first.Value))[^1];
        initial.Summary = await initial.BuildProjectionAsync(owner, command);
        var pending = (await initial.Reader.ReadAsync(Context(Approver), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        pending.ReviewStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        pending.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Submitted);
        pending.PeriodDecision.ShouldBeNull();
        pending.ProjectedPeriodDecision.ShouldBeNull();
        pending.ProjectedPeriodState.ShouldBe(reject ? TimesheetPeriodApprovalState.Rejected : TimesheetPeriodApprovalState.Approved);

        using var restarted = new TimesheetPeriodRecoveryFixture(initial.Storage, Start.AddHours(2), hideStatuses: true, authorityVersion: "v2");
        // No projection provider data survives restart. A matching admitted retry never needs it.
        var results = await Task.WhenAll(ReviewAsync(restarted, approval, reject ? rejection : null),
            ReviewAsync(restarted, approval, reject ? rejection with { RejectedEntries = rejection.RejectedEntries.Reverse().ToArray() } : null));
        results.ShouldAllBe(result => result.IsCompleted && result.AuthorityResolution!.SourceAttribution.PolicyVersion == "v1");
        EventEnvelope[] finalHistory = await restarted.EventsAsync(owner);
        finalHistory.Length.ShouldBe(reviewHistory.Length);
        foreach (var (actual, expected) in finalHistory.Zip(reviewHistory))
        {
            SameEvent(actual, expected);
        }
        SameEvent((await restarted.EventsAsync(first.Value))[^1], firstEffect);
        var persisted = (await restarted.EventsAsync(second.Value))[^1];
        persisted.UserId.ShouldBe(Approver.PartyId);
        if (reject)
        {
            var transition = Decode<StoredTimeEntryRejected>(persisted).Event;
            transition.DecidedAtUtc.ShouldBe(Start);
            transition.Reason.Value.ShouldBe("second evidence");
            transition.TimeEntryApprovalDecisionId.Value.ShouldBe("review-1");
            transition.ApprovalScope.ShouldBe(TimeEntryApprovalScope.TimesheetPeriod);
            (await restarted.EventsAsync(untouched.Value)).Length.ShouldBe(5);
            var conflict = await ReviewAsync(restarted, approval, rejection with { Reason = new("changed intent") });
            conflict.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);

            // The selected member moves after the original rejection, but that exact effect remains provable.
            await restarted.CorrectAndResubmitAsync(second);
        }
        else
        {
            var transition = Decode<StoredTimeEntryApproved>(persisted).Event;
            transition.DecidedAtUtc.ShouldBe(Start);
            transition.TimeEntryApprovalDecisionId.Value.ShouldBe("review-1");
            transition.ApprovalScope.ShouldBe(TimeEntryApprovalScope.TimesheetPeriod);
            Decode<StoredTimeEntryApproved>((await restarted.EventsAsync(untouched.Value))[^1]).Event
                .ShouldBe(transition with { TimeEntryId = untouched });
        }

        var completed = (await restarted.Reader.ReadAsync(Context(Approver), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        completed.ReviewStatus.ShouldBe(TimesheetPeriodOperationStatus.Completed);
        completed.PeriodState.ShouldBe(reject ? TimesheetPeriodApprovalState.Rejected : TimesheetPeriodApprovalState.Approved);
        completed.PeriodDecision!.TimesheetPeriodApprovalDecisionId.ShouldBe(approval.TimesheetPeriodApprovalDecisionId);
        if (reject)
        {
            completed.EntrySummaries.Single(item => item.TimeEntryId == second).ApprovalState.ShouldBe(TimeEntryApprovalState.Submitted);
        }
    }

    [Fact]
    public async Task IncompatibleLineageAndLegacyGroupedEvidenceNeverEstablishCompletion()
    {
        TimeEntryId entry = new("entry-legacy");
        var command = Submission(entry);
        using var fixture = new TimesheetPeriodRecoveryFixture();
        await fixture.SeedEntryAsync(entry);
        fixture.Gateway.InterruptBeforeDispatch = request => request.AggregateId == entry.Value;
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        var history = await fixture.EventsAsync(owner);
        using var expected = JsonDocument.Parse(history[0].Payload);
        var entryEffect = expected.RootElement.GetProperty("Entries")[0].GetProperty("Submit")
            .Deserialize<TimeEntrySubmitted>(JsonSerializerOptions.Web)!;

        // Identical typed payload is insufficient when the command lineage belongs to another operation.
        await fixture.SeedAsync(entry.Value, [new StoredTimeEntrySubmitted(entryEffect)]);
        fixture.Gateway.InterruptBeforeDispatch = _ => false;
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        var conflict = (await fixture.Reader.ReadAsync(Context(), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        conflict.EntrySummaries.ShouldBeEmpty();
        conflict.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Unknown);

        using var legacy = new TimesheetPeriodRecoveryFixture();
        await legacy.SeedEntryAsync(entry, preSubmitted: true);
        await legacy.SeedAsync(owner, [Decode<StoredTimesheetPeriodDecision>(history[1])]);
        legacy.Summary = await legacy.BuildProjectionAsync(owner, command);
        (await legacy.Commands.SubmitAsync(Context(), command, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);

        using var missing = new TimesheetPeriodRecoveryFixture();
        var legacyApproval = new ApproveTimesheetPeriod(command.TimesheetPeriodId, new("legacy-review"));
        var absent = await missing.Commands.ApproveAsync(Context(Approver), legacyApproval, Token);
        var corrupt = await legacy.Commands.ApproveAsync(Context(Approver), legacyApproval, Token);
        absent.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
        corrupt.ShouldBe(absent);
        legacy.Gateway.Readback = _ => throw new EventStoreGatewayException(503, "Injected unavailable period history.");
        (await legacy.Commands.ApproveAsync(Context(Approver), legacyApproval, Token)).ShouldBe(absent);
        legacy.Gateway.Readback = page => page;
        var legacyRead = (await legacy.Reader.ReadAsync(Context(), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        legacyRead.ProjectedPeriodState.ShouldBe(TimesheetPeriodApprovalState.Submitted);
        legacyRead.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        legacyRead.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Unknown);
        (await legacy.EventsAsync(owner)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task WholePeriodWritesDoNotDependOnAWorkingCommandStatusService()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("entry-status-down");
        var command = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        fixture.Gateway.StatusFailure = new EventStoreGatewayException(503, "Injected command status outage.");

        (await fixture.Commands.SubmitAsync(Context(), command, Token)).IsCompleted.ShouldBeTrue();

        await fixture.Gateway.Client.Received().GetWorkloadCommandStatusAsync(
            Tenant.TenantId, Arg.Any<string>(), Arg.Any<CancellationToken>());
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        var history = await fixture.EventsAsync(owner);
        history.Length.ShouldBe(2);
        history[0].EventTypeName.ShouldEndWith(".TimesheetPeriodOperationAdmitted");
        Decode<StoredTimesheetPeriodDecision>(history[1]).Submitted!.Submitter.ShouldBe(Contributor);
        var effects = await fixture.EventsAsync(entry.Value);
        effects.Length.ShouldBe(2);
        Decode<StoredTimeEntrySubmitted>(effects[1]).Event.SubmittedAtUtc.ShouldBe(Start);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APreSubmittedOrUnaffectedMemberCannotCarryOperationStepLineage(bool review)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId affected = new("entry-affected");
        TimeEntryId excluded = new("entry-excluded");
        var command = Submission(affected, excluded);
        await fixture.SeedEntryAsync(affected);
        await fixture.SeedEntryAsync(excluded, preSubmitted: !review);
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        TimesheetPeriodApprovalDecisionId? decision = review ? new("selected-review") : null;

        if (review)
        {
            fixture.Summary = await fixture.BuildProjectionAsync(owner, command);
            var rejection = new RejectTimesheetPeriod(command.TimesheetPeriodId, decision!,
                [new(affected, new("correct this entry"))], new("one entry needs correction"));
            (await fixture.Commands.RejectAsync(Context(Approver), rejection, Token)).IsCompleted.ShouldBeTrue();
        }

        // A later confirmation unrelated to this operation does not invalidate historical proof.
        await fixture.ConfirmExternallyAsync(excluded);
        var confirmed = (await fixture.Reader.ReadAsync(Context(), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        (review ? confirmed.ReviewStatus : confirmed.SubmissionStatus).ShouldBe(TimesheetPeriodOperationStatus.Completed);

        // Persist a later event carrying the forbidden scope without changing the displayed entry state.
        string forbidden = EntryStepCorrelation(command.TimesheetPeriodId, decision, excluded);
        var known = (await fixture.EventsAsync(affected.Value))[^1];
        known.CorrelationId.ShouldBe(EntryStepCorrelation(command.TimesheetPeriodId, decision, affected));
        await fixture.ConfirmExternallyAsync(excluded, forbidden);
        (await fixture.EventsAsync(excluded.Value))[^1].CorrelationId.ShouldBe(forbidden);
        var rejected = (await fixture.Reader.ReadAsync(Context(), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        (review ? rejected.ReviewStatus : rejected.SubmissionStatus).ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        rejected.EntrySummaries.ShouldNotContain(item => item.TimeEntryId == excluded);
        (await fixture.EventsAsync(owner)).Length.ShouldBe(review ? 4 : 2);
    }

    [Fact]
    public async Task FreshProjectionCannotReplaceUnavailableOwnerEvidence()
    {
        TimeEntryId first = new("available-entry");
        TimeEntryId unavailable = new("unavailable-entry");
        var command = Submission(first, unavailable);
        using var fixture = new TimesheetPeriodRecoveryFixture();
        await fixture.SeedEntryAsync(first);
        await fixture.SeedEntryAsync(unavailable);
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Summary = await fixture.BuildProjectionAsync(owner, command);
        fixture.Gateway.Readback = page => page.AggregateId == unavailable.Value
            ? throw new EventStoreGatewayException(503, "Injected unavailable owner history.") : page;

        var summary = (await fixture.Reader.ReadAsync(Context(), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        summary.ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Fresh);
        summary.ProjectedPeriodState.ShouldBe(TimesheetPeriodApprovalState.Submitted);
        summary.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        summary.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Unknown);
        summary.EntrySummaries.Select(item => item.TimeEntryId).ShouldBe([first]);
        summary.IncompleteEntryEvidenceIds.ShouldBe([unavailable]);
        var blocked = await fixture.Commands.ApproveAsync(Context(Approver), new(command.TimesheetPeriodId, new("review")), Token);
        blocked.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        (await fixture.EventsAsync(owner)).Length.ShouldBe(2);
    }

    [Fact]
    public async Task AdmissionAndReadsRequireVerifiedActorAndContributorAuthorization()
    {
        TimeEntryId entry = new("entry-auth");
        var command = Submission(entry);
        using var fixture = new TimesheetPeriodRecoveryFixture();
        await fixture.SeedEntryAsync(entry);
        fixture.Gateway.BeforeProcess = envelope => envelope with
        {
            Extensions = new Dictionary<string, string>
            {
                [EventStoreGatewayVerifiedOrigin.ExtensionKey] = "timesheets",
                [EventStoreGatewayVerifiedOrigin.ActorExtensionKey] = "another-actor"
            }
        };
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).IsCompleted.ShouldBeFalse();
        string owner = fixture.Gateway.Submitted!.AggregateId;
        (await fixture.EventsAsync(owner)).ShouldBeEmpty();
        fixture.Gateway.BeforeProcess = envelope => envelope;
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).IsCompleted.ShouldBeTrue();
        fixture.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request => request.Contributor == Contributor),
            Arg.Any<CancellationToken>()).Returns(TimesheetsAuthorizationDecision.Denied("denied"));
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).Authorization.IsAuthorized.ShouldBeFalse();
        (await fixture.Reader.ReadAsync(Context(), command.TimesheetPeriodId, Token)).Summary.ShouldBeNull();
        (await fixture.EventsAsync(owner)).Length.ShouldBe(2);
    }

    private static Task<TimesheetPeriodApprovalCommandResult> ReviewAsync(TimesheetPeriodRecoveryFixture fixture,
        ApproveTimesheetPeriod approve, RejectTimesheetPeriod? reject)
        => reject is null ? fixture.Commands.ApproveAsync(Context(Approver), approve, Token)
            : fixture.Commands.RejectAsync(Context(Approver), reject, Token);

    private static void SameEvent(EventEnvelope actual, EventEnvelope expected)
    {
        actual.MessageId.ShouldBe(expected.MessageId);
        actual.EventTypeName.ShouldBe(expected.EventTypeName);
        actual.SequenceNumber.ShouldBe(expected.SequenceNumber);
        actual.CorrelationId.ShouldBe(expected.CorrelationId);
        actual.CausationId.ShouldBe(expected.CausationId);
        actual.UserId.ShouldBe(expected.UserId);
        actual.Payload.ShouldBe(expected.Payload);
    }
}
