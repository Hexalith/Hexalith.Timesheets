using Hexalith.EventStore.Contracts.Commands;

namespace Hexalith.Timesheets.Server.MagicLinks;

/// <summary>Describes the evidence available after observing a durable command submission.</summary>
/// <param name="Status">The command status returned by EventStore, if observed.</param>
/// <param name="WasPresentAtPreflight">Whether the status was available before attempting submission.</param>
/// <param name="Recovered">Whether the caller's alternate verification established the committed batch.</param>
/// <param name="SubmitRefused">Whether the gateway explicitly refused the submission without retry guidance.</param>
internal readonly record struct DurableSubmissionObservation(
    CommandStatusQueryResponse? Status,
    bool WasPresentAtPreflight,
    bool Recovered = false,
    bool SubmitRefused = false);
