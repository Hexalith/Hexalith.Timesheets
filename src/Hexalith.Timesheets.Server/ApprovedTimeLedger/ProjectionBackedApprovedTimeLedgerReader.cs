using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.Client.Queries;
using Hexalith.EventStore.Contracts.Queries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Queries.Reporting;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.ReadModels.ApprovedTimeLedger;
using Hexalith.Timesheets.ReadModels.TimeEntries;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.Policies;
using Hexalith.Timesheets.Server.TimeEntries;

using Microsoft.Extensions.Logging;

namespace Hexalith.Timesheets.Server.ApprovedTimeLedger;

/// <summary>Reads one generation-selected, tenant-bound ledger snapshot through the SDK.</summary>
public sealed class ProjectionBackedApprovedTimeLedgerReader(
    SharedProjectionEpochCoordinator coordinator, IQueryCursorCodec cursorCodec, TimesheetsEvidencePolicyOptions evidencePolicy,
    ILogger<ProjectionBackedApprovedTimeLedgerReader>? logger = null)
    : IApprovedTimeLedgerProjectionReader
{
    /// <inheritdoc />
    public async ValueTask<bool> IsDeliveryAvailableAsync(TimesheetsRequestContext context, CancellationToken cancellationToken)
    {
        if (!context.IsProjectWorkflow || context.Tenant is not { } tenant)
        {
            return DeliveryUnavailable();
        }

        try
        {
            SharedProjectionReadResult<ApprovedTimeLedgerSnapshot> selected = await ReadSelectedAsync(
                tenant.TenantId, cancellationToken).ConfigureAwait(false);
            // A registered writer establishes an epoch before the first owner event. Ordinary
            // pending delivery and rebuild capture both appear stale, but only the former is writable.
            bool available = selected is { IsAvailable: true, IsDegraded: false } && (selected.Value is { } snapshot
                ? !string.IsNullOrWhiteSpace(selected.SelectedETag) && IsTenantSnapshot(snapshot, tenant.TenantId)
                : selected.SelectedETag is null);
            if (available && selected.IsStale)
            {
                SharedProjectionEpochStatus status = await coordinator.GetStatusAsync(ApprovedTimeLedgerEpoch.CreateScope(tenant.TenantId),
                    cancellationToken).ConfigureAwait(false);
                available = status is { IsBuilding: false, IsAborting: false, IsOffboarded: false, IsDegraded: false }
                    && status.ActiveGeneration == selected.Generation;
            }

            return available ? true : DeliveryUnavailable();
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return DeliveryUnavailable();
        }
    }

    /// <inheritdoc />
    public async ValueTask<ApprovedTimeLedgerReadModel?> QueryAsync(
        TimesheetsRequestContext context, QueryApprovedTimeLedger query, CancellationToken cancellationToken)
    {
        if (!context.IsProjectWorkflow || context.Tenant is null || context.Actor is null || query.Work is not null)
        {
            return Withhold("ledger-scope");
        }

        try
        {
            string tenant = context.Tenant.TenantId;
            SharedProjectionReadResult<ApprovedTimeLedgerSnapshot> selected = await ReadSelectedAsync(
                tenant, cancellationToken).ConfigureAwait(false);
            if (!IsHealthy(selected) || selected.Value is not { } snapshot
                || string.IsNullOrWhiteSpace(selected.SelectedETag) || !IsTenantSnapshot(snapshot, tenant))
            {
                return Withhold("ledger-snapshot");
            }

            string version = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { selected.Generation, selected.SelectedETag, snapshot.Position })));
            string scope = QueryCursorScope.Create().Add("tenant", tenant).Add("actor", context.Actor.PartyId)
                .Add("version", version).Add("filters", JsonSerializer.Serialize(query with { Cursor = null })).Build();
            if (!cursorCodec.TryDecode(query.Cursor, nameof(QueryApprovedTimeLedger), scope, out string? position, out _)
                || position is not null && !int.TryParse(position, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                return Withhold("ledger-cursor");
            }

            int offset = position is null ? 0 : int.Parse(position, CultureInfo.InvariantCulture);
            int size = EffectivePageSize(query.PageSize);
            List<ApprovedTimeLedgerRowReadModel> rows = [];
            foreach (var owner in snapshot.Owners)
            {
                TimeEntryEvidenceReadModel evidence = TimeEntryEvidenceCompactStorage.Unpack(owner.Value);
                if (evidence.TimeEntryId.Value != owner.Key)
                {
                    return Withhold("ledger-owner");
                }

                if (evidence.ApprovalState != TimeEntryApprovalState.Approved
                    || evidence.Target.TargetKind != TimeEntryTargetKind.Project)
                {
                    continue;
                }

                if (evidence.ApprovalDecision is not { } approval || approval.Tenant != context.Tenant
                    || approval.TimeEntryId != evidence.TimeEntryId
                    || evidence.ApprovedCorrection is { } corrected
                        && (corrected.Tenant != context.Tenant || corrected.TimeEntryId != evidence.TimeEntryId)
                    || evidence.Correction is { } correction
                        && (correction.Tenant != context.Tenant || correction.TimeEntryId != evidence.TimeEntryId))
                {
                    return Withhold("ledger-lineage");
                }

                bool publish = evidencePolicy.AllowsProjectionPublication();
                ApprovedTimeLedgerRowReadModel current = ApprovedTimeLedgerRowReadModel.CurrentFromEvidence(evidence, publish);
                ApprovedTimeLedgerRowReadModel? superseded = ApprovedTimeLedgerRowReadModel.SupersededFromApprovedCorrection(evidence, publish);
                if (query.Includes(current))
                {
                    rows.Add(current);
                }

                if (superseded is not null
                    && superseded.Target.TargetKind == TimeEntryTargetKind.Project
                    && query.Includes(superseded))
                {
                    rows.Add(superseded);
                }
            }

            ApprovedTimeLedgerRowReadModel[] items = ApprovedTimeLedgerOrdering.Sort(rows, query).Skip(offset).Take(size).ToArray();
            string? next = offset < rows.Count - items.Length
                ? cursorCodec.Encode(nameof(QueryApprovedTimeLedger), scope, (offset + items.Length).ToString(CultureInfo.InvariantCulture))
                : null;
            if (next?.Length > QueryPolicyLimits.MaxCursorLength)
            {
                return Withhold("ledger-cursor");
            }

            ProjectWorkflowLog.Accepted(logger, "ledger-page-read");
            return new ApprovedTimeLedgerReadModel(items, next,
                new(ProjectionFreshnessState.Fresh, snapshot.Position.ToString(CultureInfo.InvariantCulture), null, null),
                true, string.Empty)
            {
                ExportSnapshotId = version
            };
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return Withhold("ledger-read");
        }
    }

    /// <summary>Applies ledger limits without changing the requested size bound into the cursor.</summary>
    internal static int EffectivePageSize(int requested)
        => requested <= 0 ? QueryPolicyLimits.DefaultPageSize : Math.Min(requested, 500);

    private Task<SharedProjectionReadResult<ApprovedTimeLedgerSnapshot>> ReadSelectedAsync(
        string tenant, CancellationToken cancellationToken)
        => coordinator.ReadAsync<ApprovedTimeLedgerSnapshot>(
            ApprovedTimeLedgerEpoch.CreateScope(tenant), ApprovedTimeLedgerEpoch.SlotName, cancellationToken);

    private static bool IsHealthy(SharedProjectionReadResult<ApprovedTimeLedgerSnapshot> selected)
        => selected is { IsAvailable: true, IsStale: false, IsDegraded: false };

    private static bool IsTenantSnapshot(ApprovedTimeLedgerSnapshot snapshot, string tenant)
        => snapshot.TenantId == tenant && snapshot.Owners is not null && snapshot.Position >= 0;

    private bool DeliveryUnavailable()
    {
        ProjectWorkflowLog.Withheld(logger, "ledger-delivery");
        return false;
    }

    private ApprovedTimeLedgerReadModel? Withhold(string gate)
    {
        ProjectWorkflowLog.Withheld(logger, gate);
        return null;
    }
}
