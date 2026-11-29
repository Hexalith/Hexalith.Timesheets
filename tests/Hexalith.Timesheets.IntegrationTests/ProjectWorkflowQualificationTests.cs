using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

using Dapr.Actors;
using Dapr.Actors.Client;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Identity;
using Hexalith.EventStore.Contracts.Projections;
using Hexalith.EventStore.Contracts.Queries;
using Hexalith.EventStore.DomainService;
using Hexalith.EventStore.Server.Actors;
using Hexalith.EventStore.Server.Configuration;
using Hexalith.EventStore.Server.Events;
using Hexalith.EventStore.Server.Projections;
using Hexalith.EventStore.ServiceDefaults.Authentication;
using Hexalith.EventStore.Testing.Fakes;
using Hexalith.Timesheets.Contracts.Commands.TimeEntries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Policies;
using Hexalith.Timesheets.Contracts.Queries.Reporting;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Projections.ApprovedTimeLedger;
using Hexalith.Timesheets.ReadModels.ApprovedTimeLedger;
using Hexalith.Timesheets.ReadModels.TimeEntries;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.TimeEntries;
using Hexalith.Timesheets.Server.TimeEntries.Commands;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using NSubstitute;
using Shouldly;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>Qualifies Story 6.7 Project capture-to-ledger persistence across restart, HTTP shared rebuild, second-tenant isolation, and CLI contract parity.</summary>
public sealed class ProjectWorkflowQualificationTests
{
    private const string SecondTenant = "second-tenant";
    private const string PostRebuildEntry = "workflow-entry-post-rebuild";
    private const string SensitiveCaptureComment = "Sensitive captured comment never disclosed";
    private const string SensitiveCorrectionComment = "Sensitive corrected comment never disclosed";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Proves capture, submit, approve, and correction with populated comments survive host and actor restart, idempotent retry, HTTP shared rebuild, post-rebuild live write continuity, and second-tenant isolation.</summary>
    [Fact]
    public async Task WorkflowSurvivesHostAndActorRestartSharedRebuildAndSecondTenantIsolationAsync()
    {
        var retainedActorState = new InMemoryStateManager();
        var retainedCommandStatuses = new InMemoryCommandStatusStore();
        var retainedReadModels = new InMemoryReadModelStore();
        RecordTimeEntry capture = ProjectWorkflowHostTests.Capture() with
        {
            Comment = new(SensitiveCaptureComment, TimeEntryCommentPolicy.SensitiveDefault)
        };
        CorrectApprovedTimeEntry correction = ProjectWorkflowHostTests.Correction(capture) with
        {
            Comment = new(SensitiveCorrectionComment, TimeEntryCommentPolicy.SensitiveDefault)
        };
        var submit = new SubmitTimeEntriesForApproval(
            new("submission"),
            [capture.TimeEntryId],
            TimeEntrySubmissionScope.SelectedEntries);
        var approve = new ApproveTimeEntry(capture.TimeEntryId, new("decision"));

        EventEnvelope[] baselineEvents;
        ProjectWorkflowLedgerEvidence preRestartEvidence;

        using (var firstRoot = new WebApplicationFactory<Program>())
        {
            var firstCatalog = new HttpRouteCatalogFixture();
            var firstGateway = Substitute.For<IEventStoreGatewayClient>();
            using WebApplicationFactory<Program> firstHost = ProjectWorkflowHostTests.CreateHost(
                firstRoot, firstCatalog, retainedReadModels, firstGateway, unavailable: null);
            using HttpClient firstClient = firstHost.CreateClient();
            AggregateActor firstActor = ProjectWorkflowHostTests.ConnectOwner(
                firstHost,
                firstClient,
                firstCatalog,
                firstGateway,
                actorState: retainedActorState,
                commandStatuses: retainedCommandStatuses);

            await ProjectWorkflowHostTests.SeedCatalogAsync(firstHost);
            SharedProjectionEpochCoordinator firstCoordinator = firstHost.Services.GetRequiredService<SharedProjectionEpochCoordinator>();
            _ = await firstCoordinator.RegisterWriterAsync(
                ApprovedTimeLedgerEpoch.CreateScope(ProjectWorkflowHostTests.Tenant),
                ApprovedTimeLedgerEpoch.OrdinaryWriterId,
                Cancellation);

            await ProjectWorkflowHostTests.SubmitAsync(firstClient, "/api/timesheets/time-entries", capture, "contributor");
            await ProjectWorkflowHostTests.SubmitAsync(
                firstClient, $"/api/timesheets/time-entries/{ProjectWorkflowHostTests.Entry}/submit", submit, "contributor");
            await ProjectWorkflowHostTests.SubmitAsync(
                firstClient, $"/api/timesheets/time-entries/{ProjectWorkflowHostTests.Entry}/approve", approve, "approver");
            await ProjectWorkflowHostTests.SubmitAsync(
                firstClient, $"/api/timesheets/time-entries/{ProjectWorkflowHostTests.Entry}/corrections", correction, "approver");

            baselineEvents = await firstActor.GetEventsAsync(0);
            AssertExpectedOwnerEvents(baselineEvents);

            await DeliverOwnerEventsViaHttpAsync(
                firstHost, firstClient, firstCatalog, ProjectWorkflowHostTests.Entry, ProjectWorkflowHostTests.DeliveryEvents(baselineEvents));
            preRestartEvidence = await ReadAllLedgerSurfacesAsync(firstHost, firstClient, firstCatalog);
            AssertBaselineLedgerEvidence(preRestartEvidence);

            await AssertSecondTenantDeniedAtEverySurfaceAsync(
                firstHost, firstClient, firstCatalog, firstActor, firstGateway, baselineEvents,
                capture, submit, approve, correction, "pre-restart");
        }

        // Stage 2: Recreate HTTP host and AggregateActor over retained EventStore, command-status, and read-model stores.
        using var restartedRoot = new WebApplicationFactory<Program>();
        var restartedCatalog = new HttpRouteCatalogFixture();
        var restartedGateway = Substitute.For<IEventStoreGatewayClient>();
        var actorsByOwner = new Dictionary<string, AggregateActor>(StringComparer.Ordinal);
        using WebApplicationFactory<Program> restartedHost = ProjectWorkflowHostTests.CreateHost(
            restartedRoot, restartedCatalog, retainedReadModels, restartedGateway, unavailable: null);
        using HttpClient restartedClient = restartedHost.CreateClient();
        AggregateActor restartedActor = ProjectWorkflowHostTests.ConnectOwner(
            restartedHost,
            restartedClient,
            restartedCatalog,
            restartedGateway,
            actorState: retainedActorState,
            commandStatuses: retainedCommandStatuses,
            actorsByOwner: actorsByOwner);

        EventEnvelope[] postRestartEvents = await restartedActor.GetEventsAsync(0);
        AssertOwnerHistoryIdentical(baselineEvents, postRestartEvents);

        // Post-restart same-key idempotent retry returns 204 with zero duplicate events.
        await ProjectWorkflowHostTests.SubmitAsync(
            restartedClient,
            $"/api/timesheets/time-entries/{ProjectWorkflowHostTests.Entry}/corrections",
            correction,
            "approver");
        AssertOwnerHistoryIdentical(baselineEvents, await restartedActor.GetEventsAsync(0));

        ProjectWorkflowLedgerEvidence postRestartEvidence = await ReadAllLedgerSurfacesAsync(
            restartedHost, restartedClient, restartedCatalog);
        AssertLedgerEvidenceMatches(preRestartEvidence, postRestartEvidence);

        await AssertSecondTenantDeniedAtEverySurfaceAsync(
            restartedHost, restartedClient, restartedCatalog, restartedActor, restartedGateway, baselineEvents,
            capture, submit, approve, correction, "post-restart");

        // Stage 3: Full shared owner-event rebuild of approved-time-ledger via HTTP /project/rebuild/shared/v1.
        SharedProjectionEpochCoordinator coordinator = restartedHost.Services.GetRequiredService<SharedProjectionEpochCoordinator>();
        SharedProjectionScope ledgerScope = ApprovedTimeLedgerEpoch.CreateScope(ProjectWorkflowHostTests.Tenant);
        long generationBeforeRebuild = (await coordinator.GetStatusAsync(ledgerScope, Cancellation)).ActiveGeneration;

        bool verifiedMidRebuildRefusal = false;
        int gatewayCallsBeforeRebuild = restartedGateway.ReceivedCalls().Count();
        DomainSharedProjectionRebuildResponse rebuildResponse = await RebuildLedgerViaHttpAsync(
            restartedHost,
            restartedClient,
            restartedCatalog,
            ProjectWorkflowHostTests.DeliveryEvents(postRestartEvents),
            "qualify-project-workflow-rebuild",
            async (request, _, cancellationToken) =>
            {
                if (request.Action != DomainSharedProjectionRebuildAction.Begin)
                {
                    return;
                }

                (await coordinator.GetStatusAsync(ledgerScope, cancellationToken)).IsBuilding.ShouldBeTrue();
                await ProjectWorkflowHostTests.AssertHumanRefusalAsync(
                    restartedClient,
                    "/api/timesheets/approved-ledger",
                    new QueryApprovedTimeLedger { IncludeSupersededRows = true },
                    "approver");
                await ProjectWorkflowHostTests.AssertHumanRefusalAsync(
                    restartedClient,
                    "/api/timesheets/time-entries",
                    ProjectWorkflowHostTests.Capture("blocked-during-rebuild"),
                    "contributor",
                    requestKey: "blocked-during-rebuild");
                QueryResult sdkDuringRebuild = await ProjectWorkflowHostTests.QuerySdkAsync(
                    restartedHost,
                    restartedClient,
                    restartedCatalog,
                    CreateSdkLedgerEnvelope(ProjectWorkflowHostTests.Tenant, "approver", includeSupersededRows: true));
                sdkDuringRebuild.Success.ShouldBeFalse();
                sdkDuringRebuild.PayloadBytes.ShouldBeNull();
                restartedGateway.ReceivedCalls().Count().ShouldBe(gatewayCallsBeforeRebuild);
                verifiedMidRebuildRefusal = true;
            });

        verifiedMidRebuildRefusal.ShouldBeTrue();
        rebuildResponse.Phase.ShouldBe(DomainSharedProjectionRebuildPhase.Committed);
        var statusAfterRebuild = await coordinator.GetStatusAsync(ledgerScope, Cancellation);
        statusAfterRebuild.ActiveGeneration.ShouldBeGreaterThan(generationBeforeRebuild);
        statusAfterRebuild.IsBuilding.ShouldBeFalse();

        SharedProjectionReadResult<JsonObject> activeSlot = await coordinator.ReadAsync<JsonObject>(
            ledgerScope, ApprovedTimeLedgerEpoch.SlotName, Cancellation);
        activeSlot.IsAvailable.ShouldBeTrue();
        activeSlot.IsStale.ShouldBeFalse();
        activeSlot.IsDegraded.ShouldBeFalse();

        ProjectWorkflowLedgerEvidence postRebuildEvidence = await ReadAllLedgerSurfacesAsync(
            restartedHost, restartedClient, restartedCatalog);
        AssertLedgerEvidenceMatches(preRestartEvidence, postRebuildEvidence);
        AssertLedgerEvidenceMatches(postRestartEvidence, postRebuildEvidence);
        postRebuildEvidence.HumanApproverWithSuperseded.ExportSnapshotId
            .ShouldNotBe(preRestartEvidence.HumanApproverWithSuperseded.ExportSnapshotId);

        await AssertSecondTenantDeniedAtEverySurfaceAsync(
            restartedHost, restartedClient, restartedCatalog, restartedActor, restartedGateway, baselineEvents,
            capture, submit, approve, correction, "post-rebuild");

        // Stage 4: Verify live post-rebuild write & /project/v2 delivery continuity on a second Time Entry.
        RecordTimeEntry liveCapture = ProjectWorkflowHostTests.Capture(PostRebuildEntry);
        var liveSubmit = new SubmitTimeEntriesForApproval(
            new("post-rebuild-sub"),
            [liveCapture.TimeEntryId],
            TimeEntrySubmissionScope.SelectedEntries);
        var liveApprove = new ApproveTimeEntry(liveCapture.TimeEntryId, new("post-rebuild-dec"));
        await ProjectWorkflowHostTests.SubmitAsync(restartedClient, "/api/timesheets/time-entries", liveCapture, "contributor");
        await ProjectWorkflowHostTests.SubmitAsync(
            restartedClient, $"/api/timesheets/time-entries/{PostRebuildEntry}/submit", liveSubmit, "contributor");
        await ProjectWorkflowHostTests.SubmitAsync(
            restartedClient, $"/api/timesheets/time-entries/{PostRebuildEntry}/approve", liveApprove, "approver");
        EventEnvelope[] liveEvents = await actorsByOwner[PostRebuildEntry].GetEventsAsync(0);
        liveEvents.Length.ShouldBe(3);
        ProjectionEventDto[] liveDelivery = liveEvents
            .Select(item => new ProjectionEventDto(
                item.EventTypeName,
                item.Payload,
                item.SerializationFormat,
                item.SequenceNumber,
                item.Timestamp,
                item.CorrelationId,
                item.MessageId,
                item.UserId,
                item.SequenceNumber + 30))
            .ToArray();
        await DeliverOwnerEventsViaHttpAsync(restartedHost, restartedClient, restartedCatalog, PostRebuildEntry, liveDelivery);

        ApprovedTimeLedgerReadModel afterLiveWrite = await ReadHumanLedgerAsync(
            restartedClient, "approver", new QueryApprovedTimeLedger { IncludeSupersededRows = true });
        afterLiveWrite.Items.Count.ShouldBe(3);
        afterLiveWrite.Items.Single(row => row.TimeEntryId == new TimeEntryId(PostRebuildEntry))
            .DurationMinutes.ShouldBe(60);

        // Stage 5: Verify C#-to-Python contract parity on real serialized ApprovedTimeLedgerReadModel & 7-digit tick fingerprints.
        await AssertPythonCliContractParityAsync(postRebuildEvidence.HumanApproverWithSuperseded);
    }

