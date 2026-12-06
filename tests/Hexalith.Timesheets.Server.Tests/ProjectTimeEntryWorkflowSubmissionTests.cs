using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.Timesheets.Contracts.Commands.TimeEntries;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.ApprovedTimeLedger;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.TimeEntries;
using Hexalith.Timesheets.Server.TimesheetPeriods;

using Microsoft.Extensions.Options;

using NSubstitute;

using Shouldly;

namespace Hexalith.Timesheets.Server.Tests;

/// <summary>Verifies the caller-side owner isolation before trusted Project submits a command.</summary>
public sealed class ProjectTimeEntryWorkflowSubmissionTests
{
    /// <summary>Rejects reserved period owners without consulting authorization or dispatch dependencies.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReservedPeriodOwnerIsRefusedBeforeDispatch(bool upperCase)
    {
        string ownerId = TimesheetPeriodLineage.Owner(new("week-1"));
        var owner = new TimeEntryId(upperCase ? ownerId.ToUpperInvariant() : ownerId);
        IEventStoreGatewayClient gateway = Substitute.For<IEventStoreGatewayClient>();
        ITimesheetsAccessGuard guard = Substitute.For<ITimesheetsAccessGuard>();
        IApprovedTimeLedgerProjectionReader ledger = Substitute.For<IApprovedTimeLedgerProjectionReader>();
        var workflow = new ProjectTimeEntryWorkflowSubmission(guard, ledger,
            new MagicLinkDurableSubmissionService(gateway, Options.Create(new MagicLinkSubmissionPollingOptions())));
        var context = TimesheetsRequestContext.ForProjectWorkflow(new("tenant-1"), new("approver"), "request-1");

        var outcome = await workflow.SubmitAsync(context, owner, new ApproveTimeEntry(owner, new("decision-1")),
            "request-key", TestContext.Current.CancellationToken);

        outcome.ShouldBe(ProjectTimeEntrySubmissionOutcome.Refused);
        await guard.DidNotReceive().AuthorizeAsync(Arg.Any<TimesheetsAuthorizationRequest>(), Arg.Any<CancellationToken>());
        await ledger.DidNotReceive().IsDeliveryAvailableAsync(Arg.Any<TimesheetsRequestContext>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().SubmitWorkloadCommandAsync(Arg.Any<SubmitCommandRequest>(), Arg.Any<CancellationToken>());
        await gateway.DidNotReceive().GetWorkloadCommandStatusAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }
}
