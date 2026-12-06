using Hexalith.Timesheets.Contracts;
using Hexalith.Timesheets.Contracts.Commands.ExternalContributions;
using Hexalith.Timesheets.Contracts.Commands.MagicLinks;
using Hexalith.Timesheets.Contracts.Events.Rejections;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Models.MagicLinks;
using Hexalith.Timesheets.Contracts.Policies;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.MagicLinks.Commands;
using Hexalith.Timesheets.Server.ActivityTypes;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.Policies;
using Hexalith.Timesheets.Server.TimeEntries;

namespace Hexalith.Timesheets.Server.MagicLinks;

public sealed class MagicLinkConfirmationCapabilityCommandService
{
    private readonly ITimesheetsAccessGuard _accessGuard;
    private readonly ExternalContributionCommandService _externalContributionService;
    private readonly IMagicLinkTokenGenerator _tokenGenerator;

    public MagicLinkConfirmationCapabilityCommandService(
        ITimesheetsAccessGuard accessGuard,
        IMagicLinkTokenGenerator tokenGenerator,
        ExternalContributionCommandService externalContributionService)
    {
        ArgumentNullException.ThrowIfNull(accessGuard);
        ArgumentNullException.ThrowIfNull(tokenGenerator);
        ArgumentNullException.ThrowIfNull(externalContributionService);

        _accessGuard = accessGuard;
        _tokenGenerator = tokenGenerator;
        _externalContributionService = externalContributionService;
    }

    public async ValueTask<MagicLinkCapabilityCommandResult> IssueAsync(
        TimesheetsRequestContext context,
        IssueMagicLinkConfirmationCapability command,
        MagicLinkCapabilityState? state,
        ActivityTypeCatalogReadModel activityTypeCatalog,
        DateTimeOffset issuedAtUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(activityTypeCatalog);

        TimesheetsAuthorizationDecision authorization = await _accessGuard.AuthorizeAsync(
            CreateAuthorizationRequest(context, command),
            cancellationToken).ConfigureAwait(false);

        if (!authorization.IsAuthorized)
        {
            return new(authorization, null);
        }

        if (!TryResolveActivityTypeScope(context.Tenant, command, activityTypeCatalog, out TimesheetsDomainResult? rejection))
        {
            return new(authorization, rejection);
        }

        if (state?.Exists == true || command.CapabilityId is null || command.Scope.Contributor is null
            || command.Scope.TimeEntryId is null || command.Source is null
            || command.Scope.TargetKind != MagicLinkTargetKind.ProposedTimeEntry)
        {
            TimesheetsDomainResult validation = MagicLinkConfirmationCapability.HandleIssue(
                command,
                state,
                context.Tenant,
                context.Actor,
                new MagicLinkTokenHash("validation-only-placeholder"),
                issuedAtUtc);
            return new(authorization, validation);
        }

        MagicLinkTokenMaterial token = _tokenGenerator.Generate();
        TimesheetsDomainResult result = MagicLinkConfirmationCapability.HandleIssue(
            command,
            state,
            context.Tenant,
            context.Actor,
            token.TokenHash,
            issuedAtUtc);

        MagicLinkIssueResponse? response = result.IsSuccess
            ? new MagicLinkIssueResponse(command.CapabilityId, token.OneTimeToken, command.ExpiresAtUtc.ToUniversalTime())
            : null;

        return new(authorization, result, response);
    }

    public async ValueTask<MagicLinkCapabilityCommandResult> RevokeAsync(
        TimesheetsRequestContext context,
        RevokeMagicLinkConfirmationCapability command,
        MagicLinkCapabilityState? state,
        DateTimeOffset revokedAtUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);

        TimesheetsAuthorizationDecision authorization = await _accessGuard.AuthorizeAsync(
            CreateManagementAuthorizationRequest(context, state),
            cancellationToken).ConfigureAwait(false);

        if (!authorization.IsAuthorized)
        {
            return new(authorization, null);
        }