    /// <summary>Proves a parked malformed fold at an actual covered position refuses writes and reads until HTTP shared owner-event rebuild and conflict resolution recover the ledger.</summary>
    [Fact]
    public async Task ParkedMalformedFoldRefusesWorkflowUntilHttpSharedRebuildRecoversLedgerAsync()
    {
        var actorState = new InMemoryStateManager();
        var readModels = new InMemoryReadModelStore();
        RecordTimeEntry capture = ProjectWorkflowHostTests.Capture() with
        {
            Comment = new(SensitiveCaptureComment, TimeEntryCommentPolicy.SensitiveDefault)
        };
        CorrectApprovedTimeEntry correction = ProjectWorkflowHostTests.Correction(capture) with
        {
            Comment = new(SensitiveCorrectionComment, TimeEntryCommentPolicy.SensitiveDefault)
        };
        var submit = new SubmitTimeEntriesForApproval(
            new("submission"),
            [capture.TimeEntryId],
            TimeEntrySubmissionScope.SelectedEntries);
        var approve = new ApproveTimeEntry(capture.TimeEntryId, new("decision"));

        using var root = new WebApplicationFactory<Program>();
        var catalog = new HttpRouteCatalogFixture();
        var gateway = Substitute.For<IEventStoreGatewayClient>();
        using WebApplicationFactory<Program> host = ProjectWorkflowHostTests.CreateHost(
            root, catalog, readModels, gateway, unavailable: null);
        using HttpClient client = host.CreateClient();
        AggregateActor actor = ProjectWorkflowHostTests.ConnectOwner(host, client, catalog, gateway, actorState: actorState);

        await ProjectWorkflowHostTests.SeedCatalogAsync(host);
        SharedProjectionEpochCoordinator coordinator = host.Services.GetRequiredService<SharedProjectionEpochCoordinator>();
        SharedProjectionScope ledgerScope = ApprovedTimeLedgerEpoch.CreateScope(ProjectWorkflowHostTests.Tenant);
        SharedProjectionLease lease = await coordinator.RegisterWriterAsync(
            ledgerScope, ApprovedTimeLedgerEpoch.OrdinaryWriterId, Cancellation);

        await ProjectWorkflowHostTests.SubmitAsync(client, "/api/timesheets/time-entries", capture, "contributor");
        await ProjectWorkflowHostTests.SubmitAsync(
            client, $"/api/timesheets/time-entries/{ProjectWorkflowHostTests.Entry}/submit", submit, "contributor");
        await ProjectWorkflowHostTests.SubmitAsync(
            client, $"/api/timesheets/time-entries/{ProjectWorkflowHostTests.Entry}/approve", approve, "approver");
        await ProjectWorkflowHostTests.SubmitAsync(
            client, $"/api/timesheets/time-entries/{ProjectWorkflowHostTests.Entry}/corrections", correction, "approver");

        EventEnvelope[] baselineEvents = await actor.GetEventsAsync(0);
        AssertExpectedOwnerEvents(baselineEvents);
        ProjectionEventDto[] deliveryEvents = ProjectWorkflowHostTests.DeliveryEvents(baselineEvents);

        // Deliver events 1..3 (positions 11..13) normally, then park a malformed delivery at actual position 14 (sequence 4).
        await DeliverOwnerEventsViaHttpAsync(host, client, catalog, ProjectWorkflowHostTests.Entry, deliveryEvents[..3]);

        using (IServiceScope scope = host.Services.CreateScope())
        {
            ApprovedTimeLedgerProjectionHandler handler = scope.ServiceProvider
                .GetServices<IAsyncDomainProjectionHandler>()
                .OfType<ApprovedTimeLedgerProjectionHandler>()
                .Single();
            var malformed = new SharedProjectionDelivery(
                ProjectWorkflowHostTests.Entry,
                deliveryEvents[3].GlobalPosition,
                "{}"u8.ToArray(),
                [(byte)deliveryEvents[3].GlobalPosition],
                OwnerSequenceNumber: deliveryEvents[3].SequenceNumber);
            (await coordinator.JournalAsync(ledgerScope, lease, malformed, Cancellation))
                .ShouldBe(SharedProjectionJournalResult.Journaled);
            await Should.ThrowAsync<SharedProjectionRetryableFoldException>(() => coordinator.CatchUpAsync(
                ledgerScope,
                (delivery, generation, token) => handler.FoldCatchUpAsync(delivery, generation, coordinator, token),
                Cancellation));
            _ = await coordinator.CatchUpAsync(
                ledgerScope,
                (delivery, generation, token) => handler.FoldCatchUpAsync(delivery, generation, coordinator, token),
                Cancellation);
        }

        SharedProjectionReadResult<JsonObject> degraded = await coordinator.ReadAsync<JsonObject>(
            ledgerScope, ApprovedTimeLedgerEpoch.SlotName, Cancellation);
        degraded.IsDegraded.ShouldBeTrue();

        await ProjectWorkflowHostTests.AssertHumanRefusalAsync(
            client,
            "/api/timesheets/approved-ledger",
            new QueryApprovedTimeLedger { IncludeSupersededRows = true },
            "approver");
        await ProjectWorkflowHostTests.AssertHumanRefusalAsync(
            client,
            "/api/timesheets/time-entries",
            ProjectWorkflowHostTests.Capture("blocked-while-parked"),
            "contributor",
            requestKey: "blocked-while-parked");
        QueryResult degradedSdk = await ProjectWorkflowHostTests.QuerySdkAsync(
            host,
            client,
            catalog,
            CreateSdkLedgerEnvelope(ProjectWorkflowHostTests.Tenant, "approver", includeSupersededRows: true));
        degradedSdk.Success.ShouldBeFalse();
        degradedSdk.PayloadBytes.ShouldBeNull();

        long generationBeforeRecovery = (await coordinator.GetStatusAsync(ledgerScope, Cancellation)).ActiveGeneration;
        const string recoveryOperation = "qualify-project-workflow-parked-recovery";

        // Rebuild unshifted authoritative owner events (positions 11..14) covering the parked position 14.
        DomainSharedProjectionRebuildResponse recovery = await RebuildLedgerViaHttpAsync(
            host, client, catalog, deliveryEvents, recoveryOperation);
        recovery.Phase.ShouldBe(DomainSharedProjectionRebuildPhase.Committed);
        await coordinator.ResolveDeliveryConflictsAsync(ledgerScope, recoveryOperation, Cancellation);

        var recoveredStatus = await coordinator.GetStatusAsync(ledgerScope, Cancellation);
        recoveredStatus.ActiveGeneration.ShouldBeGreaterThan(generationBeforeRecovery);
        SharedProjectionReadResult<JsonObject> recoveredSlot = await coordinator.ReadAsync<JsonObject>(
            ledgerScope, ApprovedTimeLedgerEpoch.SlotName, Cancellation);
        recoveredSlot.IsAvailable.ShouldBeTrue();
        recoveredSlot.IsStale.ShouldBeFalse();
        recoveredSlot.IsDegraded.ShouldBeFalse();

        ProjectWorkflowLedgerEvidence recoveredEvidence = await ReadAllLedgerSurfacesAsync(host, client, catalog);
        AssertBaselineLedgerEvidence(recoveredEvidence);
        AssertOwnerHistoryIdentical(baselineEvents, await actor.GetEventsAsync(0));
    }

