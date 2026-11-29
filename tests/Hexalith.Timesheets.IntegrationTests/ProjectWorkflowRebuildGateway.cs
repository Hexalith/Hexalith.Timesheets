using System.Net.Http.Json;

using Hexalith.EventStore.DomainService;
using Hexalith.EventStore.Server.Projections;
using Hexalith.EventStore.ServiceDefaults.Authentication;

using Microsoft.AspNetCore.Mvc.Testing;

using Shouldly;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>Sends signed shared-projection rebuild transitions to the composed host over HTTP <c>/project/rebuild/shared/v1</c>.</summary>
/// <param name="host">The composed Timesheets HTTP host.</param>
/// <param name="client">The HTTP client targeting the composed host.</param>
/// <param name="catalog">The active Development route catalog fixture.</param>
/// <param name="onTransitionAsync">Optional hook invoked after each HTTP transition completes.</param>
internal sealed class ProjectWorkflowRebuildGateway(
    WebApplicationFactory<Program> host,
    HttpClient client,
    HttpRouteCatalogFixture catalog,
    Func<DomainSharedProjectionRebuildRequest, DomainSharedProjectionRebuildResponse, CancellationToken, Task>? onTransitionAsync = null)
    : ISharedProjectionRebuildGateway
{
    /// <inheritdoc />
    public async Task<DomainSharedProjectionRebuildResponse> SendAsync(
        DomainSharedProjectionRebuildRequest request,
        CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await ProjectWorkflowHostTests.PostWorkloadAsync(
            host,
            client,
            catalog,
            "/project/rebuild/shared/v1",
            EventStoreWorkloadOperations.DomainServiceProject,
            request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        DomainSharedProjectionRebuildResponse result = (await response.Content
            .ReadFromJsonAsync<DomainSharedProjectionRebuildResponse>(ProjectWorkflowHostTests.Json, cancellationToken)
            .ConfigureAwait(false))
            .ShouldNotBeNull();
        if (onTransitionAsync is not null)
        {
            await onTransitionAsync(request, result, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }
}