        return new(
            authorization,
            MagicLinkConfirmationCapability.HandleRevoke(command, state, context.Tenant, context.Actor, revokedAtUtc));
    }

    /// <summary>Revalidates server-resolved issuance against current capability and catalog state.</summary>
    internal async ValueTask<MagicLinkCapabilityCommandResult> IssueResolvedAsync(
        TimesheetsRequestContext context,
        IssueMagicLinkConfirmationCapability command,
        MagicLinkCapabilityState? state,
        ActivityTypeCatalogReadModel activityTypeCatalog,
        MagicLinkTokenHash tokenHash,
        DateTimeOffset issuedAtUtc,
        CancellationToken cancellationToken)
    {
        TimesheetsAuthorizationDecision authorization = await _accessGuard.AuthorizeAsync(
            CreateAuthorizationRequest(context, command), cancellationToken).ConfigureAwait(false);
        if (!authorization.IsAuthorized)
        {
            return new(authorization, null);
        }

        if (!TryResolveActivityTypeScope(context.Tenant, command, activityTypeCatalog, out TimesheetsDomainResult? rejection))
        {
            return new(authorization, rejection);
        }

        return new(authorization, MagicLinkConfirmationCapability.HandleIssue(
            command, state, context.Tenant, context.Actor, tokenHash, issuedAtUtc));
    }

    /// <summary>Revalidates a server-resolved expiry against the management authorization gate.</summary>
    internal async ValueTask<MagicLinkCapabilityCommandResult> ExpireResolvedAsync(
        TimesheetsRequestContext context,
        ExpireMagicLinkConfirmationCapability command,
        MagicLinkCapabilityState? state,
        DateTimeOffset expiredAtUtc,
        CancellationToken cancellationToken)
    {
        TimesheetsAuthorizationDecision authorization = await _accessGuard.AuthorizeAsync(
            CreateManagementAuthorizationRequest(context, state), cancellationToken).ConfigureAwait(false);
        return authorization.IsAuthorized
            ? new(authorization, MagicLinkConfirmationCapability.HandleExpire(
                command, state, context.Tenant, expiredAtUtc))
            : new(authorization, null);
    }

    /// <summary>Authorizes expiry against the same management gate as revocation.</summary>
    /// <param name="context">The server-resolved request authority.</param>
    /// <param name="command">The expiry request.</param>
    /// <param name="state">The authoritative capability state.</param>
    /// <param name="expiredAtUtc">The UTC expiry evaluation instant.</param>
    /// <param name="cancellationToken">The request cancellation token.</param>
    /// <returns>The authorization decision and, when authorized, aggregate result.</returns>
    public ValueTask<MagicLinkCapabilityCommandResult> ExpireAsync(
        TimesheetsRequestContext context,
        ExpireMagicLinkConfirmationCapability command,
        MagicLinkCapabilityState? state,
        DateTimeOffset expiredAtUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(context);

        return ExpireResolvedAsync(context, command, state, expiredAtUtc, cancellationToken);
    }

    /// <summary>Refuses synchronous expiry because it cannot evaluate asynchronous authorization. Use <see cref="ExpireAsync"/>.</summary>
    /// <param name="command">The expiry request.</param>
    /// <param name="state">The capability state.</param>
    /// <param name="context">The request context.</param>
    /// <param name="expiredAtUtc">The expiry evaluation instant.</param>
    /// <returns>An authorization-required rejection.</returns>
    [Obsolete("Synchronous expiry fails closed. Use ExpireAsync to evaluate management authorization.")]
    public TimesheetsDomainResult Expire(
        ExpireMagicLinkConfirmationCapability command,
        MagicLinkCapabilityState? state,
        TimesheetsRequestContext context,
        DateTimeOffset expiredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(context);

        return Reject(TimesheetsRejectionCode.AuthorityCannotBeResolved,
            "Magic-link expiry requires asynchronous management authorization.", "capability", "authorization-required");
    }

    /// <summary>Authorizes receipt reconciliation without authorizing another capability use.</summary>
    public async ValueTask<bool> AuthorizeRetryAsync(TimesheetsRequestContext context,
        string token, MagicLinkCapabilityState? capability, MagicLinkUseAction action,
        CancellationToken cancellationToken)
    {
        if (!(await _accessGuard.AuthorizeAsync(CreateDisclosureAuthorizationRequest(context, capability),
            cancellationToken).ConfigureAwait(false)).IsAuthorized
            || capability is not { Exists: true, TokenHash: { } hash }
            || capability.State is not (Contracts.ValueObjects.MagicLinkCapabilityState.Issued
                or Contracts.ValueObjects.MagicLinkCapabilityState.Used)
            || capability.Tenant != context.Tenant
            || action == MagicLinkUseAction.Confirm && capability.AllowedAction is not (MagicLinkAllowedAction.Confirm or MagicLinkAllowedAction.ConfirmOrAdjust)
            || action == MagicLinkUseAction.Adjust && capability.AllowedAction is not (MagicLinkAllowedAction.Adjust or MagicLinkAllowedAction.ConfirmOrAdjust)) return false;
        try { return _tokenGenerator.DeriveHash(token) == hash; }
        catch (ArgumentException) { return false; }
    }

    /// <summary>Evaluates preliminary confirmation eligibility without authoritative catalog validation or persistence.</summary>
    /// <remarks>Durable callers must submit through EventStore processing, which revalidates the catalog and current
    /// capability/Time Entry state before atomically committing confirmation and capability use.</remarks>
    public async ValueTask<MagicLinkConfirmationUseResult> ConfirmAsync(
        TimesheetsRequestContext context,
        string oneTimeToken,
        ConfirmTimeThroughMagicLink command,
        MagicLinkCapabilityState? capabilityState,
        TimeEntryState? timeEntryState,
        DateTimeOffset confirmedAtUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);

        TimesheetsAuthorizationDecision authorization = await _accessGuard.AuthorizeAsync(
            CreateDisclosureAuthorizationRequest(context, capabilityState),
            cancellationToken).ConfigureAwait(false);

        if (!authorization.IsAuthorized)
        {
            return new(null, null);
        }

        if (string.IsNullOrWhiteSpace(oneTimeToken))
        {
            return new(InvalidLinkRejection(), null);
        }

        MagicLinkTokenHash tokenHash;
        try
        {
            tokenHash = _tokenGenerator.DeriveHash(oneTimeToken);
        }
        catch (ArgumentException)
        {
            return new(InvalidLinkRejection(), null);
        }

        return await ConfirmResolvedAsync(
            context, tokenHash, command, capabilityState, timeEntryState, confirmedAtUtc, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Revalidates a server-resolved confirmation during EventStore processing.</summary>
    internal async ValueTask<MagicLinkConfirmationUseResult> ConfirmResolvedAsync(
        TimesheetsRequestContext context,
        MagicLinkTokenHash tokenHash,
        ConfirmTimeThroughMagicLink command,
        MagicLinkCapabilityState? capabilityState,
        TimeEntryState? timeEntryState,
        DateTimeOffset confirmedAtUtc,
        CancellationToken cancellationToken)
    {
        TimesheetsAuthorizationDecision authorization = await _accessGuard.AuthorizeAsync(
            CreateDisclosureAuthorizationRequest(context, capabilityState),
            cancellationToken).ConfigureAwait(false);
        if (!authorization.IsAuthorized)
        {
            return new(null, null);
        }

        TimesheetsDomainResult scopeResult = ValidateConfirmationScope(capabilityState, timeEntryState);
        if (scopeResult.IsRejection)
        {
            return new(scopeResult, null);
        }

        TimesheetsDomainResult capabilityResult = MagicLinkConfirmationCapability.HandleUse(
            command,
            capabilityState,
            context.Tenant,
            tokenHash,
            confirmedAtUtc);

        if (!capabilityResult.IsSuccess)
        {
            return new(capabilityResult, null);
        }

        TimeEntryConfirmationCommandResult timeEntryResult = await _externalContributionService.ConfirmFromMagicLinkAsync(
            context,
            new ConfirmExternalTimeEntry(
                capabilityState!.TimeEntryId!,
                capabilityState.Contributor!,
                ServerDerivedSource(capabilityState)),
            timeEntryState,
            confirmedAtUtc,
            cancellationToken).ConfigureAwait(false);

        return new(capabilityResult, timeEntryResult);
    }

    public async ValueTask<MagicLinkConfirmationUseResult> AdjustAsync(
        TimesheetsRequestContext context,
        string oneTimeToken,
        AdjustTimeThroughMagicLink command,
        MagicLinkCapabilityState? capabilityState,
        TimeEntryState? timeEntryState,
        ActivityTypeCatalogReadModel activityTypeCatalog,
        DateTimeOffset adjustedAtUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(activityTypeCatalog);

        TimesheetsAuthorizationDecision authorization = await _accessGuard.AuthorizeAsync(
            CreateDisclosureAuthorizationRequest(context, capabilityState),
            cancellationToken).ConfigureAwait(false);

        if (!authorization.IsAuthorized)
        {
            return new(null, null);
        }

        if (string.IsNullOrWhiteSpace(oneTimeToken))
        {
            return new(InvalidLinkRejection(), null);
        }

        MagicLinkTokenHash tokenHash;
        try
        {
            tokenHash = _tokenGenerator.DeriveHash(oneTimeToken);
        }
        catch (ArgumentException)
        {
            return new(InvalidLinkRejection(), null);
        }

        return await AdjustResolvedAsync(
            context, tokenHash, command, capabilityState, timeEntryState, activityTypeCatalog, adjustedAtUtc, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Revalidates server-resolved adjustment intent during EventStore processing.</summary>
    internal async ValueTask<MagicLinkConfirmationUseResult> AdjustResolvedAsync(
        TimesheetsRequestContext context,
        MagicLinkTokenHash tokenHash,
        AdjustTimeThroughMagicLink command,
        MagicLinkCapabilityState? capabilityState,
        TimeEntryState? timeEntryState,
        ActivityTypeCatalogReadModel activityTypeCatalog,
        DateTimeOffset adjustedAtUtc,
        CancellationToken cancellationToken)
    {
        TimesheetsAuthorizationDecision authorization = await _accessGuard.AuthorizeAsync(
            CreateDisclosureAuthorizationRequest(context, capabilityState),
            cancellationToken).ConfigureAwait(false);
        if (!authorization.IsAuthorized)
        {
            return new(null, null);
        }

        TimesheetsDomainResult scopeResult = ValidateAdjustmentScope(capabilityState, timeEntryState);
        if (scopeResult.IsRejection)
        {
            return new(scopeResult, null);
        }

        if (!MagicLinkConfirmationCapability.IsValidForAdjustment(capabilityState, context.Tenant, tokenHash, adjustedAtUtc))
        {
            return new(InvalidLinkRejection(), null);
        }

        if (!TryResolveDisplayLabel(capabilityState!, activityTypeCatalog, out _))
        {
            return new(InvalidLinkRejection(), null);
        }

        if (!TryResolveActivityTypeScope(context.Tenant, command, capabilityState!, activityTypeCatalog, out ActivityTypeScope activityTypeScope, out TimesheetsDomainResult? rejection))
        {
            return new(rejection, null);
        }

        TimeEntryAdjustmentCommandResult adjustmentResult = await _externalContributionService.AdjustAsync(
            context,
            command,
            timeEntryState,
            context.Tenant,
            capabilityState!.Contributor,
            capabilityState.TimeEntryId,
            capabilityState.Target,
            activityTypeScope,
            ServerDerivedSource(capabilityState),
            adjustedAtUtc,
            cancellationToken).ConfigureAwait(false);

        if (!adjustmentResult.WasDispatched || adjustmentResult.DomainResult?.IsSuccess != true)
        {
            return new(null, null, adjustmentResult);
        }

        TimesheetsDomainResult capabilityResult = MagicLinkConfirmationCapability.HandleUse(
            command,
            capabilityState,
            context.Tenant,
            tokenHash,
            adjustedAtUtc);

        return new(capabilityResult, null, adjustmentResult);
    }

    /// <summary>
    /// Validates a one-time token against the scoped capability and proposed Time Entry, then returns only the
    /// minimal, no-disclosure confirmation details. Every invalid, expired, used, revoked, wrong-action,
    /// wrong-scope, hash-mismatch, tenant-mismatch, or unavailable-state path returns <see langword="null"/> so
    /// callers emit the single opaque invalid-link response without revealing whether anything exists.
    /// </summary>
    /// <param name="context">The trusted request context.</param>
    /// <param name="oneTimeToken">The opaque one-time token presented by the external contributor.</param>
    /// <param name="capabilityState">The folded magic-link capability state, or <see langword="null"/>.</param>
    /// <param name="timeEntryState">The folded proposed Time Entry state, or <see langword="null"/>.</param>
    /// <param name="activityTypeCatalog">The Activity Type catalog used to resolve the display label.</param>
    /// <param name="observedAtUtc">The evaluation instant in UTC.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The safe display response, or <see langword="null"/> for any invalid-link state.</returns>
    public async ValueTask<MagicLinkConfirmationDisplayResponse?> DescribeAsync(
        TimesheetsRequestContext context,
        string oneTimeToken,
        MagicLinkCapabilityState? capabilityState,
        TimeEntryState? timeEntryState,
        ActivityTypeCatalogReadModel activityTypeCatalog,
        DateTimeOffset observedAtUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(activityTypeCatalog);

        TimesheetsAuthorizationDecision authorization = await _accessGuard.AuthorizeAsync(
            CreateDisclosureAuthorizationRequest(context, capabilityState),
            cancellationToken).ConfigureAwait(false);

        if (!authorization.IsAuthorized || string.IsNullOrWhiteSpace(oneTimeToken))
        {
            return null;
        }

        MagicLinkTokenHash tokenHash;
        try
        {
            tokenHash = _tokenGenerator.DeriveHash(oneTimeToken);
        }
        catch (ArgumentException)
        {
            return null;
        }

        if (ValidateConfirmationScope(capabilityState, timeEntryState).IsRejection
            || !MagicLinkConfirmationCapability.IsValidForUse(capabilityState, context.Tenant, tokenHash, observedAtUtc))
        {
            return null;
        }

        // Confirmation displays the recorded type even after capture availability changes.
        return TryResolveDisplayLabel(capabilityState!, activityTypeCatalog, out string? activityTypeLabel)
            ? new MagicLinkConfirmationDisplayResponse(
                timeEntryState!.ServiceDate,
                timeEntryState.DurationMinutes,
                "minutes",
                capabilityState!.ActivityTypeId!,
                activityTypeLabel!,
                timeEntryState.BillableState,
                capabilityState.Target!.TargetKind.ToString())
            : null;
    }

    public async ValueTask<MagicLinkAdjustmentDisplayResponse?> DescribeAdjustmentAsync(
        TimesheetsRequestContext context,
        string oneTimeToken,
        MagicLinkCapabilityState? capabilityState,
        TimeEntryState? timeEntryState,
        ActivityTypeCatalogReadModel activityTypeCatalog,
        DateTimeOffset observedAtUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(activityTypeCatalog);

        TimesheetsAuthorizationDecision authorization = await _accessGuard.AuthorizeAsync(
            CreateDisclosureAuthorizationRequest(context, capabilityState),
            cancellationToken).ConfigureAwait(false);

        if (!authorization.IsAuthorized || string.IsNullOrWhiteSpace(oneTimeToken))
        {
            return null;
        }

        MagicLinkTokenHash tokenHash;
        try
        {
            tokenHash = _tokenGenerator.DeriveHash(oneTimeToken);
        }
        catch (ArgumentException)
        {
            return null;
        }

        if (ValidateAdjustmentScope(capabilityState, timeEntryState).IsRejection
            || !MagicLinkConfirmationCapability.IsValidForAdjustment(capabilityState, context.Tenant, tokenHash, observedAtUtc))
        {
            return null;
        }

        // The recorded type remains historical evidence; the replacement must be active at commit.
        return TryResolveDisplayLabel(capabilityState!, activityTypeCatalog, out string? activityTypeLabel)
            ? new MagicLinkAdjustmentDisplayResponse(
                timeEntryState!.ServiceDate,
                timeEntryState.DurationMinutes,
                "minutes",
                capabilityState!.ActivityTypeId!,
                activityTypeLabel!,
                timeEntryState.BillableState,
                capabilityState.Target!.TargetKind.ToString(),
                ["serviceDate", "durationMinutes", "activityTypeId", "billableState", "comment"],
                ["target", "contributor", "tenant", "timeEntryId", "approvalState"])
            {
                Comment = timeEntryState.Comment?.Policy is
                {
                    ServerPublicationVersion: TimesheetsDomain.ExternalCommentPublicationVersion
                        or TimesheetsDomain.CommentPublicationVersion,
                    ServerExternalConfirmationDisplay: TimesheetsCommentPolicyDecision.Allowed,
                    ExternalConfirmationDisplay: TimesheetsCommentPolicyDecision.Allowed,
                    RedactionRequirement: TimesheetsCommentRedactionRequirement.NotRequired }
                    ? timeEntryState.Comment.Text
                    : null
            }
            : null;
    }

    private static TimesheetsAuthorizationRequest CreateAuthorizationRequest(
        TimesheetsRequestContext context,
        IssueMagicLinkConfirmationCapability command)
    {
        TimesheetsAuthorizationRequest request = new(context, TimesheetsOperation.MagicLinkIssuance)
        {
            Contributor = command.Scope?.Contributor
        };

        if (command.Scope?.Target?.TargetKind == TimeEntryTargetKind.Project)
        {
            return request with { Project = new ProjectReference(command.Scope.Target.TargetId) };
        }

        if (command.Scope?.Target?.TargetKind == TimeEntryTargetKind.Work)
        {
            return request with { Work = new WorkReference(command.Scope.Target.TargetId) };
        }

        return request;
    }

    private static TimesheetsAuthorizationRequest CreateManagementAuthorizationRequest(
        TimesheetsRequestContext context,
        MagicLinkCapabilityState? state)
    {
        TimesheetsAuthorizationRequest request = new(context, TimesheetsOperation.MagicLinkIssuance)
        {
            Contributor = state?.Contributor
        };

        if (state?.Target?.TargetKind == TimeEntryTargetKind.Project)
        {
            return request with { Project = new ProjectReference(state.Target.TargetId) };
        }

        if (state?.Target?.TargetKind == TimeEntryTargetKind.Work)
        {
            return request with { Work = new WorkReference(state.Target.TargetId) };
        }

        return request;
    }

    private static TimesheetsAuthorizationRequest CreateDisclosureAuthorizationRequest(
        TimesheetsRequestContext context,
        MagicLinkCapabilityState? state)
    {
        TimesheetsAuthorizationRequest request = new(context, TimesheetsOperation.MagicLinkDisclosure)
        {
            Contributor = state?.Contributor
        };

        if (state?.Target?.TargetKind == TimeEntryTargetKind.Project)
        {
            return request with { Project = new ProjectReference(state.Target.TargetId) };
        }

        if (state?.Target?.TargetKind == TimeEntryTargetKind.Work)
        {
            return request with { Work = new WorkReference(state.Target.TargetId) };
        }

        return request;
    }

    private static TimesheetsDomainResult ValidateConfirmationScope(
        MagicLinkCapabilityState? capabilityState,
        TimeEntryState? timeEntryState)
    {
        if (capabilityState?.Exists != true || capabilityState.CapabilityId is null
            || !TimeEntry.CanConfirmExternally(timeEntryState)
            || timeEntryState!.HasAmbiguousMagicLinkTerminalHistory
            || timeEntryState.HasTerminalMagicLinkCapability(capabilityState.CapabilityId))
        {
            return InvalidLinkRejection();
        }

        return timeEntryState.TimeEntryId == capabilityState.TimeEntryId
            && timeEntryState.Contributor == capabilityState.Contributor
            && timeEntryState.Target == capabilityState.Target
            && timeEntryState.ActivityTypeId == capabilityState.ActivityTypeId
            && timeEntryState.ActivityTypeScope == ActivityTypeScope.Tenant
            ? TimesheetsDomainResult.NoOp()
            : InvalidLinkRejection();
    }

    private static TimesheetsDomainResult ValidateAdjustmentScope(
        MagicLinkCapabilityState? capabilityState,
        TimeEntryState? timeEntryState)
    {
        if (ValidateConfirmationScope(capabilityState, timeEntryState).IsRejection)
        {
            return InvalidLinkRejection();
        }

        return timeEntryState!.ApprovalState == TimeEntryApprovalState.Draft
            && !timeEntryState.IsLockedFromDirectEdit
            && timeEntryState.CorrectionState == TimeEntryCorrectionState.None
            ? TimesheetsDomainResult.NoOp()
            : InvalidLinkRejection();
    }

    private static ExternalContributionSource ServerDerivedSource(MagicLinkCapabilityState state)
        => new("magic-link", state.CapabilityId!.Value);

    /// <summary>Requires unambiguous historical catalog evidence without imposing capture availability.</summary>
    internal static bool HasRecordedActivityTypeEvidence(MagicLinkCapabilityState state, ActivityTypeCatalogReadModel catalog)
        => TryResolveDisplayLabel(state, catalog, out _);

    private static bool TryResolveDisplayLabel(
        MagicLinkCapabilityState state,
        ActivityTypeCatalogReadModel catalog,
        out string? label)
    {
        label = null;

        if (catalog.ProjectionFreshness.State != ProjectionFreshnessState.Fresh)
        {
            return false;
        }

        ActivityTypeCatalogItem[] matches = catalog.Items
            .Where(item => item.ActivityTypeId == state.ActivityTypeId)
            .Take(2)
            .ToArray();

        if (matches.Length != 1
            || matches[0].Scope != ActivityTypeScope.Tenant
            || matches[0].Project is not null)
        {
            return false;
        }

        label = matches[0].Label;
        return true;
    }

    private static bool TryResolveActivityTypeScope(
        TenantReference? tenant,
        IssueMagicLinkConfirmationCapability command,
        ActivityTypeCatalogReadModel catalog,
        out TimesheetsDomainResult? rejection)
    {
        rejection = null;

        if (command.Scope is null)
        {
            rejection = Reject(
                TimesheetsRejectionCode.ValidationFailed,
                "Magic-link scope is required.",
                "scope",
                "required");
            return false;
        }

        if (command.Scope.Target is null || command.Scope.Target.TargetKind == TimeEntryTargetKind.Unknown)
        {
            rejection = Reject(
                TimesheetsRejectionCode.ValidationFailed,
                "Magic-link target is required.",
                "target",
                "required");
            return false;
        }

        if (catalog.ProjectionFreshness.State != ProjectionFreshnessState.Fresh)
        {
            rejection = Reject(
                TimesheetsRejectionCode.ProjectionUnavailable,
                "Activity Type catalog is not fresh enough for magic-link issuance.",
                "activityTypeCatalog",
                "not-fresh");
            return false;
        }

        ActivityTypeCatalogItem[] matches = catalog.Items
            .Where(item => item.ActivityTypeId == command.Scope.ActivityTypeId)
            .Take(2)
            .ToArray();
        ActivityTypeCatalogItem? selected = matches.Length == 1 ? matches[0] : null;

        if (selected is null)
        {
            if (matches.Length > 1)
            {
                rejection = Reject(
                    TimesheetsRejectionCode.AuthorityCannotBeResolved,
                    "Activity Type catalog returned ambiguous data for magic-link issuance.",
                    "activityTypeId",
                    "ambiguous");
                return false;
            }

            rejection = Reject(
                TimesheetsRejectionCode.ActivityTypeNotFound,
                "Activity Type was not found for magic-link issuance.",
                "activityTypeId",
                "not-found");
            return false;
        }

        if (!selected.IsActive || !selected.IsAvailableForCapture)
        {
            rejection = Reject(
                TimesheetsRejectionCode.ActivityTypeInactive,
                "Activity Type is not available for magic-link issuance.",
                "activityTypeId",
                "unavailable");
            return false;
        }

        if (selected.Scope != ActivityTypeScope.Tenant || selected.Project is not null)
        {
            rejection = Reject(
                TimesheetsRejectionCode.ActivityTypeScopeMismatch,
                "Magic-link Activity Type must be tenant-scoped.",
                "activityTypeId",
                "scope-mismatch");
            return false;
        }

        return IsAllowedByProjectPolicy(tenant, command.Scope.Target, selected.ActivityTypeId, catalog, out rejection);
    }

    private static bool TryResolveActivityTypeScope(
        TenantReference? tenant,
        AdjustTimeThroughMagicLink command,
        MagicLinkCapabilityState capabilityState,
        ActivityTypeCatalogReadModel catalog,
        out ActivityTypeScope activityTypeScope,
        out TimesheetsDomainResult? rejection)
    {
        activityTypeScope = ActivityTypeScope.Unknown;
        rejection = null;

        if (capabilityState.Target is null || capabilityState.Target.TargetKind == TimeEntryTargetKind.Unknown)
        {
            rejection = InvalidLinkRejection();
            return false;
        }

        if (catalog.ProjectionFreshness.State != ProjectionFreshnessState.Fresh)
        {
            rejection = Reject(
                TimesheetsRejectionCode.ProjectionUnavailable,
                "Activity Type catalog is not fresh enough for magic-link adjustment.",
                "activityTypeCatalog",
                "not-fresh");
            return false;
        }

        ActivityTypeCatalogItem[] matches = catalog.Items
            .Where(item => item.ActivityTypeId == command.ActivityTypeId)
            .Take(2)
            .ToArray();
        ActivityTypeCatalogItem? selected = matches.Length == 1 ? matches[0] : null;

        if (selected is null)
        {
            rejection = Reject(
                matches.Length > 1 ? TimesheetsRejectionCode.AuthorityCannotBeResolved : TimesheetsRejectionCode.ActivityTypeNotFound,
                matches.Length > 1
                    ? "Activity Type catalog returned ambiguous data for magic-link adjustment."
                    : "Activity Type was not found for magic-link adjustment.",
                "activityTypeId",
                matches.Length > 1 ? "ambiguous" : "not-found");
            return false;
        }

        if (!selected.IsActive || !selected.IsAvailableForCapture)
        {
            rejection = Reject(
                TimesheetsRejectionCode.ActivityTypeInactive,
                "Activity Type is not available for magic-link adjustment.",
                "activityTypeId",
                "unavailable");
            return false;
        }

        if (selected.Scope != ActivityTypeScope.Tenant || selected.Project is not null)
        {
            rejection = Reject(
                TimesheetsRejectionCode.ActivityTypeScopeMismatch,
                "Magic-link Activity Type must be tenant-scoped.",
                "activityTypeId",
                "scope-mismatch");
            return false;
        }

        if (!IsAllowedByProjectPolicy(tenant, capabilityState.Target, selected.ActivityTypeId, catalog, out rejection))
        {
            return false;
        }

        activityTypeScope = ActivityTypeScope.Tenant;
        return true;
    }

    /// <summary>Checks the selected activity against complete Project restriction evidence.</summary>
    internal static bool IsAllowedByProjectPolicy(
        TenantReference? tenant,
        TimeEntryTargetReference target,
        ActivityTypeId activityTypeId,
        ActivityTypeCatalogReadModel catalog,
        out TimesheetsDomainResult? rejection)
        => IsAllowedByProjectPolicy(tenant, target, activityTypeId, ActivityTypeScope.Tenant, catalog, out rejection);

    /// <summary>Checks the allowlist for the selected Activity Type's established ownership scope.</summary>
    internal static bool IsAllowedByProjectPolicy(
        TenantReference? tenant,
        TimeEntryTargetReference target,
        ActivityTypeId activityTypeId,
        ActivityTypeScope scope,
        ActivityTypeCatalogReadModel catalog,
        out TimesheetsDomainResult? rejection)
    {
        rejection = null;
        // A Work identifier provides no Project authority. Apply no inferred Project lookup.
        if (target.TargetKind == TimeEntryTargetKind.Work)
        {
            return true;
        }

        TenantActivityTypeCatalogPolicySnapshot? policy = catalog.ProjectPolicy;
        if (target.TargetKind != TimeEntryTargetKind.Project
            || !HasValidProjectPolicy(policy, tenant))
        {
            rejection = Reject(TimesheetsRejectionCode.ProjectionUnavailable,
                "Project Activity Type policy is unavailable.", "activityTypeCatalog", "policy-unavailable");
            return false;
        }

        ProjectActivityTypeCatalogRestrictionSnapshot[] matches = policy!.Restrictions
            .Where(item => StringComparer.Ordinal.Equals(item.Project.ProjectId, target.TargetId)).Take(2).ToArray();
        if (matches.Length > 1)
        {
            rejection = Reject(TimesheetsRejectionCode.AuthorityCannotBeResolved,
                "Project Activity Type policy has ambiguous source ownership.", "activityTypeCatalog", "policy-ambiguous");
            return false;
        }

        if (matches is [{ IsRestricted: true } restriction]
            && !(scope == ActivityTypeScope.Tenant
                ? restriction.AllowedTenantActivityTypeIds.Contains(activityTypeId)
                : scope == ActivityTypeScope.Project && restriction.AllowedProjectActivityTypeIds.Contains(activityTypeId)))
        {
            rejection = Reject(TimesheetsRejectionCode.ActivityTypeScopeMismatch,
                "Activity Type is excluded by Project policy.", "activityTypeId", "project-restricted");
            return false;
        }

        return true;
    }

    /// <summary>Validates complete, tenant-bound materialization without inventing a restriction stream.</summary>
    internal static bool HasValidProjectPolicy(TenantActivityTypeCatalogPolicySnapshot? policy, TenantReference? tenant)
        => policy is { IsComplete: true } && policy.HasValidShapeForTenant(tenant);

    private static TimesheetsDomainResult Reject(
        TimesheetsRejectionCode code,
        string message,
        string field,
        string fieldCode)
        => TimesheetsDomainResult.Rejection([
            new(code, message, [new TimesheetsFieldError(field, fieldCode, message)])
        ]);

    private static TimesheetsDomainResult InvalidLinkRejection()
        => InvalidLinkRejection(MagicLinkInvalidLinkDenial.Default.Title);

    private static TimesheetsDomainResult InvalidLinkRejection(string message)
        => Reject(
            TimesheetsRejectionCode.ValidationFailed,
            message,
            "capability",
            "invalid-link");
}