    private static async Task AssertPythonCliContractParityAsync(ApprovedTimeLedgerReadModel realLedgerPage)
    {
        string repoRoot = FindRepositoryRoot();
        string scriptsDir = Path.Combine(repoRoot, "scripts");

        // Build two multi-owner histories including non-zero 7th tick digits and non-UTC offsets.
        DateTimeOffset tsUtc7 = new DateTimeOffset(2026, 11, 29, 10, 0, 1, TimeSpan.Zero).AddTicks(1234567);
        DateTimeOffset tsOffset7 = new DateTimeOffset(2026, 11, 29, 12, 0, 2, TimeSpan.FromHours(2)).AddTicks(7654321);
        ProjectionEventDto[] owner0Events =
        [
            new("StoredTimeEntryRecorded", "{\"a\":1}"u8.ToArray(), "json", 1, tsUtc7, "corr-p1", "msg-p1", "contributor", 11)
        ];
        ProjectionEventDto[] owner1Events =
        [
            new("StoredTimeEntryApproved", "{\"b\":2}"u8.ToArray(), "json", 1, tsOffset7, "corr-p2", "msg-p2", "approver", 12)
        ];
        string expectedHist0 = DomainSharedProjectionRebuildFingerprint.ComputeHistory("entry-a", false, owner0Events);
        string expectedHist1 = DomainSharedProjectionRebuildFingerprint.ComputeHistory("entry-b", false, owner1Events);
        string expectedInventory = DomainSharedProjectionRebuildFingerprint.AppendInventory(
            DomainSharedProjectionRebuildFingerprint.AppendInventory(
                DomainSharedProjectionRebuildFingerprint.EmptyInventory, 0, expectedHist0),
            1,
            expectedHist1);

        string payloadJson = JsonSerializer.Serialize(new
        {
            ledger = realLedgerPage,
            entryId = ProjectWorkflowHostTests.Entry,
            owners = new object[]
            {
                new { aggregateId = "entry-a", isErased = false, events = owner0Events },
                new { aggregateId = "entry-b", isErased = false, events = owner1Events }
            }
        }, ProjectWorkflowHostTests.Json);

        const string pythonCode = """
import json, sys
sys.path.insert(0, sys.argv[1])
import qualify_project_workflow as cli
data = json.load(sys.stdin)
norm = cli.normalize_ledger_page(data["ledger"], data["entryId"])
hfps, inv = cli.compute_multi_owner_rebuild_inventory(data["owners"])
print(json.dumps({"norm": norm, "historyFingerprints": hfps, "inventoryFingerprint": inv}))
""";

        var psi = new ProcessStartInfo("python3")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(pythonCode);
        psi.ArgumentList.Add(scriptsDir);

        using Process process = Process.Start(psi).ShouldNotBeNull();
        await process.StandardInput.WriteAsync(payloadJson);
        process.StandardInput.Close();
        string stdout = await process.StandardOutput.ReadToEndAsync(Cancellation);
        string stderr = await process.StandardError.ReadToEndAsync(Cancellation);
        await process.WaitForExitAsync(Cancellation);
        process.ExitCode.ShouldBe(0, stderr);

        JsonNode parsed = JsonNode.Parse(stdout).ShouldNotBeNull();
        parsed["historyFingerprints"]![0]!.GetValue<string>().ShouldBe(expectedHist0);
        parsed["historyFingerprints"]![1]!.GetValue<string>().ShouldBe(expectedHist1);
        parsed["inventoryFingerprint"]!.GetValue<string>().ShouldBe(expectedInventory);

        JsonObject canonical = parsed["norm"]!["canonical"]!.AsObject();
        canonical["row_count"]!.GetValue<int>().ShouldBe(2);
        canonical["freshness_state"]!.GetValue<string>().ShouldBe("Fresh");
        canonical["canUseForExport"]!.GetValue<bool>().ShouldBeTrue();
        JsonArray rows = canonical["rows"]!.AsArray();
        JsonObject currentRow = rows.Single(item => item!["row_id"]!["rowState"]!.GetValue<string>() == "Current")!.AsObject();
        JsonObject supersededRow = rows.Single(item => item!["row_id"]!["rowState"]!.GetValue<string>() == "Superseded")!.AsObject();

        currentRow["effective_values"]!["durationMinutes"]!.GetValue<int>().ShouldBe(75);
        currentRow["effective_values"]!["lockState"]!.GetValue<string>().ShouldBe("LockedFromDirectEdit");
        supersededRow["effective_values"]!["durationMinutes"]!.GetValue<int>().ShouldBe(60);
        supersededRow["effective_values"]!["lockState"]!.GetValue<string>().ShouldBe("SupersededLocked");

        JsonObject approval = currentRow["approval_lineage"]!.AsObject();
        approval["approver_hash"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        approval["decidedAtUtc"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        approval["approvalState"]!.GetValue<string>().ShouldBe("Approved");
        approval["approvalScope"]!.GetValue<string>().ShouldBe("IndividualEntry");
        approval["authoritySource"]!["source"]!.GetValue<string>().ShouldBe("ProjectApprover");

        JsonObject corr = currentRow["correction_lineage"]!.AsObject();
        corr["previousValues"]!["durationMinutes"]!.GetValue<int>().ShouldBe(60);
        corr["correctedValues"]!["durationMinutes"]!.GetValue<int>().ShouldBe(75);

        JsonArray lineage = currentRow["event_lineage"]!.AsArray();
        lineage.Count.ShouldBe(4);
        lineage.Select(item => item!["ordinal"]!.GetValue<long>()).ShouldBe([1L, 2L, 3L, 4L]);
        lineage.ShouldAllBe(item => !string.IsNullOrWhiteSpace(item!["eventName"]!.GetValue<string>()));
        lineage.ShouldAllBe(item => item!["sourceAuthority"]!.GetValue<string>() == nameof(TimeEntryEvidenceSourceAuthority.TimesheetsDomainEvents));
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Hexalith.Timesheets.slnx")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root containing Hexalith.Timesheets.slnx.");
    }

    private static async Task DeliverOwnerEventsViaHttpAsync(
        WebApplicationFactory<Program> host,
        HttpClient client,
        HttpRouteCatalogFixture catalog,
        string ownerId,
        ProjectionEventDto[] delivery)
    {
        string fingerprint = ComputeCatalogFingerprint(host);
        var projectRequest = new ProjectionDispatchRequest(
            new(ProjectWorkflowHostTests.Tenant, "timesheets", ownerId, delivery),
            [ApprovedTimeLedgerEpoch.ProjectionName],
            $"qualify-ledger-delivery-{ownerId}-{delivery[^1].GlobalPosition}",
            fingerprint);
        using HttpResponseMessage response = await ProjectWorkflowHostTests.PostWorkloadAsync(
            host,
            client,
            catalog,
            "/project/v2",
            EventStoreWorkloadOperations.DomainServiceProject,
            projectRequest);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        ProjectionDispatchResponse payload = (await response.Content
            .ReadFromJsonAsync<ProjectionDispatchResponse>(Cancellation))
            .ShouldNotBeNull();
        payload.Outcomes.ShouldHaveSingleItem().Status.ShouldBe(ProjectionDispatchStatus.Completed);
    }

    private static async Task<DomainSharedProjectionRebuildResponse> RebuildLedgerViaHttpAsync(
        WebApplicationFactory<Program> host,
        HttpClient client,
        HttpRouteCatalogFixture catalog,
        ProjectionEventDto[] ownerEvents,
        string operationId,
        Func<DomainSharedProjectionRebuildRequest, DomainSharedProjectionRebuildResponse, CancellationToken, Task>? onTransitionAsync = null)
    {
        string fingerprint = ComputeCatalogFingerprint(host);
        var identity = new DomainSharedProjectionRebuildIdentity(
            ProjectWorkflowHostTests.Tenant,
            "timesheets",
            ApprovedTimeLedgerEpoch.ProjectionName,
            operationId,
            fingerprint);
        var sourceScope = new SharedProjectionSourceScope(identity.TenantId, identity.Domain);
        var owner = new AggregateIdentity(identity.TenantId, identity.Domain, ProjectWorkflowHostTests.Entry);
        AggregateIdentity[][] pages = [.. Enumerable.Range(0, 64).Select(partition =>
            partition == 0 ? new[] { owner } : Array.Empty<AggregateIdentity>())];
        SharedProjectionCapturedSourceOwner[][] capturedPages = new SharedProjectionCapturedSourceOwner[64][];

        bool begun = false;
        bool sealedCut = false;
        bool released = false;
        bool accumulated = false;
        string? sealedFingerprint = null;

        ISharedProjectionSourceRosterActor roster = Substitute.For<ISharedProjectionSourceRosterActor>();
        roster.ReadCaptureProgressAsync(sourceScope, identity.OperationId).Returns(_ => begun
            ? new SharedProjectionSourceCaptureProgress(
                1, sealedCut, !released, accumulated, sealedFingerprint, 1, false)
            : null);
        roster.BeginCaptureAsync(sourceScope, identity.OperationId).Returns(_ =>
        {
            begun = true;
            return 1L;
        });
        roster.ReadPageAsync(sourceScope, identity.OperationId, Arg.Any<int>())
            .Returns(call => new SharedProjectionSourceRosterPage(1, pages[call.Arg<int>()]));
        roster.WriteCapturedPageAsync(
            sourceScope,
            identity.OperationId,
            Arg.Any<int>(),
            Arg.Any<IReadOnlyList<SharedProjectionCapturedSourceOwner>>()).Returns(call =>
        {
            capturedPages[call.ArgAt<int>(2)] = [.. call.ArgAt<IReadOnlyList<SharedProjectionCapturedSourceOwner>>(3)];
            return true;
        });
        roster.SealCaptureAsync(
            sourceScope,
            identity.OperationId,
            Arg.Any<string>(),
            identity.ProjectionType,
            identity.CatalogFingerprint).Returns(call =>
        {
            sealedCut = true;
            sealedFingerprint = call.ArgAt<string>(2);
            return true;
        });
        roster.ReadCapturedPageAsync(sourceScope, identity.OperationId, Arg.Any<int>())
            .Returns(call => new SharedProjectionCapturedSourcePage(1, capturedPages[call.Arg<int>()]));
        roster.ReleaseAppendFenceAsync(sourceScope, identity.OperationId).Returns(_ =>
        {
            released = true;
            return true;
        });
        roster.MarkOwnersAccumulatedAsync(sourceScope, identity.OperationId).Returns(_ =>
        {
            accumulated = true;
            return true;
        });
        roster.CompleteCaptureAsync(sourceScope, identity.OperationId).Returns(_ => accumulated);

        IActorProxyFactory proxies = Substitute.For<IActorProxyFactory>();
        proxies.CreateActorProxy<ISharedProjectionSourceRosterActor>(
            new ActorId(sourceScope.ActorId),
            SharedProjectionSourceRosterActor.ActorTypeName).Returns(roster);

        IAggregateActor aggregate = Substitute.For<IAggregateActor>();
        aggregate.GetStreamMetadataAsync().Returns(new AggregateStreamMetadata(true, ownerEvents[^1].SequenceNumber));
        proxies.CreateActorProxy<IAggregateActor>(Arg.Any<ActorId>(), "AggregateActor").Returns(aggregate);

        IProjectionDeliveryHistoryReader histories = Substitute.For<IProjectionDeliveryHistoryReader>();
        histories.ReadAsync(owner, ownerEvents[^1].SequenceNumber, Arg.Any<CancellationToken>()).Returns(ownerEvents);

        var rebuildGateway = new ProjectWorkflowRebuildGateway(host, client, catalog, onTransitionAsync);
        var producer = new SharedProjectionSourceBeginProducer(
            proxies,
            histories,
            rebuildGateway,
            Options.Create(new EventStoreActorOptions()),
            Options.Create(new SharedProjectionSourceCaptureOptions { EnabledDomains = ["timesheets"] }));
        DomainSharedProjectionRebuildResponse response = await producer.RebuildAsync(identity, Cancellation);
        released.ShouldBeTrue();
        accumulated.ShouldBeTrue();
        return response;
    }

    private static string ComputeCatalogFingerprint(WebApplicationFactory<Program> host)
    {
        using IServiceScope scope = host.Services.CreateScope();
        DomainProjectionIdentityOptions identity = scope.ServiceProvider
            .GetRequiredService<IOptions<DomainProjectionIdentityOptions>>().Value;
        return ProjectionRouteCatalogFingerprint.Compute(
            identity.AppId,
            identity.ServiceVersion,
            scope.ServiceProvider.GetServices<IAsyncDomainProjectionHandler>()
                .Select(handler => new ProjectionDispatchRoute(handler.Domain, handler.ProjectionType)));
    }

    private static async Task<ProjectWorkflowLedgerEvidence> ReadAllLedgerSurfacesAsync(
        WebApplicationFactory<Program> host,
        HttpClient client,
        HttpRouteCatalogFixture catalog)
    {
        ApprovedTimeLedgerReadModel humanApproverAll = await ReadHumanLedgerAsync(
            client, "approver", new QueryApprovedTimeLedger { IncludeSupersededRows = true });
        ApprovedTimeLedgerReadModel humanApproverCurrent = await ReadHumanLedgerAsync(
            client, "approver", new QueryApprovedTimeLedger { IncludeSupersededRows = false });
        ApprovedTimeLedgerReadModel humanContributorAll = await ReadHumanLedgerAsync(
            client, "contributor", new QueryApprovedTimeLedger { IncludeSupersededRows = true });
        ApprovedTimeLedgerReadModel sdkApproverAll = ProjectWorkflowHostTests.ReadSuccessfulPage(
            await ProjectWorkflowHostTests.QuerySdkAsync(
                host,
                client,
                catalog,
                CreateSdkLedgerEnvelope(ProjectWorkflowHostTests.Tenant, "approver", includeSupersededRows: true)));
        ApprovedTimeLedgerReadModel sdkApproverCurrent = ProjectWorkflowHostTests.ReadSuccessfulPage(
            await ProjectWorkflowHostTests.QuerySdkAsync(
                host,
                client,
                catalog,
                CreateSdkLedgerEnvelope(ProjectWorkflowHostTests.Tenant, "approver", includeSupersededRows: false)));
        ApprovedTimeLedgerReadModel sdkContributorAll = ProjectWorkflowHostTests.ReadSuccessfulPage(
            await ProjectWorkflowHostTests.QuerySdkAsync(
                host,
                client,
                catalog,
                CreateSdkLedgerEnvelope(ProjectWorkflowHostTests.Tenant, "contributor", includeSupersededRows: true)));

        return new ProjectWorkflowLedgerEvidence(
            humanApproverAll,
            humanApproverCurrent,
            humanContributorAll,
            sdkApproverAll,
            sdkApproverCurrent,
            sdkContributorAll);
    }

    private static async Task<ApprovedTimeLedgerReadModel> ReadHumanLedgerAsync(
        HttpClient client,
        string actor,
        QueryApprovedTimeLedger query)
    {
        using HttpResponseMessage response = await ProjectWorkflowHostTests.PostHumanAsync(
            client, "/api/timesheets/approved-ledger", query, actor);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<ApprovedTimeLedgerReadModel>(Cancellation)).ShouldNotBeNull();
    }

