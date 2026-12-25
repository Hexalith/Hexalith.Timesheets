using System.Text.Json;

using Hexalith.EventStore.Client.Attributes;
using Hexalith.EventStore.Contracts.Queries;
using Hexalith.EventStore.DomainService;
using Hexalith.Timesheets.Contracts;
using Hexalith.Timesheets.Contracts.Queries.Reporting;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.ReadModels.ApprovedTimeLedger;
using Hexalith.Timesheets.Server.Authorization;

using Microsoft.AspNetCore.Http;

namespace Hexalith.Timesheets.Server.ApprovedTimeLedger;

/// <summary>Serves the approved ledger through the SDK's authenticated query dispatcher.</summary>
[EventStoreDomain(TimesheetsDomain.Name)]
public sealed class ApprovedTimeLedgerQueryHandler(
    ApprovedTimeLedgerQueryService service, IHttpContextAccessor? httpContextAccessor = null) : IDomainQueryHandler
{
    private static readonly JsonSerializerOptions _queryJson = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false
    };

    /// <inheritdoc />
    public string Domain => TimesheetsDomain.Name;

    /// <inheritdoc />
    public string QueryType => nameof(QueryApprovedTimeLedger);

    /// <inheritdoc />
    public async Task<QueryResult> ExecuteAsync(QueryEnvelope query, CancellationToken cancellationToken)
    {
        if (query.Domain != Domain || query.QueryType != QueryType
            || query.EntityId is { } entity && entity != query.AggregateId
            || query.Paging is { Offset: not null and not 0 }
            || query.Paging?.PageSize is <= 0 or > QueryPolicyLimits.MaxPageSize
            || VerifiedQueryCaller.Get(httpContextAccessor?.HttpContext) is not { } caller
            || !ReferenceEquals(caller.Query, query) || query.OriginalActorId != query.UserId)
        {
            return QueryResult.Failure(QueryAdapterFailureReason.Forbidden);
        }

        try
        {
            using JsonDocument payload = JsonDocument.Parse(query.Payload, new JsonDocumentOptions { AllowDuplicateProperties = false });
            QueryApprovedTimeLedger? request = payload.RootElement.Deserialize<QueryApprovedTimeLedger>(_queryJson);
            var project = new ProjectReference(query.AggregateId);
            if (request is null || request.Project is not null && request.Project != project)
            {
                return QueryResult.Failure(QueryAdapterFailureReason.Forbidden);
            }

            request = request with { Project = project };
            if (query.Paging is { } paging)
            {
                if (HasPagingConflict(payload.RootElement, request, paging))
                {
                    return QueryResult.Failure(QueryAdapterFailureReason.Forbidden);
                }

                request = request with { PageSize = paging.PageSize ?? request.PageSize, Cursor = paging.Cursor ?? request.Cursor };
            }

            var context = TimesheetsRequestContext.ForProjectWorkflow(new(query.TenantId), new(query.UserId), query.CorrelationId);
            ApprovedTimeLedgerQueryResult result = await service.QueryAsync(context, request, cancellationToken).ConfigureAwait(false);
            if (!result.WasDisclosed || result.Page is not { ProjectionFreshness.State: ProjectionFreshnessState.Fresh } page
                || string.IsNullOrWhiteSpace(page.ExportSnapshotId)
                || page.NextCursor?.Length > QueryPolicyLimits.MaxCursorLength)
            {
                return QueryResult.Failure(QueryAdapterFailureReason.Forbidden);
            }

            // The snapshot identifies ledger data only. Authorization and comment disclosure can change between reads.
            var metadata = new QueryResponseMetadata(
                IsStale: false,
                IsDegraded: false,
                ProjectionVersion: page.ExportSnapshotId,
                Paging: new QueryPagingMetadata(ProjectionBackedApprovedTimeLedgerReader.EffectivePageSize(request.PageSize),
                    NextCursor: page.NextCursor, HasMore: page.NextCursor is not null))
            {
                Provenance = QueryResponseProvenance.ProjectionBacked,
                Lifecycle = ProjectionLifecycleState.Current
            };
            return QueryResult.FromPayload(JsonSerializer.SerializeToElement(page, JsonSerializerOptions.Web),
                ApprovedTimeLedgerEpoch.ProjectionName, metadata);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            return QueryResult.Failure(QueryAdapterFailureReason.Forbidden);
        }
    }

    private static bool HasPagingConflict(JsonElement payload, QueryApprovedTimeLedger request, QueryPagingOptions paging)
        => (paging.Offset is not null && (paging.Cursor is not null || request.Cursor is not null))
            || (paging.Cursor is { } cursor && request.Cursor is { } payloadCursor
                && !string.Equals(cursor, payloadCursor, StringComparison.Ordinal))
            || (paging.PageSize is { } size && size != request.PageSize
                && payload.EnumerateObject().Any(property =>
                    string.Equals(property.Name, nameof(QueryApprovedTimeLedger.PageSize), StringComparison.OrdinalIgnoreCase)));
}
