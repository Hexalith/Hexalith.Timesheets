using System.Buffers;
using System.Text;
using System.Text.Json;

using Hexalith.EventStore.Contracts.Identity;
using Hexalith.Timesheets.Contracts.Events.Exports;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Queries.Reporting;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.Authorization;

namespace Hexalith.Timesheets.Server.Exports;

/// <summary>Defines the v1 request owner and the command identity bound to its original receipt.</summary>
internal static class ApprovedTimeExportReceipt
{
    private const string OwnerPrefix = "finance-export-";

    internal static QueryApprovedTimeLedger Normalize(QueryApprovedTimeLedger filters)
    {
        string? period = string.IsNullOrWhiteSpace(filters.TenantLocalPeriodKey)
            ? null : string.Join('/', filters.TenantLocalPeriodKey.Split('/', StringSplitOptions.TrimEntries));
        return filters with { TenantLocalPeriodKey = period, PageSize = filters.PageSize <= 0 ? 50 : Math.Min(500, filters.PageSize) };
    }

    /// <summary>Describes which row states the filters actually select, retaining the submitted flags in Filters.</summary>
    internal static ApprovedTimeExportScope Scope(QueryApprovedTimeLedger filters, int rowCount)
    {
        bool currentOnly = filters.CurrentRowsOnly && !filters.IncludeSupersededRows;
        return new(filters, rowCount, !currentOnly, currentOnly);
    }

    /// <summary>Projects the effective scope of an already verified stored receipt.</summary>
    internal static ApprovedTimeExportScope EffectiveScope(ApprovedTimeExportScope scope)
    {
        ApprovedTimeExportScope effective = Scope(scope.Filters, scope.RowCount);
        return scope with { CurrentRowsOnly = effective.CurrentRowsOnly, IncludesSupersededRows = effective.IncludesSupersededRows };
    }

    internal static TimesheetsAuthorizationRequest Authority(TimesheetsRequestContext context, QueryApprovedTimeLedger? filters)
        => new(context, TimesheetsOperation.Export) { Project = filters?.Project, Work = filters?.Work, Contributor = filters?.Contributor };

    /// <summary>Checks an optional explicit request key against the v1 length and text rules.</summary>
    internal static bool ValidRequestId(string? id)
        => id is null || (id.Length <= 256 && ValidIdentifier(id));