    private static QueryEnvelope CreateSdkLedgerEnvelope(string tenant, string actor, bool includeSupersededRows)
    {
        var query = new QueryApprovedTimeLedger { IncludeSupersededRows = includeSupersededRows };
        return new QueryEnvelope(
            tenant,
            "timesheets",
            ProjectWorkflowHostTests.Project,
            nameof(QueryApprovedTimeLedger),
            JsonSerializer.SerializeToUtf8Bytes(query, ProjectWorkflowHostTests.Json),
            $"qualify-sdk-query-{tenant}-{actor}-{includeSupersededRows}",
            actor,
            ProjectWorkflowHostTests.Project,
            false,
            null,
            actor,
            "timesheets-test-human",
            false,
            null,
            null)
        {
            CallerAuthority = new QueryCallerAuthority("authenticated-caller", [], [])
        };
    }

    private static void AssertExpectedOwnerEvents(EventEnvelope[] events)
    {
        events.Select(item => item.SequenceNumber).ShouldBe([1L, 2L, 3L, 4L]);
        events.Select(item => item.EventTypeName).ShouldBe(
        [
            typeof(StoredTimeEntryRecorded).FullName!,
            typeof(StoredTimeEntrySubmitted).FullName!,
            typeof(StoredTimeEntryApproved).FullName!,
            typeof(StoredTimeEntryApprovedCorrected).FullName!
        ]);
    }

