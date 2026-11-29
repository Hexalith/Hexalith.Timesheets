using System.Security.Claims;
using System.Text.Json;

using Hexalith.Timesheets.Contracts.Commands.TimeEntries;
using Hexalith.Timesheets.Contracts.Queries.Reporting;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Runtime;
using Hexalith.Timesheets.Runtime.ProjectWorkflow;
using Hexalith.Timesheets.Server.ApprovedTimeLedger;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.Runtime;
using Hexalith.Timesheets.Server.TimeEntries;

using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.Options;

namespace Hexalith.Timesheets.Endpoints;

/// <summary>Maps the authenticated human Project capture-to-ledger workflow.</summary>
internal static class ProjectWorkflowEndpoints
{
    /// <summary>Maps the Project command and approved ledger endpoints with the human policy.</summary>
    internal static IEndpointRouteBuilder MapTimesheetsProjectWorkflow(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/timesheets")
            .RequireAuthorization(TimesheetsAuthenticationDefaults.HumanPolicy);
        // Keep the required body schema for discovery and let the authenticated handlers enforce media types.
        group.MapPost("/time-entries", (HttpContext http, ITimesheetsTrustedContextAccessor trusted,
            ProjectTimeEntryWorkflowSubmission workflow, IOptions<JsonOptions> json, CancellationToken cancellationToken) =>
            SubmitAsync<RecordTimeEntry>(null, http, trusted, workflow, json, cancellationToken))
            .WithMetadata(new AcceptsMetadata([], typeof(RecordTimeEntry), isOptional: false));
        group.MapPost("/time-entries/{id}/submit", SubmitAsync<SubmitTimeEntriesForApproval>)
            .WithMetadata(new AcceptsMetadata([], typeof(SubmitTimeEntriesForApproval), isOptional: false));
        group.MapPost("/time-entries/{id}/approve", SubmitAsync<ApproveTimeEntry>)
            .WithMetadata(new AcceptsMetadata([], typeof(ApproveTimeEntry), isOptional: false));
        group.MapPost("/time-entries/{id}/corrections", SubmitAsync<CorrectApprovedTimeEntry>)
            .WithMetadata(new AcceptsMetadata([], typeof(CorrectApprovedTimeEntry), isOptional: false));
        group.MapPost("/approved-ledger", QueryAsync)
            .WithMetadata(new AcceptsMetadata([], typeof(QueryApprovedTimeLedger), isOptional: false));
        return endpoints;
    }

    private static async Task<IResult> SubmitAsync<TCommand>(string? id, HttpContext http, ITimesheetsTrustedContextAccessor trusted,
        ProjectTimeEntryWorkflowSubmission workflow, IOptions<JsonOptions> json, CancellationToken cancellationToken)
        where TCommand : class
    {
        http.Response.Headers.CacheControl = "no-store";
        TimesheetsRequestContext? context = CreateContext(http, trusted);
        if (context is not { Tenant: { } tenant, Actor: { } actor }
            || !http.Request.Headers.TryGetValue("Idempotency-Key", out var keys) || keys.Count != 1
            || string.IsNullOrWhiteSpace(keys[0]))
        {
            return Results.NotFound();
        }

        TCommand? body = await ReadBodyAsync<TCommand>(http.Request, json.Value.SerializerOptions, cancellationToken).ConfigureAwait(false);
        string? owner = body is RecordTimeEntry capture ? capture.TimeEntryId?.Value : id;
        if (body is null || string.IsNullOrWhiteSpace(owner))
        {
            return Results.NotFound();
        }

        http.Features.Set(new ProjectWorkflowActorBinding(tenant, actor));
        ProjectTimeEntrySubmissionOutcome outcome = await workflow.SubmitAsync(
            context, new TimeEntryId(owner), body, keys[0]!, cancellationToken).ConfigureAwait(false);
        if (outcome == ProjectTimeEntrySubmissionOutcome.Indeterminate)
        {
            http.Response.Headers.RetryAfter = "1";
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        return outcome switch
        {
            ProjectTimeEntrySubmissionOutcome.Committed => Results.NoContent(),
            ProjectTimeEntrySubmissionOutcome.TerminalOutcomeUnknown => Results.StatusCode(StatusCodes.Status504GatewayTimeout),
            _ => Results.NotFound()
        };
    }

    private static async Task<IResult> QueryAsync(HttpContext http, ITimesheetsTrustedContextAccessor trusted,
        ApprovedTimeLedgerQueryService ledger, IOptions<JsonOptions> json, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        TimesheetsRequestContext? context = CreateContext(http, trusted);
        if (context is null)
        {
            return Results.NotFound();
        }

        QueryApprovedTimeLedger? query = await ReadBodyAsync<QueryApprovedTimeLedger>(http.Request, json.Value.SerializerOptions, cancellationToken)
            .ConfigureAwait(false);
        if (query is null)
        {
            return Results.NotFound();
        }

        ApprovedTimeLedgerQueryResult result = await ledger.QueryAsync(context, query, cancellationToken).ConfigureAwait(false);
        return result.WasDisclosed ? Results.Ok(result.Page) : Results.NotFound();
    }

    private static async ValueTask<T?> ReadBodyAsync<T>(
        HttpRequest request, JsonSerializerOptions serializerOptions, CancellationToken cancellationToken)
        where T : class
    {
        if (!request.HasJsonContentType())
        {
            return null;
        }

        try
        {
            JsonSerializerOptions options = StrictRequestJsonOptions.Get(serializerOptions);
            JsonElement body = await request.ReadFromJsonAsync<JsonElement>(options, cancellationToken).ConfigureAwait(false);
            return body.Deserialize<T>(options);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is ArgumentException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static TimesheetsRequestContext? CreateContext(HttpContext http, ITimesheetsTrustedContextAccessor trusted)
    {
        if (http.User.Identity?.IsAuthenticated != true || trusted.CurrentTenant is not { } tenant)
        {
            return null;
        }

        string? subject = http.User.FindFirst("sub")?.Value ?? http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(subject) || subject.StartsWith("workload:", StringComparison.Ordinal))
        {
            return null;
        }

        PartyReference actor = trusted.CurrentActor ?? new(subject);
        return subject == actor.PartyId
            ? TimesheetsRequestContext.ForProjectWorkflow(tenant, actor, trusted.CurrentCorrelationId ?? http.TraceIdentifier)
            : null;
    }
}
