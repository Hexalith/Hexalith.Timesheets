using Hexalith.Timesheets.Contracts.Commands.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Events.Rejections;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Events.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.ActivityTypes;
using Hexalith.Timesheets.Server.ApprovalAuthority;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.TimeEntries;
using Hexalith.Timesheets.Server.TimesheetPeriods;

using NSubstitute;

using Shouldly;

namespace Hexalith.Timesheets.Server.Tests;

public sealed class TimesheetPeriodAuthorizationTests
{
    [Fact]
    public async Task PeriodSubmissionDispatchesDraftEntryTransitionsAndPeriodEventOnlyWhenAllEntriesAreValid()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        TimesheetPeriodSubmissionCommandService service = new(guard);
        TimeEntryId draft1 = new("time-entry-1");
        TimeEntryId draft2 = new("time-entry-2");
        TimeEntryId submitted = new("time-entry-3");

        TimesheetPeriodSubmissionCommandResult result = await service.SubmitAsync(
            Context(),
            Command(draft1, draft2, submitted),
            null,
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [draft1] = RecordedState(draft1),
                [draft2] = RecordedState(draft2, new DateOnly(2026, 6, 20)),
                [submitted] = SubmittedState(submitted)
            },
            FreshCatalog(),
            Policy(),
            SubmittedAtUtc(),
            TestContext.Current.CancellationToken);

        result.WasPeriodDispatched.ShouldBeTrue();
        result.HasBlockedEntries.ShouldBeFalse();
        result.EntryResults.Count.ShouldBe(2);
        result.EntryResults.SelectMany(static entry => entry.DomainResult?.Events ?? [])
            .OfType<TimeEntrySubmitted>()
            .Select(static item => item.SubmissionScope)
            .ShouldBe([TimeEntrySubmissionScope.TimesheetPeriod, TimeEntrySubmissionScope.TimesheetPeriod]);
        TimesheetPeriodSubmitted period = result.PeriodResult.ShouldNotBeNull()
            .Events.ShouldHaveSingleItem()
            .ShouldBeOfType<TimesheetPeriodSubmitted>();
        period.IncludedTimeEntryIds.ShouldBe([draft1, draft2, submitted]);
    }

    [Fact]
    public async Task PeriodSubmissionBlocksWholePeriodWhenOneEntryNeedsCorrection()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        TimesheetPeriodSubmissionCommandService service = new(guard);
        TimeEntryId valid = new("time-entry-1");
        TimeEntryId rejected = new("time-entry-2");

        TimesheetPeriodSubmissionCommandResult result = await service.SubmitAsync(
            Context(),
            Command(valid, rejected),
            null,
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [valid] = RecordedState(valid),
                [rejected] = RejectedState(rejected)
            },
            FreshCatalog(),
            Policy(),
            SubmittedAtUtc(),
            TestContext.Current.CancellationToken);

        result.WasPeriodDispatched.ShouldBeFalse();
        result.EntryResults.ShouldBeEmpty();
        result.ValidTimeEntryIds.ShouldBe([valid]);
        result.BlockingGuidance.ShouldContain(static item =>
            item.TimeEntryId == new TimeEntryId("time-entry-2")
            && item.Field == "approvalState"
            && item.Code == "invalid-transition"
            && item.Guidance == "Entry needs correction.");
        result.PeriodResult.ShouldNotBeNull().IsRejection.ShouldBeTrue();
    }

    [Fact]
    public async Task PeriodSubmissionBlocksCrossBoundaryEntriesWithoutSilentlySubmittingSubset()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        TimesheetPeriodSubmissionCommandService service = new(guard);
        TimeEntryId valid = new("time-entry-1");
        TimeEntryId outside = new("time-entry-2");

        TimesheetPeriodSubmissionCommandResult result = await service.SubmitAsync(
            Context(),
            Command(valid, outside),
            null,
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [valid] = RecordedState(valid),
                [outside] = RecordedState(outside, new DateOnly(2026, 7, 1))
            },
            FreshCatalog(),
            Policy(),
            SubmittedAtUtc(),
            TestContext.Current.CancellationToken);

        result.EntryResults.ShouldBeEmpty();
        result.ValidTimeEntryIds.ShouldBe([valid]);
        result.BlockingGuidance.ShouldContain(static item =>
            item.TimeEntryId == new TimeEntryId("time-entry-2")
            && item.Field == "serviceDate"
            && item.Code == "outside-period");
    }

    [Fact]
    public async Task PeriodSubmissionBlocksMissingEntriesWithoutDispatchingValidSubset()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        TimesheetPeriodSubmissionCommandService service = new(guard);
        TimeEntryId valid = new("time-entry-1");
        TimeEntryId missing = new("time-entry-2");

        TimesheetPeriodSubmissionCommandResult result = await service.SubmitAsync(
            Context(),
            Command(valid, missing),
            null,
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [valid] = RecordedState(valid)
            },
            FreshCatalog(),
            Policy(),
            SubmittedAtUtc(),
            TestContext.Current.CancellationToken);

        result.WasPeriodDispatched.ShouldBeFalse();
        result.EntryResults.ShouldBeEmpty();
        result.ValidTimeEntryIds.ShouldBe([valid]);
        result.BlockingGuidance.ShouldContain(static item =>
            item.TimeEntryId == new TimeEntryId("time-entry-2")
            && item.Field == "timeEntryId"
            && item.Code == "missing");
    }

    [Fact]
    public async Task PeriodSubmissionBlocksEntriesForAnotherContributorWithoutDispatchingValidSubset()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        TimesheetPeriodSubmissionCommandService service = new(guard);
        TimeEntryId valid = new("time-entry-1");
        TimeEntryId anotherContributor = new("time-entry-2");

        TimesheetPeriodSubmissionCommandResult result = await service.SubmitAsync(
            Context(),
            Command(valid, anotherContributor),
            null,
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [valid] = RecordedState(valid),
                [anotherContributor] = RecordedState(anotherContributor, contributor: OtherContributor())
            },
            FreshCatalog(),
            Policy(),
            SubmittedAtUtc(),
            TestContext.Current.CancellationToken);

        result.WasPeriodDispatched.ShouldBeFalse();
        result.EntryResults.ShouldBeEmpty();
        result.ValidTimeEntryIds.ShouldBe([valid]);
        result.BlockingGuidance.ShouldContain(static item =>
            item.TimeEntryId == new TimeEntryId("time-entry-2")
            && item.Field == "contributor"
            && item.Code == "mismatch");
    }

    [Fact]
    public async Task PeriodSubmissionBlocksWhenActivityTypeCatalogIsNotFresh()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        TimesheetPeriodSubmissionCommandService service = new(guard);
        TimeEntryId entryId = new("time-entry-1");

        TimesheetPeriodSubmissionCommandResult result = await service.SubmitAsync(
            Context(),
            Command(entryId),
            null,
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [entryId] = RecordedState(entryId)
            },
            StaleCatalog(),
            Policy(),
            SubmittedAtUtc(),
            TestContext.Current.CancellationToken);

        result.WasPeriodDispatched.ShouldBeFalse();
        result.EntryResults.ShouldBeEmpty();
        result.ValidTimeEntryIds.ShouldBeEmpty();
        result.BlockingGuidance.ShouldContain(static item =>
            item.TimeEntryId == new TimeEntryId("time-entry-1")
            && item.Field == "activityTypeCatalog"
            && item.Code == "not-fresh"
            && item.Guidance == "Projection is rebuilding.");
    }

    [Fact]
    public async Task PeriodSubmissionBlocksSupersededLockedEntries()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        TimesheetPeriodSubmissionCommandService service = new(guard);
        TimeEntryId valid = new("time-entry-1");
        TimeEntryId superseded = new("time-entry-2");

        TimesheetPeriodSubmissionCommandResult result = await service.SubmitAsync(
            Context(),
            Command(valid, superseded),
            null,
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [valid] = RecordedState(valid),
                [superseded] = SupersededSubmittedState(superseded)
            },
            FreshCatalog(),
            Policy(),
            SubmittedAtUtc(),
            TestContext.Current.CancellationToken);

        result.WasPeriodDispatched.ShouldBeFalse();
        result.EntryResults.ShouldBeEmpty();
        result.ValidTimeEntryIds.ShouldBe([valid]);
        result.BlockingGuidance.ShouldContain(static item =>
            item.TimeEntryId == new TimeEntryId("time-entry-2")
            && item.Field == "lockState"
            && item.Code == "superseded");
    }

    [Fact]
    public async Task PeriodSubmissionDenialCopyHidesRawAuthorityDetails()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        guard.AuthorizeAsync(
                Arg.Is<TimesheetsAuthorizationRequest>(request => request != null && request.Project == Project()),
                Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(TimesheetsAuthorizationDecision.Denied(
                TimesheetsDenialCategory.AmbiguousAuthority,
                "tenant-1 project-1 role Owner upstream detail")));
        TimesheetPeriodSubmissionCommandService service = new(guard);
        TimeEntryId entryId = new("time-entry-1");

        TimesheetPeriodSubmissionCommandResult result = await service.SubmitAsync(
            Context(),
            Command(entryId),
            null,
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [entryId] = RecordedState(entryId)
            },
            FreshCatalog(),
            Policy(),
            SubmittedAtUtc(),
            TestContext.Current.CancellationToken);

        TimesheetPeriodBlockingEntryGuidance guidance = result.BlockingGuidance.ShouldHaveSingleItem();
        guidance.Guidance.ShouldBe("Authority cannot be resolved.");
        guidance.Guidance.ShouldNotContain("project", Case.Insensitive);
        guidance.Guidance.ShouldNotContain("role", Case.Insensitive);
        result.EntryResults.ShouldBeEmpty();
    }

    [Fact]
    public async Task PeriodApprovalDispatchesPeriodScopedEntryApprovalsBeforePeriodEvent()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        ITimesheetsApprovalAuthorityResolver resolver = AllowingAuthority(ApprovalAuthorityAction.PeriodApproval);
        TimesheetPeriodApprovalCommandService service = new(guard, resolver);
        TimeEntryId entry1 = new("time-entry-1");
        TimeEntryId entry2 = new("time-entry-2");
        TimesheetPeriodState periodState = SubmittedPeriodState(entry1, entry2);

        TimesheetPeriodApprovalCommandResult result = await service.ApproveAsync(
            Context(),
            new ApproveTimesheetPeriod(PeriodId(), PeriodDecisionId()),
            periodState,
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [entry1] = SubmittedState(entry1),
                [entry2] = SubmittedState(entry2)
            },
            FreshPeriodProjection(entry1, entry2),
            DecidedAtUtc(),
            TestContext.Current.CancellationToken);

        result.WasPeriodDispatched.ShouldBeTrue();
        result.EntryResults.Count.ShouldBe(2);
        result.EntryResults.SelectMany(static entry => entry.DomainResult?.Events ?? [])
            .OfType<TimeEntryApproved>()
            .Select(static approved => approved.ApprovalScope)
            .ShouldBe([TimeEntryApprovalScope.TimesheetPeriod, TimeEntryApprovalScope.TimesheetPeriod]);
        result.PeriodResult.ShouldNotBeNull()
            .Events.ShouldHaveSingleItem()
            .ShouldBeOfType<TimesheetPeriodApproved>()
            .IncludedTimeEntryIds.ShouldBe([entry1, entry2]);
    }

    [Fact]
    public async Task PeriodRejectionDispatchesSelectedPeriodScopedEntryRejections()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        ITimesheetsApprovalAuthorityResolver resolver = AllowingAuthority(ApprovalAuthorityAction.PeriodRejection);
        TimesheetPeriodApprovalCommandService service = new(guard, resolver);
        TimeEntryId entry1 = new("time-entry-1");
        TimeEntryId entry2 = new("time-entry-2");
        TimesheetPeriodState periodState = SubmittedPeriodState(entry1, entry2);

        TimesheetPeriodApprovalCommandResult result = await service.RejectAsync(
            Context(),
            new RejectTimesheetPeriod(
                PeriodId(),
                PeriodDecisionId(),
                [new(entry1, new TimeEntryRejectionReason("Missing customer evidence."))],
                new TimesheetPeriodRejectionReason("Period contains entries needing correction.")),
            periodState,
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [entry1] = SubmittedState(entry1),
                [entry2] = SubmittedState(entry2)
            },
            FreshPeriodProjection(entry1, entry2),
            DecidedAtUtc(),
            TestContext.Current.CancellationToken);

        result.WasPeriodDispatched.ShouldBeTrue();
        result.EntryResults.ShouldHaveSingleItem()
            .DomainResult.ShouldNotBeNull()
            .Events.ShouldHaveSingleItem()
            .ShouldBeOfType<TimeEntryRejected>()
            .ApprovalScope.ShouldBe(TimeEntryApprovalScope.TimesheetPeriod);
        result.PeriodResult.ShouldNotBeNull()
            .Events.ShouldHaveSingleItem()
            .ShouldBeOfType<TimesheetPeriodRejected>()
            .AffectedTimeEntryIds.ShouldBe([entry1]);
    }

    [Fact]
    public async Task PeriodApprovalBlocksStalePeriodProjectionBeforeEntryOrPeriodDispatch()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        ITimesheetsApprovalAuthorityResolver resolver = AllowingAuthority(ApprovalAuthorityAction.PeriodApproval);
        TimesheetPeriodApprovalCommandService service = new(guard, resolver);
        TimeEntryId entryId = new("time-entry-1");

        TimesheetPeriodApprovalCommandResult result = await service.ApproveAsync(
            Context(),
            new ApproveTimesheetPeriod(PeriodId(), PeriodDecisionId()),
            SubmittedPeriodState(entryId),
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [entryId] = SubmittedState(entryId)
            },
            StalePeriodProjection(entryId),
            DecidedAtUtc(),
            TestContext.Current.CancellationToken);

        result.WasPeriodDispatched.ShouldBeFalse();
        result.EntryResults.ShouldBeEmpty();
        result.BlockingGuidance.ShouldContain(static item =>
            item.Field == "projectionFreshness"
            && item.Code == "not-fresh"
            && item.Guidance == "Projection is rebuilding.");
    }

    [Fact]
    public async Task PeriodApprovalFailsClosedWhenAuthorityCannotBeResolved()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        ITimesheetsApprovalAuthorityResolver resolver = Substitute.For<ITimesheetsApprovalAuthorityResolver>();
        resolver.ResolveAsync(Arg.Any<ApprovalAuthorityResolutionRequest>(), Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(ApprovalAuthorityResolutionResult.Denied(
                TimesheetsDenialCategory.AmbiguousAuthority,
                "tenant-1 role Owner raw detail",
                AuthoritySource(ApprovalAuthorityAction.PeriodApproval))));
        TimesheetPeriodApprovalCommandService service = new(guard, resolver);
        TimeEntryId entryId = new("time-entry-1");

        TimesheetPeriodApprovalCommandResult result = await service.ApproveAsync(
            Context(),
            new ApproveTimesheetPeriod(PeriodId(), PeriodDecisionId()),
            SubmittedPeriodState(entryId),
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [entryId] = SubmittedState(entryId)
            },
            FreshPeriodProjection(entryId),
            DecidedAtUtc(),
            TestContext.Current.CancellationToken);

        result.WasPeriodDispatched.ShouldBeFalse();
        result.PeriodResult.ShouldBeNull();
        result.AuthorityResolution.ShouldNotBeNull().Reason.ShouldBe("Authority cannot be resolved.");
        result.AuthorityResolution.Reason.ShouldNotContain("role", Case.Insensitive);
    }

    [Fact]
    public async Task PeriodApprovalBlocksCrossContributorEntriesWithoutDispatchingPeriodEvent()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        ITimesheetsApprovalAuthorityResolver resolver = AllowingAuthority(ApprovalAuthorityAction.PeriodApproval);
        TimesheetPeriodApprovalCommandService service = new(guard, resolver);
        TimeEntryId entryId = new("time-entry-1");

        TimesheetPeriodApprovalCommandResult result = await service.ApproveAsync(
            Context(),
            new ApproveTimesheetPeriod(PeriodId(), PeriodDecisionId()),
            SubmittedPeriodState(entryId),
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [entryId] = SubmittedState(entryId, contributor: OtherContributor())
            },
            FreshPeriodProjection(entryId),
            DecidedAtUtc(),
            TestContext.Current.CancellationToken);

        result.WasPeriodDispatched.ShouldBeFalse();
        result.EntryResults.ShouldBeEmpty();
        result.BlockingGuidance.ShouldContain(static item =>
            item.Field == "contributor" && item.Code == "mismatch");
    }

    [Fact]
    public async Task PeriodApprovalBlocksWhenAnEntrySummaryEvidenceIsStaleEvenIfPeriodProjectionIsFresh()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        ITimesheetsApprovalAuthorityResolver resolver = AllowingAuthority(ApprovalAuthorityAction.PeriodApproval);
        TimesheetPeriodApprovalCommandService service = new(guard, resolver);
        TimeEntryId freshEntry = new("time-entry-1");
        TimeEntryId staleEntry = new("time-entry-2");

        TimesheetPeriodApprovalCommandResult result = await service.ApproveAsync(
            Context(),
            new ApproveTimesheetPeriod(PeriodId(), PeriodDecisionId()),
            SubmittedPeriodState(freshEntry, staleEntry),
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [freshEntry] = SubmittedState(freshEntry),
                [staleEntry] = SubmittedState(staleEntry)
            },
            EntryStalePeriodProjection(staleEntry, freshEntry, staleEntry),
            DecidedAtUtc(),
            TestContext.Current.CancellationToken);

        result.WasPeriodDispatched.ShouldBeFalse();
        result.EntryResults.ShouldBeEmpty();
        result.BlockingGuidance.ShouldContain(static item =>
            item.Field == "projectionFreshness"
            && item.Code == "not-fresh"
            && item.Guidance == "Projection is rebuilding.");
    }

    [Fact]
    public async Task PeriodApprovalBlocksCrossTenantEntriesWithSafeDenialCopy()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        guard.AuthorizeAsync(
                Arg.Is<TimesheetsAuthorizationRequest>(request => request != null && request.Project == Project()),
                Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(TimesheetsAuthorizationDecision.Denied(
                TimesheetsDenialCategory.CrossTenantTarget,
                "tenant-2 project-1 cross tenant raw detail")));
        ITimesheetsApprovalAuthorityResolver resolver = AllowingAuthority(ApprovalAuthorityAction.PeriodApproval);
        TimesheetPeriodApprovalCommandService service = new(guard, resolver);
        TimeEntryId entryId = new("time-entry-1");

        TimesheetPeriodApprovalCommandResult result = await service.ApproveAsync(
            Context(),
            new ApproveTimesheetPeriod(PeriodId(), PeriodDecisionId()),
            SubmittedPeriodState(entryId),
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [entryId] = SubmittedState(entryId)
            },
            FreshPeriodProjection(entryId),
            DecidedAtUtc(),
            TestContext.Current.CancellationToken);

        result.WasPeriodDispatched.ShouldBeFalse();
        result.EntryResults.ShouldBeEmpty();
        TimesheetPeriodBlockingEntryGuidance guidance = result.BlockingGuidance.ShouldHaveSingleItem();
        guidance.Field.ShouldBe("authorization");
        guidance.Code.ShouldBe(nameof(TimesheetsDenialCategory.CrossTenantTarget));
        guidance.Guidance.ShouldBe("Authority cannot be resolved.");
        guidance.Guidance.ShouldNotContain("tenant", Case.Insensitive);
        guidance.Guidance.ShouldNotContain("project", Case.Insensitive);
    }

    [Fact]
    public async Task PeriodApprovalForwardsContributorAndPeriodActionSoSelfApprovalIsDeniedFailClosed()
    {
        ITimesheetsAccessGuard guard = AllowingGuard();
        ITimesheetsApprovalAuthorityResolver resolver = Substitute.For<ITimesheetsApprovalAuthorityResolver>();
        resolver.ResolveAsync(Arg.Any<ApprovalAuthorityResolutionRequest>(), Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(ApprovalAuthorityResolutionResult.Denied(
                TimesheetsDenialCategory.AmbiguousAuthority,
                "contributor-1 self approval is not allowed raw detail",
                AuthoritySource(ApprovalAuthorityAction.PeriodApproval))));
        TimesheetPeriodApprovalCommandService service = new(guard, resolver);
        TimeEntryId entryId = new("time-entry-1");

        // Self-approval: the acting party is the same Party as the period contributor.
        TimesheetsRequestContext selfApprovalContext = new(Tenant(), Contributor(), "correlation-1");

        TimesheetPeriodApprovalCommandResult result = await service.ApproveAsync(
            selfApprovalContext,
            new ApproveTimesheetPeriod(PeriodId(), PeriodDecisionId()),
            SubmittedPeriodState(entryId),
            new Dictionary<TimeEntryId, TimeEntryState?>
            {
                [entryId] = SubmittedState(entryId)
            },
            FreshPeriodProjection(entryId),
            DecidedAtUtc(),
            TestContext.Current.CancellationToken);

        await resolver.Received(1).ResolveAsync(
            Arg.Is<ApprovalAuthorityResolutionRequest>(request =>
                request != null
                && request.Action == ApprovalAuthorityAction.PeriodApproval
                && request.Contributor == Contributor()),
            Arg.Any<CancellationToken>());
        result.WasPeriodDispatched.ShouldBeFalse();
        result.PeriodResult.ShouldBeNull();
        result.EntryResults.ShouldBeEmpty();
        result.AuthorityResolution.ShouldNotBeNull().Reason.ShouldBe("Authority cannot be resolved.");
        result.AuthorityResolution.Reason.ShouldNotContain("self approval", Case.Insensitive);
    }

    [Theory]
    [InlineData("approval")]
    [InlineData("correction")]
    [InlineData("lock")]
    [InlineData("summary-tenant")]
    [InlineData("context-tenant")]
    [InlineData("review-status")]
    [InlineData("period-state")]
    public async Task PeriodReviewRequiresFreshSummaryParityWithTheTenantAndOwnerStates(string mismatch)
    {
        var service = new TimesheetPeriodApprovalCommandService(AllowingGuard(), AllowingAuthority(ApprovalAuthorityAction.PeriodApproval));
        TimeEntryId entry = new("summary-parity");
        var context = Context();
        var summary = FreshPeriodProjection(entry);
        summary = mismatch switch
        {
            "approval" => summary with { EntrySummaries = [summary.EntrySummaries[0] with { ApprovalState = TimeEntryApprovalState.Draft }] },
            "correction" => summary with { EntrySummaries = [summary.EntrySummaries[0] with { CorrectionState = TimeEntryCorrectionState.Corrected }] },
            "lock" => summary with { EntrySummaries = [summary.EntrySummaries[0] with { LockState = TimeEntryLockState.LockedFromDirectEdit }] },
            "summary-tenant" => summary with { Tenant = new("another-tenant") },
            "review-status" => summary with { ReviewStatus = TimesheetPeriodOperationStatus.Completed },
            "period-state" => summary with { PeriodState = TimesheetPeriodApprovalState.Rejected },
            _ => summary
        };
        if (mismatch == "context-tenant")
        {
            context = context with { Tenant = new("another-tenant") };
        }

        var result = await service.ApproveAsync(context, new(PeriodId(), PeriodDecisionId()), SubmittedPeriodState(entry),
            new Dictionary<TimeEntryId, TimeEntryState?> { [entry] = SubmittedState(entry) }, summary, DecidedAtUtc(),
            TestContext.Current.CancellationToken);

        result.PeriodResult!.IsRejection.ShouldBeTrue();
        result.EntryResults.ShouldBeEmpty();
        result.BlockingGuidance.ShouldContain(item => item.Field == "projectionFreshness" && item.Code == "not-fresh");
    }

    [Theory]
    [InlineData("approval-decision", "timesheetPeriodApprovalDecisionId")]
    [InlineData("approval-period", "timesheetPeriodId")]
    [InlineData("rejection-decision", "timesheetPeriodApprovalDecisionId")]
    [InlineData("rejection-period", "timesheetPeriodId")]
    [InlineData("rejection-null-selection", "rejectedEntries")]
    [InlineData("rejection-empty-selection", "rejectedEntries")]
    [InlineData("rejection-null-entry", "rejectedEntries[0].timeEntryId")]
    public async Task DirectReviewReturnsAlignedFieldGuidanceForMalformedInput(string scenario, string expectedField)
    {
        TimeEntryId entry = new("invalid-entry");
        var token = TestContext.Current.CancellationToken;
        var guard = AllowingGuard();
        var service = new TimesheetPeriodApprovalCommandService(guard,
            AllowingAuthority(scenario.StartsWith("approval", StringComparison.Ordinal)
                ? ApprovalAuthorityAction.PeriodApproval : ApprovalAuthorityAction.PeriodRejection));
        var context = Context();
        var period = SubmittedPeriodState(entry);
        var entries = new Dictionary<TimeEntryId, TimeEntryState?> { [entry] = SubmittedState(entry) };
        var summary = StalePeriodProjection(entry);
        var approval = new ApproveTimesheetPeriod(scenario.EndsWith("-period", StringComparison.Ordinal) ? null! : PeriodId(),
            scenario.EndsWith("-decision", StringComparison.Ordinal) ? null! : PeriodDecisionId());
        var rejection = new RejectTimesheetPeriod(approval.TimesheetPeriodId, approval.TimesheetPeriodApprovalDecisionId,
            scenario switch
            {
                "rejection-null-selection" => null!,
                "rejection-empty-selection" => [],
                "rejection-null-entry" => [null!],
                _ => [new(entry, new("entry reason"))]
            }, new("period reason"));
        bool approve = scenario.StartsWith("approval", StringComparison.Ordinal);
        var result = await ReviewAsync();

        var errors = result.PeriodResult!.Events.ShouldHaveSingleItem().ShouldBeOfType<TimesheetsRejection>().FieldErrors;
        errors.ShouldContain(item => item.Field == expectedField && item.Code == "required");
        result.BlockingGuidance.Select(item => (item.Field, item.Code, item.Guidance))
            .ShouldBe(errors.Select(item => (item.Field, item.Code, item.Message)));
        result.EntryResults.ShouldBeEmpty();

        guard.AuthorizeAsync(Arg.Any<TimesheetsAuthorizationRequest>(), Arg.Any<CancellationToken>())
            .Returns(TimesheetsAuthorizationDecision.Denied(TimesheetsDenialCategory.NonMember, "private scope"));
        var denied = await ReviewAsync();
        denied.PeriodResult.ShouldBeNull();
        denied.BlockingGuidance.ShouldBeEmpty();

        ValueTask<TimesheetPeriodApprovalCommandResult> ReviewAsync() => approve
            ? service.ApproveAsync(context, approval, period, entries, summary, DecidedAtUtc(), token)
            : service.RejectAsync(context, rejection, period, entries, summary, DecidedAtUtc(), token);
    }

    [Fact]
    public async Task DirectPeriodSubmissionDenialUsesSafeCopyBeforePlanningEntries()
    {
        var guard = AllowingGuard();
        guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request => request.Contributor == Contributor()),
            Arg.Any<CancellationToken>()).Returns(TimesheetsAuthorizationDecision.Denied(
                TimesheetsDenialCategory.NonMember, "private contributor and membership"));
        TimesheetPeriodSubmissionCommandService service = new(guard);
        TimeEntryId entry = new("entry-denied");
        var result = await service.SubmitAsync(Context(), Command(entry), null,
            new Dictionary<TimeEntryId, TimeEntryState?> { [entry] = RecordedState(entry) },
            FreshCatalog(), Policy(), SubmittedAtUtc(), TestContext.Current.CancellationToken);

        result.Authorization.Reason.ShouldBe("Access denied for this action.");
        result.PeriodResult.ShouldBeNull();
        result.EntryResults.ShouldBeEmpty();
        result.BlockingGuidance.ShouldBeEmpty();
    }

    [Fact]
    public async Task PeriodActivityCatalogReaderRejectsNullContext()
    {
        EventStoreTimesheetPeriodActivityCatalogReader reader = new(null!);
        var exception = await Should.ThrowAsync<ArgumentNullException>(
            () => reader.ReadAsync(null!, TestContext.Current.CancellationToken).AsTask());
        exception.ParamName.ShouldBe("context");
    }

    private static ITimesheetsAccessGuard AllowingGuard()
    {
        ITimesheetsAccessGuard guard = Substitute.For<ITimesheetsAccessGuard>();
        guard.AuthorizeAsync(Arg.Any<TimesheetsAuthorizationRequest>(), Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(TimesheetsAuthorizationDecision.Allowed()));
        return guard;
    }

    private static ITimesheetsApprovalAuthorityResolver AllowingAuthority(ApprovalAuthorityAction action)
    {
        ITimesheetsApprovalAuthorityResolver resolver = Substitute.For<ITimesheetsApprovalAuthorityResolver>();
        resolver.ResolveAsync(Arg.Any<ApprovalAuthorityResolutionRequest>(), Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(ApprovalAuthorityResolutionResult.Allowed(AuthoritySource(action))));
        return resolver;
    }

    private static SubmitTimesheetPeriod Command(params TimeEntryId[] ids)
        => new(
            new TimesheetPeriodId("period-1"),
            Contributor(),
            new TimesheetPeriodRequest(TimesheetPeriodKind.Monthly, new DateOnly(2026, 6, 19)),
            ids);

    private static TimesheetPeriodId PeriodId() => new("period-1");

    private static TimesheetPeriodApprovalDecisionId PeriodDecisionId() => new("period-decision-1");

    private static TimesheetPeriodState SubmittedPeriodState(params TimeEntryId[] ids)
    {
        TimesheetPeriodState state = new();
        state.Apply(new TimesheetPeriodSubmitted(
            PeriodId(),
            Tenant(),
            Contributor(),
            Submitter(),
            SubmittedAtUtc(),
            TimesheetPeriodKind.Monthly,
            "2026-06",
            new DateOnly(2026, 6, 1),
            new DateOnly(2026, 6, 30),
            "UTC",
            ids,
            TimesheetPeriodApprovalState.Submitted));
        return state;
    }

    private static TimesheetPeriodSummaryReadModel FreshPeriodProjection(params TimeEntryId[] ids)
        => PeriodProjection(ProjectionFreshnessMetadata.Fresh, ids);

    private static TimesheetPeriodSummaryReadModel StalePeriodProjection(params TimeEntryId[] ids)
        => PeriodProjection(ProjectionFreshnessMetadata.Stale("period-checkpoint"), ids);

    private static TimesheetPeriodSummaryReadModel PeriodProjection(
        ProjectionFreshnessMetadata freshness,
        params TimeEntryId[] ids)
        => new(
            PeriodId(),
            Tenant(),
            Contributor(),
            Submitter(),
            SubmittedAtUtc(),
            TimesheetPeriodKind.Monthly,
            "2026-06",
            new DateOnly(2026, 6, 1),
            new DateOnly(2026, 6, 30),
            "UTC",
            ids,
            TimesheetPeriodApprovalState.Submitted,
            freshness)
        {
            EntrySummaries = ids.Select(static id => new TimesheetPeriodEntrySummary(
                id,
                TimeEntryApprovalState.Submitted,
                TimeEntryCorrectionState.None,
                TimeEntryLockState.Unlocked,
                ProjectionFreshnessMetadata.Fresh)).ToArray()
        };

    private static TimesheetPeriodSummaryReadModel EntryStalePeriodProjection(
        TimeEntryId staleEntryId,
        params TimeEntryId[] ids)
        => new(
            PeriodId(),
            Tenant(),
            Contributor(),
            Submitter(),
            SubmittedAtUtc(),
            TimesheetPeriodKind.Monthly,
            "2026-06",
            new DateOnly(2026, 6, 1),
            new DateOnly(2026, 6, 30),
            "UTC",
            ids,
            TimesheetPeriodApprovalState.Submitted,
            ProjectionFreshnessMetadata.Fresh)
        {
            EntrySummaries = ids.Select(id => new TimesheetPeriodEntrySummary(
                id,
                TimeEntryApprovalState.Submitted,
                TimeEntryCorrectionState.None,
                TimeEntryLockState.Unlocked,
                id == staleEntryId
                    ? ProjectionFreshnessMetadata.Stale("entry-checkpoint")
                    : ProjectionFreshnessMetadata.Fresh)).ToArray()
        };

    private static TimeEntryState RecordedState(
        TimeEntryId timeEntryId,
        DateOnly? serviceDate = null,
        PartyReference? contributor = null)
    {
        TimeEntryState state = new();
        state.Apply(new TimeEntryRecorded(
            timeEntryId,
            TimeEntryTargetReference.ForProject(Project()),
            contributor ?? Contributor(),
            ActivityId(),
            ActivityTypeScope.Tenant,
            serviceDate ?? new DateOnly(2026, 6, 19),
            60,
            BillableState.Billable,
            TimeEntryApprovalState.Draft,
            ContributorCategory.Employee,
            AiEffortMetrics.Unavailable));
        return state;
    }

    private static TimeEntryState SupersededSubmittedState(TimeEntryId timeEntryId)
    {
        TimeEntryState state = RejectedState(timeEntryId);
        state.Apply(new TimeEntryCorrected(
            timeEntryId,
            new TimeEntryCorrectionId("correction-1"),
            Tenant(),
            Submitter(),
            SubmittedAtUtc().AddHours(1),
            CorrectionValues(),
            CorrectionValues() with { DurationMinutes = 75 },
            new TimeEntryRejectionReason("Entry needs correction."),
            new TimeEntryApprovalDecisionId("decision-1"),
            TimeEntryApprovalState.Draft,
            TimeEntryCorrectionState.Corrected));
        state.Apply(new TimeEntrySubmitted(
            timeEntryId,
            Submitter(),
            Tenant(),
            SubmittedAtUtc().AddHours(2),
            new TimeEntrySubmissionId("submission-resubmitted"),
            TimeEntrySubmissionScope.SelectedEntries,
            TimeEntryApprovalState.Submitted));
        // Synthetic lock state has no sanctioned event producer; keep this command
        // authorization fixture independent of authoritative history validation.
        typeof(TimeEntryState).GetProperty(nameof(TimeEntryState.CorrectionState))!
            .SetValue(state, TimeEntryCorrectionState.Superseded);
        return state;
    }

    private static TimeEntryState SubmittedState(TimeEntryId timeEntryId, PartyReference? contributor = null)
    {
        TimeEntryState state = RecordedState(timeEntryId, contributor: contributor);
        state.Apply(new TimeEntrySubmitted(
            timeEntryId,
            Submitter(),
            Tenant(),
            SubmittedAtUtc(),
            new TimeEntrySubmissionId("submission-existing"),
            TimeEntrySubmissionScope.SelectedEntries,
            TimeEntryApprovalState.Submitted));
        return state;
    }

    private static TimeEntryState RejectedState(TimeEntryId timeEntryId)
    {
        TimeEntryState state = SubmittedState(timeEntryId);
        state.Apply(new TimeEntryRejected(
            timeEntryId,
            new PartyReference("approver-1"),
            Tenant(),
            SubmittedAtUtc().AddMinutes(30),
            new TimeEntryApprovalDecisionId("decision-1"),
            TimeEntryApprovalState.Rejected,
            new(
                ApprovalAuthorityAction.EntryRejection,
                ApprovalAuthoritySource.ProjectApprover,
                ApprovalAuthorityDecisionState.Allowed,
                "policy",
                "v1",
                ProjectionFreshnessMetadata.Fresh),
            TimeEntryApprovalScope.IndividualEntry,
            new TimeEntryRejectionReason("Entry needs correction.")));
        return state;
    }

    private static ActivityTypeCatalogReadModel FreshCatalog()
        => new(
            [
                new(
                    ActivityId(),
                    ActivityTypeScope.Tenant,
                    null,
                    "Delivery",
                    true,
                    BillableState.Billable)
            ],
            ProjectionFreshnessMetadata.Fresh)
        {
            ProjectPolicy = new(Tenant(), true, [])
        };

    private static ActivityTypeCatalogReadModel StaleCatalog()
        => FreshCatalog() with { ProjectionFreshness = ProjectionFreshnessMetadata.Stale("catalog-checkpoint") };

    private static TimeEntryCorrectionValues CorrectionValues()
        => new(
            TimeEntryTargetReference.ForProject(Project()),
            Contributor(),
            ActivityId(),
            new DateOnly(2026, 6, 19),
            60,
            BillableState.Billable,
            ContributorCategory.Employee,
            AiEffortMetrics.Unavailable);

    private static TimesheetsRequestContext Context()
        => new(Tenant(), Submitter(), "correlation-1");

    private static TenantReference Tenant() => new("tenant-1");

    private static PartyReference Contributor() => new("contributor-1");

    private static PartyReference OtherContributor() => new("contributor-2");

    private static PartyReference Submitter() => new("submitter-1");

    private static ProjectReference Project() => new("project-1");

    private static ActivityTypeId ActivityId() => new("activity-type-1");

    private static TenantTimesheetPeriodPolicy Policy() => new("UTC", DayOfWeek.Monday);

    private static DateTimeOffset SubmittedAtUtc() => new(2026, 6, 19, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset DecidedAtUtc() => new(2026, 6, 19, 13, 0, 0, TimeSpan.Zero);

    private static ApprovalAuthoritySourceAttribution AuthoritySource(ApprovalAuthorityAction action)
        => new(
            action,
            ApprovalAuthoritySource.ProjectApprover,
            ApprovalAuthorityDecisionState.Allowed,
            "timesheets.approval-authority.v1",
            "v1",
            ProjectionFreshnessMetadata.Fresh);
}
