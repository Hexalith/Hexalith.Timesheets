using Hexalith.EventStore.Contracts.Commands;

namespace Hexalith.Timesheets.Server.MagicLinks;

/// <summary>Describes the evidence available after observing a durable command submission.</summary>
/// <param name="Status">The command status returned by EventStore, if observed.</param>
/// <param name="WasPresentAtPreflight">Whether the status was available before attempting submission.</param>
/// <param name="SubmitRefused">Whether the gateway explicitly refused the submission without retry guidance.</param>
/// <param name="WasCompletedAtPreflight">Whether the returned completion was already visible on the initial probe.</param>
/// <param name="ReplayedNoOp">Whether the owner identified a previously retained authority no-op on duplicate submit.</param>
internal readonly record struct DurableSubmissionObservation(
    CommandStatusQueryResponse? Status,
    bool WasPresentAtPreflight,
    bool SubmitRefused = false,
    bool WasCompletedAtPreflight = false,
    bool ReplayedNoOp = false);