    private static void AssertOwnerHistoryIdentical(EventEnvelope[] expected, EventEnvelope[] actual)
    {
        actual.Length.ShouldBe(expected.Length);
        for (int index = 0; index < expected.Length; index++)
        {
            actual[index].SequenceNumber.ShouldBe(expected[index].SequenceNumber);
            actual[index].EventTypeName.ShouldBe(expected[index].EventTypeName);
            actual[index].MessageId.ShouldBe(expected[index].MessageId);
            actual[index].Payload.ShouldBe(expected[index].Payload);
        }
    }

    private static void AssertCommentsSuppressed(ApprovedTimeLedgerReadModel page)
    {
        foreach (ApprovedTimeLedgerRowReadModel row in page.Items)
        {
            row.Comment.ShouldBeNull();
            row.CommentProjectionState.ShouldNotBe(TimesheetsCommentPolicyDecision.Allowed);
            if (row.ApprovedCorrection is { } approvedCorrection)
            {
                approvedCorrection.PreviousValues.Comment.ShouldBeNull();
                approvedCorrection.CorrectedValues.Comment.ShouldBeNull();
            }

            if (row.Correction is { } correction)
            {
                correction.PreviousValues.Comment.ShouldBeNull();
                correction.CorrectedValues.Comment.ShouldBeNull();
            }
        }
    }

