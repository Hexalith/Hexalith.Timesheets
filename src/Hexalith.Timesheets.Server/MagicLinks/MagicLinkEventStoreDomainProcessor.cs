using System.Reflection;
using System.Text.Json;

using Hexalith.EventStore.Client.Events;
using Hexalith.EventStore.Client.Handlers;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Identity;
using Hexalith.EventStore.Contracts.Events;
using Hexalith.EventStore.Contracts.Results;
using Hexalith.EventStore.DomainService;
using Hexalith.Timesheets.Contracts.Commands.MagicLinks;
using Hexalith.Timesheets.Contracts.Commands.ExternalContributions;
using Hexalith.Timesheets.Contracts.Events.MagicLinks;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.ActivityTypes;
using Hexalith.Timesheets.Server.MagicLinks.Commands;
using Hexalith.Timesheets.Server.Exports;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.Runtime;
using Hexalith.Timesheets.Server.TimeEntries;
using Hexalith.Timesheets.Server.TimeEntries.Commands;
using Hexalith.Timesheets.Server.TimesheetPeriods;

namespace Hexalith.Timesheets.Server.MagicLinks;

/// <summary>Processes magic-link use against the Time Entry actor's current state.</summary>
public sealed class MagicLinkEventStoreDomainProcessor(
    EventStoreMagicLinkConfirmationCapabilityStateLoader stateLoader,
    MagicLinkConfirmationCapabilityCommandService commandService,
    ExternalContributionCommandService externalContributionService,
    TimeProvider clock,
    IMagicLinkSystemExpiryAuthorizer systemExpiryAuthorizer,
    ITimesheetsAccessGuard? exportAccessGuard,
    ProjectTimeEntryEventStoreReceiver? projectWorkflow,
    TimesheetPeriodEventStoreReceiver? periodWorkflow) : IDomainProcessor, IAsyncDomainProcessor, IDomainCommandPayloadInventory
{
    private static readonly JsonSerializerOptions _strictJsonOptions = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false
    };

    /// <inheritdoc/>
    public IReadOnlyList<Type> CommandPayloadTypes => TimesheetsRouteCatalogDeclarations.PayloadTypes;

    /// <summary>Preserves the original constructor with system expiry denied by default.</summary>
    /// <param name="stateLoader">The authoritative state loader.</param>
    /// <param name="commandService">The capability command service.</param>
    /// <param name="externalContributionService">The contribution command service.</param>
    /// <param name="clock">The processing clock.</param>
    public MagicLinkEventStoreDomainProcessor(
        EventStoreMagicLinkConfirmationCapabilityStateLoader stateLoader,
        MagicLinkConfirmationCapabilityCommandService commandService,
        ExternalContributionCommandService externalContributionService,
        TimeProvider clock)
        : this(stateLoader, commandService, externalContributionService, clock, new DenyAllMagicLinkSystemExpiryAuthorizer())
    {
    }

    /// <summary>Preserves the existing constructor for capability processing.</summary>
    public MagicLinkEventStoreDomainProcessor(
        EventStoreMagicLinkConfirmationCapabilityStateLoader stateLoader,
        MagicLinkConfirmationCapabilityCommandService commandService,
        ExternalContributionCommandService externalContributionService,
        TimeProvider clock,
        IMagicLinkSystemExpiryAuthorizer systemExpiryAuthorizer)
        : this(stateLoader, commandService, externalContributionService, clock, systemExpiryAuthorizer, null)
    {
    }

    /// <summary>Preserves the constructor for existing command callers.</summary>
    public MagicLinkEventStoreDomainProcessor(
        EventStoreMagicLinkConfirmationCapabilityStateLoader stateLoader,
        MagicLinkConfirmationCapabilityCommandService commandService,
        ExternalContributionCommandService externalContributionService,
        TimeProvider clock,
        IMagicLinkSystemExpiryAuthorizer systemExpiryAuthorizer,
        ITimesheetsAccessGuard? exportAccessGuard)
        : this(stateLoader, commandService, externalContributionService, clock, systemExpiryAuthorizer, exportAccessGuard, null)
    {
    }

    /// <summary>Preserves the constructor used by existing Project workflow compositions.</summary>
    public MagicLinkEventStoreDomainProcessor(
        EventStoreMagicLinkConfirmationCapabilityStateLoader stateLoader,
        MagicLinkConfirmationCapabilityCommandService commandService,
        ExternalContributionCommandService externalContributionService,
        TimeProvider clock,
        IMagicLinkSystemExpiryAuthorizer systemExpiryAuthorizer,
        ITimesheetsAccessGuard? exportAccessGuard,
        ProjectTimeEntryEventStoreReceiver? projectWorkflow)
        : this(stateLoader, commandService, externalContributionService, clock, systemExpiryAuthorizer, exportAccessGuard,
            projectWorkflow, null)
    {
    }

    /// <inheritdoc/>
    public Task<DomainResult> ProcessAsync(CommandEnvelope command, object? currentState)
        => ProcessAsync(command, currentState, CancellationToken.None);

    /// <inheritdoc/>
    public async Task<DomainResult> ProcessAsync(
        CommandEnvelope command,
        object? currentState,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();
        if (TimesheetPeriodEventStoreReceiver.Accepts(command.CommandType))
        {
            return periodWorkflow is not null && command.Domain == TimesheetsEventStoreIntegration.DomainName
                && HasVerifiedWorkloadOrigin(command)
                ? await periodWorkflow.ProcessAsync(command, currentState, cancellationToken).ConfigureAwait(false)
                : DomainResult.NoOp();
        }

        // Other owner commands must not contaminate the disjoint period workflow journal.
        if (TimesheetPeriodLineage.IsPeriodOwner(command.AggregateId))
        {
            return DomainResult.NoOp();
        }

        if (ProjectTimeEntryEventStoreReceiver.Accepts(command.CommandType))
        {
            return projectWorkflow is not null
                && command.Domain == TimesheetsEventStoreIntegration.DomainName
                && HasVerifiedWorkloadOrigin(command)
                && !ApprovedTimeExportReceipt.IsReceiptOwner(command.AggregateId)
                ? await projectWorkflow.ProcessAsync(command, currentState, cancellationToken).ConfigureAwait(false)
                : DomainResult.NoOp();
        }

        if (StringComparer.Ordinal.Equals(command.CommandType, typeof(CommitApprovedTimeExport).FullName))
        {
            // Rejection events would occupy a first-write-only receipt stream.
            return command.Domain == TimesheetsEventStoreIntegration.DomainName && HasVerifiedWorkloadOrigin(command)
                ? await ProcessExportAsync(command, currentState, cancellationToken).ConfigureAwait(false) : DomainResult.NoOp();
        }

        if (ApprovedTimeExportReceipt.IsReceiptOwner(command.AggregateId))
        {
            return DomainResult.NoOp();
        }

        if (StringComparer.Ordinal.Equals(command.CommandType, typeof(CommitTimeEntryConfirmation).FullName))
        {
            // Refusals leave zero events on the Time Entry stream.
            return StringComparer.Ordinal.Equals(command.Domain, TimesheetsEventStoreIntegration.DomainName)
                && HasVerifiedWorkloadOrigin(command)
                ? await ProcessConfirmationAsync(command, currentState, cancellationToken).ConfigureAwait(false)
                : DomainResult.NoOp();
        }

        if (!StringComparer.Ordinal.Equals(command.Domain, TimesheetsEventStoreIntegration.DomainName))
        {
            return Reject();
        }

        if (!HasVerifiedWorkloadOrigin(command))
        {
            return Reject();
        }

        if (StringComparer.Ordinal.Equals(command.CommandType, typeof(CommitMagicLinkIssue).FullName))
        {
            return await ProcessIssueAsync(command, currentState, cancellationToken).ConfigureAwait(false);
        }

        if (StringComparer.Ordinal.Equals(command.CommandType, typeof(CommitMagicLinkTransition).FullName))
        {
            return await ProcessTransitionAsync(command, currentState, cancellationToken).ConfigureAwait(false);
        }

        if (StringComparer.Ordinal.Equals(command.CommandType, typeof(CommitTimeEntryRecord).FullName))
        {
            return await ProcessRecordAsync(command, currentState, cancellationToken).ConfigureAwait(false);
        }

        if (!StringComparer.Ordinal.Equals(command.CommandType, typeof(CommitMagicLinkUse).FullName))
        {
            return Reject();
        }

        CommitMagicLinkUse intent;
        TimeEntryState? timeEntry;
        try
        {
            intent = DeserializeCommand<CommitMagicLinkUse>(command.Payload);
            if (intent.UsedAtUtc == default || intent.UsedAtUtc.Offset != TimeSpan.Zero)
            {
                return Reject();
            }

            timeEntry = DomainStateReplay.Rehydrate<TimeEntryState>(currentState);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException
            or TargetInvocationException { InnerException: InvalidOperationException })
        {
            return Reject();
        }

        if (intent.CapabilityId is null
            || intent.Tenant is null
            || intent.TimeEntryId is null
            || intent.TokenHash is null
            || timeEntry?.IsRecorded != true
            || timeEntry.HasAmbiguousMagicLinkTerminalHistory
            || !StringComparer.Ordinal.Equals(command.TenantId, intent.Tenant.TenantId)
            || !StringComparer.Ordinal.Equals(command.AggregateId, intent.TimeEntryId.Value)
            || timeEntry.TimeEntryId != intent.TimeEntryId
            || timeEntry.HasTerminalMagicLinkCapability(intent.CapabilityId)
            || intent.Action is not (MagicLinkUseAction.Confirm or MagicLinkUseAction.Adjust)
            || (intent.Action == MagicLinkUseAction.Confirm && intent.Adjustment is not null)
            || (intent.Action == MagicLinkUseAction.Adjust && intent.Adjustment is null))
        {
            return Reject();
        }

        MagicLinkCapabilityState? capability = await stateLoader.LoadCapabilityStreamForTenantAsync(
            intent.Tenant, intent.CapabilityId, cancellationToken).ConfigureAwait(false);
        if (capability?.Exists != true
            || capability.IsTerminal
            || capability.Tenant != intent.Tenant
            || capability.TimeEntryId != intent.TimeEntryId
            || capability.TokenHash != intent.TokenHash)
        {
            return Reject();
        }

        // Decision policy: retain this validated processing snapshot across awaited authorization.
        // Later catalog changes affect subsequent decisions. Fresh is neither latest-source
        // visibility nor a transaction across the capability, owner and catalog aggregates.
        ActivityTypeCatalogReadModel catalog = await stateLoader.LoadCatalogForTenantAsync(
            intent.Tenant, cancellationToken).ConfigureAwait(false);
        if (!MagicLinkConfirmationCapabilityCommandService.HasRecordedActivityTypeEvidence(capability, catalog))
        {
            return Reject();
        }

        // The HTTP instant is audit input, not an expiry decision for a queued command.
        // Use the actor's processing clock immediately before making the use decision.
        DateTimeOffset processingAtUtc = clock.GetUtcNow();
        if (processingAtUtc >= capability.ExpiresAtUtc)
        {
            return Reject();
        }

        TimesheetsRequestContext context = MagicLinkExternalRequestContext.FromResolvedCapability(
            capability, command.CorrelationId);
        MagicLinkConfirmationUseResult result = intent.Action == MagicLinkUseAction.Confirm
            ? await commandService.ConfirmResolvedAsync(
                context,
                intent.TokenHash,
                new ConfirmTimeThroughMagicLink(),
                capability,
                timeEntry,
                intent.UsedAtUtc,
                cancellationToken).ConfigureAwait(false)
            : await commandService.AdjustResolvedAsync(
                context,
                intent.TokenHash,
                intent.Adjustment!,
                capability,
                timeEntry,
                catalog,
                intent.UsedAtUtc,
                cancellationToken).ConfigureAwait(false);

        if (!result.WasDispatched
            || result.CapabilityResult?.Events is not [MagicLinkConfirmationCapabilityUsed used]
            || (intent.Action == MagicLinkUseAction.Confirm
                && result.TimeEntryResult?.DomainResult?.Events is not [TimeEntryContributorConfirmed])
            || (intent.Action == MagicLinkUseAction.Adjust
                && result.AdjustmentResult?.DomainResult?.Events is not [TimeEntryAdjustedThroughMagicLink]))
        {
            return Reject();
        }

        // Authorization and domain-service checks can await beyond the expiry instant.
        // The original HTTP instant remains the audit value; this is the commit decision.
        if (clock.GetUtcNow() >= capability.ExpiresAtUtc)
        {
            return Reject();
        }

        IEventPayload effect = intent.Action == MagicLinkUseAction.Confirm
            ? new StoredTimeEntryConfirmed((TimeEntryContributorConfirmed)result.TimeEntryResult!.DomainResult!.Events[0])
            : new StoredTimeEntryAdjusted((TimeEntryAdjustedThroughMagicLink)result.AdjustmentResult!.DomainResult!.Events[0]);
        return DomainResult.Success([new StoredMagicLinkUsed(used), effect]);
    }

    private async Task<DomainResult> ProcessExportAsync(
        CommandEnvelope command, object? currentState, CancellationToken cancellationToken)
    {
        CommitApprovedTimeExport intent;
        bool ownerIsEmpty;
        try
        {
            intent = DeserializeCommand<CommitApprovedTimeExport>(command.Payload);
            object? ownerState = currentState is JsonElement json
                ? json.Deserialize<DomainServiceCurrentState>(_strictJsonOptions) : currentState;
            ownerIsEmpty = currentState is null || ownerState is DomainServiceCurrentState
                { SnapshotState: null, Events: [], LastSnapshotSequence: 0, CurrentSequence: 0 };
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            return DomainResult.NoOp();
        }

        if (intent.Receipt is not { Requester: { } requester } receipt
            || exportAccessGuard is null || !HasVerifiedActor(command, requester.PartyId)
            || !ApprovedTimeExportReceipt.IsValid(receipt, out string tenant) || command.TenantId != tenant
            || command.AggregateId != ApprovedTimeExportReceipt.Owner(tenant, receipt)
            || !MessageIdGrammar.IsValid(intent.AttemptId, 2)
            || command.MessageId != ApprovedTimeExportReceipt.MessageId(receipt, intent.AttemptId)
            || command.CorrelationId != command.MessageId || command.CausationId != command.MessageId)
        {
            return DomainResult.NoOp();
        }

        TimesheetsRequestContext context = new(receipt.Tenant, requester, receipt.CorrelationId);
        var decision = await exportAccessGuard.AuthorizeAsync(ApprovedTimeExportReceipt.Authority(context, receipt.Filters), cancellationToken).ConfigureAwait(false);
        if (!decision.IsAuthorized)
        {
            return DomainResult.NoOp();
        }

        // The actor serializes decisions for this tenant/request owner. A populated stream is immutable.
        return ownerIsEmpty ? DomainResult.Success([new StoredApprovedTimeExported(receipt, intent.AttemptId)]) : DomainResult.NoOp();
    }

    private async Task<DomainResult> ProcessRecordAsync(
        CommandEnvelope envelope,
        object? currentState,
        CancellationToken cancellationToken)
    {
        CommitTimeEntryRecord intent;
        TimeEntryState? current;
        try
        {
            intent = DeserializeCommand<CommitTimeEntryRecord>(envelope.Payload);
            current = DomainStateReplay.Rehydrate<TimeEntryState>(currentState);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException
            or TargetInvocationException { InnerException: InvalidOperationException })
        {
            return Reject();
        }

        SubmitExternalTimeEntry? proposed = intent.Command;
        if (proposed?.TimeEntryId is null
            || proposed.Target is null
            || proposed.Contributor is null
            || proposed.ActivityTypeId is null
            || proposed.ServiceDate == default
            || proposed.BillableState is not (BillableState.Billable or BillableState.NonBillable)
            || proposed.Source is null
            || string.IsNullOrWhiteSpace(proposed.Source.SourceSystem)
            || string.IsNullOrWhiteSpace(proposed.Source.ExternalRequestId)
            || intent.Tenant is null
            || intent.Actor is null
            || intent.SubmittedAtUtc == default
            || intent.SubmittedAtUtc.Offset != TimeSpan.Zero
            || !HasVerifiedActor(envelope, intent.Actor.PartyId)
            || envelope.TenantId != intent.Tenant.TenantId
            || envelope.AggregateId != proposed.TimeEntryId.Value
            || (current is not null && (current.IsRecorded
                || current.TimeEntryId is not null
                || current.Target is not null
                || current.Contributor is not null
                || current.ActivityTypeId is not null
                || current.ApprovalState != TimeEntryApprovalState.Unknown
                || current.TimeEntrySubmissionId is not null
                || current.ContributorConfirmationSource is not null
                || current.TimeEntryApprovalDecisionId is not null
                || current.TimeEntryCorrectionId is not null
                || current.ExternalAdjustment is not null)))
        {
            return Reject();
        }

        // Decision policy: retain this validated processing snapshot across awaited authorization.
        // Later catalog changes affect subsequent decisions. Fresh is neither latest-source
        // visibility nor a transaction across the capability, owner and catalog aggregates.
        ActivityTypeCatalogReadModel catalog = await stateLoader.LoadCatalogForTenantAsync(
            intent.Tenant, cancellationToken).ConfigureAwait(false);
        if (catalog.ProjectionFreshness.State != ProjectionFreshnessState.Fresh)
        {
            return Reject();
        }

        TimesheetsRequestContext context = TimesheetsServerRequestContext.FromTrustedSources(
            intent.Tenant.TenantId, intent.Actor.PartyId, envelope.CorrelationId);
        ExternalContributionCommandResult decision = await externalContributionService.SubmitAsync(
            context, proposed, current, catalog, intent.SubmittedAtUtc, cancellationToken).ConfigureAwait(false);
        if (!decision.RecordResult.WasDispatched
            || decision.RecordResult.DomainResult?.Events is not [TimeEntryRecorded recorded]
            || recorded.TimeEntryId != proposed.TimeEntryId
            || recorded.ExternalSource != proposed.Source)
        {
            return Reject();
        }

        if (decision.SubmissionResult is null)
        {
            return DomainResult.Success([new StoredTimeEntryRecorded(recorded)]);
        }

        if (decision.SubmissionResult.Entries is not [{ WasDispatched: true, DomainResult.Events: [TimeEntrySubmitted submitted] }]
            || submitted.TimeEntryId != proposed.TimeEntryId
            || submitted.Tenant != intent.Tenant
            || submitted.Submitter != intent.Actor)
        {
            return Reject();
        }

        return DomainResult.Success([new StoredTimeEntryRecorded(recorded), new StoredTimeEntrySubmitted(submitted)]);
    }

    private async Task<DomainResult> ProcessConfirmationAsync(
        CommandEnvelope envelope,
        object? currentState,
        CancellationToken cancellationToken)
    {
        CommitTimeEntryConfirmation? intent;
        TimeEntryState? current;
        try
        {
            intent = JsonSerializer.Deserialize<CommitTimeEntryConfirmation>(envelope.Payload, _strictJsonOptions);
            current = DomainStateReplay.Rehydrate<TimeEntryState>(currentState);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException or FormatException
            or EventPayloadEvolutionException
            or TargetInvocationException { InnerException: InvalidOperationException or ArgumentException or FormatException or NullReferenceException })
        {
            return DomainResult.NoOp();
        }

        ConfirmExternalTimeEntry? proposed = intent?.Command;
        if (proposed?.TimeEntryId is null
            || string.IsNullOrWhiteSpace(proposed.TimeEntryId.Value)
            || proposed.Contributor is null
            || string.IsNullOrWhiteSpace(proposed.Contributor.PartyId)
            || proposed.Source is null
            || string.IsNullOrWhiteSpace(proposed.Source.SourceSystem)
            || string.IsNullOrWhiteSpace(proposed.Source.ExternalRequestId)
            || intent?.Tenant is null
            || string.IsNullOrWhiteSpace(intent.Tenant.TenantId)
            || intent.Actor is null
            || string.IsNullOrWhiteSpace(intent.Actor.PartyId)
            || intent.ConfirmedAtUtc == default
            || intent.ConfirmedAtUtc.Offset != TimeSpan.Zero
            || !HasVerifiedActor(envelope, intent.Actor.PartyId)
            || !StringComparer.Ordinal.Equals(envelope.TenantId, intent.Tenant.TenantId)
            || !StringComparer.Ordinal.Equals(envelope.AggregateId, proposed.TimeEntryId.Value)
            || current?.IsRecorded != true
            || current.HasAmbiguousMagicLinkTerminalHistory
            || !current.MatchesConfirmationTenant(intent.Tenant)
            || current.TimeEntryId != proposed.TimeEntryId
            || current.Target is null
            || current.Target.TargetKind is not (TimeEntryTargetKind.Project or TimeEntryTargetKind.Work)
            || string.IsNullOrWhiteSpace(current.Target.TargetId)
            || current.Contributor != proposed.Contributor)
        {
            return DomainResult.NoOp();
        }

        TimesheetsRequestContext context = TimesheetsServerRequestContext.FromTrustedSources(
            intent.Tenant.TenantId, intent.Actor.PartyId, envelope.CorrelationId);
        TimeEntryConfirmationCommandResult decision = await externalContributionService.ConfirmAsync(
            context, proposed, current, intent.ConfirmedAtUtc, cancellationToken).ConfigureAwait(false);
        if (!decision.AggregateDispatched && decision.DomainResult is null && !decision.Authorization.IsAuthorized
            && decision.Authorization.DenialCategory is TimesheetsDenialCategory.UnavailableSiblingAuthority
                or TimesheetsDenialCategory.StaleProjection
            && envelope.MessageId == envelope.CorrelationId && envelope.MessageId == envelope.CausationId
            && envelope.MessageId == TimeEntryConfirmationSubmissionService.CreateMessageId(intent.Tenant, intent.Actor, proposed))
        {
            // Only the server-assigned UTC audit instant may change on retry.
            return WorkloadRetry.AuthorityUnavailable("confirmedAtUtc");
        }

        if (!decision.WasDispatched
            || decision.DomainResult?.Events is not [TimeEntryContributorConfirmed confirmed]
            || confirmed.TimeEntryId != proposed.TimeEntryId
            || confirmed.Contributor != proposed.Contributor
            || confirmed.Tenant != intent.Tenant
            || confirmed.Source != proposed.Source
            || confirmed.ConfirmedAtUtc == default
            || confirmed.ConfirmedAtUtc.Offset != TimeSpan.Zero
            || confirmed.ConfirmedAtUtc != intent.ConfirmedAtUtc)
        {
            return DomainResult.NoOp();
        }

        return DomainResult.Success([new StoredTimeEntryConfirmed(confirmed)]);
    }

    private async Task<DomainResult> ProcessIssueAsync(
        CommandEnvelope envelope,
        object? currentState,
        CancellationToken cancellationToken)
    {
        CommitMagicLinkIssue intent;
        MagicLinkCapabilityState? capability;
        try
        {
            intent = DeserializeCommand<CommitMagicLinkIssue>(envelope.Payload);
            if (intent.IssuedAtUtc == default || intent.IssuedAtUtc.Offset != TimeSpan.Zero)
            {
                return Reject();
            }

            capability = DomainStateReplay.Rehydrate<MagicLinkCapabilityState>(currentState);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException
            or TargetInvocationException { InnerException: InvalidOperationException })
        {
            return Reject();
        }

        if (intent.Command?.CapabilityId is null
            || intent.Command.Scope is null
            || intent.Command.Scope.TargetKind != MagicLinkTargetKind.ProposedTimeEntry
            || intent.Command.Scope.Contributor is null
            || intent.Command.Scope.Target is null
            || string.IsNullOrWhiteSpace(intent.Command.Scope.Target.TargetId)
            || intent.Command.Scope.ActivityTypeId is null
            || intent.Command.Scope.TimeEntryId is null
            || intent.Command.Source is null
            || string.IsNullOrWhiteSpace(intent.Command.Source.SourceSystem)
            || string.IsNullOrWhiteSpace(intent.Command.Source.SourceReference)
            || intent.Tenant is null
            || intent.Issuer is null
            || intent.TokenHash is null
            || !HasVerifiedActor(envelope, intent.Issuer.PartyId)
            || clock.GetUtcNow() >= intent.Command.ExpiresAtUtc
            || envelope.TenantId != intent.Tenant.TenantId
            || envelope.AggregateId != intent.Command.CapabilityId.Value
            || StringComparer.Ordinal.Equals(intent.Command.Scope.TimeEntryId.Value, intent.Command.CapabilityId.Value)
            || (capability is not null && (capability.Exists || capability.IsTerminal)))
        {
            return Reject();
        }

        // Decision policy: retain this validated processing snapshot across awaited authorization.
        // Later catalog changes affect subsequent decisions. Fresh is neither latest-source
        // visibility nor a transaction across the capability, owner and catalog aggregates.
        ActivityTypeCatalogReadModel catalog = await stateLoader.LoadCatalogForTenantAsync(
            intent.Tenant, cancellationToken).ConfigureAwait(false);
        if (clock.GetUtcNow() >= intent.Command.ExpiresAtUtc)
        {
            return Reject();
        }

        TimesheetsRequestContext context = TimesheetsServerRequestContext.FromTrustedSources(
            intent.Tenant.TenantId, intent.Issuer.PartyId, envelope.CorrelationId);
        MagicLinkCapabilityCommandResult result = await commandService.IssueResolvedAsync(
            context, intent.Command, capability, catalog, intent.TokenHash, intent.IssuedAtUtc, cancellationToken)
            .ConfigureAwait(false);
        return result.Authorization.IsAuthorized
            && clock.GetUtcNow() < intent.Command.ExpiresAtUtc
            && result.DomainResult?.Events is [MagicLinkConfirmationCapabilityIssued issued]
                ? DomainResult.Success([new StoredMagicLinkIssued(issued)])
                : Reject();
    }

    private async Task<DomainResult> ProcessTransitionAsync(
        CommandEnvelope envelope,
        object? currentState,
        CancellationToken cancellationToken)
    {
        CommitMagicLinkTransition intent;
        TimeEntryState? timeEntry;
        try
        {
            intent = DeserializeCommand<CommitMagicLinkTransition>(envelope.Payload);
            if (intent.AtUtc == default || intent.AtUtc.Offset != TimeSpan.Zero)
            {
                return Reject();
            }

            timeEntry = DomainStateReplay.Rehydrate<TimeEntryState>(currentState);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException
            or TargetInvocationException { InnerException: InvalidOperationException })
        {
            return Reject();
        }

        if (intent.CapabilityId is null
            || intent.Tenant is null
            || intent.TimeEntryId is null
            || intent.Source is null
            || (intent.Action == MagicLinkTransitionAction.Revoke
                && (intent.Actor is null || !HasVerifiedActor(envelope, intent.Actor.PartyId)))
            || (intent.Action == MagicLinkTransitionAction.Expire
                && intent.Actor is not null && !HasVerifiedActor(envelope, intent.Actor.PartyId))
            || (timeEntry is not null
                && (timeEntry.HasAmbiguousMagicLinkTerminalHistory
                    || (timeEntry.IsRecorded && timeEntry.TimeEntryId != intent.TimeEntryId)
                    || (!timeEntry.IsRecorded && timeEntry.TimeEntryId is not null)
                    || timeEntry.HasTerminalMagicLinkCapability(intent.CapabilityId)))
            || envelope.TenantId != intent.Tenant.TenantId
            || envelope.AggregateId != intent.TimeEntryId.Value
            || intent.Action is not (MagicLinkTransitionAction.Revoke or MagicLinkTransitionAction.Expire))
        {
            return Reject();
        }

        MagicLinkCapabilityState? capability = await stateLoader.LoadCapabilityStreamForTenantAsync(
            intent.Tenant, intent.CapabilityId, cancellationToken).ConfigureAwait(false);
        if (capability?.Exists != true
            || capability.IsTerminal
            || capability.Tenant != intent.Tenant
            || capability.TimeEntryId != intent.TimeEntryId
            || capability.Target is null
            || (intent.Action == MagicLinkTransitionAction.Expire && clock.GetUtcNow() < capability.ExpiresAtUtc)
            || (timeEntry?.IsRecorded != true && capability.TargetKind != MagicLinkTargetKind.ProposedTimeEntry))
        {
            return Reject();
        }

        if (intent.Action == MagicLinkTransitionAction.Expire && intent.Actor is null)
        {
            // The reserved origin was verified at processor entry. A workload name never becomes a Party.
            string verifiedWorkload = envelope.Extensions![EventStoreGatewayVerifiedOrigin.ExtensionKey];
            if (systemExpiryAuthorizer is null
                || !await systemExpiryAuthorizer.AuthorizeAsync(
                    verifiedWorkload, capability.Tenant!, capability.CapabilityId!, capability.TimeEntryId!,
                    capability.Target, cancellationToken).ConfigureAwait(false))
            {
                return Reject();
            }

            TimesheetsDomainResult expiry = MagicLinkConfirmationCapability.HandleExpire(
                new ExpireMagicLinkConfirmationCapability(intent.CapabilityId, intent.Source),
                capability, intent.Tenant, intent.AtUtc);
            return expiry.Events is [MagicLinkConfirmationCapabilityExpired expired]
                ? DomainResult.Success([new StoredMagicLinkExpired(expired with { TimeEntryId = intent.TimeEntryId })])
                : Reject();
        }

        TimesheetsRequestContext context = TimesheetsServerRequestContext.FromTrustedSources(
            intent.Tenant.TenantId, intent.Actor!.PartyId, envelope.CorrelationId);
        MagicLinkCapabilityCommandResult result = intent.Action == MagicLinkTransitionAction.Revoke
            ? await commandService.RevokeAsync(
                context,
                new RevokeMagicLinkConfirmationCapability(intent.CapabilityId, intent.Source),
                capability,
                intent.AtUtc,
                cancellationToken).ConfigureAwait(false)
            : await commandService.ExpireResolvedAsync(
                context,
                new ExpireMagicLinkConfirmationCapability(intent.CapabilityId, intent.Source),
                capability,
                intent.AtUtc,
                cancellationToken).ConfigureAwait(false);

        return result.Authorization.IsAuthorized
            ? result.DomainResult?.Events switch
            {
                [MagicLinkConfirmationCapabilityRevoked revoked] =>
                    DomainResult.Success([new StoredMagicLinkRevoked(revoked with { TimeEntryId = intent.TimeEntryId })]),
                [MagicLinkConfirmationCapabilityExpired expired] =>
                    DomainResult.Success([new StoredMagicLinkExpired(expired with { TimeEntryId = intent.TimeEntryId })]),
                _ => Reject()
            }
            : Reject();
    }

    private static T DeserializeCommand<T>(byte[] payload) where T : class
    {
        JsonDocument document;
        try
        {
            // Typed deserialization skips unknown subtrees, including duplicate keys inside them.
            document = JsonDocument.Parse(payload, new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        catch (InvalidOperationException exception)
        {
            // Duplicate checking decodes property names and can encounter an unpaired surrogate.
            throw new JsonException("Invalid command property name.", exception);
        }

        using (document)
        {
            return document.RootElement.Deserialize<T>(_strictJsonOptions) ?? throw new JsonException();
        }
    }

    private static DomainResult Reject() => DomainResult.Rejection([new MagicLinkCommitRejected()]);

    private static bool HasVerifiedWorkloadOrigin(CommandEnvelope command)
        => command.Extensions is not null
            && command.Extensions.TryGetValue(EventStoreGatewayVerifiedOrigin.ExtensionKey, out string? origin)
            && string.Equals(origin, "timesheets", StringComparison.Ordinal);

    /// <summary>Matches owner intent against the actor bound by the authenticated Gateway.</summary>
    internal static bool HasVerifiedActor(CommandEnvelope command, string actor)
        => !string.IsNullOrWhiteSpace(actor)
            && string.Equals(command.UserId, actor, StringComparison.Ordinal)
            && command.Extensions is not null
            && command.Extensions.TryGetValue(EventStoreGatewayVerifiedOrigin.ActorExtensionKey, out string? verifiedActor)
            && string.Equals(verifiedActor, actor, StringComparison.Ordinal);
}
