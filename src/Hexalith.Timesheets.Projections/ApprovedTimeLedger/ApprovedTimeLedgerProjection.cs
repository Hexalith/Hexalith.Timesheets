using System.Globalization;
using System.Text;

using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Queries.Reporting;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Projections.TimeEntries;
using Hexalith.Timesheets.ReadModels.ApprovedTimeLedger;
using Hexalith.Timesheets.Server.Policies;

namespace Hexalith.Timesheets.Projections.ApprovedTimeLedger;

public sealed class ApprovedTimeLedgerProjection
{
    public const string ProjectionName = ApprovedTimeLedgerEpoch.ProjectionName;

    private const int DefaultPageSize = 50;

    private const int MaxPageSize = 500;

    private readonly TimeEntryEvidenceProjection _evidenceProjection = new();

    private readonly bool _trustedPublicationAllowed;

    public ApprovedTimeLedgerProjection()
    {
    }

    public ApprovedTimeLedgerProjection(TimesheetsEvidencePolicyOptions evidencePolicyOptions)
    {
        ArgumentNullException.ThrowIfNull(evidencePolicyOptions);
        _trustedPublicationAllowed = evidencePolicyOptions.AllowsProjectionPublication();
    }

    public ApprovedTimeLedgerReadModel Project(
        string tenantId,
        IEnumerable<TimeEntryProjectionEvent> events,
        TimesheetsProjectionCheckpoint checkpoint,
        QueryApprovedTimeLedger query)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(query);

        checkpoint.ValidateTenant(tenantId);

        List<ApprovedTimeLedgerRowReadModel> rows = [];
        foreach (TimeEntryEvidenceReadModel evidence in _evidenceProjection.ProjectTenantHistory(tenantId, events, checkpoint))
        {
            if (evidence.ApprovalState != TimeEntryApprovalState.Approved
                || evidence.ApprovalDecision is null)
            {
                continue;
            }

            rows.Add(ApprovedTimeLedgerRowReadModel.CurrentFromEvidence(evidence, _trustedPublicationAllowed));

            ApprovedTimeLedgerRowReadModel? superseded = ApprovedTimeLedgerRowReadModel
                .SupersededFromApprovedCorrection(evidence, _trustedPublicationAllowed);
            if (superseded is not null)
            {
                rows.Add(superseded);
            }
        }

        IReadOnlyList<ApprovedTimeLedgerRowReadModel> filteredRows = rows
            .Where(query.Includes)
            .ToArray();
        IReadOnlyList<ApprovedTimeLedgerRowReadModel> sortedRows = ApprovedTimeLedgerOrdering.Sort(filteredRows, query);
        int pageSize = NormalizePageSize(query.PageSize);
        int offset = DecodeCursor(query.Cursor);
        ApprovedTimeLedgerRowReadModel[] pageItems = sortedRows
            .Skip(offset)
            .Take(pageSize)
            .ToArray();
        string? nextCursor = offset + pageItems.Length < sortedRows.Count
            ? EncodeCursor(offset + pageItems.Length)
            : null;
        ProjectionFreshnessMetadata freshness = ProjectionFreshnessMetadataMapper.ToMetadata(checkpoint);

        return new(
            pageItems,
            nextCursor,
            freshness,
            checkpoint.CanServeReads,
            !checkpoint.CanServeReads
                ? "Projection freshness does not allow export preview."
                : pageItems.Length == 0
                    ? "No approved ledger rows are available for export preview."
                    : "Approved ledger rows are fresh enough for export preview.");
    }

    private static int NormalizePageSize(int requestedPageSize)
        => requestedPageSize <= 0
            ? DefaultPageSize
            : Math.Min(requestedPageSize, MaxPageSize);

    private static string EncodeCursor(int offset)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"offset:{offset}")));

    private static int DecodeCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return 0;
        }

        try
        {
            string decoded = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            const string Prefix = "offset:";
            return decoded.StartsWith(Prefix, StringComparison.Ordinal)
                && int.TryParse(decoded[Prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out int offset)
                && offset > 0
                    ? offset
                    : 0;
        }
        catch (FormatException)
        {
            return 0;
        }
    }
}