    private static void AssertBaselineLedgerEvidence(ProjectWorkflowLedgerEvidence evidence)
    {
        ProjectWorkflowHostTests.AssertLedger(evidence.HumanApproverWithSuperseded);
        ProjectWorkflowHostTests.AssertLedger(evidence.HumanContributorWithSuperseded);
        ProjectWorkflowHostTests.AssertLedger(evidence.SdkApproverWithSuperseded);
        ProjectWorkflowHostTests.AssertLedger(evidence.SdkContributorWithSuperseded);

        AssertCommentsSuppressed(evidence.HumanApproverWithSuperseded);
        AssertCommentsSuppressed(evidence.HumanApproverCurrentOnly);
        AssertCommentsSuppressed(evidence.HumanContributorWithSuperseded);
        AssertCommentsSuppressed(evidence.SdkApproverWithSuperseded);
        AssertCommentsSuppressed(evidence.SdkApproverCurrentOnly);
        AssertCommentsSuppressed(evidence.SdkContributorWithSuperseded);

        ApprovedTimeLedgerRowReadModel currentOnly = evidence.HumanApproverCurrentOnly.Items.ShouldHaveSingleItem();
        currentOnly.TimeEntryId.Value.ShouldBe(ProjectWorkflowHostTests.Entry);
        currentOnly.RowState.ShouldBe(ApprovedTimeLedgerRowState.Current);
        currentOnly.DurationMinutes.ShouldBe(75);

        AssertLedgerPagesMatch(evidence.HumanApproverWithSuperseded, evidence.HumanContributorWithSuperseded);
        AssertLedgerPagesMatch(evidence.HumanApproverWithSuperseded, evidence.SdkApproverWithSuperseded);
        AssertLedgerPagesMatch(evidence.HumanApproverWithSuperseded, evidence.SdkContributorWithSuperseded);
        AssertLedgerPagesMatch(evidence.HumanApproverCurrentOnly, evidence.SdkApproverCurrentOnly);
    }

