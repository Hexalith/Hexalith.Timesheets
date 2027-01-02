using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

using Hexalith.EventStore.Contracts.Queries;
using Hexalith.Tenants.Contracts.Enums;
using Hexalith.Tenants.Contracts.Identity;
using Hexalith.Tenants.Contracts.Queries;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>Stands in for the three sibling owners and the authority credential endpoint.</summary>
internal sealed class ProjectWorkflowSiblingTransport(string? unavailable) : HttpMessageHandler
{
    /// <summary>Dispatches a pooled test transport request through this isolated transport instance.</summary>
    internal Task<HttpResponseMessage> DispatchAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => SendAsync(request, cancellationToken);

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri?.Host == "workflow-authority.example")
        {
            return Response(new { access_token = "isolated-authority", token_type = "Bearer", expires_in = 120 });
        }

        if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: "isolated-authority" }
            || request.Content is null || request.RequestUri?.AbsolutePath != "/api/v1/queries")
        {
            return new(HttpStatusCode.Forbidden);
        }

        SubmitQueryRequest? scope = await request.Content.ReadFromJsonAsync<SubmitQueryRequest>(cancellationToken);
        if (scope is null || scope.Domain == unavailable)
        {
            return new(HttpStatusCode.ServiceUnavailable);
        }

        if (unavailable == "sibling-redirect")
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://workflow-gateway.example/redirected");
            return redirect;
        }

        object payload;
        QueryPagingMetadata? paging = null;
        switch (scope.Domain, scope.QueryType)
        {
            case var (domain, queryType) when domain == GetUserTenantsQuery.Domain && queryType == GetUserTenantsQuery.QueryType:
                if (scope.Tenant != TenantPlatformScopes.Tenants || scope.AggregateId != "index"
                    || scope.ProjectionType != GetUserTenantsQuery.ProjectionType
                    || scope.Paging is not { PageSize: 2, Cursor: null, Offset: null }
                    || scope.Payload is not { ValueKind: JsonValueKind.Object } input
                    || !input.TryGetProperty("UserId", out JsonElement target)
                    || target.GetString() is not ("contributor" or "approver" or "other-contributor" or "workload:eventstore")
                    || scope.EntityId != target.GetString())
                {
                    return new(HttpStatusCode.BadRequest);
                }

                UserTenantMembership membership = new(
                    unavailable == "tenant-membership-wrong-scope" ? "different-tenant" : "workflow-tenant",
                    "Sibling tenant display value",
                    unavailable == "tenant-membership-disabled" ? TenantStatus.Disabled : TenantStatus.Active,
                    unavailable switch
                    {
                        "tenant-membership-unknown-role" => TenantRole.Unknown,
                        "tenant-reader" => TenantRole.TenantReader,
                        "tenant-owner" => TenantRole.TenantOwner,
                        _ => TenantRole.TenantContributor
                    });
                UserTenantMembership[] memberships = unavailable == "tenant-membership-multiple"
                    ? [membership, membership with { TenantId = "other-tenant" }]
                    : [membership];
                bool payloadHasMore = unavailable == "tenant-membership-payload-incomplete";
                bool metadataHasMore = unavailable == "tenant-membership-metadata-incomplete";
                int? totalCount = unavailable == "tenant-membership-total-count-gt-one" ? 2 : null;
                payload = new PaginatedResult<UserTenantMembership>(memberships, payloadHasMore ? "owner-cursor" : null, payloadHasMore);
                paging = unavailable == "tenant-membership-paging-missing"
                    ? null : new QueryPagingMetadata(2, TotalCount: totalCount, NextCursor: metadataHasMore ? "owner-cursor" : null, HasMore: metadataHasMore);
                break;
            case ("party", "PartyDetail") when scope.Tenant == "workflow-tenant":
                payload = new { id = unavailable == "party-id-mismatch" ? "different-party" : scope.AggregateId, type = "Person",
                    isActive = unavailable != "party-inactive", isRestricted = unavailable == "party-restricted",
                    isErased = unavailable == "party-erased", displayName = "Sibling Party display value",
                    sortName = "Sibling Party sort value",
                    freshness = new { status = unavailable == "party-stale" ? "Stale" : "Current" } };
                if (unavailable is "party-restriction-missing" or "party-erasure-missing")
                {
                    JsonObject truncated = JsonSerializer.SerializeToNode(payload)!.AsObject();
                    truncated.Remove(unavailable == "party-restriction-missing" ? "isRestricted" : "isErased");
                    payload = truncated;
                }
                break;
            case ("projects", "Hexalith.Projects.Queries.GetProject.v1") when scope.Tenant == "workflow-tenant":
                payload = new { projectId = unavailable == "project-id-mismatch" ? "different-project" : scope.AggregateId,
                    name = "Sibling Project display value",
                    lifecycleState = unavailable == "project-archived" ? "Archived" : "Active",
                    createdAt = DateTimeOffset.UnixEpoch, updatedAt = DateTimeOffset.UnixEpoch,
                    references = Array.Empty<object>(), snapshot = new { responseState = unavailable switch
                    {
                        "project-denied" => "Denied",
                        "project-unavailable" => "Unavailable",
                        "project-partial" => "Partial",
                        _ => "Complete"
                    },
                        asOf = DateTimeOffset.UtcNow, projectVersion = unavailable == "project-version-zero" ? 0 : 1,
                        components = Array.Empty<object>(),
                        recoveryActions = Array.Empty<string>() } };
                if (unavailable is "project-lifecycle-missing" or "project-admission-missing")
                {
                    JsonObject truncated = JsonSerializer.SerializeToNode(payload)!.AsObject();
                    if (unavailable == "project-lifecycle-missing")
                    {
                        truncated.Remove("lifecycleState");
                    }
                    else
                    {
                        truncated["snapshot"]!.AsObject().Remove("responseState");
                    }
                    payload = truncated;
                }
                break;
            default:
                return new(HttpStatusCode.BadRequest);
        }

        QueryResponseProvenance provenance = (scope.Domain, unavailable) switch
        {
            ("projects", _) or ("party", "party-provenance-handler-computed") => QueryResponseProvenance.HandlerComputed,
            _ => QueryResponseProvenance.ProjectionBacked
        };
        ProjectionLifecycleState lifecycle = (scope.Domain, unavailable) switch
        {
            ("tenants", "tenant-lifecycle-unknown") or ("party", "party-lifecycle-unknown") => ProjectionLifecycleState.Unknown,
            ("party", "party-lifecycle-stale") => ProjectionLifecycleState.Stale,
            ("party", "party-lifecycle-degraded") => ProjectionLifecycleState.Degraded,
            _ => ProjectionLifecycleState.Current
        };
        QueryResponseMetadata? metadata = provenance == QueryResponseProvenance.ProjectionBacked
            ? new QueryResponseMetadata(
                IsStale: lifecycle == ProjectionLifecycleState.Stale,
                IsDegraded: lifecycle == ProjectionLifecycleState.Degraded, Paging: paging)
            {
                Provenance = provenance,
                Lifecycle = lifecycle
            }
            : new() { Provenance = provenance };
        if (scope.Domain == "party" && unavailable == "party-metadata-missing")
        {
            metadata = null;
        }

        HttpResponseMessage result = Response(new
        {
            correlationId = "workflow-sibling",
            payload,
            success = true,
            metadata
        });
        if (scope.Domain != "projects" && metadata is not null)
        {
            result.Headers.Add(QueryResponseProvenancePolicy.HeaderName, QueryResponseProvenancePolicy.Format(provenance));
            if (provenance == QueryResponseProvenance.ProjectionBacked && lifecycle != ProjectionLifecycleState.Unknown
                && (scope.Domain, unavailable) != ("party", "party-lifecycle-header-missing"))
            {
                result.Headers.Add(ProjectionLifecyclePolicy.HeaderName, lifecycle.ToString());
            }
        }

        return result;
    }

    private static HttpResponseMessage Response(object payload) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(payload)
    };
}
