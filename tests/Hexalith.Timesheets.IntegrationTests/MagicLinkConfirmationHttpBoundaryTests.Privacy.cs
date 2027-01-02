using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Hexalith.Timesheets.Contracts.Models.MagicLinks;
using Hexalith.Timesheets.Contracts.Commands.MagicLinks;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.MagicLinks;

using Microsoft.Extensions.Logging;

using NSubstitute;

using Shouldly;

namespace Hexalith.Timesheets.IntegrationTests;

public sealed class MagicLinkConfirmationHttpBoundaryPrivacyTests(MagicLinkHttpBoundaryHostPool hostPool)
    : MagicLinkHttpBoundaryTestBase(hostPool), IClassFixture<MagicLinkHttpBoundaryHostPool>
{
    /// <summary>Proves scopes and complete exception chains reach the privacy assertions.</summary>
    /// <param name="field">The sole captured field carrying the protected value.</param>
    [Theory]
    [InlineData("scalar-scope")]
    [InlineData("structured-scope")]
    [InlineData("exception")]
    [InlineData("inner-exception")]
    public void LoggerPrivacyChecksCaptureScopesAndExceptions(string field)
    {
        const string Secret = "query-secret-probe";
        using CapturingLoggerProvider provider = new();
        using ILoggerFactory loggers = LoggerFactory.Create(builder => builder.AddProvider(provider));
        ILogger logger = loggers.CreateLogger("ThirdParty.Diagnostics");
        using (logger.BeginScope("outer-scope"))
        using (logger.BeginScope(field == "scalar-scope" ? Secret : "inner-scope"))
        using (logger.BeginScope(new Dictionary<string, object?>
        {
            ["Probe"] = field == "structured-scope" ? Secret : "safe-value"
        }))
        {
            Exception? exception = field switch
            {
                "exception" => new InvalidOperationException(Secret),
                "inner-exception" => new InvalidOperationException("outer-failure", new ArgumentException(Secret)),
                _ => null
            };
            logger.LogWarning(exception, "safe-message");
        }

        LogRecord captured = provider.Records.ShouldHaveSingleItem();
        captured.Scopes.ShouldContain("outer-scope");
        captured.Scopes.Length.ShouldBe(3);
        Should.Throw<ShouldAssertException>(() => AssertSensitiveDiagnosticsAbsent(captured, Secret));
        if (field.Contains("exception", StringComparison.Ordinal))
        {
            captured.Exception.ShouldNotBeNull().ShouldContain(Secret);
            captured.Exception.ShouldContain(nameof(InvalidOperationException));
        }

        logger.LogWarning("after-disposal");
        provider.Records.Last().Scopes.ShouldBeEmpty();
        AssertSensitiveDiagnosticsAbsent(provider.Records.Last(), Secret);
    }

    /// <summary>Proves asynchronous scope ownership is isolated and restored after disposal.</summary>
    [Fact]
    public async Task LoggerScopesRemainIsolatedAcrossConcurrentOperations()
    {
        using CapturingLoggerProvider provider = new();
        using ILoggerFactory loggers = LoggerFactory.Create(builder => builder.AddProvider(provider));
        ILogger logger = loggers.CreateLogger("ThirdParty.Diagnostics");
        await Task.WhenAll(CaptureAsync("first"), CaptureAsync("second"));
        provider.Records.Count.ShouldBe(2);
        foreach (LogRecord record in provider.Records)
        {
            record.Scopes.ShouldHaveSingleItem().ShouldBe(record.Message);
        }

        async Task CaptureAsync(string identity)
        {
            using (logger.BeginScope(identity))
            {
                await Task.Yield();
                logger.LogWarning("{Identity}", identity);
            }
        }
    }

    /// <summary>Separates permitted diagnostic metadata from the known duration sentinel.</summary>
    /// <param name="field">The diagnostic or response field under test.</param>
    /// <param name="content">The candidate text.</param>
    /// <param name="shouldReject">Whether duration evidence must be rejected.</param>
    [Theory]
    [InlineData("state", "CorrelationId=request-60", false)]
    [InlineData("scope", "RequestId=request-60", false)]
    [InlineData("state", "TimestampUtc=2026-06-19T13:30:00.60+00:00", false)]
    [InlineData("message", "External link denial emitted with category Unknown at 2026-06-19T13:30:00.60+00:00 for correlation request-60.", false)]
    [InlineData("message", "State read failed: operation=capability-read outcome=integrity-failure trace=a60b0000000000000000000000000000", false)]
    [InlineData("message", "State read failed: operation=capability-read outcome=integrity-failure trace=a60b", true)]
    [InlineData("message", "State read failed: operation=capability-read outcome=integrity-failure trace=a60b0000000000000000000000000000 minutes=60", true)]
    [InlineData("response", "{\"traceId\":\"request-60\",\"status\":403}", false)]
    [InlineData("response", "{\"timestampUtc\":\"2026-06-19T13:30:00.60+00:00\"}", false)]
    [InlineData("message", "60", true)]
    [InlineData("state", "Minutes=60", true)]
    [InlineData("scope", "Minutes=60", true)]
    [InlineData("exception", "Recorded effort was 60", true)]
    [InlineData("state", "CorrelationId=request-60 Minutes=60", true)]
    [InlineData("state", "Evidence=CorrelationId=60", true)]
    [InlineData("scope", "Evidence=CorrelationId=60", true)]
    [InlineData("message", "Evidence=CorrelationId=60", true)]
    [InlineData("exception", "CorrelationId=60", true)]
    [InlineData("message", "60min", true)]
    [InlineData("message", "PT60M", true)]
    [InlineData("message", "Recorded effort was 60 for correlation request-60.", true)]
    [InlineData("response", "{\"traceId\":\"request-60\",\"minutes\":60}", true)]
    [InlineData("response", "{\"traceId\":\"request-60\",\"minutes\":\"60\"}", true)]
    [InlineData("response", "{\"traceId\":\"request-60\",\"detail\":\"60\"}", true)]
    [InlineData("response", "{\"traceId\":\"party-1\"}", true)]
    [InlineData("response", "{\"traceId\":\"request-60\",\"minutes\":6e1}", true)]
    [InlineData("response", "{\"traceId\":\"Recorded effort was 60\"}", true)]
    public void DurationPrivacyAssertionsDistinguishDiagnosticMetadata(string field, string content, bool shouldReject)
    {
        LogRecord record = new("Hexalith.Timesheets.Tests", field == "message" ? content : "safe",
            field == "state" ? [content] : [])
        {
            Scopes = field == "scope" ? [content] : [],
            Exception = field == "exception" ? content : null
        };
        Action assertion = field == "response"
            ? () => AssertSensitiveResponseMaterialAbsent(content, "query-secret-probe")
            : () => AssertSensitiveDiagnosticsAbsent(record, "query-secret-probe");
        if (shouldReject)
        {
            Should.Throw<ShouldAssertException>(assertion);
        }
        else
        {
            assertion();
        }
    }

    /// <summary>Scans both header collections, including names and normally variable Date values.</summary>
    /// <param name="location">The response or content header carrying the sole sentinel.</param>
    /// <param name="material">The protected sentinel.</param>
    [Theory]
    [MemberData(nameof(ProtectedHeaderCases))]
    public async Task ResponsePrivacyChecksRejectProtectedHeaders(string location, string material)
    {
        using HttpResponseMessage response = OpaqueDenialResponse();
        bool added = location switch
        {
            "response-name" => response.Headers.TryAddWithoutValidation($"X-{material}", "safe"),
            "content-name" => response.Content.Headers.TryAddWithoutValidation($"X-{material}", "safe"),
            "response-value" => response.Headers.TryAddWithoutValidation("X-Probe", material),
            "content-value" => response.Content.Headers.TryAddWithoutValidation("X-Probe", material),
            "date" => response.Headers.TryAddWithoutValidation("Date", material),
            _ => throw new ArgumentOutOfRangeException(nameof(location))
        };
        added.ShouldBeTrue();
        await Assert.ThrowsAsync<ShouldAssertException>(() => CaptureFailureAsync(response, location, "query-secret-probe"));
    }

    /// <summary>Supplies independent protected values in each HTTP header channel.</summary>
    /// <returns>Header locations and protected-value sentinels.</returns>
    public static IEnumerable<object[]> ProtectedHeaderCases()
    {
        foreach (string material in new[]
        {
            "query-secret-probe", Hash("query-secret-probe"), "tenant-1", "tenant-2", "party-1", "party-2",
            "project-1", "work-1", "time-entry-1", "time-entry-2", "sensitive customer comment"
        })
        {
            foreach (string location in new[] { "response-name", "content-name", "response-value", "content-value", "date" })
            {
                // Header names cannot contain whitespace; its value channels still cover comment text.
                if (!location.EndsWith("name", StringComparison.Ordinal) || !material.Contains(' '))
                {
                    yield return [location, material.ToUpperInvariant()];
                }
            }
        }
    }

    /// <summary>Keeps routine protocol vocabulary and numeric lengths distinct from business evidence.</summary>
    [Fact]
    public async Task ResponsePrivacyChecksAllowProtocolHeaders()
    {
        using HttpResponseMessage response = OpaqueDenialResponse();
        response.Content.Headers.ContentLength = 60;
        response.Headers.TryAddWithoutValidation("X-Correlation-Id", "request-60").ShouldBeTrue();
        response.Headers.TryAddWithoutValidation("X-Token-Policy", "no-store").ShouldBeTrue();
        response.Headers.Date = new DateTimeOffset(2060, 6, 19, 13, 30, 0, TimeSpan.Zero);
        await CaptureFailureAsync(response, "safe-headers", "query-secret-probe");
    }

    /// <summary>Rejects identical business-value leaks that header equivalence cannot detect.</summary>
    /// <param name="name">The custom response header name.</param>
    /// <param name="value">The disclosed business value.</param>
    [Theory]
    [InlineData("X-Duration-Minutes", "60")]
    [InlineData("X-Approval-State", "Draft")]
    [InlineData("X-Activity-Label", "Delivery")]
    public async Task ResponsePrivacyChecksRejectBusinessHeaders(string name, string value)
    {
        using HttpResponseMessage response = OpaqueDenialResponse();
        response.Headers.TryAddWithoutValidation(name, value).ShouldBeTrue();
        await Assert.ThrowsAsync<ShouldAssertException>(() => CaptureFailureAsync(response, name, "query-secret-probe"));
    }

    /// <summary>Malformed or duplicate JSON must not prevent raw protected-value or header scans.</summary>
    /// <param name="body">The malformed or ambiguous JSON body.</param>
    [Theory]
    [InlineData("{\"traceId\":\"first\",\"traceId\":\"second\",\"detail\":\"query-secret-probe\"}")]
    [InlineData("{\"traceId\":\"query-secret-probe\"")]
    public async Task MalformedResponseJsonStillChecksProtectedMaterial(string body)
    {
        using HttpResponseMessage response = OpaqueDenialResponse(HttpStatusCode.InternalServerError);
        response.Content = new StringContent(body);
        ShouldAssertException failure = await Assert.ThrowsAsync<ShouldAssertException>(() =>
            CaptureFailureAsync(response, "malformed-response", "query-secret-probe"));
        failure.Message.ShouldContain("query-secret-probe");
    }

    /// <summary>Duplicate diagnostic fields must not prevent protected header checks.</summary>
    [Fact]
    public async Task DuplicateResponseJsonStillChecksProtectedHeaders()
    {
        using HttpResponseMessage response = OpaqueDenialResponse(HttpStatusCode.InternalServerError);
        response.Content = new StringContent("{\"traceId\":\"first\",\"traceId\":\"second\"}");
        response.Headers.TryAddWithoutValidation("X-Probe", "query-secret-probe").ShouldBeTrue();
        ShouldAssertException failure = await Assert.ThrowsAsync<ShouldAssertException>(() =>
            CaptureFailureAsync(response, "duplicate-response", "query-secret-probe"));
        failure.Message.ShouldContain("query-secret-probe");
    }

    /// <summary>Framework error bodies retain response-specific tenant exclusions without banning type vocabulary.</summary>
    /// <param name="tenant">The protected tenant identifier.</param>
    [Theory]
    [InlineData("tenant-1")]
    [InlineData("TENANT-2")]
    public void ErrorResponsePrivacyRejectsTenantIdentifiers(string tenant)
        => Should.Throw<ShouldAssertException>(() => AssertProtectedResponseMaterialAbsent(
            $"System.Threading.CancellationToken {tenant}", "query-secret-probe"));

    /// <summary>Proves privacy scans run before status, content-type and JSON-shape checks.</summary>
    /// <param name="status">An unexpected HTTP status.</param>
    /// <param name="location">The sole protected response channel.</param>
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "body")]
    [InlineData(HttpStatusCode.Unauthorized, "header")]
    [InlineData(HttpStatusCode.InternalServerError, "body")]
    [InlineData(HttpStatusCode.InternalServerError, "header")]
    public async Task UnexpectedStatusStillChecksResponsePrivacyFirst(HttpStatusCode status, string location)
    {
        const string Secret = "query-secret-probe";
        using HttpResponseMessage response = OpaqueDenialResponse(status);
        if (location == "body")
        {
            response.Content = new StringContent(Secret);
        }
        else
        {
            response.Headers.TryAddWithoutValidation("X-Probe", Secret).ShouldBeTrue();
        }

        ShouldAssertException failure = await Assert.ThrowsAsync<ShouldAssertException>(() =>
            CaptureFailureAsync(response, "unexpected-status", Secret));
        failure.Message.ShouldContain(Secret);
        failure.Message.ShouldNotContain("Forbidden");
    }

    /// <summary>Retains the status gate even when an unexpected response is privacy-safe.</summary>
    [Fact]
    public async Task SafeUnexpectedStatusStillFailsTheForbiddenGate()
    {
        using HttpResponseMessage response = OpaqueDenialResponse(HttpStatusCode.Unauthorized);
        ShouldAssertException failure = await Assert.ThrowsAsync<ShouldAssertException>(() =>
            CaptureFailureAsync(response, "safe-unexpected-status", "query-secret-probe"));
        failure.Message.ShouldContain("Forbidden");
    }

    /// <summary>Exercises exception middleware through every real external route without disclosing query values.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThrowingMagicLinkDependencyKeepsQueryValuesOutOfDiagnostics(bool dependencyCancellation)
    {
        IMagicLinkConfirmationCapabilityStateLoader loader = Substitute.For<IMagicLinkConfirmationCapabilityStateLoader>();
        loader.LoadTokenStateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromException<MagicLinkEndpointTokenState>(dependencyCancellation ? new OperationCanceledException("dependency-failure-probe") : new InvalidOperationException("dependency-failure-probe")));
        using MagicLinkHttpBoundaryFactory factory = CreateFactory(stateLoader: loader);
        using HttpClient client = factory.CreateClient();
        List<string> tokens = [];
        foreach (ExternalRoute route in ExternalRoutes())
        {
            string token = $"{route.Name}-query-secret-probe";
            tokens.Add(token);
            using HttpResponseMessage response = await SendAsync(client, route, token);
            string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            AssertProtectedResponseMaterialAbsent(body, token);
            AssertSensitiveResponseHeadersAbsent(response, token);
            foreach (LogRecord record in factory.Logs.Records)
            {
                foreach (string observedToken in tokens)
                {
                    AssertSensitiveDiagnosticsAbsent(record, observedToken);
                }
            }

            response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            response.Headers.CacheControl!.NoStore.ShouldBeTrue();
            response.Headers.GetValues("Referrer-Policy").ShouldBe(["no-referrer"]);
            using JsonDocument problem = JsonDocument.Parse(body);
            problem.RootElement.GetProperty("title").GetString().ShouldBe("Unable to process link.");
            problem.RootElement.GetProperty("detail").GetString().ShouldBe("The link request could not be completed.");
            body.ShouldNotContain("dependency-failure-probe");
        }

        factory.Gateway.SubmissionCount.ShouldBe(0);
        LogRecord[] faults = factory.Logs.Records.Where(record => record.Level >= LogLevel.Error).ToArray();
        faults.Length.ShouldBe(4);
        foreach (LogRecord fault in faults)
        {
            fault.Exception.ShouldBeNull();
            fault.Message.ShouldNotContain("dependency-failure-probe");
            fault.State.Length.ShouldBe(3);
        }
        await loader.Received(4).LoadTokenStateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CommandServiceAuthorizationFaultsAfterSuccessfulLoadingStayOpaqueForEveryRoute()
    {
        using MagicLinkHttpBoundaryFactory factory = CreateFactory();
        using HttpClient client = factory.CreateClient();
        factory.AccessGuard.OnAuthorizeAsync = _ => ValueTask.FromException(new InvalidOperationException("private-service-fault-material"));
        foreach (ExternalRoute route in ExternalRoutes())
        {
            int authorizations = factory.AccessGuard.AuthorizationCount;
            string token = route.Action == MagicLinkAllowedAction.Confirm ? ValidConfirmToken() : ValidAdjustToken();
            using HttpResponseMessage response = await SendAsync(client, route, token);
            factory.AccessGuard.AuthorizationCount.ShouldBe(authorizations + 1);
            response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            response.Headers.CacheControl!.NoStore.ShouldBeTrue();
            response.Headers.GetValues("Referrer-Policy").ShouldBe(["no-referrer"]);
            string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            body.ShouldNotContain("private-service-fault-material");
            AssertProtectedResponseMaterialAbsent(body, token);
            using JsonDocument problem = JsonDocument.Parse(body);
            problem.RootElement.GetProperty("title").GetString().ShouldBe("Unable to process link.");
            problem.RootElement.GetProperty("detail").GetString().ShouldBe("The link request could not be completed.");
        }
        LogRecord[] faults = factory.Logs.Records.Where(record => record.Level == LogLevel.Error).ToArray();
        faults.Length.ShouldBe(4);
        faults.ShouldAllBe(record => record.Exception == null && !record.Message.Contains("private-service-fault-material", StringComparison.Ordinal));
        factory.Gateway.SubmissionCount.ShouldBe(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiagnosticProviderFailuresPreserveOpaqueDenialOrFaultForEveryRoute(bool dependencyFaults)
    {
        IMagicLinkConfirmationCapabilityStateLoader loader = Substitute.For<IMagicLinkConfirmationCapabilityStateLoader>();
        loader.LoadTokenStateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => dependencyFaults
            ? ValueTask.FromException<MagicLinkEndpointTokenState>(new IOException("private-fault-material"))
            : ValueTask.FromResult(new MagicLinkEndpointTokenState(null, null, UnavailableCatalog())));
        using MagicLinkHttpBoundaryFactory factory = CreateFactory(stateLoader: loader);
        using HttpClient client = factory.CreateClient();
        factory.Logs.ThrowBoundaryDiagnostics = true;
        foreach (ExternalRoute route in ExternalRoutes())
        {
            using HttpResponseMessage response = await SendAsync(client, route, "query-secret-probe");
            response.StatusCode.ShouldBe(dependencyFaults ? HttpStatusCode.InternalServerError : HttpStatusCode.Forbidden);
            response.Headers.CacheControl!.NoStore.ShouldBeTrue();
            response.Headers.GetValues("Referrer-Policy").ShouldBe(["no-referrer"]);
            (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldNotContain("private-fault-material");
        }
        factory.Gateway.SubmissionCount.ShouldBe(0);
    }

    [Fact]
    public async Task GenuinePublicRequestCancellationPropagatesWithoutErrorDiagnosticsForEveryRoute()
    {
        foreach (ExternalRoute route in ExternalRoutes())
        {
            IMagicLinkConfirmationCapabilityStateLoader loader = Substitute.For<IMagicLinkConfirmationCapabilityStateLoader>();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<MagicLinkEndpointTokenState> WaitAsync(CancellationToken token)
            {
                started.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                catch (OperationCanceledException) { cancelled.TrySetResult(); throw; }
                throw new InvalidOperationException();
            }
            loader.LoadTokenStateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(call => new ValueTask<MagicLinkEndpointTokenState>(WaitAsync(call.Arg<CancellationToken>())));
            using MagicLinkHttpBoundaryFactory factory = CreateFactory(stateLoader: loader);
            using HttpClient client = factory.CreateClient();
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            using var request = new HttpRequestMessage(route.Method, route.Path + "?t=query-secret-probe");
            if (route.Method == HttpMethod.Post)
                request.Content = JsonContent.Create(route.Action == MagicLinkAllowedAction.Confirm
                    ? (object)new ConfirmTimeThroughMagicLink() : AdjustCommand());
            Task<HttpResponseMessage> pending = client.SendAsync(request, caller.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            caller.Cancel();
            await Should.ThrowAsync<OperationCanceledException>(() => pending);
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            factory.Logs.Records.Where(record => record.Category == "Hexalith.Timesheets.MagicLinkBoundary" && record.Level == LogLevel.Error).ShouldBeEmpty();
        }
    }

    private static HttpResponseMessage OpaqueDenialResponse(HttpStatusCode status = HttpStatusCode.Forbidden)
        => new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                title = MagicLinkInvalidLinkDenial.Default.Title,
                detail = MagicLinkInvalidLinkDenial.Default.Detail,
                status = (int)status
            }), System.Text.Encoding.UTF8, "application/problem+json")
        };

}