    private static void AssertLedgerEvidenceMatches(
        ProjectWorkflowLedgerEvidence expected,
        ProjectWorkflowLedgerEvidence actual)
    {
        AssertLedgerPagesMatch(expected.HumanApproverWithSuperseded, actual.HumanApproverWithSuperseded);
        AssertLedgerPagesMatch(expected.HumanApproverCurrentOnly, actual.HumanApproverCurrentOnly);
        AssertLedgerPagesMatch(expected.HumanContributorWithSuperseded, actual.HumanContributorWithSuperseded);
        AssertLedgerPagesMatch(expected.SdkApproverWithSuperseded, actual.SdkApproverWithSuperseded);
        AssertLedgerPagesMatch(expected.SdkApproverCurrentOnly, actual.SdkApproverCurrentOnly);
        AssertLedgerPagesMatch(expected.SdkContributorWithSuperseded, actual.SdkContributorWithSuperseded);
    }

    private static void AssertLedgerPagesMatch(
        ApprovedTimeLedgerReadModel expected,
        ApprovedTimeLedgerReadModel actual)
    {
        actual.ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Fresh);
        actual.CanUseForExport.ShouldBe(expected.CanUseForExport);
        actual.ExportReadinessDetail.ShouldBe(expected.ExportReadinessDetail);
        actual.NextCursor.ShouldBe(expected.NextCursor);
        actual.Items.Count.ShouldBe(expected.Items.Count);
        AssertCommentsSuppressed(actual);