    /// <summary>Checks a required identifier for nonblank, control-free, lossless text.</summary>
    internal static bool ValidIdentifier(string? value)
        => !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl) && IsWellFormed(value);

    /// <summary>Checks requester, tenant, correlation and optional request identity independently of storage naming.</summary>
    /// <param name="receipt">The proposed or stored finance receipt.</param>
    /// <returns>Whether all attribution fields can be recorded without changing their values.</returns>
    internal static bool HasValidAttribution(ApprovedTimeExported receipt)
        => HasValidAttribution(receipt.Requester?.PartyId, receipt.Tenant?.TenantId, receipt.CorrelationId)
            && ValidRequestId(receipt.RequestId);

    /// <summary>Checks the attribution required on both preview and generation requests.</summary>
    /// <param name="requester">The authenticated finance party identifier.</param>
    /// <param name="tenant">The exact tenant identifier before storage canonicalization.</param>
    /// <param name="correlation">The trace identifier and fallback request key.</param>
    /// <returns>Whether all three identifiers are present and safe to record.</returns>
    internal static bool HasValidAttribution(string? requester, string? tenant, string? correlation)
        => ValidIdentifier(requester) && ValidIdentifier(tenant) && ValidIdentifier(correlation);

    /// <summary>Omits malformed text from blocked metadata. A changed filter set must never be executed or recorded.</summary>
    internal static QueryApprovedTimeLedger FiltersForMetadata(QueryApprovedTimeLedger filters)
        => filters with
        {
            Project = IsWellFormed(filters.Project?.ProjectId) ? filters.Project : null,
            Work = IsWellFormed(filters.Work?.WorkId) ? filters.Work : null,
            Contributor = IsWellFormed(filters.Contributor?.PartyId) ? filters.Contributor : null,
            ActivityTypeId = IsWellFormed(filters.ActivityTypeId?.Value) ? filters.ActivityTypeId : null,
            TenantLocalPeriodKey = IsWellFormed(filters.TenantLocalPeriodKey) ? filters.TenantLocalPeriodKey : null,
            Cursor = IsWellFormed(filters.Cursor) ? filters.Cursor : null
        };

    /// <summary>Checks the ledger version text and any supplied UTC snapshot instant.</summary>
    internal static bool HasValidSnapshot(ApprovedTimeExportScope scope)
        => (scope.LedgerCheckpoint is null || !string.IsNullOrWhiteSpace(scope.LedgerCheckpoint))
            && IsWellFormed(scope.LedgerCheckpoint) && IsWellFormed(scope.LedgerCursor)
            && ValidSnapshotTime(scope.LedgerAsOfUtc);

    /// <summary>Checks request, generation and optional snapshot instants, including offsets ignored by record equality.</summary>
    /// <param name="receipt">The proposed or acknowledged finance receipt.</param>
    /// <param name="allowClockSkew">Allows an earlier generation clock only while looking for an existing receipt.</param>
    /// <returns>Whether the instants are present where required, in UTC and correctly ordered for this operation.</returns>
    internal static bool HasValidTimestamps(ApprovedTimeExported receipt, bool allowClockSkew = false)
        => IsUtcInstant(receipt.RequestedAtUtc) && IsUtcInstant(receipt.GeneratedAtUtc)
            && (allowClockSkew || receipt.GeneratedAtUtc >= receipt.RequestedAtUtc)
            && ValidSnapshotTime(receipt.OutputScope?.LedgerAsOfUtc);

    /// <summary>Resolves an EventStore owner tenant only for a fully attributed request.</summary>
    internal static bool TryGetOwnerTenant(ApprovedTimeExported receipt, out string storageTenant)
    {
        storageTenant = string.Empty;
        return HasValidAttribution(receipt) && TenantCanonicalizer.TryCanonicalize(receipt.Tenant.TenantId, out storageTenant);
    }

    private static bool ValidSnapshotTime(DateTimeOffset? instant)
        => instant is null || IsUtcInstant(instant.Value);

    private static bool IsUtcInstant(DateTimeOffset value)
        => value != default && value.Offset == TimeSpan.Zero;

    // EventStore lowercases the storage tenant. Timesheets authorization and payload comparisons retain the exact tenant.
    internal static string Owner(string storageTenant, ApprovedTimeExported receipt)
        => OwnerPrefix + MagicLinkDurableSubmissionService.CreateMessageId(
            JsonSerializer.Serialize(new[] { storageTenant, receipt.RequestId ?? receipt.CorrelationId }));

    internal static bool IsReceiptOwner(string owner)
        => owner.StartsWith(OwnerPrefix, StringComparison.Ordinal)
            && MessageIdGrammar.IsValid(owner[OwnerPrefix.Length..], version: 2);

    // Frozen v1 scalar order. Future public record properties do not change the lineage of stored receipts.
    // Validation requires scope.Filters == Filters and checks duplicate scope fields before deriving this identity.
    internal static string MessageId(ApprovedTimeExported receipt, string attemptId)
    {
        var filters = receipt.Filters;
        var scope = receipt.OutputScope;
        object?[] fields =
        [
            attemptId, receipt.RequestId, receipt.Tenant.TenantId, receipt.Requester!.PartyId, receipt.CorrelationId,
            receipt.RequestedAtUtc, receipt.GeneratedAtUtc, filters.Project?.ProjectId, filters.Work?.WorkId,
            filters.Contributor?.PartyId, filters.ActivityTypeId?.Value, filters.TenantLocalPeriodKey,
            filters.ServiceDateFrom, filters.ServiceDateTo, (int?)filters.BillableState, filters.CurrentRowsOnly,
            filters.IncludeSupersededRows, (int)filters.SortBy, (int)filters.SortDirection, filters.PageSize,
            scope.LedgerCheckpoint, scope.LedgerCursor, scope.LedgerAsOfUtc, (int)receipt.FreshnessState,
            receipt.RowCount, (int)receipt.Format, receipt.FormatVersion, receipt.OutputContentHashSha256, receipt.OutputRowsHashSha256
        ];
        return MagicLinkDurableSubmissionService.CreateMessageId("approved-time-export-receipt-v1\n" + JsonSerializer.Serialize(fields));
    }

    internal static bool IsValid(ApprovedTimeExported receipt, out string storageTenant, bool allowLegacyScopeFlags = false)
        => TryGetOwnerTenant(receipt, out storageTenant) && HasValidTimestamps(receipt)
            && receipt.Format == ApprovedTimeExportFormat.Csv && receipt.FormatVersion == "approved-time-export.csv.v1"
            && receipt.FreshnessState == ProjectionFreshnessState.Fresh
            && receipt.Filters is { BillableState: BillableState.Billable, Cursor: null } filters
            && filters == FiltersForMetadata(filters) && filters == Normalize(filters)
            && receipt.OutputScope is { RowCount: > 0 } scope && scope.RowCount == receipt.RowCount
            && HasValidSnapshot(scope) && scope.Filters == filters
            && (scope == EffectiveScope(scope) || (allowLegacyScopeFlags
                && scope.IncludesSupersededRows == filters.IncludeSupersededRows && scope.CurrentRowsOnly == filters.CurrentRowsOnly))
            && IsSha256(receipt.OutputContentHashSha256) && IsSha256(receipt.OutputRowsHashSha256);

    private static bool IsSha256(string? hash)
        => hash is { Length: 64 } && hash.All(static c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    /// <summary>Checks that optional text contains no unpaired UTF-16 surrogates.</summary>
    internal static bool IsWellFormed(string? value)
    {
        ReadOnlySpan<char> remaining = value.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out _, out int consumed) != OperationStatus.Done)
            {
                return false;
            }

            remaining = remaining[consumed..];
        }

        return true;
    }
}
