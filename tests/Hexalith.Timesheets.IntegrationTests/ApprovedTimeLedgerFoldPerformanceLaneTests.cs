using System.Diagnostics;
using System.Globalization;

using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Queries.Reporting;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Projections;
using Hexalith.Timesheets.Projections.ApprovedTimeLedger;
using Hexalith.Timesheets.Projections.TimeEntries;

using Shouldly;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>Measures one synchronous Approved-Time Ledger page over supplied history.</summary>
public sealed class ApprovedTimeLedgerFoldPerformanceLaneTests(ITestOutputHelper output)
{
    private const string TenantId = "tenant-1";
    private const int Iterations = 5;
    private const int PageSize = 50;

    [Theory]
    [InlineData(60)]
    [InlineData(240)]
    [InlineData(960)]
    public void SuppliedHistoryPageRecordsMedianElapsedAndCallingThreadAllocation(int entryCount)
    {
        if (Environment.GetEnvironmentVariable("TIMESHEETS_PERF") != "1")
        {
            Assert.Skip("Set TIMESHEETS_PERF=1 to run the supplied-history ledger fold performance lane.");
        }

        IReadOnlyList<TimeEntryProjectionEvent> events = SeedEvents(entryCount);
        var checkpoint = new TimesheetsProjectionCheckpoint(
            TenantId, ApprovedTimeLedgerProjection.ProjectionName, events.Count, ProjectionFreshness.Fresh);
        var query = new QueryApprovedTimeLedger
        {
            BillableState = BillableState.Billable,
            CurrentRowsOnly = true,
            SortBy = TimeEntryQuerySortBy.TimeEntryId,
            PageSize = PageSize
        };
        var projection = new ApprovedTimeLedgerProjection();
        TimeEntryId[] expectedIds = [.. Enumerable.Range(1, PageSize).Select(EntryId)];
        double[] elapsedMilliseconds = new double[Iterations];
        long[] allocatedBytes = new long[Iterations];

        for (int i = 0; i < Iterations; i++)
        {
            AssertPage(projection.Project(TenantId, events, checkpoint, query), expectedIds);
        }

        for (int i = 0; i < Iterations; i++)
        {
            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            long startedAt = Stopwatch.GetTimestamp();
            ApprovedTimeLedgerReadModel page = projection.Project(TenantId, events, checkpoint, query);
            TimeSpan elapsed = Stopwatch.GetElapsedTime(startedAt);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            elapsedMilliseconds[i] = elapsed.TotalMilliseconds;
            allocatedBytes[i] = allocated;
            AssertPage(page, expectedIds);
        }

        Array.Sort(elapsedMilliseconds);
        Array.Sort(allocatedBytes);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{entryCount} entries | {events.Count} events | median {elapsedMilliseconds[Iterations / 2]:F4} ms | median {allocatedBytes[Iterations / 2]} bytes"));
    }

    private static void AssertPage(ApprovedTimeLedgerReadModel page, TimeEntryId[] expectedIds)
    {
        page.Items.Select(static row => row.TimeEntryId).ShouldBe(expectedIds);
        page.Items.ShouldAllBe(static row => row.RowState == ApprovedTimeLedgerRowState.Current);
        page.NextCursor.ShouldBe("b2Zmc2V0OjUw");
        page.CanUseForExport.ShouldBeTrue();
        page.ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Fresh);
    }

    private static IReadOnlyList<TimeEntryProjectionEvent> SeedEvents(int entryCount)
    {
        var events = new List<TimeEntryProjectionEvent>(entryCount * 3);
        var tenant = new TenantReference(TenantId);
        var contributor = new PartyReference("party-1");
        var activityType = new ActivityTypeId("activity-type-1");
        var submitter = new PartyReference("submitter-1");
        var approver = new PartyReference("approver-1");
        var project = TimeEntryTargetReference.ForProject(new ProjectReference("project-1"));
        var work = TimeEntryTargetReference.ForWork(new WorkReference("work-1"));
        var serviceDate = new DateOnly(2026, 6, 19);
        var submittedAt = new DateTimeOffset(2026, 6, 19, 12, 0, 0, TimeSpan.Zero);
        var approvedAt = submittedAt.AddHours(1);
        var authority = new ApprovalAuthoritySourceAttribution(
            ApprovalAuthorityAction.EntryApproval,
            ApprovalAuthoritySource.ProjectApprover,
            ApprovalAuthorityDecisionState.Allowed,
            "timesheets.approval-authority.v1",
            "v1",
            ProjectionFreshnessMetadata.Fresh);

        for (int index = 1; index <= entryCount; index++)
        {
            TimeEntryId id = EntryId(index);
            events.Add(new($"{id.Value}-record", 1, new TimeEntryRecorded(
                id, index % 2 == 0 ? project : work, contributor, activityType, ActivityTypeScope.Tenant,
                serviceDate, 30, BillableState.Billable, TimeEntryApprovalState.Draft,
                ContributorCategory.Employee, AiEffortMetrics.Unavailable), TenantId));
            events.Add(new($"{id.Value}-submit", 2, new TimeEntrySubmitted(
                id, submitter, tenant, submittedAt, new TimeEntrySubmissionId($"submission-{id.Value}"),
                TimeEntrySubmissionScope.SelectedEntries, TimeEntryApprovalState.Submitted), TenantId));
            events.Add(new($"{id.Value}-approve", 3, new TimeEntryApproved(
                id, approver, tenant, approvedAt, new TimeEntryApprovalDecisionId($"decision-{id.Value}"),
                TimeEntryApprovalState.Approved, authority, TimeEntryApprovalScope.IndividualEntry), TenantId));
        }

        return events;
    }

    private static TimeEntryId EntryId(int index)
        => new(string.Create(CultureInfo.InvariantCulture, $"time-entry-{index:D4}"));
}
