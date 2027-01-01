using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Contracts.Commands;

using Microsoft.Extensions.Options;

namespace Hexalith.Timesheets.Tests;

/// <summary>Returns a controlled HTTP failure through the real EventStore workload client.</summary>
internal sealed class GatewaySubmitFailure(HttpStatusCode status, string problem, bool retryAfter = false)
    : HttpMessageHandler, IEventStoreGatewayWorkloadAssertionSource
{
    /// <summary>Gets the SDK error seen by the submission service.</summary>
    internal EventStoreGatewayException? Error { get; private set; }

    /// <inheritdoc />
    public ValueTask<string?> IssueAsync(string operation, string tenant, CancellationToken cancellationToken)
        => ValueTask.FromResult<string?>("fixture-assertion");

    /// <summary>Submits the original request and records the exception before Timesheets classifies it.</summary>
    internal async Task<SubmitCommandResponse> SubmitAsync(SubmitCommandRequest request, CancellationToken cancellationToken)
    {
        using var http = new HttpClient(this, disposeHandler: false) { BaseAddress = new Uri("https://gateway.test/") };
        var client = new EventStoreGatewayClient(http, Options.Create(new EventStoreGatewayClientOptions()), this);
        try
        {
            return await client.SubmitWorkloadCommandAsync(request, cancellationToken);
        }
        catch (EventStoreGatewayException exception)
        {
            Error = exception;
            throw;
        }
    }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(problem, Encoding.UTF8, "application/problem+json")
        };
        if (retryAfter)
        {
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
        }

        return Task.FromResult(response);
    }
}
