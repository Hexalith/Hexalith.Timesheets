using System.Text.Json;
using System.Text.Json.Nodes;

using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.Client.Queries;
using Hexalith.EventStore.Contracts.Projections;
using Hexalith.EventStore.DomainService;
using Hexalith.EventStore.Testing.Fakes;
using Hexalith.Timesheets.Contracts.Events.MagicLinks;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Models.MagicLinks;
using Hexalith.Timesheets.Contracts.Policies;
using Hexalith.Timesheets.Contracts.Queries.Reporting;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Projections;
using Hexalith.Timesheets.Projections.ApprovedTimeLedger;
using Hexalith.Timesheets.Projections.TimeEntries;
using Hexalith.Timesheets.ReadModels.ApprovedTimeLedger;
using Hexalith.Timesheets.ReadModels.TimeEntries;
using Hexalith.Timesheets.Server.ApprovedTimeLedger;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.Policies;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;

using Shouldly;

namespace Hexalith.Timesheets.Projections.Tests;

public sealed class ApprovedTimeLedgerProjectionTests
{
    private const string LedgerTenant = "tenant-1";
    private const string LedgerEntry = "time-entry-1";
    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web);
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Withholds the snapshot when it or any lineage item identifies a foreign tenant.</summary>
    [Theory]
    [InlineData("snapshot")]
    [InlineData("approval")]
    [InlineData("approved-correction")]
    [InlineData("correction")]
    public async Task DeliveredReaderRefusesForeignTenantEvidence(string foreign)
    {
        var store = new InMemoryReadModelStore();
        var coordinator = new SharedProjectionEpochCoordinator(store, store);
        var handler = new ApprovedTimeLedgerProjectionHandler(store);
        ApprovedTimeLedgerSnapshot snapshot = await LedgerSnapshotAsync(handler);
        TimeEntryEvidenceReadModel evidence = TimeEntryEvidenceCompactStorage.Unpack(snapshot.Owners[LedgerEntry]);
        var reader = new ProjectionBackedApprovedTimeLedgerReader(coordinator,
            new QueryCursorCodec(new EphemeralDataProtectionProvider(), "ledger-test"), TimesheetsEvidencePolicyOptions.FailClosedDefault);
        SharedProjectionScope scope = handler.CreateScope(LedgerTenant);
        await PublishSnapshotAsync(coordinator, scope, snapshot, "healthy-ledger");
        TimesheetsRequestContext context = TimesheetsRequestContext.ForProjectWorkflow(new(LedgerTenant), Contributor(), "ledger-test");
        QueryApprovedTimeLedger query = new() { IncludeSupersededRows = true };
        (await reader.QueryAsync(context, query, Cancellation)).ShouldNotBeNull().Items.Count.ShouldBe(2);

        var tenant = new TenantReference("different-tenant");
        TimeEntryApprovedCorrectionEvidence original = evidence.ApprovedCorrection.ShouldNotBeNull();
        evidence = foreign switch
        {
            "approval" => evidence with { ApprovalDecision = evidence.ApprovalDecision.ShouldNotBeNull() with { Tenant = tenant } },
            "approved-correction" => evidence with { ApprovedCorrection = original with { Tenant = tenant } },
            "correction" => evidence with
            {
                Correction = new(evidence.TimeEntryId, new("rejected-correction"), original.CorrectedBy, tenant,
                    original.CorrectedAtUtc, new("Rejection"), new("rejected-decision"), original.PreviousValues,
                    original.CorrectedValues, original.CorrectionState)
            },
            _ => evidence
        };
        snapshot.Owners[LedgerEntry] = TimeEntryEvidenceCompactStorage.Pack(evidence);
        if (foreign == "snapshot")
        {
            snapshot = snapshot with { TenantId = tenant.TenantId };
        }

        await PublishSnapshotAsync(coordinator, scope, snapshot, "foreign-ledger");
        (await reader.QueryAsync(context, query, Cancellation)).ShouldBeNull();
        if (foreign == "snapshot")
        {
            (await reader.IsDeliveryAvailableAsync(context, Cancellation)).ShouldBeFalse();
        }
    }

    /// <summary>Withholds the snapshot when an owner key or lineage item identifies another entry.</summary>
    [Theory]
    [InlineData("owner-key")]
    [InlineData("approval-entry")]
    [InlineData("approved-correction-entry")]
    [InlineData("correction-entry")]
    public async Task DeliveredReaderRefusesMismatchedOwnerOrLineageEntryId(string mismatch)
    {
        var store = new InMemoryReadModelStore();
        var coordinator = new SharedProjectionEpochCoordinator(store, store);
        var handler = new ApprovedTimeLedgerProjectionHandler(store);
        ApprovedTimeLedgerSnapshot snapshot = await LedgerSnapshotAsync(handler);
        TimeEntryEvidenceReadModel evidence = TimeEntryEvidenceCompactStorage.Unpack(snapshot.Owners[LedgerEntry]);
        var reader = new ProjectionBackedApprovedTimeLedgerReader(coordinator,
            new QueryCursorCodec(new EphemeralDataProtectionProvider(), "ledger-test"), TimesheetsEvidencePolicyOptions.FailClosedDefault);
        SharedProjectionScope scope = handler.CreateScope(LedgerTenant);
        TimesheetsRequestContext context = TimesheetsRequestContext.ForProjectWorkflow(new(LedgerTenant), Contributor(), "ledger-test");
        QueryApprovedTimeLedger query = new() { IncludeSupersededRows = true };

        var otherEntry = new TimeEntryId("different-entry");
        TimeEntryApprovedCorrectionEvidence original = evidence.ApprovedCorrection.ShouldNotBeNull();
        if (mismatch == "owner-key")
        {
            snapshot.Owners[otherEntry.Value] = snapshot.Owners[LedgerEntry];
            snapshot.Owners.Remove(LedgerEntry);
        }
        else
        {
            evidence = mismatch switch
            {
                "approval-entry" => evidence with { ApprovalDecision = evidence.ApprovalDecision.ShouldNotBeNull() with { TimeEntryId = otherEntry } },
                "approved-correction-entry" => evidence with { ApprovedCorrection = original with { TimeEntryId = otherEntry } },
                "correction-entry" => evidence with
                {
                    Correction = new(otherEntry, new("rejected-correction"), original.CorrectedBy, new(LedgerTenant),
                        original.CorrectedAtUtc, new("Rejection"), new("rejected-decision"), original.PreviousValues,
                        original.CorrectedValues, original.CorrectionState)
                },
                _ => throw new ArgumentOutOfRangeException(nameof(mismatch))
            };
            snapshot.Owners[LedgerEntry] = TimeEntryEvidenceCompactStorage.Pack(evidence);
        }

        await PublishSnapshotAsync(coordinator, scope, snapshot, "mismatched-entry-ledger");
        (await reader.QueryAsync(context, query, Cancellation)).ShouldBeNull();
    }

    /// <summary>Excludes approved Work-target owners from Project workflow ledger reads.</summary>
    [Fact]
    public async Task DeliveredReaderExcludesApprovedWorkTargetRows()
    {
        const string workEntry = "work-entry-1";
        const string crossTargetEntry = "work-to-project-entry-1";
        var store = new InMemoryReadModelStore();
        var coordinator = new SharedProjectionEpochCoordinator(store, store);
        var handler = new ApprovedTimeLedgerProjectionHandler(store);
        ApprovedTimeLedgerSnapshot snapshot = await LedgerSnapshotAsync(handler);
        TimeEntryEvidenceReadModel projectEvidence = TimeEntryEvidenceCompactStorage.Unpack(snapshot.Owners[LedgerEntry]);
        var workId = new TimeEntryId(workEntry);
        TimeEntryEvidenceReadModel workEvidence = projectEvidence with
        {
            TimeEntryId = workId,
            Target = TimeEntryTargetReference.ForWork(new WorkReference("work-1")),
            ApprovalDecision = projectEvidence.ApprovalDecision.ShouldNotBeNull() with { TimeEntryId = workId },
            ApprovedCorrection = null
        };
        snapshot.Owners[workEntry] = TimeEntryEvidenceCompactStorage.Pack(workEvidence);

        var crossTargetId = new TimeEntryId(crossTargetEntry);
        TimeEntryApprovedCorrectionEvidence originalCorrection = projectEvidence.ApprovedCorrection.ShouldNotBeNull();
        TimeEntryEvidenceReadModel crossTargetEvidence = projectEvidence with
        {
            TimeEntryId = crossTargetId,
            ApprovalDecision = projectEvidence.ApprovalDecision with { TimeEntryId = crossTargetId },
            ApprovedCorrection = originalCorrection with
            {
                TimeEntryId = crossTargetId,
                PreviousValues = originalCorrection.PreviousValues with
                {
                    Target = TimeEntryTargetReference.ForWork(new WorkReference("work-2"))
                }
            }
        };
        snapshot.Owners[crossTargetEntry] = TimeEntryEvidenceCompactStorage.Pack(crossTargetEvidence);

        var reader = new ProjectionBackedApprovedTimeLedgerReader(coordinator,
            new QueryCursorCodec(new EphemeralDataProtectionProvider(), "ledger-test"), TimesheetsEvidencePolicyOptions.FailClosedDefault);
        SharedProjectionScope scope = handler.CreateScope(LedgerTenant);
        await PublishSnapshotAsync(coordinator, scope, snapshot, "mixed-target-ledger");
        TimesheetsRequestContext context = TimesheetsRequestContext.ForProjectWorkflow(new(LedgerTenant), Contributor(), "ledger-test");

        ApprovedTimeLedgerReadModel page = (await reader.QueryAsync(
            context, new QueryApprovedTimeLedger { IncludeSupersededRows = true }, Cancellation)).ShouldNotBeNull();
        page.Items.Count.ShouldBe(3);
        page.Items.ShouldAllBe(row => row.Target.TargetKind == TimeEntryTargetKind.Project);
        page.Items.Count(row => row.TimeEntryId.Value == LedgerEntry).ShouldBe(2);
        page.Items.Single(row => row.TimeEntryId.Value == crossTargetEntry).RowState.ShouldBe(ApprovedTimeLedgerRowState.Current);
        page.Items.ShouldNotContain(row => row.TimeEntryId.Value == workEntry);
        (await reader.QueryAsync(context, new QueryApprovedTimeLedger { Work = new WorkReference("work-1") }, Cancellation)).ShouldBeNull();
    }

    /// <summary>Verifies the reader's default limit, 500-row cap, next page and tamper handling.</summary>
    [Fact]
    public async Task DeliveredReaderEnforcesPageLimitAndAuthenticatesCursor()
    {
        var store = new InMemoryReadModelStore();
        var coordinator = new SharedProjectionEpochCoordinator(store, store);
        var handler = new ApprovedTimeLedgerProjectionHandler(store);
        ApprovedTimeLedgerSnapshot snapshot = await LedgerSnapshotAsync(handler);
        SharedProjectionScope scope = handler.CreateScope(LedgerTenant);
        await PublishSnapshotAsync(coordinator, scope, snapshot, "paging-ledger");
        SeedLargeSelectedSnapshot(store, scope, snapshot);
        var reader = new ProjectionBackedApprovedTimeLedgerReader(coordinator,
            new QueryCursorCodec(new EphemeralDataProtectionProvider(), "ledger-test"), TimesheetsEvidencePolicyOptions.FailClosedDefault);
        TimesheetsRequestContext context = TimesheetsRequestContext.ForProjectWorkflow(new(LedgerTenant), Contributor(), "ledger-test");
        (await reader.QueryAsync(context, new(), Cancellation)).ShouldNotBeNull().Items.Count.ShouldBe(50);
        var query = new QueryApprovedTimeLedger { PageSize = 900, SortBy = TimeEntryQuerySortBy.TimeEntryId };
        ApprovedTimeLedgerReadModel first = (await reader.QueryAsync(context, query, Cancellation)).ShouldNotBeNull();
        first.Items.Count.ShouldBe(500);
        first.NextCursor.ShouldNotBeNullOrWhiteSpace();
        string cursor = first.NextCursor!;
        ApprovedTimeLedgerReadModel second = (await reader.QueryAsync(context, query with { Cursor = cursor }, Cancellation)).ShouldNotBeNull();
        second.Items.ShouldHaveSingleItem().TimeEntryId.Value.ShouldBe("time-entry-500");
        second.NextCursor.ShouldBeNull();
        string tampered = (cursor[0] == 'A' ? 'B' : 'A') + cursor[1..];
        (await reader.QueryAsync(context, query with { Cursor = tampered }, Cancellation)).ShouldBeNull();
    }

    /// <summary>Withholds a page whose encoded continuation cursor exceeds the EventStore decode limit.</summary>
    [Fact]
    public async Task DeliveredReaderWithholdsOversizedContinuationCursor()
    {
        var store = new InMemoryReadModelStore();
        var coordinator = new SharedProjectionEpochCoordinator(store, store);
        var handler = new ApprovedTimeLedgerProjectionHandler(store);
        ApprovedTimeLedgerSnapshot snapshot = await LedgerSnapshotAsync(handler);
        SharedProjectionScope scope = handler.CreateScope(LedgerTenant);
        await PublishSnapshotAsync(coordinator, scope, snapshot, "oversized-cursor-ledger");
        using var log = new DeliveryOutcomeLogger();
        var reader = new ProjectionBackedApprovedTimeLedgerReader(coordinator,
            new QueryCursorCodec(new EphemeralDataProtectionProvider(), "ledger-test"),
            TimesheetsEvidencePolicyOptions.FailClosedDefault,
            log.CreateLogger<ProjectionBackedApprovedTimeLedgerReader>());
        TimesheetsRequestContext context = TimesheetsRequestContext.ForProjectWorkflow(new(LedgerTenant), Contributor(), "ledger-test");
        var padded = new QueryApprovedTimeLedger
        {
            IncludeSupersededRows = true,
            TenantLocalPeriodKey = "2026-06" + new string(' ', 4096)
        };

        (await reader.QueryAsync(context, padded, Cancellation)).ShouldNotBeNull().Items.Count.ShouldBe(2);
        log.Records.Clear();

        (await reader.QueryAsync(context, padded with { PageSize = 1 }, Cancellation)).ShouldBeNull();
        log.Records.ShouldContain(record => record.Id.Id == 1406 && record.Message.Contains("ledger-cursor", StringComparison.Ordinal));
        log.Records.ShouldNotContain(record => record.Id.Id == 1405);
    }

    /// <summary>Parks a valid ordinary event whose ledger mutation would exceed the SDK batch limit.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrdinaryDeliveryThatExceedsBatchCapacityParksAndPreservesSelectedLedger(bool existingOwner)
    {
        string targetOwner = existingOwner ? LedgerEntry : "incoming-entry";
        var innerStore = new InMemoryReadModelStore();
        var store = new CachedReadModelStore(innerStore);
        var coordinator = new SharedProjectionEpochCoordinator(store, store);
        var handler = new ApprovedTimeLedgerProjectionHandler(store);
        SharedProjectionScope scope = handler.CreateScope(LedgerTenant);
        ApprovedTimeLedgerSnapshot snapshot = existingOwner
            ? await LedgerSnapshotAsync(handler, includeCorrection: false)
            : await LedgerSnapshotAsync(handler);
        await PublishSnapshotAsync(coordinator, scope, snapshot, "before-oversized-delivery",
            seedOwner: existingOwner, ownerSequence: existingOwner ? 3 : 4);
        SeedLargeSelectedSnapshot(innerStore, scope, snapshot, preserveOwner: existingOwner ? LedgerEntry : null);
        SharedProjectionReadResult<ApprovedTimeLedgerSnapshot> cachedBeforeRead = await coordinator
            .ReadAsync<ApprovedTimeLedgerSnapshot>(scope, ApprovedTimeLedgerEpoch.SlotName, Cancellation);
        ApprovedTimeLedgerSnapshot cachedBefore = cachedBeforeRead.Value.ShouldNotBeNull();
        int expectedOwnerCount = cachedBefore.Owners.Count;
        string? beforeOwnerJson = existingOwner ? cachedBefore.Owners[targetOwner].ToJsonString() : null;
        SharedProjectionLease lease = await coordinator.RefreshLeaseAsync(scope, handler.OrdinaryWriterId, Cancellation);

        ProjectionEventDto item;
        long sequence;
        if (existingOwner)
        {
            sequence = 4;
            item = LedgerRequest().Events[3] with { SequenceNumber = sequence, GlobalPosition = 5 };
        }
        else
        {
            sequence = 1;
            TimeEntryRecorded recorded = Recorded(targetOwner, 45);
            item = new ProjectionEventDto(typeof(TimeEntryRecorded).FullName!, JsonSerializer.SerializeToUtf8Bytes(recorded, s_json),
                "json", sequence, DateTimeOffset.UnixEpoch, "oversized-ledger", "incoming-recorded", "ledger-actor", 5);
        }

        var request = new ProjectionRequest(LedgerTenant, "timesheets", targetOwner, [item]);
        var delivery = new SharedProjectionDelivery(targetOwner, 5, JsonSerializer.SerializeToUtf8Bytes(request, s_json), [5],
            OwnerSequenceNumber: sequence);
        (await coordinator.JournalAsync(scope, lease, delivery, Cancellation)).ShouldBe(SharedProjectionJournalResult.Journaled);

        Task<int> FoldAsync() => coordinator.CatchUpAsync(scope,
            (item, generation, token) => handler.FoldCatchUpAsync(item, generation, coordinator, token), Cancellation);
        await Should.ThrowAsync<SharedProjectionRetryableFoldException>(FoldAsync);
        _ = await FoldAsync();
        SharedProjectionEpochStatus status = await coordinator.GetStatusAsync(scope, Cancellation);
        status.PendingDeliveryCount.ShouldBe(0);
        status.ParkingEvidence.ShouldHaveSingleItem().SourceStream.ShouldBe(targetOwner);
        cachedBefore.Owners.Count.ShouldBe(expectedOwnerCount);
        if (existingOwner)
        {
            cachedBefore.Owners[targetOwner].ToJsonString().ShouldBe(beforeOwnerJson);
        }
        else
        {
            cachedBefore.Owners.ContainsKey(targetOwner).ShouldBeFalse();
        }

        SharedProjectionReadResult<ApprovedTimeLedgerSnapshot> selected = await coordinator.ReadAsync<ApprovedTimeLedgerSnapshot>(
            scope, ApprovedTimeLedgerEpoch.SlotName, Cancellation);
        selected.IsDegraded.ShouldBeTrue();
        selected.Value.ShouldNotBeNull().Position.ShouldBe(snapshot.Position);
        selected.Value.Owners.Count.ShouldBe(expectedOwnerCount);
        if (existingOwner)
        {
            selected.Value.Owners[targetOwner].ToJsonString().ShouldBe(beforeOwnerJson);
        }
        else
        {
            selected.Value.Owners.ContainsKey(targetOwner).ShouldBeFalse();
        }
    }

    /// <summary>Rejects direct non-shared dispatch and oversized rebuild finalization.</summary>
    [Fact]
    public async Task DeliveredHandlerRefusesDirectProjectAndOversizedFinalize()
    {
        var handler = new ApprovedTimeLedgerProjectionHandler(new InMemoryReadModelStore());
        DomainProjectionHandlerResult direct = await handler.ProjectAsync(LedgerRequest(), "direct-dispatch", Cancellation);
        direct.ShouldBe(DomainProjectionHandlerResult.Failed(ProjectionDispatchReasonCodes.UnsupportedCapability));

        ApprovedTimeLedgerSnapshot snapshot = await LedgerSnapshotAsync(handler);
        TimeEntryEvidenceReadModel template = TimeEntryEvidenceCompactStorage.Unpack(snapshot.Owners[LedgerEntry]);
        snapshot.Owners.Clear();
        for (int index = 0; index < 501; index++)
        {
            var entry = new TimeEntryId($"time-entry-{index:D3}");
            TimeEntryEvidenceReadModel row = template with
            {
                TimeEntryId = entry,
                ApprovalDecision = template.ApprovalDecision.ShouldNotBeNull() with { TimeEntryId = entry },
                ApprovedCorrection = null
            };
            snapshot.Owners[entry.Value] = TimeEntryEvidenceCompactStorage.Pack(row);
        }

        var oversizedCandidate = new DomainSharedProjectionRebuildCandidate(JsonSerializer.SerializeToUtf8Bytes(snapshot, s_json));
        InvalidOperationException exception = await Should.ThrowAsync<InvalidOperationException>(() =>
            handler.FinalizeAsync(LedgerIdentity(handler), oversizedCandidate, Cancellation));
        exception.Message.ShouldContain("batch mutation limit");
    }

    /// <summary>Verifies authoritative rebuild admission before the candidate can be promoted.</summary>
    [Fact]
    public async Task DeliveredHandlerRejectsForeignAndDuplicateRebuildOwners()
    {
        var handler = new ApprovedTimeLedgerProjectionHandler(new InMemoryReadModelStore());
        DomainSharedProjectionRebuildIdentity identity = LedgerIdentity(handler);
        DomainSharedProjectionRebuildCandidate candidate = await handler.CreateEmptyCandidateAsync(identity, Cancellation);
        ProjectionRequest owner = LedgerRequest();
        await Should.ThrowAsync<InvalidOperationException>(() => handler.AccumulateAsync(identity, candidate,
            owner with { TenantId = "different-tenant" }, Cancellation));
        candidate = await handler.AccumulateAsync(identity, candidate, owner, Cancellation);
        await Should.ThrowAsync<InvalidOperationException>(() => handler.AccumulateAsync(identity, candidate, owner, Cancellation));
    }

    /// <summary>Retries bad delivery once, parks it, and preserves the prior selected ledger snapshot.</summary>
    [Theory]
    [InlineData("null-event")]
    [InlineData("sequence-gap")]
    [InlineData("missing-values-digest")]
    public async Task InvalidDeliveryParksWithoutStallingTheJournal(string malformed)
    {
        var store = new InMemoryReadModelStore();
        var coordinator = new SharedProjectionEpochCoordinator(store, store);
        var handler = new ApprovedTimeLedgerProjectionHandler(store);
        SharedProjectionScope scope = handler.CreateScope(LedgerTenant);
        ApprovedTimeLedgerSnapshot snapshot = await LedgerSnapshotAsync(handler);
        if (malformed == "missing-values-digest")
        {
            snapshot.Owners[LedgerEntry] = TimeEntryEvidenceCompactStorage.Pack(
                TimeEntryEvidenceCompactStorage.Unpack(snapshot.Owners[LedgerEntry]));
        }
        await PublishSnapshotAsync(coordinator, scope, snapshot, "opening-ledger", seedOwner: true);
        SharedProjectionLease lease = await coordinator.RefreshLeaseAsync(scope, handler.OrdinaryWriterId, Cancellation);
        long sequence = malformed == "sequence-gap" ? 6 : 5;
        if (malformed == "sequence-gap")
        {
            // A prior parked delivery advances the SDK checkpoint without extending the selected owner evidence.
            await AssertParksAsync([null!], 5, 8);
        }
        ProjectionEventDto[] events = malformed == "null-event" ? [null!] : [LedgerRequest().Events[3] with
        {
            SequenceNumber = sequence,
            GlobalPosition = 9
        }];
        await AssertParksAsync(events, sequence, 9);
        SharedProjectionEpochStatus status = await coordinator.GetStatusAsync(scope, Cancellation);
        status.PendingDeliveryCount.ShouldBe(0);
        status.ParkingEvidence.Any(item => item.SourceStream == LedgerEntry && item.EnvelopePosition == 9).ShouldBeTrue();
        SharedProjectionReadResult<ApprovedTimeLedgerSnapshot> selected = await coordinator.ReadAsync<ApprovedTimeLedgerSnapshot>(
            scope, ApprovedTimeLedgerEpoch.SlotName, Cancellation);
        selected.IsDegraded.ShouldBeTrue();
        selected.IsStale.ShouldBeFalse();
        selected.Value.ShouldNotBeNull().Position.ShouldBe(4);

        async Task AssertParksAsync(ProjectionEventDto[] items, long ordinal, long position)
        {
            var request = new ProjectionRequest(LedgerTenant, "timesheets", LedgerEntry, items);
            var delivery = new SharedProjectionDelivery(LedgerEntry, position, JsonSerializer.SerializeToUtf8Bytes(request, s_json),
                [(byte)position], OwnerSequenceNumber: ordinal);
            (await coordinator.JournalAsync(scope, lease, delivery, Cancellation)).ShouldBe(SharedProjectionJournalResult.Journaled);
            Task<int> FoldAsync() => coordinator.CatchUpAsync(scope,
                (item, generation, token) => handler.FoldCatchUpAsync(item, generation, coordinator, token), Cancellation);
            await Should.ThrowAsync<SharedProjectionRetryableFoldException>(FoldAsync);
            _ = await FoldAsync();
        }
    }

    private static DomainSharedProjectionRebuildIdentity LedgerIdentity(ApprovedTimeLedgerProjectionHandler handler)
        => new(LedgerTenant, "timesheets", handler.ProjectionType, "ledger-fixture", "ledger-test");

    private static ProjectionRequest LedgerRequest(bool includeCorrection = true)
    {
        TimeEntryRecorded recorded = Recorded(LedgerEntry, 45) with { Comment = null };
        TimeEntryApprovedCorrected corrected = ApprovedCorrected(LedgerEntry, 75);
        corrected = corrected with
        {
            PreviousValues = corrected.PreviousValues with { Comment = null },
            CorrectedValues = corrected.CorrectedValues with { Comment = null }
        };
        object[] events = includeCorrection
            ? [recorded, Submitted(LedgerEntry), Approved(LedgerEntry), corrected]
            : [recorded, Submitted(LedgerEntry), Approved(LedgerEntry)];
        return new(LedgerTenant, "timesheets", LedgerEntry, events.Select((item, index) =>
            new ProjectionEventDto(item.GetType().FullName!, JsonSerializer.SerializeToUtf8Bytes(item, item.GetType(), s_json),
                "json", index + 1, DateTimeOffset.UnixEpoch, "ledger-test", $"ledger-event-{index}", "ledger-actor", index + 1)).ToArray());
    }

    private static async Task<ApprovedTimeLedgerSnapshot> LedgerSnapshotAsync(
        ApprovedTimeLedgerProjectionHandler handler, bool includeCorrection = true)
    {
        DomainSharedProjectionRebuildIdentity identity = LedgerIdentity(handler);
        DomainSharedProjectionRebuildCandidate candidate = await handler.CreateEmptyCandidateAsync(identity, Cancellation);
        candidate = await handler.AccumulateAsync(identity, candidate, LedgerRequest(includeCorrection), Cancellation);
        return JsonSerializer.Deserialize<ApprovedTimeLedgerSnapshot>(candidate.State.Span, s_json).ShouldNotBeNull();
    }

    private static void SeedLargeSelectedSnapshot(
        InMemoryReadModelStore store, SharedProjectionScope scope, ApprovedTimeLedgerSnapshot snapshot, string? preserveOwner = null)
    {
        JsonObject? preserved = preserveOwner is not null ? snapshot.Owners[preserveOwner] : null;
        TimeEntryEvidenceReadModel template = TimeEntryEvidenceCompactStorage.Unpack(snapshot.Owners[LedgerEntry]);
        snapshot.Owners.Clear();
        if (preserveOwner is not null && preserved is not null)
        {
            snapshot.Owners[preserveOwner] = preserved;
        }

        int generatedCount = preserveOwner is not null ? 500 : 501;
        for (int index = 0; index < generatedCount; index++)
        {
            var entry = new TimeEntryId($"time-entry-{index:D3}");
            TimeEntryEvidenceReadModel row = template with
            {
                TimeEntryId = entry,
                ApprovalDecision = template.ApprovalDecision.ShouldNotBeNull() with { TimeEntryId = entry },
                ApprovedCorrection = null
            };
            snapshot.Owners[entry.Value] = TimeEntryEvidenceCompactStorage.Pack(row);
        }

        // Seed the selected in-memory value directly to exercise reader and delivery behavior
        // above the SDK's single-mutation capacity.
        string selectedKey = store.SnapshotRawEntries(scope.StoreName).Keys
            .Single(key => key.StartsWith("shared-generation:", StringComparison.Ordinal));
        store.SeedRaw(scope.StoreName, selectedKey, snapshot);
    }

    private static async Task PublishSnapshotAsync(SharedProjectionEpochCoordinator coordinator, SharedProjectionScope scope,
        ApprovedTimeLedgerSnapshot snapshot, string operation, bool seedOwner = false, long ownerSequence = 4)
    {
        _ = await coordinator.RegisterWriterAsync(scope, ApprovedTimeLedgerEpoch.OrdinaryWriterId, Cancellation);
        Dictionary<string, long> positions = seedOwner ? new() { [LedgerEntry] = snapshot.Position } : [];
        _ = await coordinator.BeginAsync(scope, operation, "ledger-fixture", positions, Cancellation);
        _ = await coordinator.StageAsync(scope, operation,
            [ReadModelBatchOperation.Write(ApprovedTimeLedgerEpoch.SlotName, snapshot, ReadModelBatchConcurrency.LastWrite)], Cancellation);
        await coordinator.CommitAsync(scope, operation, Cancellation, requireOwnerSequenceHandoff: seedOwner);
        if (seedOwner)
        {
            await coordinator.SeedCapturedOwnerSequenceAsync(scope, operation, LedgerEntry, ownerSequence, Cancellation);
            await coordinator.CompleteOwnerSequenceHandoffAsync(scope, operation, Cancellation);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("tenant-2")]
    [InlineData("TENANT-1")]
    [InlineData("tenant-1 ")]
    public void LedgerRejectsMismatchedCheckpointTenantBeforeExportReadiness(string? checkpointTenant)
    {
        TimeEntryProjectionEvent[][] histories =
        [
            [],
            [Event("m1", 1, Recorded("time-entry-1", 45)),
                Event("m2", 2, Submitted("time-entry-1")),
                Event("m3", 3, Approved("time-entry-1"))]
        ];
        foreach (ProjectionFreshness freshness in Enum.GetValues<ProjectionFreshness>())
        {
            var checkpoint = new TimesheetsProjectionCheckpoint(
                checkpointTenant!, ApprovedTimeLedgerProjection.ProjectionName, 3, freshness);
            foreach (TimeEntryProjectionEvent[] events in histories)
            {
                Should.Throw<InvalidOperationException>(() => Projector().Project(
                    "tenant-1", events, checkpoint, new QueryApprovedTimeLedger()));
            }
        }
    }

    [Fact]
    public void LedgerRejectsUnscopedRecording()
    {
        Should.Throw<InvalidOperationException>(() => Projector().Project(
            "tenant-1",
            [Event("m1", 1, Recorded("time-entry-1", 45)) with { TenantId = null }],
            FreshCheckpoint(1), new QueryApprovedTimeLedger()));
    }

    [Theory]
    [InlineData("contradiction", "contradictory evidence")]
    [InlineData("lifecycle", "lifecycle or scope")]
    [InlineData("foreign envelope", "tenant")]
    [InlineData("foreign payload", "tenant")]
    [InlineData("foreign terminal envelope", "tenant")]
    [InlineData("foreign terminal payload", "tenant")]
    [InlineData("terminal contradiction", "contradictory evidence")]
    public void LedgerValidatesInterleavedHistoryEvenForEntriesOutsideTheQuery(string violation, string diagnostic)
    {
        const string WorkEntry = "work-entry";
        var work = Recorded(WorkEntry, 30, TimeEntryTargetReference.ForWork(new WorkReference("work-1")));
        var workApproval = Approved(WorkEntry, "work-decision");
        var foreignTenant = new TenantReference("tenant-2");
        TimeEntryProjectionEvent workApprovalDelivery = Event("work-approved", 3, workApproval);
        var terminal = CapabilityUsed("terminal-only-entry", LedgerTenant);
        TimeEntryProjectionEvent[] history =
        [
            Event("work-recorded", 1, work),
            Event("project-approved", 3, Approved(LedgerEntry)),
            Event("project-recorded", 1, Recorded(LedgerEntry, 45)),
            Event("work-submitted", 2, Submitted(WorkEntry)),
            violation == "foreign payload"
                ? workApprovalDelivery with { Payload = new StoredTimeEntryApproved(workApproval with { Tenant = foreignTenant }) }
                : workApprovalDelivery,
            Event("project-submitted", 2, Submitted(LedgerEntry))
        ];
        TimeEntryProjectionEvent[] invalidHistory = violation switch
        {
            "contradiction" => [.. history, Event("conflicting-work-record", 1, work with { DurationMinutes = 60 })],
            "lifecycle" => [.. history, Event("late-submission", 4, Submitted(WorkEntry, "late-submission"))],
            "foreign envelope" => [.. history, Event("foreign-work-event", 4, new object()) with { TenantId = foreignTenant.TenantId }],
            "foreign payload" => history,
            "foreign terminal envelope" => [.. history, Event("foreign-terminal", 1, new StoredMagicLinkUsed(terminal)) with { TenantId = foreignTenant.TenantId }],
            "foreign terminal payload" => [.. history, Event("foreign-terminal", 1, new StoredMagicLinkUsed(terminal with { Tenant = foreignTenant }))],
            "terminal contradiction" => [.. history, Event("terminal", 1, terminal),
                Event("conflicting-terminal", 1, new StoredMagicLinkUsed(terminal with { UsedAtUtc = terminal.UsedAtUtc.AddSeconds(1) }))],
            _ => throw new ArgumentOutOfRangeException(nameof(violation))
        };
        QueryApprovedTimeLedger query = new() { Project = Project() };

        InvalidOperationException exception = Should.Throw<InvalidOperationException>(() =>
            Projector().Project(LedgerTenant, invalidHistory, FreshCheckpoint(4), query));

        exception.Message.ShouldContain(diagnostic);
    }

    [Fact]
    public void LedgerRejectsAForeignEnvelopeBeforeReadingMalformedPayloadTenants()
    {
        TimeEntryProjectionEvent[] history =
        [
            Event("project-recorded", 1, Recorded(LedgerEntry, 45)),
            Event("malformed-submission", 2, new StoredTimeEntrySubmitted(Submitted(LedgerEntry) with { Tenant = null! })),
            Event("foreign-terminal", 3, CapabilityUsed("terminal-only-entry", LedgerTenant)) with { TenantId = "tenant-2" }
        ];

        InvalidOperationException exception = Should.Throw<InvalidOperationException>(() =>
            Projector().Project(LedgerTenant, history, FreshCheckpoint(3), new()));

        exception.Message.ShouldContain("delivery tenant");
    }

    [Fact]
    public void LedgerRejectsAnOrphanedWorkCorrectionOutsideTheProjectFilter()
    {
        var workTarget = TimeEntryTargetReference.ForWork(new WorkReference("work-1"));
        var correction = ApprovedCorrected("orphaned-work-entry", 60);
        correction = correction with
        {
            PreviousValues = correction.PreviousValues with { Target = workTarget },
            CorrectedValues = correction.CorrectedValues with { Target = workTarget }
        };
        TimeEntryProjectionEvent[] history =
        [
            Event("project-recorded", 1, Recorded(LedgerEntry, 45)),
            Event("orphaned-correction", 4, new StoredTimeEntryApprovedCorrected(correction)),
            Event("project-approved", 3, Approved(LedgerEntry)),
            Event("project-submitted", 2, Submitted(LedgerEntry))
        ];

        InvalidOperationException exception = Should.Throw<InvalidOperationException>(() =>
            Projector().Project(LedgerTenant, history, FreshCheckpoint(4), new() { Project = Project() }));

        exception.Message.ShouldContain("lifecycle or scope");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LedgerReturnsAnEmptyPageWhenNormalizationFindsNoLifecycleEvents(bool terminalOnly)
    {
        var terminal = CapabilityUsed("terminal-only-entry", LedgerTenant);
        TimeEntryProjectionEvent[] history = terminalOnly
            ? [Event("terminal", 1, new StoredMagicLinkUsed(terminal)),
                Event("terminal-replay", 1, terminal)]
            : [];

        ApprovedTimeLedgerReadModel page = Projector().Project(LedgerTenant, history, FreshCheckpoint(1), new());

        page.Items.ShouldBeEmpty();
        page.NextCursor.ShouldBeNull();
        page.ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Fresh);
        page.CanUseForExport.ShouldBeTrue();
        page.ExportReadinessDetail.ShouldBe("No approved ledger rows are available for export preview.");
    }

    [Theory]
    [InlineData("foreign-envelope", "delivery tenant")]
    [InlineData("foreign-payload", "event tenant")]
    public void LedgerRejectsForeignTenantTerminalOnlyHistory(string violation, string diagnostic)
    {
        var terminal = CapabilityUsed("terminal-only-entry", violation == "foreign-payload" ? "tenant-2" : LedgerTenant);
        TimeEntryProjectionEvent delivery = Event("terminal", 1, new StoredMagicLinkUsed(terminal));
        if (violation == "foreign-envelope")
        {
            delivery = delivery with { TenantId = "tenant-2" };
        }

        InvalidOperationException exception = Should.Throw<InvalidOperationException>(() =>
            Projector().Project(LedgerTenant, [delivery], FreshCheckpoint(1), new()));

        exception.Message.ShouldContain(diagnostic);
    }

    [Fact]
    public void LedgerRejectsContradictoryDeliveriesInTerminalOnlyHistory()
    {
        var terminal = CapabilityUsed("terminal-only-entry", LedgerTenant);
        TimeEntryProjectionEvent[] history =
        [
            Event("terminal", 1, terminal),
            Event("conflicting-terminal", 1, new StoredMagicLinkUsed(terminal with { UsedAtUtc = terminal.UsedAtUtc.AddSeconds(1) }))
        ];

        InvalidOperationException exception = Should.Throw<InvalidOperationException>(() =>
            Projector().Project(LedgerTenant, history, FreshCheckpoint(1), new()));

        exception.Message.ShouldContain("contradictory evidence");
    }

    [Fact]
    public void LedgerRejectsForeignDuplicateEnvelopeRegardlessOfOrder()
    {
        var terminal = CapabilityUsed("terminal-only-entry", LedgerTenant);
        TimeEntryProjectionEvent local = Event("terminal", 1, terminal);
        TimeEntryProjectionEvent localDuplicate = Event("terminal-replay", 1, new StoredMagicLinkUsed(terminal with { }));
        TimeEntryProjectionEvent foreign = localDuplicate with { TenantId = "tenant-2" };
        TimeEntryProjectionEvent[] history =
        [
            Event("project-recorded", 1, Recorded(LedgerEntry, 45)),
            Event("project-submitted", 2, Submitted(LedgerEntry)),
            Event("project-approved", 3, Approved(LedgerEntry))
        ];

        ApprovedTimeLedgerReadModel page = Projector().Project(
            LedgerTenant, [.. history, local, localDuplicate], FreshCheckpoint(3), new());
        page.Items.ShouldHaveSingleItem().EventLineage.Select(item => item.EventName).ShouldBe(
            [nameof(TimeEntryRecorded), nameof(TimeEntrySubmitted), nameof(TimeEntryApproved)]);

        Should.Throw<InvalidOperationException>(() => Projector().Project(
            LedgerTenant, [.. history, local, foreign], FreshCheckpoint(3), new()))
            .Message.ShouldContain("delivery tenant");
        Should.Throw<InvalidOperationException>(() => Projector().Project(
            LedgerTenant, [.. history, foreign, local], FreshCheckpoint(3), new()))
            .Message.ShouldContain("delivery tenant");
    }

    [Fact]
    public void LedgerAcceptsIndependentOwnerStreamsWithTheSameLocalSequences()
    {
        TimeEntryProjectionEvent[] events =
        [
            Event("first-recorded", 1, Recorded("time-entry-1", 45)),
            Event("second-recorded", 1, Recorded("time-entry-2", 30)),
            Event("first-submitted", 2, Submitted("time-entry-1")),
            Event("second-submitted", 2, Submitted("time-entry-2")),
            Event("first-approved", 3, Approved("time-entry-1", "decision-1")),
            Event("second-approved", 3, Approved("time-entry-2", "decision-2"))
        ];

        ApprovedTimeLedgerReadModel page = Projector().Project(
            "tenant-1", events, FreshCheckpoint(3), new QueryApprovedTimeLedger());

        page.Items.Select(static row => row.TimeEntryId.Value)
            .OrderBy(static id => id, StringComparer.Ordinal)
            .ShouldBe(["time-entry-1", "time-entry-2"]);
    }

    [Fact]
    public void LedgerFoldsWrappedMagicLinkAdjustmentAndConfirmationInOwnerSequence()
    {
        const string WorkEntry = "work-entry";
        var tenant = new TenantReference(LedgerTenant);
        var source = new ExternalContributionSource("magic-link", "capability-1");
        var recorded = Recorded(LedgerEntry, 45) with
        {
            ContributorCategory = ContributorCategory.ExternalContributor,
            ExternalSource = source
        };
        var previous = new TimeEntryCorrectionValues(
            recorded.Target, recorded.Contributor, recorded.ActivityTypeId, recorded.ServiceDate,
            recorded.DurationMinutes, recorded.BillableState, recorded.ContributorCategory, recorded.AiMetrics)
        {
            ActivityTypeScope = recorded.ActivityTypeScope,
            Comment = recorded.Comment
        };
        var adjustedAt = new DateTimeOffset(2026, 6, 19, 11, 0, 0, TimeSpan.Zero);
        var adjusted = new TimeEntryAdjustedThroughMagicLink(
            recorded.TimeEntryId, tenant, recorded.Contributor, adjustedAt, recorded.ActivityTypeScope,
            previous, previous with { DurationMinutes = 75 }, source);
        var confirmed = new TimeEntryContributorConfirmed(
            recorded.TimeEntryId, recorded.Contributor, tenant, adjustedAt.AddMinutes(15), source);
        TimeEntryProjectionEvent[] history =
        [
            Event("project-confirmed", 3, new StoredTimeEntryConfirmed(confirmed)),
            Event("work-recorded", 1, Recorded(WorkEntry, 30, TimeEntryTargetReference.ForWork(new WorkReference("work-1")))),
            Event("project-approved", 5, Approved(LedgerEntry)),
            Event("project-adjusted", 2, new StoredTimeEntryAdjusted(adjusted)),
            Event("work-submitted", 2, Submitted(WorkEntry)),
            Event("project-recorded", 1, recorded),
            Event("work-approved", 3, Approved(WorkEntry, "work-decision")),
            Event("project-submitted", 4, Submitted(LedgerEntry))
        ];

        ApprovedTimeLedgerReadModel page = Projector().Project(
            LedgerTenant, history, FreshCheckpoint(5), new() { Project = Project() });

        ApprovedTimeLedgerRowReadModel row = page.Items.ShouldHaveSingleItem();
        row.TimeEntryId.ShouldBe(recorded.TimeEntryId);
        row.DurationMinutes.ShouldBe(75);
        row.EventLineage.Select(static item => (item.EventName, item.Ordinal)).ShouldBe(
            [(nameof(TimeEntryRecorded), 1L),
                (nameof(TimeEntryAdjustedThroughMagicLink), 2L),
                (nameof(TimeEntryContributorConfirmed), 3L),
                (nameof(TimeEntrySubmitted), 4L),
                (nameof(TimeEntryApproved), 5L)]);
    }

    [Fact]
    public void LedgerIncludesOnlyApprovedEntriesByDefault()
    {
        ApprovedTimeLedgerReadModel page = Projector().Project(
            "tenant-1",
            [
                Event("m1", 1, Recorded("draft-entry", 15)),
                Event("m2", 2, Recorded("submitted-entry", 30)),
                Event("m3", 3, Submitted("submitted-entry")),
                Event("m4", 4, Recorded("approved-entry", 45)),
                Event("m5", 5, Submitted("approved-entry")),
                Event("m6", 6, Approved("approved-entry"))
            ],
            FreshCheckpoint(6),
            new QueryApprovedTimeLedger());

        ApprovedTimeLedgerRowReadModel row = page.Items.ShouldHaveSingleItem();
        row.TimeEntryId.ShouldBe(new TimeEntryId("approved-entry"));
        row.ApprovalDecision.ApprovalState.ShouldBe(TimeEntryApprovalState.Approved);
        row.RowState.ShouldBe(ApprovedTimeLedgerRowState.Current);
        row.ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Fresh);
        page.CanUseForExport.ShouldBeTrue();
    }

    /// <summary>Preserves the same correction evidence when owner events are wrapped for storage.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LedgerPreservesApprovedCorrectionLineageAndIncludesSupersededRowsOnlyWhenRequested(bool wrapped)
    {
        TimeEntryApproved approved = Approved(LedgerEntry);
        TimeEntryApprovedCorrected corrected = ApprovedCorrected(LedgerEntry, 75);
        TimeEntryProjectionEvent duplicateCorrection = Event("m4", 4, wrapped ? new StoredTimeEntryApprovedCorrected(corrected) : corrected);
        TimeEntryProjectionEvent[] events =
        [
            Event("m1", 1, Recorded(LedgerEntry, 45)),
            Event("m2", 2, Submitted(LedgerEntry)),
            Event("m3", 3, wrapped ? new StoredTimeEntryApproved(approved) : approved),
            duplicateCorrection,
            duplicateCorrection
        ];

        ApprovedTimeLedgerReadModel currentOnly = Projector().Project(
            "tenant-1",
            events,
            FreshCheckpoint(4),
            new QueryApprovedTimeLedger
            {
                SortBy = TimeEntryQuerySortBy.TimeEntryId
            });

        ApprovedTimeLedgerRowReadModel current = currentOnly.Items.ShouldHaveSingleItem();
        current.DurationMinutes.ShouldBe(75);
        current.RowState.ShouldBe(ApprovedTimeLedgerRowState.Current);
        current.ApprovalDecision.TimeEntryApprovalDecisionId.ShouldBe(approved.TimeEntryApprovalDecisionId);
        current.ApprovedCorrection.ShouldNotBeNull().TimeEntryCorrectionId.ShouldBe(corrected.TimeEntryCorrectionId);
        current.Comment.ShouldBeNull();
        current.CommentProjectionState.ShouldBe(TimesheetsCommentPolicyDecision.PolicyRequired);
        current.EventLineage.Select(static item => item.EventName)
            .ShouldBe([
                nameof(TimeEntryRecorded),
                nameof(TimeEntrySubmitted),
                nameof(TimeEntryApproved),
                nameof(TimeEntryApprovedCorrected)
            ]);

        ApprovedTimeLedgerReadModel includingSuperseded = Projector().Project(
            "tenant-1",
            events,
            FreshCheckpoint(4),
            new QueryApprovedTimeLedger
            {
                CurrentRowsOnly = false,
                IncludeSupersededRows = true,
                SortBy = TimeEntryQuerySortBy.TimeEntryId
            });

        includingSuperseded.Items.Count.ShouldBe(2);
        includingSuperseded.Items.Select(static row => row.RowState)
            .ShouldBe([ApprovedTimeLedgerRowState.Current, ApprovedTimeLedgerRowState.Superseded]);
        ApprovedTimeLedgerRowReadModel superseded = includingSuperseded.Items
            .Single(static row => row.RowState == ApprovedTimeLedgerRowState.Superseded);
        superseded.DurationMinutes.ShouldBe(45);
        superseded.LockEvidence.LockState.ShouldBe(TimeEntryLockState.SupersededLocked);
    }

    [Fact]
    public void LedgerPreservesRejectedCorrectionLineageOnlyAfterLaterApproval()
    {
        TimeEntryProjectionEvent[] beforeApproval =
        [
            Event("m1", 1, Recorded("time-entry-1", 45)),
            Event("m2", 2, Submitted("time-entry-1")),
            Event("m3", 3, Rejected("time-entry-1")),
            Event("m4", 4, Corrected("time-entry-1", 75)),
            Event("m5", 5, Submitted("time-entry-1", "submission-2"))
        ];

        Projector().Project(
            "tenant-1",
            beforeApproval,
            FreshCheckpoint(5),
            new QueryApprovedTimeLedger()).Items.ShouldBeEmpty();

        ApprovedTimeLedgerReadModel afterApproval = Projector().Project(
            "tenant-1",
            [.. beforeApproval, Event("m6", 6, Approved("time-entry-1", "decision-3"))],
            FreshCheckpoint(6),
            new QueryApprovedTimeLedger());

        ApprovedTimeLedgerRowReadModel row = afterApproval.Items.ShouldHaveSingleItem();
        row.DurationMinutes.ShouldBe(75);
        row.Correction.ShouldNotBeNull();
        row.Correction.RejectionDecisionId.ShouldBe(new TimeEntryApprovalDecisionId("decision-2"));
        row.ApprovalDecision.TimeEntryApprovalDecisionId.ShouldBe(new TimeEntryApprovalDecisionId("decision-3"));
    }

    [Fact]
    public void LedgerFiltersSortsPagesAndDoesNotDuplicateReplayedEvents()
    {
        TimeEntryProjectionEvent duplicate = Event("m6", 6, Approved("time-entry-2", "decision-2"));
        TimeEntryProjectionEvent[] events =
        [
            Event("m1", 1, Recorded("time-entry-1", 45)),
            Event("m2", 2, Submitted("time-entry-1")),
            Event("m3", 3, Approved("time-entry-1", "decision-1")),
            Event("m4", 4, Recorded("time-entry-2", 30)),
            Event("m5", 5, Submitted("time-entry-2")),
            duplicate,
            duplicate
        ];

        ApprovedTimeLedgerReadModel firstPage = Projector().Project(
            "tenant-1",
            events,
            FreshCheckpoint(6),
            new QueryApprovedTimeLedger
            {
                Project = Project(),
                BillableState = BillableState.Billable,
                SortBy = TimeEntryQuerySortBy.TimeEntryId,
                PageSize = 1
            });

        firstPage.Items.ShouldHaveSingleItem().TimeEntryId.ShouldBe(new TimeEntryId("time-entry-1"));
        firstPage.NextCursor.ShouldNotBeNull();

        ApprovedTimeLedgerReadModel secondPage = Projector().Project(
            "tenant-1",
            events,
            FreshCheckpoint(6),
            new QueryApprovedTimeLedger
            {
                Project = Project(),
                BillableState = BillableState.Billable,
                SortBy = TimeEntryQuerySortBy.TimeEntryId,
                PageSize = 1,
                Cursor = firstPage.NextCursor
            });

        secondPage.Items.ShouldHaveSingleItem().TimeEntryId.ShouldBe(new TimeEntryId("time-entry-2"));
        secondPage.NextCursor.ShouldBeNull();
    }

    [Fact]
    public void LedgerAppliesWorkContributorActivityPeriodDateAndBillableFilters()
    {
        TimeEntryProjectionEvent[] events =
        [
            Event("m1", 1, Recorded("project-entry", 45)),
            Event("m2", 2, Submitted("project-entry")),
            Event("m3", 3, Approved("project-entry", "decision-1")),
            Event(
                "m4",
                4,
                Recorded(
                    "work-entry",
                    30,
                    TimeEntryTargetReference.ForWork(new WorkReference("work-1")),
                    new PartyReference("party-2"),
                    new ActivityTypeId("activity-type-2"),
                    new DateOnly(2026, 7, 1),
                    BillableState.NonBillable)),
            Event("m5", 5, Submitted("work-entry")),
            Event("m6", 6, Approved("work-entry", "decision-2"))
        ];

        ApprovedTimeLedgerReadModel page = Projector().Project(
            "tenant-1",
            events,
            FreshCheckpoint(6),
            new QueryApprovedTimeLedger
            {
                Work = new WorkReference("work-1"),
                Contributor = new PartyReference("party-2"),
                ActivityTypeId = new ActivityTypeId("activity-type-2"),
                TenantLocalPeriodKey = "2026-07",
                ServiceDateFrom = new DateOnly(2026, 7, 1),
                ServiceDateTo = new DateOnly(2026, 7, 31),
                BillableState = BillableState.NonBillable
            });

        ApprovedTimeLedgerRowReadModel row = page.Items.ShouldHaveSingleItem();
        row.TimeEntryId.ShouldBe(new TimeEntryId("work-entry"));
        row.Target.TargetKind.ShouldBe(TimeEntryTargetKind.Work);
        row.Target.TargetId.ShouldBe("work-1");
        row.Contributor.ShouldBe(new PartyReference("party-2"));
        row.ActivityTypeId.ShouldBe(new ActivityTypeId("activity-type-2"));
        row.ServiceDate.ShouldBe(new DateOnly(2026, 7, 1));
        row.BillableState.ShouldBe(BillableState.NonBillable);
    }

    [Fact]
    public void LedgerMapsDegradedFreshnessAndBlocksExportReadiness()
    {
        ApprovedTimeLedgerReadModel page = Projector().Project(
            "tenant-1",
            [
                Event("m1", 1, Recorded("time-entry-1", 45)),
                Event("m2", 2, Submitted("time-entry-1")),
                Event("m3", 3, Approved("time-entry-1"))
            ],
            new("tenant-1", ApprovedTimeLedgerProjection.ProjectionName, 3, ProjectionFreshness.Degraded),
            new QueryApprovedTimeLedger());

        page.Items.ShouldHaveSingleItem().ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Degraded);
        page.ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Degraded);
        page.CanUseForExport.ShouldBeFalse();
    }

    [Theory]
    [InlineData(ProjectionFreshness.Rebuilding, ProjectionFreshnessState.Rebuilding)]
    [InlineData(ProjectionFreshness.Stale, ProjectionFreshnessState.Stale)]
    [InlineData(ProjectionFreshness.Unavailable, ProjectionFreshnessState.Unavailable)]
    public void LedgerMapsNonFreshProjectionStatesAndBlocksExportReadiness(
        ProjectionFreshness freshness,
        ProjectionFreshnessState expectedState)
    {
        ApprovedTimeLedgerReadModel page = Projector().Project(
            "tenant-1",
            [
                Event("m1", 1, Recorded("time-entry-1", 45)),
                Event("m2", 2, Submitted("time-entry-1")),
                Event("m3", 3, Approved("time-entry-1"))
            ],
            new("tenant-1", ApprovedTimeLedgerProjection.ProjectionName, 3, freshness),
            new QueryApprovedTimeLedger());

        page.Items.ShouldHaveSingleItem().ProjectionFreshness.State.ShouldBe(expectedState);
        page.ProjectionFreshness.State.ShouldBe(expectedState);
        page.CanUseForExport.ShouldBeFalse();
        page.ExportReadinessDetail.ShouldBe("Projection freshness does not allow export preview.");
    }

    [Theory]
    [InlineData(1, true, true, true, false)]
    [InlineData(2, true, true, false, true)]
    [InlineData(0, true, true, false, false)]
    [InlineData(3, true, true, false, false)]
    [InlineData(4, true, true, false, false)]
    [InlineData(2, false, true, false, false)]
    [InlineData(2, true, false, false, false)]
    public void LedgerRebuildPublishesOnlyServerAuthorizedValues(
        int version, bool configured, bool hostAllows, bool publishOld, bool publishNew)
    {
        const string Id = "time-entry-1";
        const string Original = "original-marker";
        const string Corrected = "corrected-marker";
        TimeEntryComment Comment(string text, bool allowed) => new(text, TimeEntryCommentPolicy.SensitiveDefault with
        {
            // The caller-facing decision deliberately disagrees with issued authority.
            ProjectionInclusion = allowed ? TimesheetsCommentPolicyDecision.Excluded : TimesheetsCommentPolicyDecision.Allowed,
            ServerPublicationVersion = version,
            ServerProjectionInclusion = allowed ? TimesheetsCommentPolicyDecision.Allowed : TimesheetsCommentPolicyDecision.Excluded
        });
        bool allowOld = version == 1;
        TimeEntryApprovedCorrected correction = ApprovedCorrected(Id, 75);
        correction = correction with
        {
            PreviousValues = correction.PreviousValues with { Comment = Comment(Original, allowOld) },
            CorrectedValues = correction.CorrectedValues with { Comment = Comment(Corrected, !allowOld) }
        };
        TimeEntryProjectionEvent[] history =
        [
            Event("m1", 1, Recorded(Id, 45) with { Comment = correction.PreviousValues.Comment }),
            Event("m2", 2, Submitted(Id)),
            Event("m3", 3, Approved(Id)),
            Event("m4", 4, correction)
        ];
        QueryApprovedTimeLedger query = new() { IncludeSupersededRows = true };
        ApprovedTimeLedgerProjection projector = new(new()
        {
            CommentSensitivityPolicyConfigured = configured,
            ProjectionCommentsAllowed = hostAllows
        });
        string direct = JsonSerializer.Serialize(projector.Project("tenant-1", history, FreshCheckpoint(4), query));
        ApprovedTimeLedgerReadModel rebuilt = projector.Project("tenant-1", history.Reverse(), FreshCheckpoint(4), query);
        JsonSerializer.Serialize(rebuilt).ShouldBe(direct);
        direct.Contains(Original, StringComparison.Ordinal).ShouldBe(publishOld);
        direct.Contains(Corrected, StringComparison.Ordinal).ShouldBe(publishNew);
        rebuilt.Items.Count.ShouldBe(2);
        foreach (ApprovedTimeLedgerRowReadModel row in rebuilt.Items)
        {
            (row.Comment?.Text).ShouldBe(row.RowState == ApprovedTimeLedgerRowState.Current
                ? (publishNew ? Corrected : null) : (publishOld ? Original : null));
            TimeEntryApprovedCorrectionEvidence evidence = row.ApprovedCorrection.ShouldNotBeNull();
            (evidence.PreviousValues.Comment?.Text).ShouldBe(publishOld ? Original : null);
            (evidence.CorrectedValues.Comment?.Text).ShouldBe(publishNew ? Corrected : null);
            evidence.TimeEntryCorrectionId.ShouldBe(correction.TimeEntryCorrectionId);
            row.EventLineage.Select(item => item.EventName).ShouldContain(nameof(TimeEntryApprovedCorrected));
        }
    }

    [Fact]
    public void MaximumTenantLocalMonthIncludesTheLastRepresentableDay()
    {
        var page = Projector().Project("tenant-1",
            [
                Event("m1", 1, Recorded("entry", 45, serviceDate: DateOnly.MaxValue)),
                Event("m2", 2, Submitted("entry")),
                Event("m3", 3, Approved("entry"))
            ],
            FreshCheckpoint(3), new QueryApprovedTimeLedger { TenantLocalPeriodKey = "9999-12" });
        page.Items.ShouldHaveSingleItem().ServiceDate.ShouldBe(DateOnly.MaxValue);
    }

    private static ApprovedTimeLedgerProjection Projector() => new();

    private static TimeEntryProjectionEvent Event(string messageId, long sequenceNumber, object payload)
        => new(messageId, sequenceNumber, payload, "tenant-1");

    private static MagicLinkConfirmationCapabilityUsed CapabilityUsed(string owner, string tenant)
        => new(new("capability-1"), new(tenant), Contributor(), new(owner), DateTimeOffset.UnixEpoch,
            new MagicLinkAuditMetadata("timesheets", "terminal"));

    private static TimeEntryRecorded Recorded(
        string id,
        int durationMinutes,
        TimeEntryTargetReference? target = null,
        PartyReference? contributor = null,
        ActivityTypeId? activityTypeId = null,
        DateOnly? serviceDate = null,
        BillableState billableState = BillableState.Billable)
        => new(
            new TimeEntryId(id),
            target ?? TimeEntryTargetReference.ForProject(Project()),
            contributor ?? Contributor(),
            activityTypeId ?? ActivityId(),
            ActivityTypeScope.Tenant,
            serviceDate ?? new DateOnly(2026, 6, 19),
            durationMinutes,
            billableState,
            TimeEntryApprovalState.Draft,
            ContributorCategory.Employee,
            AiEffortMetrics.Unavailable)
        {
            Comment = new("Internal context.", TimeEntryCommentPolicy.SensitiveDefault)
        };

    private static TimeEntrySubmitted Submitted(string id, string submissionId = "submission-1")
        => new(
            new TimeEntryId(id),
            new PartyReference("submitter-1"),
            new TenantReference("tenant-1"),
            new DateTimeOffset(2026, 6, 19, 12, 0, 0, TimeSpan.Zero),
            new TimeEntrySubmissionId(submissionId),
            TimeEntrySubmissionScope.SelectedEntries,
            TimeEntryApprovalState.Submitted);

    private static TimeEntryApproved Approved(string id, string decisionId = "decision-1")
        => new(
            new TimeEntryId(id),
            new PartyReference("approver-1"),
            new TenantReference("tenant-1"),
            new DateTimeOffset(2026, 6, 19, 13, 0, 0, TimeSpan.Zero),
            new TimeEntryApprovalDecisionId(decisionId),
            TimeEntryApprovalState.Approved,
            Authority(ApprovalAuthorityAction.EntryApproval),
            TimeEntryApprovalScope.IndividualEntry);

    private static TimeEntryRejected Rejected(string id)
        => new(
            new TimeEntryId(id),
            new PartyReference("approver-1"),
            new TenantReference("tenant-1"),
            new DateTimeOffset(2026, 6, 19, 13, 15, 0, TimeSpan.Zero),
            new TimeEntryApprovalDecisionId("decision-2"),
            TimeEntryApprovalState.Rejected,
            Authority(ApprovalAuthorityAction.EntryRejection),
            TimeEntryApprovalScope.IndividualEntry,
            new TimeEntryRejectionReason("Needs customer PO evidence."));

    private static TimeEntryCorrected Corrected(string id, int durationMinutes)
        => new(
            new TimeEntryId(id),
            new TimeEntryCorrectionId("correction-1"),
            new TenantReference("tenant-1"),
            new PartyReference("operator-1"),
            new DateTimeOffset(2026, 6, 20, 9, 30, 0, TimeSpan.Zero),
            CorrectionValues(45, "Original evidence."),
            CorrectionValues(durationMinutes, "Corrected after rejection."),
            new TimeEntryRejectionReason("Needs customer PO evidence."),
            new TimeEntryApprovalDecisionId("decision-2"),
            TimeEntryApprovalState.Draft,
            TimeEntryCorrectionState.Corrected);

    private static TimeEntryApprovedCorrected ApprovedCorrected(string id, int durationMinutes)
        => new(
            new TimeEntryId(id),
            new TimeEntryCorrectionId("approved-correction-1"),
            new TenantReference("tenant-1"),
            new PartyReference("operator-1"),
            new DateTimeOffset(2026, 6, 20, 9, 30, 0, TimeSpan.Zero),
            CorrectionValues(45, "Original evidence."),
            CorrectionValues(durationMinutes, "Approved correction evidence."),
            new TimeEntryCorrectionReason("Correct approved duration after audit review."),
            new TimeEntryApprovalDecisionId("decision-1"),
            TimeEntryApprovalScope.IndividualEntry,
            TimeEntryApprovalState.Approved,
            TimeEntryCorrectionState.Corrected);

    private static TimeEntryCorrectionValues CorrectionValues(int durationMinutes, string comment)
        => new(
            TimeEntryTargetReference.ForProject(Project()),
            Contributor(),
            ActivityId(),
            new DateOnly(2026, 6, 19),
            durationMinutes,
            BillableState.Billable,
            ContributorCategory.Employee,
            AiEffortMetrics.Unavailable)
        {
            Comment = new(comment, TimeEntryCommentPolicy.SensitiveDefault)
        };

    private static ApprovalAuthoritySourceAttribution Authority(ApprovalAuthorityAction action)
        => new(
            action,
            ApprovalAuthoritySource.ProjectApprover,
            ApprovalAuthorityDecisionState.Allowed,
            "timesheets.approval-authority.v1",
            "v1",
            ProjectionFreshnessMetadata.Fresh);

    private static TimesheetsProjectionCheckpoint FreshCheckpoint(long sequenceNumber)
        => new("tenant-1", ApprovedTimeLedgerProjection.ProjectionName, sequenceNumber, ProjectionFreshness.Fresh);

    private static ProjectReference Project() => new("project-1");

    private static PartyReference Contributor() => new("party-1");

    private static ActivityTypeId ActivityId() => new("activity-type-1");
}
