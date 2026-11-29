using Hexalith.Timesheets.Contracts.Models.ActivityTypes;
using Hexalith.Timesheets.ReadModels.ActivityTypes;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.Timesheets.Contracts.Events.MagicLinks;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.Runtime;
using Hexalith.Timesheets.Server.TimeEntries;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hexalith.Timesheets.Server.MagicLinks;

/// <summary>
/// Loads authoritative magic-link and Time Entry state from EventStore and combines it with the
/// rebuildable token-hash index and tenant Activity Type catalog.
/// </summary>
/// <param name="eventStore">The EventStore gateway used to replay authoritative streams.</param>
/// <param name="readModelStore">The read-model store used for non-authoritative index and catalog lookup.</param>
/// <param name="tokenGenerator">The canonical token hash derivation service.</param>
/// <param name="contextAccessor">The trusted ambient context used by administrator paths.</param>
/// <param name="indexCoordinator">The selected global candidate-index epoch, when registered.</param>
/// <param name="allowLegacyIndexRead">Explicit compatibility for isolated legacy index and direct catalog fixtures.</param>
/// <param name="loggerFactory">Optional internal outcome diagnostics.</param>
/// <param name="stateLoadingOptions">Optional invocation deadline and history read allowances.</param>
public sealed class EventStoreMagicLinkConfirmationCapabilityStateLoader(
    IEventStoreGatewayClient eventStore,
    IReadModelStore readModelStore,
    IMagicLinkTokenGenerator tokenGenerator,
    ITimesheetsTrustedContextAccessor contextAccessor,
    SharedProjectionEpochCoordinator? indexCoordinator = null,
    bool allowLegacyIndexRead = false,
    ILoggerFactory? loggerFactory = null,
    IOptions<MagicLinkStateLoadingOptions>? stateLoadingOptions = null) : IMagicLinkConfirmationCapabilityStateLoader
{
    private readonly IEventStoreGatewayClient _eventStore = eventStore ?? throw new ArgumentNullException(nameof(eventStore));
    private readonly IReadModelStore _readModelStore = readModelStore ?? throw new ArgumentNullException(nameof(readModelStore));
    private readonly IMagicLinkTokenGenerator _tokenGenerator = tokenGenerator ?? throw new ArgumentNullException(nameof(tokenGenerator));
    private readonly ITimesheetsTrustedContextAccessor _contextAccessor = contextAccessor ?? throw new ArgumentNullException(nameof(contextAccessor));
    private readonly SharedProjectionEpochCoordinator? _indexCoordinator = indexCoordinator;
    private readonly MagicLinkStateLoadingOptions _stateLoadingOptions = ValidateOptions(stateLoadingOptions?.Value ?? new());

    private readonly ILogger? _logger = loggerFactory?.CreateLogger("Hexalith.Timesheets.StateResolution");

    /// <summary>Preserves the original public constructor signature for existing binary consumers.</summary>
    /// <param name="eventStore">The authoritative stream gateway.</param>
    /// <param name="readModelStore">The candidate and catalog store.</param>
    /// <param name="tokenGenerator">The token hash derivation service.</param>
    /// <param name="contextAccessor">The trusted ambient authority.</param>
    /// <param name="indexCoordinator">The selected candidate-index epoch.</param>
    /// <param name="allowLegacyIndexRead">Explicit compatibility for isolated legacy fixtures.</param>
    /// <param name="loggerFactory">Optional internal outcome diagnostics.</param>
    public EventStoreMagicLinkConfirmationCapabilityStateLoader(
        IEventStoreGatewayClient eventStore,
        IReadModelStore readModelStore,
        IMagicLinkTokenGenerator tokenGenerator,
        ITimesheetsTrustedContextAccessor contextAccessor,
        SharedProjectionEpochCoordinator? indexCoordinator,
        bool allowLegacyIndexRead,
        ILoggerFactory? loggerFactory)
        : this(eventStore, readModelStore, tokenGenerator, contextAccessor,
            indexCoordinator, allowLegacyIndexRead, loggerFactory, null)
    {
    }

    /// <inheritdoc/>
    public async ValueTask<ActivityTypeCatalogReadModel> LoadActivityTypeCatalogAsync(CancellationToken cancellationToken)
    {
        TenantReference? tenant = _contextAccessor.CurrentTenant;
        if (tenant is null)
        {
            return UnavailableCatalog();
        }

        return await LoadActivityTypeCatalogAsync(tenant, new(_stateLoadingOptions), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask<MagicLinkCapabilityState?> LoadCapabilityAsync(
        MagicLinkCapabilityId capabilityId,
        CancellationToken cancellationToken)
    {
        if (capabilityId is null)
        {
            return null;
        }

        TenantReference? tenant = _contextAccessor.CurrentTenant;
        if (tenant is null)
        {
            return null;
        }

        return await LoadCapabilityAsync(tenant, capabilityId, new(_stateLoadingOptions), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads only the different capability stream while the Time Entry actor owns processing.</summary>
    internal Task<MagicLinkCapabilityState?> LoadCapabilityStreamForTenantAsync(
        TenantReference tenant,
        MagicLinkCapabilityId capabilityId,
        CancellationToken cancellationToken)
        => LoadCapabilityAsync(tenant, capabilityId, new(_stateLoadingOptions), cancellationToken, includeOwnerStream: false);

    /// <summary>Loads the tenant catalog without using a caller-supplied ambient claim.</summary>
    internal Task<ActivityTypeCatalogReadModel> LoadCatalogForTenantAsync(
        TenantReference tenant,
        CancellationToken cancellationToken)
        => LoadActivityTypeCatalogAsync(tenant, new(_stateLoadingOptions), cancellationToken);

    /// <inheritdoc/>
    public async ValueTask<MagicLinkEndpointTokenState> LoadTokenStateAsync(
        string oneTimeToken,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(oneTimeToken))
        {
            return UnavailableTokenState();
        }

        var budget = new MagicLinkStateLoadingBudget(_stateLoadingOptions);
        MagicLinkTokenHash tokenHash;
        try
        {
            tokenHash = _tokenGenerator.DeriveHash(oneTimeToken);
        }
        catch (ArgumentException)
        {
            return UnavailableTokenState();
        }

        MagicLinkTokenHashCapabilityIndexEntry? candidate = await ResolveCandidateWithinBudgetAsync(
            tokenHash,
            budget,
            cancellationToken).ConfigureAwait(false);
        if (candidate is null)
        {
            return UnavailableTokenState();
        }

        MagicLinkCapabilityState? capability = await LoadCapabilityAsync(
            candidate.Tenant,
            candidate.CapabilityId,
            budget,
            cancellationToken).ConfigureAwait(false);
        if (capability is null
            || capability.Tenant != candidate.Tenant
            || capability.CapabilityId != candidate.CapabilityId
            || capability.TokenHash != tokenHash
            || capability.TimeEntryId is null)
        {
            return UnavailableTokenState();
        }

        TimeEntryState? timeEntry = await LoadTimeEntryAsync(
            candidate.Tenant,
            capability.TimeEntryId,
            budget,
            cancellationToken).ConfigureAwait(false);
        if (timeEntry is null
            || !timeEntry.IsRecorded
            || capability.ActivityTypeId is null
            || timeEntry.ActivityTypeId != capability.ActivityTypeId
                && capability.State != Contracts.ValueObjects.MagicLinkCapabilityState.Used
            || timeEntry.ActivityTypeScope != ActivityTypeScope.Tenant)
        {
            return UnavailableTokenState();
        }

        ActivityTypeCatalogReadModel catalog = await LoadActivityTypeCatalogAsync(
            candidate.Tenant,
            budget,
            cancellationToken).ConfigureAwait(false);
        if (catalog.ProjectionFreshness.State != ProjectionFreshnessState.Fresh)
        {
            // Retain only the sanitized catalog status for internal diagnosis. No resolved
            // capability, Time Entry, or catalog item can be used while the catalog is non-Fresh.
            return new MagicLinkEndpointTokenState(null, null, catalog);
        }

        ActivityTypeCatalogItem[] matchingActivityTypes = catalog.Items
            .Where(item => item.ActivityTypeId == capability.ActivityTypeId)
            .Take(2)
            .ToArray();
        // A matching catalog item is required to prove that the capability's Activity Type is still
        // present. The canonical catalog loader above already rejects duplicate, non-tenant, and
        // project-owned items, so only those ownership-shape checks are defence in depth. The
        // authoritative use-time ownership gate is the folded Time Entry scope check above.
        if (matchingActivityTypes.Length != 1
            || matchingActivityTypes[0].Scope != ActivityTypeScope.Tenant
            || matchingActivityTypes[0].Project is not null)
        {
            return UnavailableTokenState();
        }

        try
        {
            budget.ThrowIfUnavailable(cancellationToken);
        }
        catch (TimeoutException exception)
        {
            MagicLinkStateReadLog.Failure(_logger, "catalog-read", exception);
            return UnavailableTokenState();
        }

        return new MagicLinkEndpointTokenState(capability, timeEntry, catalog);
    }

    private async Task<MagicLinkTokenHashCapabilityIndexEntry?> ResolveCandidateWithinBudgetAsync(
        MagicLinkTokenHash tokenHash,
        MagicLinkStateLoadingBudget budget,
        CancellationToken cancellationToken)
    {
        try
        {
            return await budget.ReadModelAsync(token => ResolveCandidateAsync(tokenHash, token),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsFailClosedReadException(ex, cancellationToken))
        {
            MagicLinkStateReadLog.Failure(_logger, "index-read", ex);
            return null;
        }
    }

    private async Task<MagicLinkTokenHashCapabilityIndexEntry?> ResolveCandidateAsync(
        MagicLinkTokenHash tokenHash,
        CancellationToken cancellationToken)
    {
        try
        {
            MagicLinkTokenHashCapabilityIndexReadModel? value;
            long? selectedGeneration = null;
            string? selectedRootETag = null;
            if (_indexCoordinator is { } coordinator)
            {
                SharedProjectionScope scope = MagicLinkTokenHashCapabilityIndexProjection.GlobalScope();
                SharedProjectionReadResult<MagicLinkTokenHashCapabilityIndexTreeFormat> format = await coordinator
                    .ReadAsync<MagicLinkTokenHashCapabilityIndexTreeFormat>(scope,
                        MagicLinkTokenHashCapabilityIndexTreeReader.FormatKey, cancellationToken)
                    .ConfigureAwait(false);
                SharedProjectionReadResult<MagicLinkTokenHashCapabilityIndexTreeRoot> tree = await coordinator
                    .ReadAsync<MagicLinkTokenHashCapabilityIndexTreeRoot>(scope,
                        MagicLinkTokenHashCapabilityIndexTreeReader.RootKey, cancellationToken)
                    .ConfigureAwait(false);
                if (!format.IsAvailable || !tree.IsAvailable || format.IsStale || tree.IsStale)
                    return null;
                if (format.Value is not null || tree.Value is not null)
                {
                    if (format.Value?.StorageVersion != 7
                        || tree.Value is not { StorageVersion: 7 } numericRoot
                        || tree.Generation != format.Generation
                        || string.IsNullOrWhiteSpace(tree.SelectedETag)) return null;
                    var reader = new MagicLinkTokenHashCapabilityIndexTreeReader(coordinator, scope);
                    IReadOnlyList<MagicLinkTokenHashCapabilityIndexEntry> candidates = await reader
                        .FindCandidatesAsync(numericRoot.TokenRoot, tokenHash.Value, cancellationToken)
                        .ConfigureAwait(false);
                    if (candidates.Count != 1) return null;
                    SharedProjectionReadResult<MagicLinkTokenHashCapabilityIndexTreeRoot> rechecked =
                        await coordinator.ReadAsync<MagicLinkTokenHashCapabilityIndexTreeRoot>(scope,
                            MagicLinkTokenHashCapabilityIndexTreeReader.RootKey, cancellationToken)
                            .ConfigureAwait(false);
                    return rechecked.IsAvailable && !rechecked.IsStale
                        && rechecked.Generation == tree.Generation
                        && string.Equals(rechecked.SelectedETag, tree.SelectedETag, StringComparison.Ordinal)
                        ? candidates[0] : null;
                }
                SharedProjectionReadResult<MagicLinkTokenHashCapabilityIndexReadModel> selected = await coordinator
                    .ReadAsync<MagicLinkTokenHashCapabilityIndexReadModel>(
                        MagicLinkTokenHashCapabilityIndexProjection.GlobalScope(),
                        MagicLinkTokenHashCapabilityIndexProjection.ShardKey(tokenHash.Value),
                        cancellationToken).ConfigureAwait(false);
                value = selected.IsAvailable && !selected.IsStale ? selected.Value : null;
                selectedGeneration = selected.Generation;
                selectedRootETag = selected.SelectedETag;
            }
            else if (allowLegacyIndexRead)
            {
                // Legacy isolated loader fixtures continue to use the pre-epoch read-model seam.
                // The composed host registers the epoch coordinator and always takes the selected path.
                value = (await _readModelStore.GetAsync<MagicLinkTokenHashCapabilityIndexReadModel>(
                    MagicLinkTokenHashCapabilityIndexProjection.StateStoreName,
                    MagicLinkTokenHashCapabilityIndexProjection.StateKey,
                    cancellationToken).ConfigureAwait(false)).Value;
            }
            else return null;

            if (value is null
                || _indexCoordinator is not null && string.IsNullOrWhiteSpace(selectedRootETag)
                || !MagicLinkTokenHashCapabilityIndexProjection.HasValidPageManifest(value)
                || value.StorageVersion != MagicLinkTokenHashCapabilityIndexProjection.CurrentStorageVersion
                || value.LegacyContributionsUnverified
                || value.CandidatePageCounts.ContainsKey(tokenHash.Value))
            {
                return null;
            }

            // Validate the complete selected shard before publishing even an inline hit.
            // Otherwise an unread page can hide another owner for the same hash.
            int shard = MagicLinkTokenHashCapabilityIndexProjection.ShardOrdinal(tokenHash.Value);
            var selectedDirectory = new List<MagicLinkTokenHashCapabilityIndexDirectoryEntry>();
            foreach (MagicLinkTokenHashCapabilityIndexDirectoryReference reference in value.DirectoryPages)
            {
                if (_indexCoordinator is null) return null;
                ReadModelEntry<MagicLinkTokenHashCapabilityIndexDirectoryPage> selectedPage =
                    await _indexCoordinator.ReadGenerationAsync<MagicLinkTokenHashCapabilityIndexDirectoryPage>(
                        MagicLinkTokenHashCapabilityIndexProjection.GlobalScope(),
                        selectedGeneration!.Value,
                        MagicLinkTokenHashCapabilityIndexProjection.DirectoryPageKey(shard, reference.PageId),
                        cancellationToken).ConfigureAwait(false);
                if (!MagicLinkTokenHashCapabilityIndexProjection.HasValidDirectoryPage(value,
                        shard, reference, selectedPage.Value)) return null;
                if (selectedDirectory.Count > 0
                    && MagicLinkTokenHashCapabilityIndexProjection.CompareDirectoryRows(
                        selectedDirectory[^1], selectedPage.Value!.Entries[0]) >= 0) return null;
                selectedDirectory.AddRange(selectedPage.Value!.Entries);
            }
            foreach ((string hash, IReadOnlyList<int> pageIds) in value.CandidatePageIds)
            {
                if (_indexCoordinator is null) return null;
                foreach (int pageId in pageIds)
                {
                    ReadModelEntry<MagicLinkTokenHashCapabilityIndexPage> selectedPage =
                        await _indexCoordinator.ReadGenerationAsync<MagicLinkTokenHashCapabilityIndexPage>(
                            MagicLinkTokenHashCapabilityIndexProjection.GlobalScope(),
                            selectedGeneration!.Value,
                            MagicLinkTokenHashCapabilityIndexProjection.CandidatePageKey(shard, pageId),
                            cancellationToken).ConfigureAwait(false);
                    if (!MagicLinkTokenHashCapabilityIndexProjection.HasValidCandidatePage(value,
                            hash, pageId, selectedPage.Value)) return null;
                }
            }

            MagicLinkTokenHashCapabilityIndexEntry? candidate;
            if (value.Contributions.TryGetValue(tokenHash.Value, out var owners))
            {
                if (owners.Count != 1 || !value.Entries.TryGetValue(tokenHash.Value, out candidate)
                    || candidate != owners[0]) return null;
            }
            else
            {
                if (_indexCoordinator is null || value.Entries.ContainsKey(tokenHash.Value)) return null;
                MagicLinkTokenHashCapabilityIndexDirectoryEntry[] found = selectedDirectory
                    .Where(row => row.TokenHash == tokenHash.Value).ToArray();
                if (found.Length != 1) return null;
                candidate = found[0].Candidate;
            }

            if (candidate is null
                || string.IsNullOrWhiteSpace(candidate.Tenant.TenantId)
                || string.IsNullOrWhiteSpace(candidate.CapabilityId.Value)) return null;

            if (_indexCoordinator is { } selectedCoordinator)
            {
                SharedProjectionReadResult<MagicLinkTokenHashCapabilityIndexReadModel> rechecked =
                    await selectedCoordinator.ReadAsync<MagicLinkTokenHashCapabilityIndexReadModel>(
                        MagicLinkTokenHashCapabilityIndexProjection.GlobalScope(),
                        MagicLinkTokenHashCapabilityIndexProjection.ShardKey(shard),
                        cancellationToken).ConfigureAwait(false);
                if (!rechecked.IsAvailable || rechecked.IsStale
                    || rechecked.Generation != selectedGeneration
                    || !string.Equals(rechecked.SelectedETag, selectedRootETag, StringComparison.Ordinal))
                    return null;
            }

            return candidate;
        }
        catch (Exception ex) when (IsFailClosedReadException(ex, cancellationToken))
        {
            MagicLinkStateReadLog.Failure(_logger, "index-read", ex);
            return null;
        }
    }

    private async Task<MagicLinkCapabilityState?> LoadCapabilityAsync(
        TenantReference tenant,
        MagicLinkCapabilityId capabilityId,
        MagicLinkStateLoadingBudget budget,
        CancellationToken cancellationToken,
        bool includeOwnerStream = true)
    {
        try
        {
            StreamReadEvent[] events = await ReadAllEventsAsync(
                tenant,
                capabilityId.Value,
                budget,
                cancellationToken).ConfigureAwait(false);

            MagicLinkCapabilityState state = new();
            MagicLinkConfirmationCapabilityIssued? firstIssuance = null;
            int terminalCount = 0;
            foreach (StreamReadEvent streamEvent in events)
            {
                object payload = TimeEntryOwnerReplay.ReadCapabilityEvent(streamEvent);
                if (payload is MagicLinkCommitRejected) continue;
                if (!MatchesCapabilityIdentity(payload, tenant, capabilityId))
                {
                    throw new InvalidOperationException("A capability event does not match the requested stream identity.");
                }

                switch (payload)
                {
                    case MagicLinkConfirmationCapabilityIssued issued:
                        if (terminalCount != 0 || firstIssuance is not null)
                        {
                            throw new InvalidOperationException("A capability has ambiguous issuance history.");
                        }

                        firstIssuance ??= issued;
                        state.Apply(issued);
                        break;
                    case MagicLinkConfirmationCapabilityRevoked revoked:
                        terminalCount++;
                        state.Apply(revoked);
                        break;
                    case MagicLinkConfirmationCapabilityExpired expired:
                        terminalCount++;
                        state.Apply(expired);
                        break;
                    case MagicLinkConfirmationCapabilityUsed used:
                        terminalCount++;
                        state.Apply(used);
                        break;
                }
            }

            if (!state.Exists || terminalCount > 1 || state.TimeEntryId is null)
            {
                return null;
            }

            if (!includeOwnerStream)
            {
                budget.ThrowIfUnavailable(cancellationToken);
                return state;
            }

            // New terminal events belong to the Time Entry owner. Legacy terminal events in the
            // capability stream remain authoritative, and two terminal transitions fail closed.
            StreamReadEvent[] ownerEvents;
            try
            {
                ownerEvents = await ReadAllEventsAsync(
                    tenant, state.TimeEntryId.Value, budget, cancellationToken).ConfigureAwait(false);
            }
            catch (EventStoreGatewayException ex) when (
                state.TargetKind == MagicLinkTargetKind.ProposedTimeEntry
                && ex.StatusCode == 404
                && string.Equals(ex.ReasonCode, StreamReplayReasonCodes.MissingStream, StringComparison.Ordinal))
            {
                // A proposed entry may not have an owner stream yet. A missing event,
                // malformed 404, or any other read failure still denies resolution.
                ownerEvents = [];
            }
            foreach (StreamReadEvent streamEvent in ownerEvents)
            {
                object? payload = TimeEntryOwnerReplay.ReadOwnerEvent(streamEvent, tenant, state.TimeEntryId);
                if (payload is MagicLinkConfirmationCapabilityUsed used && used.CapabilityId == capabilityId)
                {
                    terminalCount++;
                    state.Apply(used);
                }
                else if (payload is MagicLinkConfirmationCapabilityRevoked revoked && revoked.CapabilityId == capabilityId)
                {
                    terminalCount++;
                    state.Apply(revoked);
                }
                else if (payload is MagicLinkConfirmationCapabilityExpired expired && expired.CapabilityId == capabilityId)
                {
                    terminalCount++;
                    state.Apply(expired);
                }
            }

            if (terminalCount > 1)
            {
                return null;
            }

            budget.ThrowIfUnavailable(cancellationToken);
            return state.Exists ? state : null;
        }
        catch (Exception ex) when (IsFailClosedReadException(ex, cancellationToken))
        {
            MagicLinkStateReadLog.Failure(_logger, "capability-read", ex);
            return null;
        }
    }

    private async Task<TimeEntryState?> LoadTimeEntryAsync(
        TenantReference tenant,
        TimeEntryId timeEntryId,
        MagicLinkStateLoadingBudget budget,
        CancellationToken cancellationToken)
    {
        try
        {
            StreamReadEvent[] events = await ReadAllEventsAsync(
                tenant,
                timeEntryId.Value,
                budget,
                cancellationToken).ConfigureAwait(false);

            TimeEntryState state = TimeEntryOwnerReplay.Fold(events, tenant, timeEntryId);
            budget.ThrowIfUnavailable(cancellationToken);
            return state.IsRecorded && !state.HasAmbiguousMagicLinkTerminalHistory ? state : null;
        }
        catch (Exception ex) when (IsFailClosedReadException(ex, cancellationToken))
        {
            MagicLinkStateReadLog.Failure(_logger, "entry-read", ex);
            return null;
        }
    }

    private async Task<ActivityTypeCatalogReadModel> LoadActivityTypeCatalogAsync(
        TenantReference tenant,
        MagicLinkStateLoadingBudget budget,
        CancellationToken cancellationToken)
    {
        try
        {
            ActivityTypeCatalogReadModel? catalog;
            if (_indexCoordinator is { } coordinator)
            {
                SharedProjectionReadResult<ActivityTypeCatalogReadModel> selected = await budget.ReadModelAsync(
                    token => coordinator.ReadAsync<ActivityTypeCatalogReadModel>(
                        TenantActivityTypeCatalogEpoch.CreateScope(tenant.TenantId),
                        TenantActivityTypeCatalogReadModelAddress.StateKey(tenant), token), cancellationToken)
                    .ConfigureAwait(false);
                if (!selected.IsAvailable || selected.IsStale || selected.IsDegraded)
                {
                    return UnavailableCatalog();
                }

                catalog = selected.Value;
            }
            else if (allowLegacyIndexRead)
            {
                // Explicit standalone legacy fixtures have no epoch coordinator. The composed host always
                // validates the tenant's selected generation, including pending-delivery state.
                catalog = (await budget.ReadModelAsync(
                    token => _readModelStore.GetAsync<ActivityTypeCatalogReadModel>(
                        TenantActivityTypeCatalogReadModelAddress.StateStoreName,
                        TenantActivityTypeCatalogReadModelAddress.StateKey(tenant), token),
                    cancellationToken).ConfigureAwait(false)).Value;
            }
            else
            {
                return UnavailableCatalog();
            }

            if (catalog?.ProjectionFreshness is null
                || !Enum.IsDefined(catalog.ProjectionFreshness.State)
                || catalog.Items is null
                || catalog.Items.Any(static item =>
                    item is null || item.ActivityTypeId is null || item.Scope != ActivityTypeScope.Tenant
                    || item.Project is not null
                    || string.IsNullOrWhiteSpace(item.ActivityTypeId.Value)
                    || string.IsNullOrWhiteSpace(item.Label))
                || catalog.Items
                    .GroupBy(static item => item.ActivityTypeId.Value, StringComparer.Ordinal)
                    .Any(static group => group.Count() != 1))
            {
                return UnavailableCatalog();
            }

            // Invalid or incomplete Project policy never becomes unrestricted by default. Retain
            // historical catalog evidence for confirmation; new Project selection validates policy.
            if (catalog.ProjectPolicy is not null
                && !MagicLinkConfirmationCapabilityCommandService.HasValidProjectPolicy(catalog.ProjectPolicy, tenant))
            {
                catalog = catalog with { ProjectPolicy = null };
            }

            budget.ThrowIfUnavailable(cancellationToken);
            return catalog.ProjectionFreshness.State == ProjectionFreshnessState.Fresh
                ? catalog
                : new ActivityTypeCatalogReadModel(
                    [],
                    ProjectionFreshnessMetadata.StatusOnly(catalog.ProjectionFreshness.State));
        }
        catch (Exception ex) when (IsFailClosedReadException(ex, cancellationToken))
        {
            MagicLinkStateReadLog.Failure(_logger, "catalog-read", ex);
            return UnavailableCatalog();
        }
    }

    private Task<StreamReadEvent[]> ReadAllEventsAsync(
        TenantReference tenant,
        string aggregateId,
        MagicLinkStateLoadingBudget budget,
        CancellationToken cancellationToken)
        => AuthoritativeStreamReplay.ReadAsync(
            tenant,
            aggregateId,
            (request, token) => budget.ReadAsync(
                readToken => _eventStore.ReadWorkloadStreamAsync(request, readToken), token),
            cancellationToken);

    private static bool MatchesCapabilityIdentity(
        object payload,
        TenantReference tenant,
        MagicLinkCapabilityId capabilityId)
        => payload switch
        {
            MagicLinkConfirmationCapabilityIssued item => item.Tenant == tenant && item.CapabilityId == capabilityId,
            MagicLinkConfirmationCapabilityRevoked item => item.Tenant == tenant && item.CapabilityId == capabilityId,
            MagicLinkConfirmationCapabilityExpired item => item.Tenant == tenant && item.CapabilityId == capabilityId,
            MagicLinkConfirmationCapabilityUsed item => item.Tenant == tenant && item.CapabilityId == capabilityId,
            _ => false
        };

    private static MagicLinkEndpointTokenState UnavailableTokenState()
        => new(null, null, UnavailableCatalog());

    private static ActivityTypeCatalogReadModel UnavailableCatalog()
        => new([], ProjectionFreshnessMetadata.Unavailable());

    private static MagicLinkStateLoadingOptions ValidateOptions(MagicLinkStateLoadingOptions options)
    {
        var snapshot = new MagicLinkStateLoadingOptions
        {
            MaxPages = options.MaxPages,
            MaxEvents = options.MaxEvents,
            MaxPayloadBytes = options.MaxPayloadBytes,
            Timeout = options.Timeout
        };
        return snapshot.IsValid() ? snapshot : throw new ArgumentException("Magic-link state loading options must be bounded.");
    }

    private static bool IsFailClosedReadException(Exception exception, CancellationToken cancellationToken)
        => exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested;
}
