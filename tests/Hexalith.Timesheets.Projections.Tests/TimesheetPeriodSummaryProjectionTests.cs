using System.Text;

using Hexalith.EventStore.Contracts.Events;
using Hexalith.EventStore.Contracts.Security;
using Hexalith.Timesheets.Contracts.Events.MagicLinks;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Events.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Models.MagicLinks;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Projections;
using Hexalith.Timesheets.Projections.TimesheetPeriods;
using Hexalith.Timesheets.Server.MagicLinks;

using Shouldly;

namespace Hexalith.Timesheets.Projections.Tests;

public sealed class TimesheetPeriodSummaryProjectionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("tenant-2")]
    [InlineData("TENANT-1")]
    [InlineData("tenant-1 ")]
    public void PeriodRejectsMismatchedCheckpointTenantEvenWithoutIncludedEntries(string? checkpointTenant)
    {
        TimesheetPeriodProjectionEvent[][] histories =
        [
            [],
            [Event("m1", 1, PeriodSubmitted())],
            [Event("m1", 1, Recorded(new TimeEntryId("time-entry-1"))),
                Event("m2", 2, PeriodSubmitted(new TimeEntryId("time-entry-1")))]
        ];
        foreach (ProjectionFreshness freshness in Enum.GetValues<ProjectionFreshness>())
        {
            var checkpoint = new TimesheetsProjectionCheckpoint(
                checkpointTenant!, TimesheetPeriodSummaryProjection.ProjectionName, 2, freshness);
            foreach (TimesheetPeriodProjectionEvent[] events in histories)
            {
                Should.Throw<InvalidOperationException>(() => Projector().Project(
                    "tenant-1", PeriodId(), events, checkpoint));
            }
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("tenant-2")]
    public void PeriodRejectsUnscopedOrCrossTenantRecording(string? deliveryTenant)
    {
        TimeEntryId entry = new("time-entry-1");
        Should.Throw<InvalidOperationException>(() => Projector().Project(
            "tenant-1", PeriodId(),
            [Event("m1", 1, Recorded(entry)) with { TenantId = deliveryTenant },
                Event("m2", 2, PeriodSubmitted(entry))],
            FreshCheckpoint(2)));
    }

    [Fact]
    public void PeriodRejectsCrossTenantDecisionPayload()
    {
        TimeEntryId entry = new("time-entry-1");
        Should.Throw<InvalidOperationException>(() => Projector().Project(
            "tenant-1", PeriodId(),
            [Event("m1", 1, Recorded(entry)), Event("m2", 2, PeriodSubmitted(entry)),
                Event("m3", 3, PeriodApproved(entry) with { Tenant = new TenantReference("tenant-2") })],
            FreshCheckpoint(3)));
    }

    [Fact]
    public void EmptyPeriodRejectsCrossTenantEntryRejectionBeforePublishingSummary()
    {
        var entryId = new TimeEntryId("entry-outside-empty-period");
        Should.Throw<InvalidOperationException>(() => Projector().Project(
            "tenant-1", PeriodId(),
            [Event("m1", 1, PeriodSubmitted()),
                Event("m2", 2, EntryRejected(entryId) with { Tenant = new TenantReference("tenant-2") })],
            FreshCheckpoint(2)));
    }

    [Theory]
    [InlineData("used")]
    [InlineData("revoked")]
    [InlineData("expired")]
    public void EmptyPeriodRejectsCrossTenantNormalizedMagicLinkTerminal(string terminal)
    {
        var capabilityId = new MagicLinkCapabilityId("capability-outside-empty-period");
        var entryId = new TimeEntryId("entry-outside-empty-period");
        var otherTenant = new TenantReference("tenant-2");
        var source = new MagicLinkAuditMetadata("timesheets", "terminal");
        DateTimeOffset atUtc = new(2026, 6, 19, 13, 0, 0, TimeSpan.Zero);
        object payload = terminal switch
        {
            "used" => new StoredMagicLinkUsed(new MagicLinkConfirmationCapabilityUsed(
                capabilityId, otherTenant, Contributor(), entryId, atUtc, source)),
            "revoked" => new StoredMagicLinkRevoked(new MagicLinkConfirmationCapabilityRevoked(
                capabilityId, otherTenant, Approver(), atUtc, source) { TimeEntryId = entryId }),
            "expired" => new StoredMagicLinkExpired(new MagicLinkConfirmationCapabilityExpired(
                capabilityId, otherTenant, atUtc, source) { TimeEntryId = entryId }),
            _ => throw new ArgumentOutOfRangeException(nameof(terminal))
        };

        Should.Throw<InvalidOperationException>(() => Projector().Project(
            "tenant-1", PeriodId(), [Event("m1", 1, PeriodSubmitted()), Event("m2", 2, payload)],
            FreshCheckpoint(2)));
    }

    [Fact]
    public void ProjectionReplaysPeriodAndEntryEvidenceWithSeparateStates()
    {
        TimeEntryId draft = new("time-entry-1");
        TimeEntryId submitted = new("time-entry-2");

        TimesheetPeriodSummaryReadModel? model = Projector().Project(
            "tenant-1",
            PeriodId(),
            [
                Event("m4", 4, PeriodSubmitted(draft, submitted)),
                Event("m1", 1, Recorded(draft)),
                Event("m2", 1, Recorded(submitted)),
                Event("m3", 2, EntrySubmitted(submitted))
            ],
            FreshCheckpoint(4));

        model.ShouldNotBeNull();
        model.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Unknown);
        model.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        model.ReviewStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        model.ProjectedPeriodState.ShouldBe(TimesheetPeriodApprovalState.Submitted);
        model.PeriodKind.ShouldBe(TimesheetPeriodKind.Monthly);
        model.PeriodKey.ShouldBe("2026-06");
        model.EntrySummaries.Count.ShouldBe(2);
        model.EntrySummaries.Single(item => item.TimeEntryId == draft)
            .ApprovalState.ShouldBe(TimeEntryApprovalState.Draft);
        model.EntrySummaries.Single(item => item.TimeEntryId == submitted)
            .ApprovalState.ShouldBe(TimeEntryApprovalState.Submitted);
        model.ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Fresh);
        model.ProjectionFreshness.Cursor.ShouldBe("4");
        model.EntrySummaries.Single(item => item.TimeEntryId == draft).ProjectionFreshness.Cursor.ShouldBe("entry:1");
        model.EntrySummaries.Single(item => item.TimeEntryId == submitted).ProjectionFreshness.Cursor.ShouldBe("entry:2");
        model.IncompleteEntryEvidenceIds.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(ProjectionFreshness.Rebuilding, ProjectionFreshnessState.Rebuilding)]
    [InlineData(ProjectionFreshness.Unavailable, ProjectionFreshnessState.Unavailable)]
    [InlineData(ProjectionFreshness.Unknown, ProjectionFreshnessState.Unknown)]
    [InlineData(ProjectionFreshness.Degraded, ProjectionFreshnessState.Degraded)]
    public void UnusableCheckpointDoesNotPublishEntryCursor(ProjectionFreshness checkpoint, ProjectionFreshnessState expected)
    {
        TimeEntryId entry = new("entry-1");
        var model = Projector().Project("tenant-1", PeriodId(),
            [Event("recorded", 1, Recorded(entry)), Event("period", 2, PeriodSubmitted(entry))],
            FreshCheckpoint(2) with { Freshness = checkpoint }).ShouldNotBeNull();

        model.ProjectionFreshness.State.ShouldBe(expected);
        model.ProjectionFreshness.Cursor.ShouldBeNull();
        var summary = model.EntrySummaries.ShouldHaveSingleItem();
        summary.ProjectionFreshness.State.ShouldBe(expected);
        summary.ProjectionFreshness.Cursor.ShouldBeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReasonFreeRejectionMarkerFillsOnlyItsOwnerSequence(bool hasProtectionMetadata)
    {
        TimeEntryId entry = new("entry-1");
        TimeEntryId sibling = new("entry-2");
        string? protection = hasProtectionMetadata
            ? EventStorePayloadProtectionMetadataCarrier.Serialize(EventStorePayloadProtectionMetadata.Unprotected()) : null;
        var model = Projector().Project("tenant-1", PeriodId(),
            [Event("recorded", 1, Recorded(entry)), Event("sibling-recorded", 1, Recorded(sibling)),
                Event("rejection", 2, Marker(MarkerMetadata(entry), "{}", protection)),
                Event("submitted", 3, EntrySubmitted(entry)), Event("period", 2, PeriodSubmitted(entry, sibling))],
            FreshCheckpoint(3)).ShouldNotBeNull();

        model.IncompleteEntryEvidenceIds.ShouldBeEmpty();
        var summaries = model.EntrySummaries.ToDictionary(item => item.TimeEntryId);
        summaries[entry].ApprovalState.ShouldBe(TimeEntryApprovalState.Submitted);
        summaries[entry].ProjectionFreshness.Cursor.ShouldBe("entry:3");
        summaries[sibling].ApprovalState.ShouldBe(TimeEntryApprovalState.Draft);
        summaries[sibling].ProjectionFreshness.Cursor.ShouldBe("entry:1");
    }

    [Theory]
    [InlineData("nonempty", false)]
    [InlineData("nonempty", true)]
    [InlineData("different-owner", false)]
    [InlineData("different-owner", true)]
    public void DuplicateMessageCannotHideAnIncompatibleRejectionMarker(string conflict, bool reverse)
    {
        TimeEntryId entry = new("entry-1");
        var metadata = MarkerMetadata(entry);
        var valid = Event("rejection", 2, Marker(metadata));
        var invalid = Event("rejection", 2, conflict == "nonempty"
            ? Marker(metadata, "{\"reason\":\"private\"}")
            : Marker(metadata with { AggregateId = "other-owner" }));
        TimesheetPeriodProjectionEvent[] deliveries = reverse ? [invalid, valid] : [valid, invalid];

        var exception = Should.Throw<InvalidOperationException>(() => Projector().Project("tenant-1", PeriodId(),
            [Event("recorded", 1, Recorded(entry)), .. deliveries, Event("submitted", 3, EntrySubmitted(entry)),
                Event("period", 2, PeriodSubmitted(entry))], FreshCheckpoint(3)));
        exception.Message.ShouldBe(conflict == "nonempty"
            ? "Time Entry rejection envelope does not contain a reason-free marker."
            : "Time Entry rejection message has conflicting deliveries.");
    }

    [Fact]
    public void ExactDuplicateRejectionMarkersContributeOnlyOneSequence()
    {
        TimeEntryId entry = new("entry-1");
        var metadata = MarkerMetadata(entry);
        var model = Projector().Project("tenant-1", PeriodId(),
            [Event("recorded", 1, Recorded(entry)), Event("rejection", 2, Marker(metadata)),
                Event("rejection", 2, Marker(metadata)), Event("submitted", 3, EntrySubmitted(entry)),
                Event("period", 2, PeriodSubmitted(entry))], FreshCheckpoint(3)).ShouldNotBeNull();

        model.IncompleteEntryEvidenceIds.ShouldBeEmpty();
        model.EntrySummaries.ShouldHaveSingleItem().ProjectionFreshness.Cursor.ShouldBe("entry:3");
    }

    [Fact]
    public void RejectionWithoutEventStoreEnvelopeCannotFillAnOwnerSequence()
    {
        TimeEntryId entry = new("entry-1");
        var model = Projector().Project("tenant-1", PeriodId(),
            [Event("recorded", 1, Recorded(entry)), Event("rejection", 2, new MagicLinkCommitRejected()),
                Event("submitted", 3, EntrySubmitted(entry)), Event("period", 2, PeriodSubmitted(entry))],
            FreshCheckpoint(3)).ShouldNotBeNull();

        model.IncompleteEntryEvidenceIds.ShouldBe([entry]);
        model.EntrySummaries.ShouldHaveSingleItem().ProjectionFreshness.Cursor.ShouldBeNull();
    }

    [Theory]
    [InlineData("tenant")]
    [InlineData("domain")]
    [InlineData("sequence")]
    [InlineData("message")]
    [InlineData("aggregate")]
    [InlineData("metadata-version")]
    [InlineData("payload-version")]
    [InlineData("format")]
    public void RejectsMarkerWithIncompatibleEnvelopeProvenance(string invalidField)
    {
        TimeEntryId entry = new("entry-1");
        var metadata = MarkerMetadata(entry);
        metadata = invalidField switch
        {
            "tenant" => metadata with { TenantId = "tenant-2" },
            "domain" => metadata with { Domain = "other-domain" },
            "sequence" => MarkerMetadata(entry, sequence: 3),
            "message" => MarkerMetadata(entry, messageId: "different-message"),
            "aggregate" => metadata with { AggregateId = null! },
            "metadata-version" => MarkerMetadata(entry, version: 2),
            "payload-version" => metadata with { PayloadVersion = 2 },
            "format" => metadata with { SerializationFormat = "binary" },
            _ => throw new ArgumentOutOfRangeException(nameof(invalidField))
        };

        AssertInvalidMarker(entry, Marker(metadata)).Message
            .ShouldBe("Time Entry rejection envelope does not match the delivered evidence.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-json")]
    [InlineData("{\"state\":\"Protected\",\"metadataVersion\":1,\"scheme\":\"example\"}")]
    [InlineData("{\"state\":\"ProviderOpaque\",\"metadataVersion\":1}")]
    [InlineData("{\"state\":\"Unprotected\",\"metadataVersion\":2}")]
    public void RejectsMarkerWithoutRecognizedUnprotectedPayload(string protection)
    {
        TimeEntryId entry = new("entry-1");

        AssertInvalidMarker(entry, Marker(MarkerMetadata(entry), "{}", protection)).Message
            .ShouldBe("Time Entry rejection envelope does not match the delivered evidence.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"reason\":\"protected text\"}")]
    public void NormalizesMarkerPayloadFailuresWithoutRetainingThePayload(string payload)
    {
        TimeEntryId entry = new("entry-1");
        var exception = AssertInvalidMarker(entry, Marker(MarkerMetadata(entry), payload));

        exception.Message.ShouldBe("Time Entry rejection envelope does not contain a reason-free marker.");
        exception.InnerException.ShouldBeNull();
    }

    [Fact]
    public void FreshCheckpointCannotCertifyAnEntryHistoryWithASequenceGap()
    {
        TimeEntryId entry = new("entry-with-gap");
        var model = Projector().Project("tenant-1", PeriodId(),
            [Event("record", 1, Recorded(entry)), Event("submit", 3, EntrySubmitted(entry)),
                Event("period", 2, PeriodSubmitted(entry))], FreshCheckpoint(100)).ShouldNotBeNull();

        model.IncompleteEntryEvidenceIds.ShouldBe([entry]);
        model.ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Rebuilding);
        var summary = model.EntrySummaries.ShouldHaveSingleItem();
        summary.ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Rebuilding);
        summary.ProjectionFreshness.Cursor.ShouldBeNull();
    }

    [Fact]
    public void ProjectionDeduplicatesDuplicateDeliveryByMessageId()
    {
        TimeEntryId entryId = new("time-entry-1");
        TimesheetPeriodProjectionEvent period = Event("m2", 2, PeriodSubmitted(entryId));

        TimesheetPeriodSummaryReadModel? model = Projector().Project(
            "tenant-1",
            PeriodId(),
            [
                Event("m1", 1, Recorded(entryId)),
                period,
                period
            ],
            FreshCheckpoint(2));

        model.ShouldNotBeNull();
        model.IncludedTimeEntryIds.ShouldHaveSingleItem().ShouldBe(entryId);
        model.EntrySummaries.ShouldHaveSingleItem().TimeEntryId.ShouldBe(entryId);
    }

    [Fact]
    public void ProjectionMarksRebuildingWhenPeriodArrivesBeforeEntryEvidence()
    {
        TimeEntryId missing = new("time-entry-1");

        TimesheetPeriodSummaryReadModel? model = Projector().Project(
            "tenant-1",
            PeriodId(),
            [Event("m1", 1, PeriodSubmitted(missing))],
            FreshCheckpoint(1));

        model.ShouldNotBeNull();
        model.ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Rebuilding);
        model.IncompleteEntryEvidenceIds.ShouldBe([missing]);
        model.EntrySummaries.ShouldBeEmpty();
    }

    [Fact]
    public void ProjectionAppliesPeriodApprovalWithoutFlatteningEntryLockStateSource()
    {
        TimeEntryId entryId = new("time-entry-1");

        TimesheetPeriodSummaryReadModel? model = Projector().Project(
            "tenant-1",
            PeriodId(),
            [
                Event("m1", 1, Recorded(entryId)),
                Event("m2", 2, EntrySubmitted(entryId)),
                Event("m3", 3, EntryApproved(entryId)),
                Event("m4", 4, PeriodSubmitted(entryId)),
                Event("m5", 5, PeriodApproved(entryId))
            ],
            FreshCheckpoint(5));

        model.ShouldNotBeNull();
        model.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Unknown);
        model.ProjectedPeriodState.ShouldBe(TimesheetPeriodApprovalState.Approved);
        model.ProjectedPeriodDecision.ShouldNotBeNull();
        model.ProjectedPeriodDecision.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Approved);
        model.ProjectedPeriodDecision.AuthoritySource.Action.ShouldBe(ApprovalAuthorityAction.PeriodApproval);
        model.ProjectedPeriodDecision!.AffectedTimeEntryIds.ShouldBe([entryId]);
        model.AffectedEntryIds.ShouldBeEmpty();
        model.PeriodDecision.ShouldBeNull();
        TimesheetPeriodEntrySummary entry = model.EntrySummaries.ShouldHaveSingleItem();
        entry.ApprovalState.ShouldBe(TimeEntryApprovalState.Approved);
        entry.LockState.ShouldBe(TimeEntryLockState.LockedFromDirectEdit);
    }

    [Fact]
    public void ProjectionAppliesPeriodRejectionWithSelectedEntryReasonsAndSeparateEntryState()
    {
        TimeEntryId rejectedEntry = new("time-entry-1");
        TimeEntryId submittedEntry = new("time-entry-2");

        TimesheetPeriodSummaryReadModel? model = Projector().Project(
            "tenant-1",
            PeriodId(),
            [
                Event("m1", 1, Recorded(rejectedEntry)),
                Event("m2", 1, Recorded(submittedEntry)),
                Event("m3", 2, EntrySubmitted(rejectedEntry)),
                Event("m4", 2, EntrySubmitted(submittedEntry)),
                Event("m5", 3, EntryRejected(rejectedEntry)),
                Event("m6", 6, PeriodSubmitted(rejectedEntry, submittedEntry)),
                Event("m7", 7, PeriodRejected(rejectedEntry))
            ],
            FreshCheckpoint(7));

        model.ShouldNotBeNull();
        model.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Unknown);
        model.ProjectedPeriodState.ShouldBe(TimesheetPeriodApprovalState.Rejected);
        model.ProjectedPeriodDecision.ShouldNotBeNull();
        model.ProjectedPeriodDecision.PeriodRejectionReason.ShouldNotBeNull().Value.ShouldBe("Period contains entries needing correction.");
        model.ProjectedPeriodDecision.RejectedEntries.ShouldHaveSingleItem().Reason.Value.ShouldBe("Missing customer evidence.");
        model.EntrySummaries.Single(entry => entry.TimeEntryId == rejectedEntry)
            .ApprovalState.ShouldBe(TimeEntryApprovalState.Rejected);
        model.EntrySummaries.Single(entry => entry.TimeEntryId == submittedEntry)
            .ApprovalState.ShouldBe(TimeEntryApprovalState.Submitted);
    }

    [Fact]
    public void ProjectionDeduplicatesDuplicatePeriodDecisionDelivery()
    {
        TimeEntryId entryId = new("time-entry-1");
        TimesheetPeriodProjectionEvent decision = Event("m5", 5, PeriodApproved(entryId));

        TimesheetPeriodSummaryReadModel? model = Projector().Project(
            "tenant-1",
            PeriodId(),
            [
                Event("m1", 1, Recorded(entryId)),
                Event("m2", 2, EntrySubmitted(entryId)),
                Event("m3", 3, EntryApproved(entryId)),
                Event("m4", 4, PeriodSubmitted(entryId)),
                decision,
                decision
            ],
            FreshCheckpoint(5));

        model.ShouldNotBeNull();
        model.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Unknown);
        model.ProjectedPeriodState.ShouldBe(TimesheetPeriodApprovalState.Approved);
        model.ProjectedPeriodDecision.ShouldNotBeNull();
        model.ProjectedPeriodDecision!.AffectedTimeEntryIds.ShouldBe([entryId]);
        model.AffectedEntryIds.ShouldBeEmpty();
        model.PeriodDecision.ShouldBeNull();
    }

    [Fact]
    public void ProjectionKeepsRebuildingWhenPeriodDecisionArrivesBeforeEntryEvidence()
    {
        TimeEntryId missing = new("time-entry-1");

        TimesheetPeriodSummaryReadModel? model = Projector().Project(
            "tenant-1",
            PeriodId(),
            [
                Event("m1", 1, PeriodSubmitted(missing)),
                Event("m2", 2, PeriodApproved(missing))
            ],
            FreshCheckpoint(2));

        model.ShouldNotBeNull();
        model.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Unknown);
        model.ProjectedPeriodState.ShouldBe(TimesheetPeriodApprovalState.Approved);
        model.ProjectedPeriodDecision.ShouldNotBeNull();
        model.ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Rebuilding);
        model.IncompleteEntryEvidenceIds.ShouldBe([missing]);
    }

    private static TimesheetPeriodSummaryProjection Projector() => new();

    private static TimesheetPeriodProjectionEvent Event(string messageId, long sequence, object payload)
        => new(messageId, sequence, payload, "tenant-1");

    private static EventMetadata MarkerMetadata(TimeEntryId entry, string messageId = "rejection", long sequence = 2, int version = 1)
        => new(messageId, entry.Value, "timesheets", "tenant-1", "timesheets", sequence, sequence,
            new DateTimeOffset(2026, 6, 19, 12, 0, 0, TimeSpan.Zero), "correlation-1", "command-1", "actor-1",
            "1.0.0", typeof(MagicLinkCommitRejected).FullName!, version, "JSON");

    private static EventEnvelope Marker(EventMetadata metadata, string payload = "{}", string? protection = null)
        => new(metadata, Encoding.UTF8.GetBytes(payload), protection is null ? null : new Dictionary<string, string>
        {
            [EventStorePayloadProtectionMetadataCarrier.ExtensionKey] = protection
        });

    private static InvalidOperationException AssertInvalidMarker(TimeEntryId entry, EventEnvelope marker)
        => Should.Throw<InvalidOperationException>(() => Projector().Project("tenant-1", PeriodId(),
            [Event("recorded", 1, Recorded(entry)), Event("rejection", 2, marker),
                Event("submitted", 3, EntrySubmitted(entry)), Event("period", 2, PeriodSubmitted(entry))], FreshCheckpoint(3)));

    private static TimesheetPeriodSubmitted PeriodSubmitted(params TimeEntryId[] ids)
        => new(
            PeriodId(),
            Tenant(),
            Contributor(),
            Submitter(),
            new DateTimeOffset(2026, 6, 19, 12, 0, 0, TimeSpan.Zero),
            TimesheetPeriodKind.Monthly,
            "2026-06",
            new DateOnly(2026, 6, 1),
            new DateOnly(2026, 6, 30),
            "UTC",
            ids,
            TimesheetPeriodApprovalState.Submitted);

    private static TimeEntryRecorded Recorded(TimeEntryId timeEntryId)
        => new(
            timeEntryId,
            TimeEntryTargetReference.ForProject(Project()),
            Contributor(),
            ActivityId(),
            ActivityTypeScope.Tenant,
            new DateOnly(2026, 6, 19),
            60,
            BillableState.Billable,
            TimeEntryApprovalState.Draft,
            ContributorCategory.Employee,
            AiEffortMetrics.Unavailable);

    private static TimeEntrySubmitted EntrySubmitted(TimeEntryId timeEntryId)
        => new(
            timeEntryId,
            Submitter(),
            Tenant(),
            new DateTimeOffset(2026, 6, 19, 12, 0, 0, TimeSpan.Zero),
            new TimeEntrySubmissionId("submission-1"),
            TimeEntrySubmissionScope.TimesheetPeriod,
            TimeEntryApprovalState.Submitted);

    private static TimeEntryApproved EntryApproved(TimeEntryId timeEntryId)
        => new(
            timeEntryId,
            Approver(),
            Tenant(),
            new DateTimeOffset(2026, 6, 19, 13, 0, 0, TimeSpan.Zero),
            new TimeEntryApprovalDecisionId("period-decision-1"),
            TimeEntryApprovalState.Approved,
            AuthoritySource(ApprovalAuthorityAction.PeriodApproval),
            TimeEntryApprovalScope.TimesheetPeriod);

    private static TimeEntryRejected EntryRejected(TimeEntryId timeEntryId)
        => new(
            timeEntryId,
            Approver(),
            Tenant(),
            new DateTimeOffset(2026, 6, 19, 13, 0, 0, TimeSpan.Zero),
            new TimeEntryApprovalDecisionId("period-decision-1"),
            TimeEntryApprovalState.Rejected,
            AuthoritySource(ApprovalAuthorityAction.PeriodRejection),
            TimeEntryApprovalScope.TimesheetPeriod,
            new TimeEntryRejectionReason("Missing customer evidence."));

    private static TimesheetPeriodApproved PeriodApproved(params TimeEntryId[] ids)
        => new(
            PeriodId(),
            Tenant(),
            Contributor(),
            Approver(),
            new DateTimeOffset(2026, 6, 19, 13, 0, 0, TimeSpan.Zero),
            new TimesheetPeriodApprovalDecisionId("period-decision-1"),
            TimesheetPeriodApprovalState.Approved,
            AuthoritySource(ApprovalAuthorityAction.PeriodApproval),
            ids);

    private static TimesheetPeriodRejected PeriodRejected(params TimeEntryId[] ids)
        => new(
            PeriodId(),
            Tenant(),
            Contributor(),
            Approver(),
            new DateTimeOffset(2026, 6, 19, 13, 0, 0, TimeSpan.Zero),
            new TimesheetPeriodApprovalDecisionId("period-decision-1"),
            TimesheetPeriodApprovalState.Rejected,
            AuthoritySource(ApprovalAuthorityAction.PeriodRejection),
            ids,
            new TimesheetPeriodRejectionReason("Period contains entries needing correction."),
            ids.Select(static id => new TimesheetPeriodSelectedEntryRejectionEvidence(
                id,
                new TimeEntryRejectionReason("Missing customer evidence."))).ToArray());

    private static TimesheetsProjectionCheckpoint FreshCheckpoint(long sequence)
        => new("tenant-1", TimesheetPeriodSummaryProjection.ProjectionName, sequence, ProjectionFreshness.Fresh);

    private static TimesheetPeriodId PeriodId() => new("period-1");

    private static TenantReference Tenant() => new("tenant-1");

    private static PartyReference Contributor() => new("contributor-1");

    private static PartyReference Submitter() => new("submitter-1");

    private static PartyReference Approver() => new("approver-1");

    private static ProjectReference Project() => new("project-1");

    private static ActivityTypeId ActivityId() => new("activity-type-1");

    private static ApprovalAuthoritySourceAttribution AuthoritySource(ApprovalAuthorityAction action)
        => new(
            action,
            ApprovalAuthoritySource.ProjectApprover,
            ApprovalAuthorityDecisionState.Allowed,
            "timesheets.approval-authority.v1",
            "v1",
            ProjectionFreshnessMetadata.Fresh);
}