        for (int index = 0; index < expected.Items.Count; index++)
        {
            AssertLedgerRowMatches(expected.Items[index], actual.Items[index]);
        }
    }

    private static void AssertLedgerRowMatches(
        ApprovedTimeLedgerRowReadModel expected,
        ApprovedTimeLedgerRowReadModel actual)
    {
        // Row identity
        actual.TimeEntryId.ShouldBe(expected.TimeEntryId);
        actual.RowState.ShouldBe(expected.RowState);

        // Effective values
        actual.Contributor.ShouldBe(expected.Contributor);
        actual.Target.ShouldBe(expected.Target);
        actual.ServiceDate.ShouldBe(expected.ServiceDate);
        actual.DurationMinutes.ShouldBe(expected.DurationMinutes);
        actual.ActivityTypeId.ShouldBe(expected.ActivityTypeId);
        actual.ActivityTypeScope.ShouldBe(expected.ActivityTypeScope);
        actual.BillableState.ShouldBe(expected.BillableState);
        actual.ContributorCategory.ShouldBe(expected.ContributorCategory);
        actual.LockEvidence.ShouldBe(expected.LockEvidence);
        actual.AiMetrics.ShouldBe(expected.AiMetrics);
        actual.Comment.ShouldBe(expected.Comment);
        actual.CommentProjectionState.ShouldBe(expected.CommentProjectionState);
        actual.DisplayHydration.ShouldBe(expected.DisplayHydration);

        // Approval & correction lineage
        actual.ApprovalDecision.ShouldBe(expected.ApprovalDecision);
        actual.ApprovedCorrection.ShouldBe(expected.ApprovedCorrection);
        actual.Correction.ShouldBe(expected.Correction);
        actual.EventLineage.ShouldBe(expected.EventLineage);
    }

    private static async Task AssertSecondTenantDeniedAtEverySurfaceAsync(
        WebApplicationFactory<Program> host,
        HttpClient client,
        HttpRouteCatalogFixture catalog,
        AggregateActor actor,
        IEventStoreGatewayClient gateway,
        EventEnvelope[] expectedEvents,
        RecordTimeEntry capture,
        SubmitTimeEntriesForApproval submit,
        ApproveTimeEntry approve,
        CorrectApprovedTimeEntry correction,
        string stage)
    {
        int gatewayCallsBefore = gateway.ReceivedCalls().Count();
        DomainServiceCurrentState currentState = await ProjectWorkflowHostTests.ReadOwnerStateAsync(actor);

        // Second-tenant human write denials (capture, submit, approve, correct)
        await ProjectWorkflowHostTests.AssertHumanRefusalAsync(
            client,
            "/api/timesheets/time-entries",
            ProjectWorkflowHostTests.Capture($"second-tenant-entry-{stage}"),
            "contributor",
            SecondTenant,
            requestKey: $"second-tenant-capture-{stage}");
        await ProjectWorkflowHostTests.AssertHumanRefusalAsync(
            client,
            $"/api/timesheets/time-entries/{ProjectWorkflowHostTests.Entry}/submit",
            submit,
            "contributor",
            SecondTenant,
            requestKey: $"second-tenant-submit-{stage}");
        await ProjectWorkflowHostTests.AssertHumanRefusalAsync(
            client,
            $"/api/timesheets/time-entries/{ProjectWorkflowHostTests.Entry}/approve",
            approve,
            "approver",
            SecondTenant,
            requestKey: $"second-tenant-approve-{stage}");
        await ProjectWorkflowHostTests.AssertHumanRefusalAsync(
            client,
            $"/api/timesheets/time-entries/{ProjectWorkflowHostTests.Entry}/corrections",
            correction,
            "approver",
            SecondTenant,
            requestKey: $"second-tenant-correct-{stage}");

        // Second-tenant human ledger read denials (approver & contributor)
        await ProjectWorkflowHostTests.AssertHumanRefusalAsync(
            client,
            "/api/timesheets/approved-ledger",
            new QueryApprovedTimeLedger { IncludeSupersededRows = true },
            "approver",
            SecondTenant);
        await ProjectWorkflowHostTests.AssertHumanRefusalAsync(
            client,
            "/api/timesheets/approved-ledger",
            new QueryApprovedTimeLedger { IncludeSupersededRows = true },
            "contributor",
            SecondTenant);

        // Zero gateway submissions from any second-tenant human call
        gateway.ReceivedCalls().Count().ShouldBe(gatewayCallsBefore);

        // Second-tenant SDK /process denials for all four commands (both second-tenant envelope and cross-tenant intent)
        var secondTenantRef = new TenantReference(SecondTenant);
        foreach ((object intent, string verifiedActor, DomainServiceCurrentState? state) in new (object, string, DomainServiceCurrentState?)[]
        {
            (new CommitProjectTimeEntryRecord(capture, secondTenantRef, new("contributor")), "contributor", null),
            (new CommitProjectTimeEntrySubmit(submit, secondTenantRef, new("contributor")), "contributor", currentState),
            (new CommitProjectTimeEntryApprove(approve, secondTenantRef, new("approver")), "approver", currentState),
            (new CommitProjectTimeEntryCorrect(correction, secondTenantRef, new("approver")), "approver", currentState)
        })
        {
            await ProjectWorkflowHostTests.AssertSdkCommandRefusedAsync(
                host, client, catalog, intent, verifiedActor, state: state, envelopeTenant: SecondTenant);
            await ProjectWorkflowHostTests.AssertSdkCommandRefusedAsync(
                host, client, catalog, intent, verifiedActor, state: state, envelopeTenant: ProjectWorkflowHostTests.Tenant);
        }

        // Second-tenant SDK /query denials (approver & contributor)
        foreach (string actorId in new[] { "approver", "contributor" })
        {
            QueryResult sdkDenied = await ProjectWorkflowHostTests.QuerySdkAsync(
                host,
                client,
                catalog,
                CreateSdkLedgerEnvelope(SecondTenant, actorId, includeSupersededRows: true));
            sdkDenied.Success.ShouldBeFalse();
            sdkDenied.PayloadBytes.ShouldBeNull();
        }

        // Zero persisted owner events added by any second-tenant probe
        AssertOwnerHistoryIdentical(expectedEvents, await actor.GetEventsAsync(0));
    }
}
