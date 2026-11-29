using Hexalith.Timesheets.Contracts.References;

namespace Hexalith.Timesheets.Runtime.ProjectWorkflow;

/// <summary>Carries Project actor evidence validated by the human command endpoint.</summary>
/// <param name="Tenant">The authenticated tenant for the outbound command.</param>
/// <param name="Actor">The Party matched to the authenticated subject.</param>
internal sealed record ProjectWorkflowActorBinding(TenantReference Tenant, PartyReference Actor);
