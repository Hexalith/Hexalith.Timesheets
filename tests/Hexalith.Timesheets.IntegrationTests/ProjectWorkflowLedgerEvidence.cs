using Hexalith.Timesheets.Contracts.Models;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>Captures human and SDK approved-ledger readouts for exact cross-boundary comparison.</summary>
/// <param name="HumanApproverWithSuperseded">The approver's human ledger page including superseded rows.</param>
/// <param name="HumanApproverCurrentOnly">The approver's human ledger page containing current rows only.</param>
/// <param name="HumanContributorWithSuperseded">The contributor's human ledger page including superseded rows.</param>
/// <param name="SdkApproverWithSuperseded">The approver's SDK <c>/query</c> ledger page including superseded rows.</param>
/// <param name="SdkApproverCurrentOnly">The approver's SDK <c>/query</c> ledger page containing current rows only.</param>
/// <param name="SdkContributorWithSuperseded">The contributor's SDK <c>/query</c> ledger page including superseded rows.</param>
internal sealed record ProjectWorkflowLedgerEvidence(
    ApprovedTimeLedgerReadModel HumanApproverWithSuperseded,
    ApprovedTimeLedgerReadModel HumanApproverCurrentOnly,
    ApprovedTimeLedgerReadModel HumanContributorWithSuperseded,
    ApprovedTimeLedgerReadModel SdkApproverWithSuperseded,
    ApprovedTimeLedgerReadModel SdkApproverCurrentOnly,
    ApprovedTimeLedgerReadModel SdkContributorWithSuperseded);
