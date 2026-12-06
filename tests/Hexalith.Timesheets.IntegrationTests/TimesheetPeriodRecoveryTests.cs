using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

using Hexalith.EventStore.Client.Events;
using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Events;
using Hexalith.EventStore.Contracts.Results;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.Timesheets.Contracts.Commands.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Events.MagicLinks;
using Hexalith.Timesheets.Contracts.Events.Rejections;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.ReadModels.TimeEntries;
using Hexalith.Timesheets.ReadModels.TimesheetPeriods;
using Hexalith.Timesheets.Server.ApprovalAuthority;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.TimesheetPeriods;
using Hexalith.Timesheets.Server.MagicLinks;

using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;

using ContractEventEnvelope = Hexalith.EventStore.Contracts.Events.EventEnvelope;
using EventEnvelope = Hexalith.EventStore.Server.Events.EventEnvelope;

using static Hexalith.Timesheets.IntegrationTests.TimesheetPeriodRecoveryFixture;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>Qualifies durable whole-period recovery against EventStore actor streams.</summary>
public sealed class TimesheetPeriodRecoveryTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task InvalidSubmissionReturnsFieldGuidanceAndNeverAdmits()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId valid = new("valid");
        TimeEntryId outsidePeriod = new("wrong-period");
        await fixture.SeedEntryAsync(valid);
        await fixture.SeedEntryAsync(outsidePeriod, invalid: true);

        var result = await fixture.Commands.SubmitAsync(Context(), Submission(valid, outsidePeriod), Token);

        result.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
        result.ValidTimeEntryIds.ShouldBe([valid]);
        result.BlockingGuidance.ShouldContain(item => item.TimeEntryId == outsidePeriod && item.Field == "serviceDate");
        fixture.Gateway.Submitted.ShouldBeNull();
        (await fixture.EventsAsync(valid.Value)).ShouldHaveSingleItem();
        (await fixture.EventsAsync(outsidePeriod.Value)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task SubmissionWithMissingMemberIdReturnsFieldGuidanceAndKeepsValidIds()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId valid = new("valid");
        await fixture.SeedEntryAsync(valid);

        var result = await fixture.Commands.SubmitAsync(Context(), Submission(valid, null!, valid), Token);

        result.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
        result.ValidTimeEntryIds.ShouldBe([valid]);
        result.PeriodResult!.Events.ShouldHaveSingleItem().ShouldBeOfType<TimesheetsRejection>()
            .FieldErrors.ShouldContain(item => item.Field == "timeEntryIds" && item.Code == "required");
        result.PeriodResult!.Events.ShouldHaveSingleItem().ShouldBeOfType<TimesheetsRejection>()
            .FieldErrors.ShouldContain(item => item.Field == "timeEntryIds" && item.Code == "distinct");
        fixture.Gateway.Submitted.ShouldBeNull();
        (await fixture.EventsAsync(valid.Value)).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task MandatorySubmissionIdentityHasSafeFieldGuidanceAfterAuthorization(bool missingId, bool missingContributor)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        var submit = Submission(new TimeEntryId("entry"));
        submit = submit with
        {
            TimesheetPeriodId = missingId ? null! : submit.TimesheetPeriodId,
            Contributor = missingContributor ? null! : submit.Contributor
        };
        var result = await fixture.Commands.SubmitAsync(Context(), submit, Token);
        var errors = result.PeriodResult!.Events.ShouldHaveSingleItem().ShouldBeOfType<TimesheetsRejection>().FieldErrors;
        errors.All(error => error.Code == "required").ShouldBeTrue();
        errors.Select(error => error.Field).ShouldBe((missingId, missingContributor) switch
        {
            (true, true) => ["timesheetPeriodId", "contributor"],
            (true, false) => ["timesheetPeriodId"],
            _ => new[] { "contributor" }
        });
        result.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
        fixture.Gateway.Client.ReceivedCalls().ShouldBeEmpty();

        fixture.Guard.AuthorizeAsync(Arg.Any<TimesheetsAuthorizationRequest>(), Arg.Any<CancellationToken>())
            .Returns(TimesheetsAuthorizationDecision.Denied(TimesheetsDenialCategory.NonMember, "private"));
        var denied = await fixture.Commands.SubmitAsync(Context(), submit, Token);
        denied.Authorization.DenialCategory.ShouldBe(TimesheetsDenialCategory.NonMember);
        denied.PeriodResult.ShouldBeNull();
        fixture.Gateway.Client.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task DurableReviewReturnsFieldGuidanceForMissingIdsAndSelectionsAfterAuthorization()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("missing-review-fields");
        var submit = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        var approval = new ApproveTimesheetPeriod(submit.TimesheetPeriodId, new("review-fields"));
        var rejection = new RejectTimesheetPeriod(submit.TimesheetPeriodId, approval.TimesheetPeriodApprovalDecisionId,
            [new(entry, new("entry reason"))], new("period reason"));
        fixture.Gateway.Client.ClearReceivedCalls();

        Check(await fixture.Commands.ApproveAsync(Context(Approver), approval with { TimesheetPeriodId = null! }, Token), "timesheetPeriodId");
        Check(await fixture.Commands.ApproveAsync(Context(Approver), approval with { TimesheetPeriodApprovalDecisionId = null! }, Token),
            "timesheetPeriodApprovalDecisionId");
        Check(await fixture.Commands.RejectAsync(Context(Approver), rejection with { TimesheetPeriodId = null! }, Token), "timesheetPeriodId");
        Check(await fixture.Commands.RejectAsync(Context(Approver), rejection with { TimesheetPeriodApprovalDecisionId = null! }, Token),
            "timesheetPeriodApprovalDecisionId");
        Check(await fixture.Commands.RejectAsync(Context(Approver), rejection with { RejectedEntries = null! }, Token), "rejectedEntries");
        fixture.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request => request.Contributor == Contributor),
            Arg.Any<CancellationToken>()).Returns(TimesheetsAuthorizationDecision.Denied("private contributor"));
        Check(await fixture.Commands.ApproveAsync(Context(Approver), approval with { TimesheetPeriodApprovalDecisionId = null! }, Token),
            "timesheetPeriodApprovalDecisionId");
        Check(await fixture.Commands.ApproveAsync(Context(Approver), new(new("missing-period"), null!), Token),
            "timesheetPeriodApprovalDecisionId");
        Check(await fixture.Commands.RejectAsync(Context(Approver), rejection with { RejectedEntries = null! }, Token), "rejectedEntries");
        Check(await fixture.Commands.RejectAsync(Context(Approver),
            rejection with { TimesheetPeriodId = new("missing-period"), RejectedEntries = null! }, Token), "rejectedEntries");
        fixture.Gateway.Client.ReceivedCalls().ShouldBeEmpty();
        (await fixture.EventsAsync(owner)).Length.ShouldBe(2);
        (await fixture.EventsAsync(entry.Value)).Length.ShouldBe(2);

        fixture.Guard.AuthorizeAsync(Arg.Any<TimesheetsAuthorizationRequest>(), Arg.Any<CancellationToken>())
            .Returns(TimesheetsAuthorizationDecision.Denied(TimesheetsDenialCategory.NonMember, "private"));
        fixture.Gateway.Client.ClearReceivedCalls();
        var denied = await fixture.Commands.ApproveAsync(Context(Approver), approval with { TimesheetPeriodId = null! }, Token);
        denied.PeriodResult.ShouldBeNull();
        denied.BlockingGuidance.ShouldBeEmpty();
        fixture.Gateway.Client.ReceivedCalls().ShouldBeEmpty();

        static void Check(TimesheetPeriodApprovalCommandResult result, string field)
        {
            result.EntryResults.ShouldBeEmpty();
            result.AuthorityResolution.ShouldBeNull();
            var error = result.PeriodResult!.Events.ShouldHaveSingleItem().ShouldBeOfType<TimesheetsRejection>().FieldErrors.ShouldHaveSingleItem();
            error.Field.ShouldBe(field);
            error.Code.ShouldBe("required");
            var guidance = result.BlockingGuidance.ShouldHaveSingleItem();
            (guidance.Field, guidance.Code, guidance.Guidance).ShouldBe((error.Field, error.Code, error.Message));
        }
    }

    [Fact]
    public async Task TenantAndActorDenialsPrecedeReadsAndPeriodDoesNotAcquireProjectContext()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("period-context");
        var submit = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        fixture.Gateway.Client.ClearReceivedCalls();

        (await fixture.Commands.SubmitAsync(Context() with { Tenant = null }, submit, Token))
            .Authorization.DenialCategory.ShouldBe(TimesheetsDenialCategory.MissingTenant);
        (await fixture.Commands.SubmitAsync(Context() with { Actor = null }, submit, Token))
            .Authorization.DenialCategory.ShouldBe(TimesheetsDenialCategory.UnknownUser);
        fixture.Gateway.Client.ReceivedCalls().ShouldBeEmpty();

        fixture.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request => request.Context.IsProjectWorkflow),
            Arg.Any<CancellationToken>()).Returns(TimesheetsAuthorizationDecision.Denied("wrong provenance"));
        var projectContext = TimesheetsRequestContext.ForProjectWorkflow(Tenant, Contributor, "unrelated-workflow");
        (await fixture.Commands.SubmitAsync(projectContext, submit, Token)).IsCompleted.ShouldBeTrue();
        await fixture.Guard.DidNotReceive().AuthorizeAsync(
            Arg.Is<TimesheetsAuthorizationRequest>(request => request.Context.IsProjectWorkflow), Arg.Any<CancellationToken>());
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        (await fixture.EventsAsync(owner)).Length.ShouldBe(2);
        (await fixture.EventsAsync(entry.Value)).Length.ShouldBe(2);
    }

    [Fact]
    public async Task FirstReadAndRacingForeignAdmissionDoNotDiscloseItsContributorOrConflict()
    {
        using var loser = new TimesheetPeriodRecoveryFixture();
        using var winner = new TimesheetPeriodRecoveryFixture(loser.Storage);
        TimeEntryId first = new("race-contributor-a");
        TimeEntryId second = new("race-contributor-b");
        PartyReference other = new("other-contributor");
        await loser.SeedEntryAsync(first);
        await winner.SeedEntryAsync(second, contributor: other);
        loser.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request => request.Contributor == other),
            Arg.Any<CancellationToken>()).Returns(TimesheetsAuthorizationDecision.Denied(TimesheetsDenialCategory.NonMember, "private"));

        var requested = Submission(first);
        var approval = new ApproveTimesheetPeriod(requested.TimesheetPeriodId, new("foreign-review"));
        var absent = await loser.Commands.ApproveAsync(Context(Approver), approval, Token);
        var absentRead = await loser.Reader.ReadAsync(Context(), requested.TimesheetPeriodId, Token);
        loser.Gateway.BeforeSubmitAsync = async _ =>
        {
            loser.Gateway.BeforeSubmitAsync = null;
            (await winner.Commands.SubmitAsync(Context(other), Submission(second) with { Contributor = other }, Token))
                .IsCompleted.ShouldBeTrue();
        };

        var racing = await loser.Commands.SubmitAsync(Context(), requested, Token);
        racing.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
        racing.PeriodResult.ShouldBeNull();
        racing.EntryResults.ShouldBeEmpty();
        (await loser.Commands.SubmitAsync(Context(), requested, Token)).ShouldBe(racing);
        (await loser.Commands.ApproveAsync(Context(Approver), approval, Token)).ShouldBe(absent);
        (await loser.Reader.ReadAsync(Context(), requested.TimesheetPeriodId, Token)).ShouldBe(absentRead);
        (await loser.EventsAsync(first.Value)).ShouldHaveSingleItem();
        (await loser.EventsAsync(second.Value)).Length.ShouldBe(2);
        (await loser.EventsAsync(loser.Gateway.Submitted!.AggregateId)).Length.ShouldBe(2);
    }

    [Fact]
    public async Task GroupedReadbackContributorDenialWithholdsAttributionAndStopsEntryDispatch()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("grouped-readback-entry");
        var submit = Submission(entry);
        var approve = new ApproveTimesheetPeriod(submit.TimesheetPeriodId, new("grouped-readback-review"));
        var opaque = await fixture.Commands.ApproveAsync(Context(Approver), approve, Token);
        await fixture.SeedEntryAsync(entry);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        bool revoked = false;
        fixture.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request => request.Contributor == Contributor),
            Arg.Any<CancellationToken>()).Returns(_ => revoked
                ? TimesheetsAuthorizationDecision.Denied(TimesheetsDenialCategory.NonMember, "private")
                : TimesheetsAuthorizationDecision.Allowed());
        fixture.Gateway.Readback = page =>
        {
            revoked |= page.AggregateId == owner && page.Events.Count == 4;
            return page;
        };

        var denied = await fixture.Commands.ApproveAsync(Context(Approver), approve, Token);
        denied.ShouldBe(opaque);
        denied.AuthorityResolution.ShouldBeNull();
        denied.EntryResults.ShouldBeEmpty();
        (await fixture.EventsAsync(owner)).Length.ShouldBe(4);
        (await fixture.EventsAsync(entry.Value)).Length.ShouldBe(2);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("incomplete")]
    [InlineData("foreign")]
    [InlineData("ambiguous")]
    [InlineData("tenant-excluded")]
    [InlineData("project-excluded")]
    [InlineData("scope-mismatch")]
    [InlineData("work-project-unresolved")]
    [InlineData("tenant-allowed")]
    [InlineData("project-allowed")]
    [InlineData("work-tenant")]
    public async Task SubmissionRequiresTheCatalogScopeAndMatchingPolicy(string scenario)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("scoped-activity");
        ActivityTypeId activity = new("delivery");
        ProjectReference project = new("project");
        bool work = scenario.StartsWith("work-", StringComparison.Ordinal);
        var selectedScope = scenario is "project-allowed" or "project-excluded" or "scope-mismatch" or "work-project-unresolved"
            ? ActivityTypeScope.Project : ActivityTypeScope.Tenant;
        await fixture.SeedEntryAsync(entry,
            target: work ? TimeEntryTargetReference.ForWork(new("work")) : TimeEntryTargetReference.ForProject(project),
            scope: scenario == "scope-mismatch" ? ActivityTypeScope.Tenant : selectedScope);
        var restriction = new ProjectActivityTypeCatalogRestrictionSnapshot("catalog", project, true,
            scenario is "tenant-excluded" or "project-allowed" ? [] : [activity],
            scenario is "project-excluded" or "tenant-allowed" ? [] : [activity]);
        fixture.Catalog = new([new(activity, selectedScope, selectedScope == ActivityTypeScope.Project ? project : null,
            "Delivery", true, BillableState.Billable)], ProjectionFreshnessMetadata.Fresh)
        {
            ProjectPolicy = scenario is "missing" or "work-tenant" ? null
                : new(scenario == "foreign" ? new("other-tenant") : Tenant, scenario != "incomplete",
                    scenario == "ambiguous" ? [restriction, restriction with { SourceAggregateId = "other" }] : [restriction])
        };

        var result = await fixture.Commands.SubmitAsync(Context(), Submission(entry), Token);
        if (scenario is "tenant-allowed" or "project-allowed" or "work-tenant")
        {
            result.IsCompleted.ShouldBeTrue();
            (await fixture.EventsAsync(entry.Value)).Length.ShouldBe(2);
            (await fixture.EventsAsync(fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner))
                .Length.ShouldBe(2);
            return;
        }

        result.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
        result.ValidTimeEntryIds.ShouldBeEmpty();
        result.BlockingGuidance.ShouldHaveSingleItem().Code.ShouldBe(scenario switch
        {
            "missing" or "incomplete" or "foreign" => "policy-unavailable",
            "ambiguous" => "policy-ambiguous",
            "tenant-excluded" or "project-excluded" => "project-restricted",
            _ => scenario
        });
        fixture.Gateway.Submitted.ShouldBeNull();
        (await fixture.EventsAsync(entry.Value)).ShouldHaveSingleItem();
        string blockedOwner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        (await fixture.EventsAsync(blockedOwner)).ShouldBeEmpty();
    }

    [Fact]
    public async Task DefaultPeriodPolicyDoesNotDispatchOrAdmit()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture(useDefaultPeriodPolicy: true);
        TimeEntryId entry = new("policy-default");
        await fixture.SeedEntryAsync(entry);

        var result = await fixture.Commands.SubmitAsync(Context(), Submission(entry), Token);
        result.Authorization.IsAuthorized.ShouldBeFalse();
        result.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
        fixture.Gateway.Submitted.ShouldBeNull();
        (await fixture.EventsAsync(entry.Value)).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("intent")]
    [InlineData("member")]
    [InlineData("empty-roster")]
    [InlineData("case-insensitive-format")]
    [InlineData("weekly-length")]
    [InlineData("weekly-key")]
    [InlineData("monthly-length")]
    [InlineData("monthly-key")]
    [InlineData("blank-message")]
    [InlineData("duplicate-message")]
    public async Task JournalRejectsMalformedAdmissionsWithoutConfusingThemWithOutage(string variant)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("journal-shape");
        var submit = Submission(entry);
        if (variant.StartsWith("weekly", StringComparison.Ordinal))
        {
            submit = submit with { Period = submit.Period with { PeriodKind = TimesheetPeriodKind.Weekly } };
        }
        await fixture.SeedEntryAsync(entry);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        var history = await fixture.EventsAsync(owner);
        fixture.Gateway.Readback = page =>
        {
            if (page.AggregateId != owner)
            {
                return page;
            }

            var events = page.Events.ToArray();
            if (variant == "case-insensitive-format")
            {
                events[0] = events[0] with { SerializationFormat = "JSON" };
            }
            else if (variant is "blank-message" or "duplicate-message")
            {
                events[0] = events[0] with { MessageId = variant == "blank-message" ? " " : events[1].MessageId };
            }
            else
            {
                var payload = JsonNode.Parse(events[0].Payload)!.AsObject();
                if (variant == "intent")
                {
                    payload["Intent"] = null;
                }
                else if (variant == "member")
                {
                    payload["Entries"] = new JsonArray((JsonNode?)null);
                }
                else if (variant == "empty-roster")
                {
                    payload["Entries"] = new JsonArray();
                    payload["Intent"]!["Submission"]!["TimeEntryIds"] = new JsonArray();
                    payload["PeriodDecision"]!["Submitted"]!["IncludedTimeEntryIds"] = new JsonArray();
                }
                else
                {
                    var grouped = JsonNode.Parse(events[1].Payload)!.AsObject();
                    string property = variant.EndsWith("length", StringComparison.Ordinal) ? "LocalEndDate" : "PeriodKey";
                    string value = variant switch
                    {
                        "weekly-length" => "2026-06-22",
                        "monthly-length" => "2026-06-29",
                        _ => "invalid-period-key"
                    };
                    payload["Boundary"]![property] = value;
                    payload["PeriodDecision"]!["Submitted"]![property] = value;
                    grouped["Submitted"]![property] = value;
                    events[1] = events[1] with { Payload = JsonSerializer.SerializeToUtf8Bytes(grouped) };
                }

                events[0] = events[0] with { Payload = JsonSerializer.SerializeToUtf8Bytes(payload) };
            }

            return page with { Events = events };
        };

        var retried = await fixture.Commands.SubmitAsync(Context(), submit, Token);
        var summary = await fixture.Reader.ReadAsync(Context(), submit.TimesheetPeriodId, Token);
        if (variant == "case-insensitive-format")
        {
            retried.IsCompleted.ShouldBeTrue();
            summary.Summary!.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Completed);
        }
        else
        {
            retried.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
            retried.PeriodResult.ShouldBeNull();
            summary.Outcome.ShouldBe(TimesheetPeriodSummaryQueryOutcome.NotFoundOrDenied);
            summary.Summary.ShouldBeNull();
        }

        (await fixture.EventsAsync(owner)).Select(item => item.MessageId).ShouldBe(history.Select(item => item.MessageId));
        (await fixture.EventsAsync(entry.Value)).Length.ShouldBe(2);
    }

    [Theory]
    [InlineData(500, StreamReplayReasonCodes.MissingEvent, false)]
    [InlineData(500, StreamReplayReasonCodes.CorruptEvent, false)]
    [InlineData(200, null, false)]
    [InlineData(503, StreamReplayReasonCodes.ServiceUnavailable, true)]
    public async Task GatewayReplayUsesReasonCodesAndStatusToKeepKnownCorruptionOpaque(int statusCode, string? reasonCode, bool outage)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("gateway-replay");
        var submit = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Gateway.Readback = page => page.AggregateId == owner
            ? throw new EventStoreGatewayException(statusCode, "Same injected failure text", reasonCode: reasonCode) : page;

        var command = await fixture.Commands.SubmitAsync(Context(), submit, Token);
        command.RecoveryStatus.ShouldBe(outage ? TimesheetPeriodOperationStatus.Unavailable : TimesheetPeriodOperationStatus.NotAdmitted);
        command.PeriodResult.ShouldBeNull();
        var query = await fixture.Reader.ReadAsync(Context(), submit.TimesheetPeriodId, Token);
        query.Outcome.ShouldBe(outage ? TimesheetPeriodSummaryQueryOutcome.Unavailable : TimesheetPeriodSummaryQueryOutcome.NotFoundOrDenied);
        query.Summary.ShouldBeNull();
        (await fixture.EventsAsync(owner)).Length.ShouldBe(2);
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("{\"reason\":\"private\"}", false)]
    [InlineData("[]", false)]
    public async Task OperationCompletionCannotIgnoreAnIncompatibleEntryRejectionMarker(string payload, bool accepted)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("rejection-marker-entry");
        var submit = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        await fixture.SeedAsync(entry.Value,
            [new TimesheetPeriodFixtureSerializedEvent(typeof(MagicLinkCommitRejected).FullName!, System.Text.Encoding.UTF8.GetBytes(payload))]);

        var retry = await fixture.Commands.SubmitAsync(Context(), submit, Token);
        var expected = accepted ? TimesheetPeriodOperationStatus.Completed : TimesheetPeriodOperationStatus.Unavailable;
        retry.RecoveryStatus.ShouldBe(expected);
        var summary = (await fixture.Reader.ReadAsync(Context(), submit.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        summary.SubmissionStatus.ShouldBe(expected);
        summary.EntrySummaries.Count.ShouldBe(accepted ? 1 : 0);
        (await fixture.EventsAsync(entry.Value)).Length.ShouldBe(3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StableDenialAndMissingMemberGetTheSameGenericReviewFreshnessGuidance(bool missing)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId hidden = new("private-roster-member");
        TimeEntryId sibling = new("visible-roster-member");
        var submit = Submission(hidden, sibling);
        await fixture.SeedEntryAsync(hidden, target: TimeEntryTargetReference.ForProject(new("protected-target")));
        await fixture.SeedEntryAsync(sibling);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        if (missing)
        {
            fixture.Storage.TryRemove((Tenant.TenantId, hidden.Value), out _).ShouldBeTrue();
        }
        else
        {
            fixture.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request => request.Project != null
                    && request.Project.ProjectId == "protected-target"), Arg.Any<CancellationToken>())
                .Returns(TimesheetsAuthorizationDecision.Denied("private scope"));
        }

        var approve = new ApproveTimesheetPeriod(submit.TimesheetPeriodId, new("proof-missing"));
        var result = await fixture.Commands.ApproveAsync(Context(Approver), approve, Token);
        result.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        result.BlockingGuidance.ShouldHaveSingleItem()
            .ShouldBe(new(new("period-evidence"), "projectionFreshness", "not-fresh", "Refresh the period evidence before reviewing."));
        result.PeriodResult!.Events.ShouldHaveSingleItem().ShouldBeOfType<TimesheetsRejection>()
            .FieldErrors.ShouldHaveSingleItem().Field.ShouldBe("projectionFreshness");
        result.EntryResults.ShouldBeEmpty();
        (await fixture.EventsAsync(owner)).Length.ShouldBe(2);
        (await fixture.EventsAsync(sibling.Value)).Length.ShouldBe(2);
        (await fixture.EventsAsync(hidden.Value)).Length.ShouldBe(missing ? 0 : 2);
    }

    [Fact]
    public async Task AnEmptyPersistedRejectionSelectionIsNotAnAdmission()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("empty-selected-review");
        var submit = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        var reject = new RejectTimesheetPeriod(submit.TimesheetPeriodId, new("empty-review"),
            [new(entry, new("original entry reason"))], new("original group reason"));
        fixture.Gateway.InterruptBeforeDispatch = request => request.CommandType == typeof(CommitTimesheetPeriodEffect).FullName;
        (await fixture.Commands.RejectAsync(Context(Approver), reject, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        fixture.Gateway.Readback = page =>
        {
            if (page.AggregateId != owner)
            {
                return page;
            }

            var events = page.Events.ToArray();
            var payload = JsonNode.Parse(events[2].Payload)!.AsObject();
            payload["Intent"]!["Rejection"]!["RejectedEntries"] = new JsonArray();
            var grouped = payload["PeriodDecision"]!["Rejected"]!;
            grouped["RejectedEntries"] = new JsonArray();
            grouped["AffectedTimeEntryIds"] = new JsonArray();
            payload["Entries"]![0]!["Reject"] = null;
            events[2] = events[2] with { Payload = JsonSerializer.SerializeToUtf8Bytes(payload) };
            return page with { Events = events };
        };

        var retried = await fixture.Commands.RejectAsync(Context(Approver), reject, Token);
        retried.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
        retried.AuthorityResolution.ShouldBeNull();
        (await fixture.Reader.ReadAsync(Context(Approver), submit.TimesheetPeriodId, Token)).Summary.ShouldBeNull();
        (await fixture.EventsAsync(owner)).Length.ShouldBe(3);
        (await fixture.EventsAsync(entry.Value)).Length.ShouldBe(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EntryConflictRequiresTheCurrentProjectOrWorkGrant(bool work)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId hidden = new("opaque-entry");
        TimeEntryId visible = new("visible-entry");
        var command = Submission(visible, hidden);
        await fixture.SeedEntryAsync(hidden, target: work ? TimeEntryTargetReference.ForWork(new("private"))
            : TimeEntryTargetReference.ForProject(new("private")));
        await fixture.SeedEntryAsync(visible);
        fixture.Gateway.InterruptBeforeDispatch = request => request.AggregateId == hidden.Value;
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        await fixture.ConfirmExternallyAsync(hidden);
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);

        fixture.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request =>
                request.Work != null && request.Work.WorkId == "private"
                || request.Project != null && request.Project.ProjectId == "private"),
            Arg.Any<CancellationToken>()).Returns(TimesheetsAuthorizationDecision.Denied("protected"));
        var concealed = await fixture.Commands.SubmitAsync(Context(), command, Token);
        concealed.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        concealed.PeriodResult.ShouldBeNull();
        var summary = (await fixture.Reader.ReadAsync(Context(), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        summary.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        summary.EntrySummaries.Select(item => item.TimeEntryId).ShouldBe([visible]);
        (await fixture.EventsAsync(hidden.Value)).Length.ShouldBe(2);
        Decode<StoredTimeEntryConfirmed>((await fixture.EventsAsync(hidden.Value))[^1]).Event.TimeEntryId.ShouldBe(hidden);
    }

    [Fact]
    public async Task GroupedNoOpRefreshesEntryProofBeforeReportingPending()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("no-op-race");
        var submit = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        fixture.Gateway.InterruptBeforeDispatch = request => request.CommandType == typeof(CommitTimesheetPeriodEffect).FullName;
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        string owner = fixture.Gateway.Submitted!.AggregateId;
        fixture.Gateway.InterruptBeforeDispatch = _ => false;
        fixture.Gateway.BeforeSubmitAsync = async _ =>
        {
            fixture.Gateway.BeforeSubmitAsync = null;
            await fixture.ConfirmExternallyAsync(entry);
        };

        var conflicted = await fixture.Commands.SubmitAsync(Context(), submit, Token);
        conflicted.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        conflicted.PeriodResult.ShouldBeNull();
        (await fixture.EventsAsync(owner)).ShouldHaveSingleItem();
        Decode<StoredTimeEntryConfirmed>((await fixture.EventsAsync(entry.Value))[^1]).Event.TimeEntryId.ShouldBe(entry);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task InterruptedReviewRetainsSiblingProofAndOriginalAttributionAcrossFaultAndRevocation(int readThatFails)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId first = new("fault-a");
        TimeEntryId second = new("fault-b");
        var submit = Submission(first, second);
        await fixture.SeedEntryAsync(first);
        await fixture.SeedEntryAsync(second);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        var approve = new ApproveTimesheetPeriod(submit.TimesheetPeriodId, new("recover-authority"));
        fixture.Gateway.InterruptBeforeDispatch = request => request.AggregateId == second.Value;
        (await fixture.Commands.ApproveAsync(Context(Approver), approve, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        var approvedSibling = (await fixture.EventsAsync(first.Value))[^1];

        using var restarted = new TimesheetPeriodRecoveryFixture(fixture.Storage, Start.AddDays(1), authorityVersion: "v2",
            pollingTimeout: TimeSpan.FromMilliseconds(350));
        int reads = 0;
        restarted.Gateway.Readback = page => page.AggregateId == second.Value && ++reads >= readThatFails
            ? throw new EventStoreGatewayException(503, "readback fault while rechecking owner evidence") : page;
        var partial = await restarted.Commands.ApproveAsync(Context(Approver), approve, Token);
        partial.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        partial.AuthorityResolution!.SourceAttribution!.PolicyVersion.ShouldBe("v1");
        partial.EntryResults.ShouldHaveSingleItem().TimeEntryId.ShouldBe(first);
        partial.PeriodResult.ShouldBeNull();
        // The second observation is post-dispatch. A persisted but unreadable entry
        // must be withheld just like a write that never reached the owner.
        var secondHistory = await restarted.EventsAsync(second.Value);
        secondHistory.Length.ShouldBe(readThatFails == 1 ? 2 : 3);

        restarted.Gateway.Readback = page => page;
        restarted.Authority.ResolveAsync(Arg.Any<ApprovalAuthorityResolutionRequest>(), Arg.Any<CancellationToken>())
            .Returns(ApprovalAuthorityResolutionResult.Denied(TimesheetsDenialCategory.InsufficientRole,
                "private upstream reason", new(ApprovalAuthorityAction.PeriodApproval, ApprovalAuthoritySource.TenantAdministrator,
                    ApprovalAuthorityDecisionState.Denied, "review", "v2", ProjectionFreshnessMetadata.Fresh)));
        var denied = await restarted.Commands.ApproveAsync(Context(Approver), approve, Token);
        denied.AuthorityResolution!.IsAllowed.ShouldBeFalse();
        denied.AuthorityResolution.Reason.ShouldNotContain("private upstream reason");
        denied.EntryResults.ShouldBeEmpty();
        (await restarted.EventsAsync(second.Value)).Length.ShouldBe(secondHistory.Length);

        using var restored = new TimesheetPeriodRecoveryFixture(fixture.Storage, Start.AddDays(2), authorityVersion: "v3");
        (await restored.Commands.ApproveAsync(Context(Approver), approve, Token)).IsCompleted.ShouldBeTrue();
        SameEvent((await restored.EventsAsync(first.Value))[^1], approvedSibling);
        (await restored.EventsAsync(owner)).Length.ShouldBe(4);
        var restoredHistory = await restored.EventsAsync(second.Value);
        restoredHistory.Length.ShouldBe(3);
        if (secondHistory.Length == 3)
        {
            SameEvent(restoredHistory[^1], secondHistory[^1]);
        }

        var secondEffect = Decode<StoredTimeEntryApproved>(restoredHistory[^1]).Event;
        secondEffect.AuthoritySource.PolicyVersion.ShouldBe("v1");
        secondEffect.DecidedAtUtc.ShouldBe(Start);
    }

    [Fact]
    public async Task SummaryUsesOneCutPerEntryAndDoesNotMaskAuthorizedReviewConflict()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId unavailable = new("cut-a");
        TimeEntryId conflicting = new("cut-b");
        TimeEntryId visible = new("cut-c");
        TimeEntryId[] roster = [unavailable, conflicting, visible];
        var submit = Submission(roster);
        foreach (var id in roster)
        {
            await fixture.SeedEntryAsync(id);
        }

        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        var reject = new RejectTimesheetPeriod(submit.TimesheetPeriodId, new("cut-review"),
            [new(unavailable, new("private entry reason"))], new("private group reason"));
        (await fixture.Commands.RejectAsync(Context(Approver), reject, Token)).IsCompleted.ShouldBeTrue();
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        await fixture.ConfirmExternallyAsync(conflicting, EntryStepCorrelation(submit.TimesheetPeriodId,
            reject.TimesheetPeriodApprovalDecisionId, conflicting));
        Dictionary<string, int> reads = new(StringComparer.Ordinal);
        fixture.Gateway.Readback = page =>
        {
            reads[page.AggregateId!] = reads.GetValueOrDefault(page.AggregateId!) + 1;
            return page.AggregateId == unavailable.Value && reads[unavailable.Value] == 1
                ? throw new EventStoreGatewayException(503, "failed first observation") : page;
        };

        var summary = (await fixture.Reader.ReadAsync(Context(Approver), submit.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        summary.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        summary.ReviewStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        summary.PeriodDecision.ShouldBeNull();
        summary.ProjectedPeriodDecision.ShouldBeNull();
        summary.EntrySummaries.Select(item => item.TimeEntryId).ShouldBe([visible]);
        summary.ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Fresh);
        foreach (var id in roster)
        {
            reads[id.Value].ShouldBe(1);
        }

        reads.Clear();
        var commandRetry = await fixture.Commands.RejectAsync(Context(Approver), reject, Token);
        commandRetry.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        commandRetry.PeriodResult.ShouldBeNull();
        commandRetry.EntryResults.ShouldBeEmpty();
        foreach (var id in roster)
        {
            reads[id.Value].ShouldBe(1);
        }

        var retried = (await fixture.Reader.ReadAsync(Context(Approver), submit.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        retried.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Completed);
        retried.ReviewStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        retried.EntrySummaries.Select(item => item.TimeEntryId).ShouldBe([unavailable, visible]);
        (await fixture.EventsAsync(owner)).Length.ShouldBe(4);
    }

    [Fact]
    public async Task CompletedRejectionIsWithheldWhenTheCorrectedTargetIsNoLongerDisclosable()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId hidden = new("corrected-hidden");
        TimeEntryId visible = new("corrected-visible");
        var submit = Submission(hidden, visible);
        await fixture.SeedEntryAsync(hidden);
        await fixture.SeedEntryAsync(visible);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        var reject = new RejectTimesheetPeriod(submit.TimesheetPeriodId, new("target-review"),
            [new(hidden, new("private entry reason"))], new("private group reason"));
        (await fixture.Commands.RejectAsync(Context(Approver), reject, Token)).IsCompleted.ShouldBeTrue();
        await fixture.CorrectAndResubmitAsync(hidden, TimeEntryTargetReference.ForWork(new("new-target")));
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        var complete = (await fixture.Reader.ReadAsync(Context(Approver), submit.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        complete.ReviewStatus.ShouldBe(TimesheetPeriodOperationStatus.Completed);
        complete.PeriodDecision!.PeriodRejectionReason.ShouldBe(reject.Reason);

        // The extra event does not change approval state, but it duplicates the affected review step.
        await fixture.ConfirmExternallyAsync(hidden, EntryStepCorrelation(submit.TimesheetPeriodId,
            reject.TimesheetPeriodApprovalDecisionId, hidden));
        (await fixture.Commands.RejectAsync(Context(Approver), reject, Token)).RecoveryStatus
            .ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        (await fixture.Reader.ReadAsync(Context(Approver), submit.TimesheetPeriodId, Token)).Summary!.ReviewStatus
            .ShouldBe(TimesheetPeriodOperationStatus.Conflict);

        fixture.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request => request.Work != null
                && request.Work.WorkId == "new-target"), Arg.Any<CancellationToken>())
            .Returns(TimesheetsAuthorizationDecision.Denied("private new work"));
        var withheldCommand = await fixture.Commands.RejectAsync(Context(Approver), reject, Token);
        withheldCommand.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        withheldCommand.PeriodResult.ShouldBeNull();
        withheldCommand.EntryResults.ShouldBeEmpty();
        var withheld = (await fixture.Reader.ReadAsync(Context(Approver), submit.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        withheld.ReviewStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        withheld.PeriodState.ShouldNotBe(TimesheetPeriodApprovalState.Rejected);
        withheld.ProjectedPeriodState.ShouldNotBe(TimesheetPeriodApprovalState.Rejected);
        withheld.PeriodDecision.ShouldBeNull();
        withheld.ProjectedPeriodDecision.ShouldBeNull();
        withheld.AffectedEntryIds.ShouldBeEmpty();
        withheld.EntrySummaries.Select(item => item.TimeEntryId).ShouldBe([visible]);
        (await fixture.EventsAsync(hidden.Value)).Length.ShouldBe(6);
        (await fixture.EventsAsync(visible.Value)).Length.ShouldBe(2);
        (await fixture.EventsAsync(owner)).Length.ShouldBe(4);
    }

    [Theory]
    [InlineData("null-freshness")]
    [InlineData("null-entry")]
    [InlineData("null-roster")]
    [InlineData("blocking")]
    [InlineData("contradictory-state")]
    [InlineData("denied-unaffected")]
    public async Task ReviewCannotAdmitAgainstMalformedBlockedOrDeniedRosterEvidence(string scenario)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId selected = new("review-selected");
        TimeEntryId unaffected = new("review-unaffected");
        var submit = Submission(selected, unaffected);
        await fixture.SeedEntryAsync(selected);
        await fixture.SeedEntryAsync(unaffected, target: TimeEntryTargetReference.ForProject(new("unaffected")));
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        var projected = await fixture.BuildProjectionAsync(owner, submit);
        fixture.Summary = scenario switch
        {
            "null-freshness" => projected with { ProjectionFreshness = null! },
            "null-entry" => projected with { EntrySummaries = [projected.EntrySummaries[0], null!] },
            "null-roster" => projected with { IncludedTimeEntryIds = null! },
            "blocking" => projected with { BlockingGuidance = [new(unaffected, "projectionFreshness", "unavailable", "Unavailable.")] },
            "contradictory-state" => projected with { PeriodState = TimesheetPeriodApprovalState.Approved },
            _ => projected
        };
        if (scenario == "denied-unaffected")
        {
            int calls = 0;
            fixture.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request =>
                    request.Project != null && request.Project.ProjectId == "unaffected"), Arg.Any<CancellationToken>())
                .Returns(_ => ++calls == 1 ? TimesheetsAuthorizationDecision.Allowed()
                    : TimesheetsAuthorizationDecision.Denied(TimesheetsDenialCategory.InsufficientRole, "private role"));
        }

        var reject = new RejectTimesheetPeriod(submit.TimesheetPeriodId, new("no-review"),
            [new(selected, new("entry reason"))], new("group reason"));
        var result = await fixture.Commands.RejectAsync(Context(Approver), reject, Token);
        result.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
        if (scenario == "denied-unaffected")
        {
            result.Authorization.DenialCategory.ShouldBe(TimesheetsDenialCategory.InsufficientRole);
            result.Authorization.Reason.ShouldNotContain("private role");
        }
        else
        {
            result.BlockingGuidance.ShouldContain(item => item.Field == "projectionFreshness");
        }

        result.EntryResults.ShouldBeEmpty();
        (await fixture.EventsAsync(owner)).Length.ShouldBe(2);
        (await fixture.EventsAsync(selected.Value)).Length.ShouldBe(2);
        (await fixture.EventsAsync(unaffected.Value)).Length.ShouldBe(2);
    }

    [Fact]
    public async Task ProjectionOnlyUnadmittedAndMismatchedSummariesNeverSubstituteForOwnerProof()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("projection-boundary");
        var submit = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        var raw = await fixture.BuildProjectionAsync(owner, submit);
        var projection = Substitute.For<ITimesheetPeriodSummaryProjectionReader>();
        projection.ReadAsync(Arg.Any<TimesheetsRequestContext>(), submit.TimesheetPeriodId, Arg.Any<CancellationToken>())
            .Returns(raw with { PeriodState = TimesheetPeriodApprovalState.Approved });
        var projectionOnly = new TimesheetPeriodSummaryQueryService(fixture.Guard, projection);
        var withheld = (await projectionOnly.ReadAsync(Context(), submit.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        withheld.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        withheld.ReviewStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        withheld.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Unknown);
        withheld.EntrySummaries.ShouldBeEmpty();

        using var empty = new TimesheetPeriodRecoveryFixture();
        empty.Summary = raw;
        (await empty.Reader.ReadAsync(Context(), submit.TimesheetPeriodId, Token)).Summary.ShouldBeNull();
        fixture.Summary = raw with { Contributor = new("mismatched-projection-contributor") };
        var authoritative = (await fixture.Reader.ReadAsync(Context(), submit.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        authoritative.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Completed);
        authoritative.Contributor.ShouldBe(Contributor);
        authoritative.ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Unavailable);
        authoritative.ProjectedPeriodState.ShouldBe(TimesheetPeriodApprovalState.Unknown);
    }

    [Fact]
    public async Task SubmissionDoesNotDistinguishAnInaccessibleOwnerFromAMissingOwner()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("protected");
        fixture.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request => request.Project != null),
            Arg.Any<CancellationToken>()).Returns(TimesheetsAuthorizationDecision.Denied("private project"));

        var missing = await fixture.Commands.SubmitAsync(Context(), Submission(entry), Token);
        await fixture.SeedEntryAsync(entry);
        var inaccessible = await fixture.Commands.SubmitAsync(Context(), Submission(entry), Token);

        inaccessible.RecoveryStatus.ShouldBe(missing.RecoveryStatus);
        inaccessible.ValidTimeEntryIds.ShouldBeEmpty();
        inaccessible.BlockingGuidance.ShouldBe(missing.BlockingGuidance);
        inaccessible.PeriodResult!.Events.ShouldHaveSingleItem().ShouldBeOfType<TimesheetsRejection>()
            .FieldErrors.ShouldBe(missing.PeriodResult!.Events.ShouldHaveSingleItem().ShouldBeOfType<TimesheetsRejection>().FieldErrors);
        fixture.Gateway.Submitted.ShouldBeNull();
        (await fixture.EventsAsync(entry.Value)).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(TimesheetPeriodKind.Weekly)]
    [InlineData(TimesheetPeriodKind.Monthly)]
    public async Task SubmissionResumesAfterAdmissionAndBetweenOwnersWithoutTransportStatus(TimesheetPeriodKind periodKind)
    {
        TimeEntryId first = new("draft-a");
        TimeEntryId second = new("draft-b");
        TimeEntryId preSubmitted = new("pre-submitted");
        var submit = Submission(second, preSubmitted, first) with
        {
            Period = new(periodKind, new DateOnly(2026, 6, 20))
        };
        string periodOwner;
        EventEnvelope admission;
        EventEnvelope[] alreadySubmitted;
        using var initial = new TimesheetPeriodRecoveryFixture();
        await initial.SeedEntryAsync(first);
        await initial.SeedEntryAsync(second);
        await initial.SeedEntryAsync(preSubmitted, preSubmitted: true);
        alreadySubmitted = await initial.EventsAsync(preSubmitted.Value);
        initial.Gateway.InterruptBeforeDispatch = request => request.CommandType == typeof(CommitTimesheetPeriodEffect).FullName;

        var interrupted = await initial.Commands.SubmitAsync(Context(), submit, Token);
        interrupted.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        interrupted.PeriodResult.ShouldBeNull();
        interrupted.EntryResults.ShouldBeEmpty();
        periodOwner = initial.Gateway.Submitted!.AggregateId;
        admission = (await initial.EventsAsync(periodOwner)).ShouldHaveSingleItem();
        admission.EventTypeName.ShouldEndWith(".TimesheetPeriodOperationAdmitted");
        using (var document = JsonDocument.Parse(admission.Payload))
        {
            var intent = document.RootElement.GetProperty("Intent").Deserialize<AdmitTimesheetPeriodOperation>(JsonSerializerOptions.Web)!;
            intent.Actor.ShouldBe(Contributor);
            intent.Contributor.ShouldBe(Contributor);
            intent.Tenant.ShouldBe(Tenant);
            intent.Submission!.TimeEntryIds.ShouldBe([first, second, preSubmitted]);
            var expected = document.RootElement.GetProperty("PeriodDecision").Deserialize<StoredTimesheetPeriodDecision>(JsonSerializerOptions.Web)!;
            expected.Submitted!.SubmittedAtUtc.ShouldBe(Start);
            var effects = document.RootElement.GetProperty("Entries").EnumerateArray().ToArray();
            effects[0].GetProperty("Submit").Deserialize<TimeEntrySubmitted>(JsonSerializerOptions.Web)!.SubmittedAtUtc.ShouldBe(Start);
            effects[0].GetProperty("ExpectedSequence").GetInt64().ShouldBe(1);
            effects[2].GetProperty("PreSubmitted").GetProperty("MessageId").GetString().ShouldBe(alreadySubmitted[^1].MessageId);
            effects[2].GetProperty("ExpectedSequence").GetInt64().ShouldBe(2);
        }

        var pending = (await initial.Reader.ReadAsync(Context(), submit.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        pending.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        pending.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Unknown);
        pending.EntrySummaries.Single(item => item.TimeEntryId == first).ApprovalState.ShouldBe(TimeEntryApprovalState.Draft);
        var premature = await initial.Commands.ApproveAsync(Context(Approver), new(submit.TimesheetPeriodId, new("review")), Token);
        premature.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        (await initial.EventsAsync(periodOwner)).ShouldHaveSingleItem();

        using var midway = new TimesheetPeriodRecoveryFixture(initial.Storage, Start.AddHours(1), hideStatuses: true);
        midway.Gateway.InterruptBeforeDispatch = request => request.AggregateId == second.Value;
        var partial = await midway.Commands.SubmitAsync(Context(), submit with { TimeEntryIds = [first, second, preSubmitted] }, Token);
        partial.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        partial.EntryResults.Select(item => item.TimeEntryId).ShouldBe([first]);
        var firstWrite = (await midway.EventsAsync(first.Value))[^1];
        var groupedWrite = (await midway.EventsAsync(periodOwner))[^1];

        using var resumed = new TimesheetPeriodRecoveryFixture(initial.Storage, Start.AddDays(1),
            periodPolicy: new("UTC", DayOfWeek.Sunday));
        EventEnvelope[] missingBeforeNoOp = await resumed.EventsAsync(second.Value);

        // Submit the already-written grouped step again to the EventStore actor using a fresh transport ID.
        string attemptId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var groupedRetry = new CommitTimesheetPeriodEffect(Tenant, Contributor, Contributor, submit.TimesheetPeriodId,
            null, null, admission.SequenceNumber);
        await resumed.Gateway.Client.SubmitWorkloadCommandAsync(new(attemptId, Tenant.TenantId, "timesheets", periodOwner,
            typeof(CommitTimesheetPeriodEffect).FullName!, JsonSerializer.SerializeToElement(groupedRetry, JsonSerializerOptions.Web),
            groupedWrite.CorrelationId), Token);
        var noOp = (await resumed.Gateway.Client.GetWorkloadCommandStatusAsync(Tenant.TenantId, attemptId, Token)).ShouldNotBeNull();
        noOp.Status.ShouldBe(nameof(CommandStatus.Completed));
        noOp.EventCount.ShouldBe(0);
        EventEnvelope[] afterNoOp = await resumed.EventsAsync(periodOwner);
        afterNoOp.Length.ShouldBe(2);
        SameEvent(afterNoOp[0], admission);
        SameEvent(afterNoOp[1], groupedWrite);
        SameEvent((await resumed.EventsAsync(first.Value))[^1], firstWrite);
        SameEvent((await resumed.EventsAsync(second.Value)).ShouldHaveSingleItem(), missingBeforeNoOp.ShouldHaveSingleItem());
        var stillPending = (await resumed.Reader.ReadAsync(Context(), submit.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        stillPending.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);

        var matching = submit with
        {
            Period = submit.Period with { LocalAnchorDate = periodKind == TimesheetPeriodKind.Weekly ? new(2026, 6, 21) : new(2026, 6, 30) },
            TimeEntryIds = [preSubmitted, second, first]
        };
        var results = await Task.WhenAll(resumed.Commands.SubmitAsync(Context(), submit, Token),
            resumed.Commands.SubmitAsync(Context(), matching, Token));

        results.ShouldAllBe(result => result.IsCompleted
            && result.EntryResults.Select(item => item.TimeEntryId).SequenceEqual(new[] { first, second }));
        results[0].ValidTimeEntryIds.ShouldBe(submit.TimeEntryIds);
        results[1].ValidTimeEntryIds.ShouldBe(matching.TimeEntryIds);
        (await resumed.Commands.SubmitAsync(Context(), submit with { TimeEntryIds = [first, second] }, Token))
            .RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        (await resumed.Commands.SubmitAsync(Context(), submit with
            { Period = submit.Period with { LocalAnchorDate = periodKind == TimesheetPeriodKind.Weekly ? new(2026, 6, 22) : new(2026, 7, 1) } }, Token))
            .RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        (await resumed.Commands.SubmitAsync(Context(), submit with
            { Period = submit.Period with { PeriodKind = periodKind == TimesheetPeriodKind.Weekly ? TimesheetPeriodKind.Monthly : TimesheetPeriodKind.Weekly } }, Token))
            .RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        (await resumed.Commands.SubmitAsync(Context(Approver), submit, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        (await resumed.Commands.SubmitAsync(Context(), submit with { Contributor = Approver }, Token))
            .RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        var groupedHistory = await resumed.EventsAsync(periodOwner);
        groupedHistory.Length.ShouldBe(2);
        SameEvent(groupedHistory[0], admission);
        SameEvent(groupedHistory[1], groupedWrite);
        var grouped = Decode<StoredTimesheetPeriodDecision>(groupedHistory[1]).Submitted.ShouldNotBeNull();
        grouped.SubmittedAtUtc.ShouldBe(Start);
        grouped.Submitter.ShouldBe(Contributor);
        grouped.PeriodKind.ShouldBe(periodKind);
        grouped.LocalStartDate.ShouldBe(periodKind == TimesheetPeriodKind.Weekly ? new DateOnly(2026, 6, 15) : new DateOnly(2026, 6, 1));
        grouped.LocalEndDate.ShouldBe(periodKind == TimesheetPeriodKind.Weekly ? new DateOnly(2026, 6, 21) : new DateOnly(2026, 6, 30));
        grouped.IncludedTimeEntryIds.ShouldBe([first, second, preSubmitted]);
        var firstHistory = await resumed.EventsAsync(first.Value);
        var secondHistory = await resumed.EventsAsync(second.Value);
        firstHistory.Length.ShouldBe(2);
        secondHistory.Length.ShouldBe(2);
        SameEvent(firstHistory[^1], firstWrite);
        var firstEffect = Decode<StoredTimeEntrySubmitted>(firstHistory[^1]).Event;
        var secondEffect = Decode<StoredTimeEntrySubmitted>(secondHistory[^1]).Event;
        secondEffect.ShouldBe(firstEffect with { TimeEntryId = second });
        secondEffect.SubmittedAtUtc.ShouldBe(Start);
        firstHistory[^1].CorrelationId.ShouldNotBe(secondHistory[^1].CorrelationId);
        firstHistory[^1].CausationId.ShouldNotBe(secondHistory[^1].CausationId);
        var unchanged = await resumed.EventsAsync(preSubmitted.Value);
        unchanged.Length.ShouldBe(2);
        SameEvent(unchanged[^1], alreadySubmitted[^1]);
        var completed = (await resumed.Reader.ReadAsync(Context(), submit.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        completed.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Completed);
        completed.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Submitted);
    }

    [Theory]
    [InlineData(true, TimesheetPeriodKind.Monthly)]
    [InlineData(false, TimesheetPeriodKind.Monthly)]
    [InlineData(true, TimesheetPeriodKind.Weekly)]
    [InlineData(false, TimesheetPeriodKind.Weekly)]
    public async Task ReviewChecksEntireRosterAndRecoversWithOriginalScopeAfterRestart(bool reject, TimesheetPeriodKind periodKind)
    {
        TimeEntryId first = new("entry-a");
        TimeEntryId second = new("entry-b");
        TimeEntryId untouched = new("entry-c");
        var command = Submission(first, second, untouched) with { Period = new(periodKind, new DateOnly(2026, 6, 20)) };
        var approval = new ApproveTimesheetPeriod(command.TimesheetPeriodId, new("review-1"));
        var rejection = new RejectTimesheetPeriod(command.TimesheetPeriodId, approval.TimesheetPeriodApprovalDecisionId,
            [new(second, new("second evidence")), new(first, new("first evidence"))], new("two entries need correction"));
        using var initial = new TimesheetPeriodRecoveryFixture();
        foreach (TimeEntryId entry in command.TimeEntryIds)
        {
            await initial.SeedEntryAsync(entry);
        }

        await initial.SeedAsync(untouched.Value, [new MagicLinkCommitRejected()]);
        (await initial.Commands.SubmitAsync(Context(), command, Token)).IsCompleted.ShouldBeTrue();
        // Submit's final dispatched owner is an entry. Resolve the period owner from retained streams.
        string owner = initial.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        var fresh = await initial.BuildProjectionAsync(owner, command);
        fresh.EntrySummaries.Single(item => item.TimeEntryId == untouched).ProjectionFreshness.Cursor.ShouldBe("entry:3");
        if (reject)
        {
            initial.Summary = fresh;
            var invalid = await ReviewAsync(initial, approval, rejection with { RejectedEntries = [new(null!, new("invalid ID"))] });
            invalid.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
            invalid.PeriodResult!.Events.ShouldHaveSingleItem().ShouldBeOfType<TimesheetsRejection>()
                .FieldErrors.ShouldContain(item => item.Field == "rejectedEntries[0].timeEntryId");
            (await initial.EventsAsync(owner)).Length.ShouldBe(2);
        }

        foreach (TimesheetPeriodSummaryReadModel? unfit in new TimesheetPeriodSummaryReadModel?[]
        {
            null,
            fresh with { Tenant = new("other-tenant") },
            fresh with { TimesheetPeriodId = new("other-period") },
            fresh with { PeriodKey = "2099-99" },
            fresh with { ProjectionFreshness = ProjectionFreshnessMetadata.Stale() },
            fresh with { EntrySummaries = [.. fresh.EntrySummaries, fresh.EntrySummaries[0] with { TimeEntryId = new("extra-entry") }] },
            fresh with { EntrySummaries = fresh.EntrySummaries.Where(item => item.TimeEntryId != untouched).ToArray() },
            fresh with { EntrySummaries = fresh.EntrySummaries.Select(item => item.TimeEntryId == untouched
                ? item with { ProjectionFreshness = ProjectionFreshnessMetadata.Stale() } : item).ToArray() },
            fresh with { EntrySummaries = [fresh.EntrySummaries[0], fresh.EntrySummaries[1], fresh.EntrySummaries[1]] },
            fresh with { Contributor = new("another-contributor") }
        })
        {
            initial.Summary = unfit;
            var blocked = await ReviewAsync(initial, approve: approval, reject ? rejection : null);
            blocked.IsCompleted.ShouldBeFalse();
            blocked.BlockingGuidance.ShouldNotBeEmpty();
            (await initial.EventsAsync(owner)).Length.ShouldBe(2);
        }

        // A confirmation advances the owner without changing its displayed approval, correction, or lock state.
        // For selected rejection this is precisely the member that will receive no review transition.
        await initial.ConfirmExternallyAsync(untouched);
        initial.Summary = fresh;
        var staleCut = await ReviewAsync(initial, approval, reject ? rejection : null);
        staleCut.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
        staleCut.BlockingGuidance.ShouldNotBeEmpty();
        (await initial.EventsAsync(owner)).Length.ShouldBe(2);

        await initial.SeedAsync(untouched.Value, [new MagicLinkCommitRejected()]);
        initial.Summary = await initial.BuildProjectionAsync(owner, command);
        initial.Summary.EntrySummaries.Single(item => item.TimeEntryId == untouched).ProjectionFreshness.Cursor.ShouldBe("entry:5");
        initial.Gateway.InterruptBeforeDispatch = request => request.CommandType == typeof(CommitTimesheetPeriodEffect).FullName;
        var reserved = await ReviewAsync(initial, approval, reject ? rejection : null);
        reserved.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        reserved.EntryResults.ShouldBeEmpty();
        (await initial.EventsAsync(owner)).Length.ShouldBe(3);
        var reservedSummary = (await initial.Reader.ReadAsync(Context(Approver), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        reservedSummary.ReviewStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        reservedSummary.ProjectedPeriodDecision.ShouldBeNull();
        (await initial.Commands.ApproveAsync(Context(Approver), approval with { TimesheetPeriodApprovalDecisionId = new("other-review") }, Token))
            .RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);

        initial.Gateway.InterruptBeforeDispatch = request => request.AggregateId == second.Value;
        var interrupted = await ReviewAsync(initial, approval, reject ? rejection : null);
        interrupted.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        interrupted.EntryResults.Select(item => item.TimeEntryId).ShouldBe([first]);
        var reviewHistory = await initial.EventsAsync(owner);
        reviewHistory.Length.ShouldBe(4);
        reviewHistory[2].EventTypeName.ShouldEndWith(".TimesheetPeriodOperationAdmitted");
        var firstEffect = (await initial.EventsAsync(first.Value))[^1];
        initial.Summary = await initial.BuildProjectionAsync(owner, command);
        var pending = (await initial.Reader.ReadAsync(Context(Approver), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        pending.ReviewStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        pending.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Submitted);
        pending.PeriodDecision.ShouldBeNull();
        pending.ProjectedPeriodDecision.ShouldBeNull();
        pending.AffectedEntryIds.ShouldBeEmpty();
        pending.ProjectedPeriodState.ShouldBe(TimesheetPeriodApprovalState.Unknown);
        pending.EntrySummaries.Single(item => item.TimeEntryId == first).ApprovalState
            .ShouldBe(reject ? TimeEntryApprovalState.Rejected : TimeEntryApprovalState.Approved);
        pending.EntrySummaries.Single(item => item.TimeEntryId == second).ApprovalState
            .ShouldBe(TimeEntryApprovalState.Submitted);

        using var restarted = new TimesheetPeriodRecoveryFixture(initial.Storage, Start.AddHours(2), hideStatuses: true, authorityVersion: "v2");
        // Exercise a grouped review period no-op after interruption before retrying.
        string reviewNoOpAttempt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var groupedReviewRetry = new CommitTimesheetPeriodEffect(Tenant, Approver, Contributor, command.TimesheetPeriodId,
            approval.TimesheetPeriodApprovalDecisionId, null, reviewHistory[2].SequenceNumber);
        await restarted.Gateway.Client.SubmitWorkloadCommandAsync(new(reviewNoOpAttempt, Tenant.TenantId, "timesheets", owner,
            typeof(CommitTimesheetPeriodEffect).FullName!, JsonSerializer.SerializeToElement(groupedReviewRetry, JsonSerializerOptions.Web),
            reviewHistory[3].CorrelationId), Token);
        (await restarted.EventsAsync(owner)).Length.ShouldBe(4);
        (await restarted.Reader.ReadAsync(Context(Approver), command.TimesheetPeriodId, Token)).Summary!
            .ReviewStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);

        // No projection provider data survives restart. A matching admitted retry never needs it.
        var results = await Task.WhenAll(ReviewAsync(restarted, approval, reject ? rejection : null),
            ReviewAsync(restarted, approval, reject ? rejection with { RejectedEntries = rejection.RejectedEntries.Reverse().ToArray() } : null));
        results.ShouldAllBe(result => result.IsCompleted && result.AuthorityResolution!.SourceAttribution.PolicyVersion == "v1");
        // Cross-action and different-approver conflicts under the same decision ID fail closed.
        (await (reject
            ? restarted.Commands.ApproveAsync(Context(Approver), approval, Token)
            : restarted.Commands.RejectAsync(Context(Approver), rejection, Token)))
            .RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        (await (reject
            ? restarted.Commands.RejectAsync(Context(Contributor), rejection, Token)
            : restarted.Commands.ApproveAsync(Context(Contributor), approval, Token)))
            .RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        EventEnvelope[] finalHistory = await restarted.EventsAsync(owner);
        finalHistory.Length.ShouldBe(reviewHistory.Length);
        foreach (var (actual, expected) in finalHistory.Zip(reviewHistory))
        {
            SameEvent(actual, expected);
        }
        SameEvent((await restarted.EventsAsync(first.Value))[^1], firstEffect);
        var persisted = (await restarted.EventsAsync(second.Value))[^1];
        persisted.UserId.ShouldBe(Approver.PartyId);
        if (reject)
        {
            var transition = Decode<StoredTimeEntryRejected>(persisted).Event;
            transition.DecidedAtUtc.ShouldBe(Start);
            transition.Reason.Value.ShouldBe("second evidence");
            transition.TimeEntryApprovalDecisionId.Value.ShouldBe("review-1");
            transition.ApprovalScope.ShouldBe(TimeEntryApprovalScope.TimesheetPeriod);
            (await restarted.EventsAsync(untouched.Value)).Length.ShouldBe(5);
            var conflict = await ReviewAsync(restarted, approval, rejection with { Reason = new("changed intent") });
            conflict.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
            (await ReviewAsync(restarted, approval, rejection with { RejectedEntries = [new(first, new("first evidence"))] }))
                .RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
            (await ReviewAsync(restarted, approval, rejection with
            {
                RejectedEntries = [new(second, new("different entry reason")), new(first, new("first evidence"))]
            })).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);

            // The selected member moves after the original rejection, but that exact effect remains provable.
            await restarted.CorrectAndResubmitAsync(second);
        }
        else
        {
            var transition = Decode<StoredTimeEntryApproved>(persisted).Event;
            transition.DecidedAtUtc.ShouldBe(Start);
            transition.TimeEntryApprovalDecisionId.Value.ShouldBe("review-1");
            transition.ApprovalScope.ShouldBe(TimeEntryApprovalScope.TimesheetPeriod);
            Decode<StoredTimeEntryApproved>((await restarted.EventsAsync(untouched.Value))[^1]).Event
                .ShouldBe(transition with { TimeEntryId = untouched });
        }

        var completed = (await restarted.Reader.ReadAsync(Context(Approver), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        completed.ReviewStatus.ShouldBe(TimesheetPeriodOperationStatus.Completed);
        completed.PeriodState.ShouldBe(reject ? TimesheetPeriodApprovalState.Rejected : TimesheetPeriodApprovalState.Approved);
        completed.PeriodDecision!.TimesheetPeriodApprovalDecisionId.ShouldBe(approval.TimesheetPeriodApprovalDecisionId);
        if (reject)
        {
            completed.EntrySummaries.Single(item => item.TimeEntryId == second).ApprovalState.ShouldBe(TimeEntryApprovalState.Submitted);
        }
    }

    [Fact]
    public async Task IncompatibleLineageAndLegacyGroupedEvidenceNeverEstablishCompletion()
    {
        TimeEntryId entry = new("entry-legacy");
        var command = Submission(entry);
        using var fixture = new TimesheetPeriodRecoveryFixture();
        await fixture.SeedEntryAsync(entry);
        fixture.Gateway.InterruptBeforeDispatch = request => request.AggregateId == entry.Value;
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        var history = await fixture.EventsAsync(owner);
        using var expected = JsonDocument.Parse(history[0].Payload);
        var entryEffect = expected.RootElement.GetProperty("Entries")[0].GetProperty("Submit")
            .Deserialize<TimeEntrySubmitted>(JsonSerializerOptions.Web)!;

        // Identical typed payload is insufficient when the command lineage belongs to another operation.
        await fixture.SeedAsync(entry.Value, [new StoredTimeEntrySubmitted(entryEffect)]);
        fixture.Gateway.InterruptBeforeDispatch = _ => false;
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        var conflict = (await fixture.Reader.ReadAsync(Context(), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        conflict.EntrySummaries.ShouldBeEmpty();
        conflict.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Unknown);

        using var legacy = new TimesheetPeriodRecoveryFixture();
        await legacy.SeedEntryAsync(entry, preSubmitted: true);
        await legacy.SeedAsync(owner, [Decode<StoredTimesheetPeriodDecision>(history[1])]);
        legacy.Summary = await legacy.BuildProjectionAsync(owner, command);
        (await legacy.Commands.SubmitAsync(Context(), command, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);

        using var missing = new TimesheetPeriodRecoveryFixture();
        var legacyApproval = new ApproveTimesheetPeriod(command.TimesheetPeriodId, new("legacy-review"));
        var absent = await missing.Commands.ApproveAsync(Context(Approver), legacyApproval, Token);
        var corrupt = await legacy.Commands.ApproveAsync(Context(Approver), legacyApproval, Token);
        absent.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
        corrupt.ShouldBe(absent);
        legacy.Gateway.Readback = _ => throw new EventStoreGatewayException(503, "Injected unavailable period history.");
        var outage = await legacy.Commands.ApproveAsync(Context(Approver), legacyApproval, Token);
        outage.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        outage.PeriodResult.ShouldBeNull();
        outage.AuthorityResolution.ShouldBeNull();
        (await legacy.Reader.ReadAsync(Context(), command.TimesheetPeriodId, Token)).Outcome
            .ShouldBe(TimesheetPeriodSummaryQueryOutcome.Unavailable);
        legacy.Gateway.Readback = page => page;
        var legacyRead = await legacy.Reader.ReadAsync(Context(), command.TimesheetPeriodId, Token);
        legacyRead.ShouldBe(await missing.Reader.ReadAsync(Context(), command.TimesheetPeriodId, Token));
        (await legacy.EventsAsync(owner)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task WholePeriodWritesDoNotDependOnAWorkingCommandStatusService()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("entry-status-down");
        var command = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        fixture.Gateway.StatusFailure = new EventStoreGatewayException(503, "Injected command status outage.");

        (await fixture.Commands.SubmitAsync(Context(), command, Token)).IsCompleted.ShouldBeTrue();

        await fixture.Gateway.Client.Received().GetWorkloadCommandStatusAsync(
            Tenant.TenantId, Arg.Any<string>(), Arg.Any<CancellationToken>());
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        var history = await fixture.EventsAsync(owner);
        history.Length.ShouldBe(2);
        history[0].EventTypeName.ShouldEndWith(".TimesheetPeriodOperationAdmitted");
        Decode<StoredTimesheetPeriodDecision>(history[1]).Submitted!.Submitter.ShouldBe(Contributor);
        var effects = await fixture.EventsAsync(entry.Value);
        effects.Length.ShouldBe(2);
        Decode<StoredTimeEntrySubmitted>(effects[1]).Event.SubmittedAtUtc.ShouldBe(Start);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APreSubmittedOrUnaffectedMemberCannotCarryOperationStepLineage(bool review)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId affected = new("entry-affected");
        TimeEntryId excluded = new("entry-excluded");
        var command = Submission(affected, excluded);
        await fixture.SeedEntryAsync(affected);
        await fixture.SeedEntryAsync(excluded, preSubmitted: !review);
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        TimesheetPeriodApprovalDecisionId? decision = review ? new("selected-review") : null;

        if (review)
        {
            fixture.Summary = await fixture.BuildProjectionAsync(owner, command);
            var rejection = new RejectTimesheetPeriod(command.TimesheetPeriodId, decision!,
                [new(affected, new("correct this entry"))], new("one entry needs correction"));
            (await fixture.Commands.RejectAsync(Context(Approver), rejection, Token)).IsCompleted.ShouldBeTrue();
        }

        // A later confirmation unrelated to this operation does not invalidate historical proof.
        await fixture.ConfirmExternallyAsync(excluded);
        var confirmed = (await fixture.Reader.ReadAsync(Context(), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        (review ? confirmed.ReviewStatus : confirmed.SubmissionStatus).ShouldBe(TimesheetPeriodOperationStatus.Completed);

        // Persist a later event carrying the forbidden scope without changing the displayed entry state.
        string forbidden = EntryStepCorrelation(command.TimesheetPeriodId, decision, excluded);
        var known = (await fixture.EventsAsync(affected.Value))[^1];
        known.CorrelationId.ShouldBe(EntryStepCorrelation(command.TimesheetPeriodId, decision, affected));
        await fixture.ConfirmExternallyAsync(excluded, forbidden);
        (await fixture.EventsAsync(excluded.Value))[^1].CorrelationId.ShouldBe(forbidden);
        var rejected = (await fixture.Reader.ReadAsync(Context(), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        (review ? rejected.ReviewStatus : rejected.SubmissionStatus).ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        rejected.EntrySummaries.ShouldNotContain(item => item.TimeEntryId == excluded);
        (await fixture.EventsAsync(owner)).Length.ShouldBe(review ? 4 : 2);
    }

    [Fact]
    public async Task FreshProjectionCannotReplaceUnavailableOwnerEvidence()
    {
        TimeEntryId first = new("available-entry");
        TimeEntryId unavailable = new("unavailable-entry");
        var command = Submission(first, unavailable);
        using var fixture = new TimesheetPeriodRecoveryFixture();
        await fixture.SeedEntryAsync(first);
        await fixture.SeedEntryAsync(unavailable);
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Summary = await fixture.BuildProjectionAsync(owner, command);
        fixture.Gateway.Readback = page => page.AggregateId == unavailable.Value
            ? throw new EventStoreGatewayException(503, "Injected unavailable owner history.") : page;

        var summary = (await fixture.Reader.ReadAsync(Context(), command.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        summary.ProjectionFreshness.State.ShouldBe(ProjectionFreshnessState.Fresh);
        summary.ProjectedPeriodState.ShouldBe(TimesheetPeriodApprovalState.Submitted);
        summary.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        summary.PeriodState.ShouldBe(TimesheetPeriodApprovalState.Unknown);
        summary.EntrySummaries.Select(item => item.TimeEntryId).ShouldBe([first]);
        summary.IncompleteEntryEvidenceIds.ShouldBe([unavailable]);
        var blocked = await fixture.Commands.ApproveAsync(Context(Approver), new(command.TimesheetPeriodId, new("review")), Token);
        blocked.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        (await fixture.EventsAsync(owner)).Length.ShouldBe(2);
    }

    [Fact]
    public async Task AdmissionAndReadsRequireVerifiedActorAndContributorAuthorization()
    {
        TimeEntryId entry = new("entry-auth");
        var command = Submission(entry);
        using var fixture = new TimesheetPeriodRecoveryFixture();
        await fixture.SeedEntryAsync(entry);
        fixture.Gateway.BeforeProcess = envelope => envelope with
        {
            Extensions = new Dictionary<string, string>
            {
                [EventStoreGatewayVerifiedOrigin.ExtensionKey] = "timesheets",
                [EventStoreGatewayVerifiedOrigin.ActorExtensionKey] = "another-actor"
            }
        };
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).IsCompleted.ShouldBeFalse();
        string owner = fixture.Gateway.Submitted!.AggregateId;
        (await fixture.EventsAsync(owner)).ShouldBeEmpty();
        fixture.Gateway.BeforeProcess = envelope => envelope;
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).IsCompleted.ShouldBeTrue();
        fixture.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request => request.Contributor == Contributor),
            Arg.Any<CancellationToken>()).Returns(TimesheetsAuthorizationDecision.Denied("denied"));
        (await fixture.Commands.SubmitAsync(Context(), command, Token)).Authorization.IsAuthorized.ShouldBeFalse();
        (await fixture.Reader.ReadAsync(Context(), command.TimesheetPeriodId, Token)).Summary.ShouldBeNull();
        (await fixture.EventsAsync(owner)).Length.ShouldBe(2);
    }

    [Fact]
    public async Task LostSubmitAcknowledgementAfterCommitRecoversFromOwnerHistory()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId first = new("ack-a");
        TimeEntryId second = new("ack-b");
        var command = Submission(first, second);
        await fixture.SeedEntryAsync(first);
        await fixture.SeedEntryAsync(second);
        fixture.Gateway.LoseSubmitAcknowledgement = _ => true;

        var submitted = await fixture.Commands.SubmitAsync(Context(), command, Token);
        submitted.IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        (await fixture.EventsAsync(owner)).Length.ShouldBe(2);
        (await fixture.EventsAsync(first.Value)).Length.ShouldBe(2);
        (await fixture.EventsAsync(second.Value)).Length.ShouldBe(2);

        fixture.Summary = await fixture.BuildProjectionAsync(owner, command);
        var approved = await fixture.Commands.ApproveAsync(Context(Approver), new(command.TimesheetPeriodId, new("ack-review")), Token);
        approved.IsCompleted.ShouldBeTrue();
        (await fixture.EventsAsync(owner)).Length.ShouldBe(4);
        (await fixture.EventsAsync(first.Value)).Length.ShouldBe(3);
        (await fixture.EventsAsync(second.Value)).Length.ShouldBe(3);
    }

    [Fact]
    public async Task ConcurrentInitialAdmissionAndGroupedCommitAcrossScopesWriteOnce()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId first = new("race-a");
        TimeEntryId second = new("race-b");
        var submit = Submission(first, second);
        var reordered = submit with { TimeEntryIds = [second, first] };
        await fixture.SeedEntryAsync(first);
        await fixture.SeedEntryAsync(second);
        fixture.Gateway.InterruptBeforeDispatch = request => request.CommandType == typeof(CommitTimesheetPeriodEffect).FullName;

        using IServiceScope scopeA = fixture.CreateScope();
        using IServiceScope scopeB = fixture.CreateScope();
        var coordinatorA = scopeA.ServiceProvider.GetRequiredService<TimesheetPeriodDurableCoordinator>();
        var coordinatorB = scopeB.ServiceProvider.GetRequiredService<TimesheetPeriodDurableCoordinator>();

        // Concurrent initial admission from sequence 0 across independent scopes.
        var admittedPair = await Task.WhenAll(
            coordinatorA.SubmitAsync(Context(), submit, Token),
            coordinatorB.SubmitAsync(Context(), reordered, Token));
        admittedPair.ShouldAllBe(result => result.RecoveryStatus == TimesheetPeriodOperationStatus.Pending);
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        (await fixture.EventsAsync(owner)).ShouldHaveSingleItem();

        // Concurrent grouped submission commit from sequence 1 across independent scopes.
        fixture.Gateway.InterruptBeforeDispatch = _ => false;
        var committedPair = await Task.WhenAll(
            coordinatorA.SubmitAsync(Context(), submit, Token),
            coordinatorB.SubmitAsync(Context(), reordered, Token));
        committedPair.ShouldAllBe(result => result.IsCompleted);
        (await fixture.EventsAsync(owner)).Length.ShouldBe(2);
        (await fixture.EventsAsync(first.Value)).Length.ShouldBe(2);
        (await fixture.EventsAsync(second.Value)).Length.ShouldBe(2);

        // Concurrent competing initial review admissions from sequence 2 across independent scopes.
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        var reviewOne = new ApproveTimesheetPeriod(submit.TimesheetPeriodId, new("race-review-1"));
        var reviewTwo = new ApproveTimesheetPeriod(submit.TimesheetPeriodId, new("race-review-2"));
        var competingReviews = await Task.WhenAll(
            coordinatorA.ApproveAsync(Context(Approver), reviewOne, Token),
            coordinatorB.ApproveAsync(Context(Approver), reviewTwo, Token));
        competingReviews.Count(result => result.IsCompleted).ShouldBe(1);
        competingReviews.Count(result => result.RecoveryStatus == TimesheetPeriodOperationStatus.Conflict).ShouldBe(1);
        (await fixture.EventsAsync(owner)).Length.ShouldBe(4);
        (await fixture.EventsAsync(first.Value)).Length.ShouldBe(3);
        (await fixture.EventsAsync(second.Value)).Length.ShouldBe(3);
    }

    [Fact]
    public async Task ReceiverInvariantsAndSanitizedDenialCopyHoldForPeriodCommits()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("invariant-entry");
        var submit = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        fixture.Gateway.InterruptBeforeDispatch = request => request.CommandType == typeof(CommitTimesheetPeriodEffect).FullName;
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Gateway.InterruptBeforeDispatch = _ => false;

        // Entry commit must NoOp before the grouped period decision is written.
        string correlation = EntryStepCorrelation(submit.TimesheetPeriodId, null, entry);
        var entryCommit = new CommitTimesheetPeriodEffect(Tenant, Contributor, Contributor, submit.TimesheetPeriodId, null, entry, 1);
        string attemptBeforePeriod = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        await fixture.Gateway.Client.SubmitWorkloadCommandAsync(new(attemptBeforePeriod, Tenant.TenantId, "timesheets", entry.Value,
            typeof(CommitTimesheetPeriodEffect).FullName!, JsonSerializer.SerializeToElement(entryCommit, JsonSerializerOptions.Web),
            correlation), Token);
        (await fixture.Gateway.Client.GetWorkloadCommandStatusAsync(Tenant.TenantId, attemptBeforePeriod, Token))!.EventCount.ShouldBe(0);
        (await fixture.EventsAsync(entry.Value)).ShouldHaveSingleItem();

        // Write grouped period decision, then test spoofed actor and stale expected sequence on entry commit.
        fixture.Gateway.InterruptBeforeDispatch = request => request.AggregateId == entry.Value;
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        (await fixture.EventsAsync(owner)).Length.ShouldBe(2);
        fixture.Gateway.InterruptBeforeDispatch = _ => false;

        fixture.FixedVerifiedActor = "spoofed-actor";
        string attemptSpoofed = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        await fixture.Gateway.Client.SubmitWorkloadCommandAsync(new(attemptSpoofed, Tenant.TenantId, "timesheets", entry.Value,
            typeof(CommitTimesheetPeriodEffect).FullName!, JsonSerializer.SerializeToElement(entryCommit, JsonSerializerOptions.Web),
            correlation), Token);
        (await fixture.Gateway.Client.GetWorkloadCommandStatusAsync(Tenant.TenantId, attemptSpoofed, Token))!.EventCount.ShouldBe(0);
        (await fixture.EventsAsync(entry.Value)).ShouldHaveSingleItem();
        fixture.FixedVerifiedActor = null;

        var staleFenceCommit = entryCommit with { ExpectedSequence = 99 };
        string attemptStale = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        await fixture.Gateway.Client.SubmitWorkloadCommandAsync(new(attemptStale, Tenant.TenantId, "timesheets", entry.Value,
            typeof(CommitTimesheetPeriodEffect).FullName!, JsonSerializer.SerializeToElement(staleFenceCommit, JsonSerializerOptions.Web),
            correlation), Token);
        (await fixture.Gateway.Client.GetWorkloadCommandStatusAsync(Tenant.TenantId, attemptStale, Token))!.EventCount.ShouldBe(0);
        (await fixture.EventsAsync(entry.Value)).ShouldHaveSingleItem();

        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();

        // Sanitized denial copy must hide internal upstream details for both authorization and approval authority.
        fixture.Authority.ResolveAsync(Arg.Any<ApprovalAuthorityResolutionRequest>(), Arg.Any<CancellationToken>())
            .Returns(ApprovalAuthorityResolutionResult.Denied(
                TimesheetsDenialCategory.InsufficientRole,
                "secret-upstream-role-id-42",
                new(ApprovalAuthorityAction.PeriodApproval, ApprovalAuthoritySource.TenantAdministrator,
                    ApprovalAuthorityDecisionState.Denied, "review", "v1", ProjectionFreshnessMetadata.Fresh)));
        var deniedAuthority = await fixture.Commands.ApproveAsync(Context(Approver), new(submit.TimesheetPeriodId, new("denied-review")), Token);
        deniedAuthority.AuthorityResolution!.IsAllowed.ShouldBeFalse();
        deniedAuthority.AuthorityResolution.Reason.ShouldBe("Access denied for this action.");
        deniedAuthority.AuthorityResolution.Reason.ShouldNotContain("secret-upstream-role-id-42");

        fixture.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request => request.Contributor == Contributor),
            Arg.Any<CancellationToken>())
            .Returns(TimesheetsAuthorizationDecision.Denied(TimesheetsDenialCategory.NonMember, "secret-tenant-membership-row-99"));
        var deniedAuth = await fixture.Commands.SubmitAsync(Context(), submit, Token);
        deniedAuth.Authorization.IsAuthorized.ShouldBeFalse();
        deniedAuth.Authorization.Reason.ShouldBe("Access denied for this action.");
        deniedAuth.Authorization.Reason.ShouldNotContain("secret-tenant-membership-row-99");
    }

    [Theory]
    [InlineData("bad/entry")]
    [InlineData("-not-an-owner")]
    [InlineData("period-workflow-01ARZ3NDEKTSV4RRFFQ69G5FAV")]
    [InlineData("finance-export-01ARZ3NDEKTSV4RRFFQ69G5FAV")]
    public async Task InvalidOrReservedEntryAddressesCannotAdmitOrWrite(string entryId)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId valid = new("valid-member");
        await fixture.SeedEntryAsync(valid);
        var result = await fixture.Commands.SubmitAsync(Context(), Submission(valid, new(entryId)), Token);
        result.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
        result.ValidTimeEntryIds.ShouldBe([valid]);
        result.BlockingGuidance.ShouldContain(item => item.TimeEntryId.Value == entryId);
        fixture.Gateway.Submitted.ShouldBeNull();
        fixture.Gateway.Client.ReceivedCalls().ShouldNotContain(call => call.GetArguments()
            .OfType<StreamReadRequest>().Any(request => request.AggregateId == entryId));
        fixture.Storage.Keys.ShouldNotContain(key => key.Owner == entryId);
        (await fixture.EventsAsync(valid.Value)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task DirectMalformedPeriodCommandsDoNotChangeEitherOwner()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture(pollingTimeout: TimeSpan.FromMilliseconds(250));
        TimeEntryId entry = new("direct-malformed");
        var submit = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        fixture.Gateway.InterruptBeforeDispatch = _ => true;
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        string owner = fixture.Gateway.Submitted!.AggregateId;
        fixture.Gateway.InterruptBeforeDispatch = _ => false;
        var approval = new ApproveTimesheetPeriod(submit.TimesheetPeriodId, new("approval"));
        var admission = new AdmitTimesheetPeriodOperation(Tenant, Contributor, Contributor, submit);
        var grouped = new CommitTimesheetPeriodEffect(Tenant, Contributor, Contributor, submit.TimesheetPeriodId, null, null, 1);
        string admitStep = StepCorrelation(submit.TimesheetPeriodId, null, "admit");
        string groupedStep = StepCorrelation(submit.TimesheetPeriodId, null, "period");
        foreach (object? intent in new object?[]
        {
            null, admission with { Tenant = null! }, admission with { Actor = null! }, admission with { Contributor = null! },
            admission with { Submission = submit with { TimeEntryIds = [null!] } },
            admission with { Submission = submit with { Period = null! } },
            admission with { Approval = approval }
        })
        {
            await SubmitDirectAsync(fixture, owner, admitStep, intent, typeof(AdmitTimesheetPeriodOperation));
            (await fixture.EventsAsync(owner)).ShouldBeEmpty();
        }

        await SubmitDirectAsync(fixture, owner, admitStep, admission, typeof(AdmitTimesheetPeriodOperation), expectedEvents: 1);
        var admissionEvent = (await fixture.EventsAsync(owner)).ShouldHaveSingleItem();
        admissionEvent.EventTypeName.ShouldEndWith(".TimesheetPeriodOperationAdmitted");
        var groupedBefore = (await fixture.EventsAsync(entry.Value)).ShouldHaveSingleItem();
        object? eligibleCut = null;
        fixture.Gateway.BeforeOwnerState = (_, state) => eligibleCut = state;
        foreach (object? effect in new object?[]
        {
            null, grouped with { Tenant = null! }, grouped with { Actor = null! }, grouped with { Contributor = null! },
            grouped with { PeriodId = null! }, grouped with { ExpectedSequence = 0 },
            grouped with { EntryId = new(owner) }
        })
        {
            await SubmitDirectAsync(fixture, owner, groupedStep, effect, typeof(CommitTimesheetPeriodEffect));
            SameEvent((await fixture.EventsAsync(owner)).ShouldHaveSingleItem(), admissionEvent);
        }

        // Exercise the receiver itself on a well-formed grouped effect at its exact fence.
        // Sending an unrecognized type through the processor would only test its routing fallback.
        using var scope = fixture.CreateScope();
        var receiver = scope.ServiceProvider.GetRequiredService<TimesheetPeriodEventStoreReceiver>();
        var process = typeof(TimesheetPeriodEventStoreReceiver).GetMethod("ProcessAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        eligibleCut.ShouldBeOfType<DomainServiceCurrentState>().CurrentSequence.ShouldBe(1);
        var supported = fixture.Gateway.Submitted! with { Payload = JsonSerializer.SerializeToUtf8Bytes(grouped, JsonSerializerOptions.Web) };
        var unsupported = supported with { CommandType = typeof(ApproveTimesheetPeriod).FullName! };
        (await (Task<DomainResult>)process.Invoke(receiver, [supported, eligibleCut, Token])!).Events.ShouldHaveSingleItem();
        (await (Task<DomainResult>)process.Invoke(receiver, [unsupported, eligibleCut, Token])!).Events.ShouldBeEmpty();
        SameEvent((await fixture.EventsAsync(owner)).ShouldHaveSingleItem(), admissionEvent);
        SameEvent((await fixture.EventsAsync(entry.Value)).ShouldHaveSingleItem(), groupedBefore);
        fixture.Gateway.BeforeOwnerState = (_, state) => state;

        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        var submittedHistory = await fixture.EventsAsync(owner);
        submittedHistory.Length.ShouldBe(2);
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        var review = new AdmitTimesheetPeriodOperation(Tenant, Approver, Contributor, Approval: approval);
        string reviewStep = StepCorrelation(submit.TimesheetPeriodId, approval.TimesheetPeriodApprovalDecisionId, "admit");
        var reject = new RejectTimesheetPeriod(submit.TimesheetPeriodId, approval.TimesheetPeriodApprovalDecisionId,
            [new(entry, new("entry reason"))], new("period reason"));
        foreach (var malformed in new[]
        {
            review with { Approval = approval with { TimesheetPeriodApprovalDecisionId = null! } },
            review with { Approval = approval with { TimesheetPeriodId = null! } },
            review with { Approval = null, Rejection = reject with { RejectedEntries = null! } },
            review with { Approval = null, Rejection = reject with { RejectedEntries = [null!] } }
        })
        {
            await SubmitDirectAsync(fixture, owner, reviewStep, malformed, typeof(AdmitTimesheetPeriodOperation));
            var unchanged = await fixture.EventsAsync(owner);
            unchanged.Length.ShouldBe(2);
            foreach (var (actual, expected) in unchanged.Zip(submittedHistory))
            {
                SameEvent(actual, expected);
            }
        }

        await SubmitDirectAsync(fixture, owner, reviewStep, review, typeof(AdmitTimesheetPeriodOperation), expectedEvents: 1);
        (await fixture.EventsAsync(owner)).Length.ShouldBe(3);
        (await fixture.EventsAsync(entry.Value)).Length.ShouldBe(2);
    }

    [Theory]
    [InlineData("snapshot")]
    [InlineData("missing-events")]
    [InlineData("null-event")]
    [InlineData("missing-metadata")]
    [InlineData("wrong-sequence")]
    [InlineData("wrong-tenant")]
    [InlineData("wrong-domain")]
    [InlineData("wrong-owner")]
    [InlineData("duplicate-message")]
    [InlineData("non-json-event")]
    [InlineData("unsupported-metadata")]
    [InlineData("duplicate-step")]
    [InlineData("ambiguous-terminal")]
    public async Task DirectEntryCommitRejectsAnInexactActorCut(string variant)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture(pollingTimeout: TimeSpan.FromMilliseconds(250));
        TimeEntryId entry = new("malformed-cut");
        var submit = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        await fixture.ConfirmExternallyAsync(entry);
        await fixture.ConfirmExternallyAsync(entry);
        fixture.Gateway.InterruptBeforeDispatch = request => request.AggregateId == entry.Value;
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        fixture.Gateway.InterruptBeforeDispatch = _ => false;
        var retained = await fixture.EventsAsync(entry.Value);
        string correlation = EntryStepCorrelation(submit.TimesheetPeriodId, null, entry);
        fixture.Gateway.BeforeOwnerState = (_, state) =>
        {
            var cut = state.ShouldBeOfType<DomainServiceCurrentState>();
            var events = cut.Events.ToArray();
            var item = events[1];
            events[1] = variant switch
            {
                "null-event" => null!,
                "missing-metadata" => (ContractEventEnvelope)RuntimeHelpers.GetUninitializedObject(typeof(ContractEventEnvelope)),
                "wrong-sequence" => WithMetadata(item, sequence: 3),
                "wrong-tenant" => new(item.Metadata with { TenantId = "other-tenant" }, item.Payload, item.Extensions),
                "wrong-domain" => new(item.Metadata with { Domain = "other-domain" }, item.Payload, item.Extensions),
                "wrong-owner" => new(item.Metadata with { AggregateId = "other-owner" }, item.Payload, item.Extensions),
                "duplicate-message" => WithMetadata(item, messageId: events[0].Metadata.MessageId),
                "non-json-event" => new(item.Metadata with { SerializationFormat = "binary" }, item.Payload, item.Extensions),
                "unsupported-metadata" => WithMetadata(item, metadataVersion: 2),
                "duplicate-step" => new(item.Metadata with { CorrelationId = correlation }, item.Payload, item.Extensions),
                _ => item
            };
            if (variant == "ambiguous-terminal")
            {
                var terminal = new StoredMagicLinkRevoked(new MagicLinkConfirmationCapabilityRevoked(
                    new("capability"), Tenant, Contributor, Start, new("source", "terminal")) { TimeEntryId = entry });
                for (int i = 1; i < events.Length; i++)
                {
                    events[i] = new(events[i].Metadata with { EventTypeName = typeof(StoredMagicLinkRevoked).FullName! },
                        JsonSerializer.SerializeToUtf8Bytes(terminal, JsonSerializerOptions.Web), events[i].Extensions);
                }
            }

            return variant switch
            {
                "snapshot" => cut with { SnapshotState = new object(), Events = [], LastSnapshotSequence = 3 },
                "missing-events" => cut with { Events = null! },
                _ => cut with { Events = events }
            };
        };
        var effect = new CommitTimesheetPeriodEffect(Tenant, Contributor, Contributor, submit.TimesheetPeriodId, null, entry, 3);
        await SubmitDirectAsync(fixture, entry.Value, correlation, effect);
        var unchanged = await fixture.EventsAsync(entry.Value);
        unchanged.Length.ShouldBe(retained.Length);
        foreach (var (actual, expected) in unchanged.Zip(retained))
        {
            SameEvent(actual, expected);
        }
    }

    [Theory]
    [InlineData("admit")]
    [InlineData("period")]
    [InlineData("entry")]
    [InlineData("roster-after-period")]
    [InlineData("short-roster-after-period")]
    public async Task PostDispatchReadbackRetriesDelayedVisibilityAndTransientOutageWithoutRedispatch(string stage)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("visibility");
        var submit = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        fixture.Gateway.Client.ClearReceivedCalls();
        int reads = 0;
        bool groupedObserved = false;
        var (readOwner, receiptSequence) = stage switch
        {
            "admit" => (owner, 3),
            "period" => (owner, 4),
            _ => (entry.Value, 3)
        };
        fixture.Gateway.Readback = page =>
        {
            if (stage is "roster-after-period" or "short-roster-after-period")
            {
                groupedObserved |= page.AggregateId == owner && page.Metadata.LatestSequence == 4;
                if (groupedObserved && page.AggregateId == entry.Value && ++reads <= 2)
                {
                    if (stage == "short-roster-after-period")
                    {
                        return HideTail(page, 1);
                    }

                    throw new EventStoreGatewayException(503, "temporary roster gateway fault");
                }

                return page;
            }

            if (page.AggregateId != readOwner || page.Metadata.LatestSequence < receiptSequence)
            {
                return page;
            }

            return ++reads switch
            {
                1 => throw new EventStoreGatewayException(503, "temporary owner gateway fault"),
                2 => HideTail(page, stage == "entry" ? 1 : receiptSequence - 1),
                _ => page
            };
        };
        var approve = new ApproveTimesheetPeriod(submit.TimesheetPeriodId, new("delayed-review"));
        var result = await fixture.Commands.ApproveAsync(Context(Approver), approve, Token);
        result.IsCompleted.ShouldBeTrue();
        reads.ShouldBeGreaterThanOrEqualTo(3);
        fixture.Gateway.Client.ReceivedCalls().SelectMany(call => call.GetArguments().OfType<SubmitCommandRequest>())
            .Select(request => request.CorrelationId).ShouldBe(
            [StepCorrelation(submit.TimesheetPeriodId, approve.TimesheetPeriodApprovalDecisionId, "admit"),
                StepCorrelation(submit.TimesheetPeriodId, approve.TimesheetPeriodApprovalDecisionId, "period"),
                EntryStepCorrelation(submit.TimesheetPeriodId, approve.TimesheetPeriodApprovalDecisionId, entry)]);
        (await fixture.EventsAsync(owner)).Length.ShouldBe(4);
        (await fixture.EventsAsync(entry.Value)).Length.ShouldBe(3);
        Decode<StoredTimeEntryApproved>((await fixture.EventsAsync(entry.Value))[^1]).Event.DecidedAtUtc.ShouldBe(Start);
    }

    [Theory]
    [InlineData("outage")]
    [InlineData("format")]
    [InlineData("unsupported")]
    [InlineData("evolution")]
    public async Task ReviewAdmissionReadbackKeepsOnlySafeAttributionOnFailure(string failure)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture(pollingTimeout: TimeSpan.FromMilliseconds(250));
        TimeEntryId entry = new("unconfirmed-admission");
        var submit = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        int reads = 0;
        fixture.Gateway.Readback = page =>
        {
            if (page.AggregateId != owner || page.Metadata.LatestSequence != 3)
            {
                return page;
            }

            reads++;
            throw failure switch
            {
                "format" => new FormatException("invalid decode"),
                "unsupported" => new NotSupportedException("invalid serialization"),
                "evolution" => new EventPayloadEvolutionException("event", 2, 3, "invalid version"),
                _ => new EventStoreGatewayException(503, "transient owner gateway fault")
            };
        };
        var approve = new ApproveTimesheetPeriod(submit.TimesheetPeriodId, new("readback-safety"));
        var result = await fixture.Commands.ApproveAsync(Context(Approver), approve, Token);
        if (failure == "outage")
        {
            result.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
            result.AuthorityResolution!.SourceAttribution!.PolicyVersion.ShouldBe("v1");
            reads.ShouldBeGreaterThan(1);
        }
        else
        {
            result.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.NotAdmitted);
            result.AuthorityResolution.ShouldBeNull();
            reads.ShouldBe(1);
        }

        result.PeriodResult.ShouldBeNull();
        result.EntryResults.ShouldBeEmpty();
        (await fixture.EventsAsync(owner)).Length.ShouldBe(3);
        (await fixture.EventsAsync(entry.Value)).Length.ShouldBe(2);
    }

    [Theory]
    [InlineData("admission-outage", 3, 2)]
    [InlineData("grouped-outage", 4, 2)]
    [InlineData("entry-outage", 4, 3)]
    [InlineData("entry-visible", 4, 3)]
    public async Task ContributorRevocationDuringReadbackWithholdsAllAttribution(string stage, int periodSequence, int entrySequence)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture(pollingTimeout: TimeSpan.FromMilliseconds(250));
        TimeEntryId entry = new("revoked-readback");
        var submit = Submission(entry);
        var approve = new ApproveTimesheetPeriod(submit.TimesheetPeriodId, new("revoked-review"));
        var opaque = await fixture.Commands.ApproveAsync(Context(Approver), approve, Token);
        await fixture.SeedEntryAsync(entry);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        bool revoked = false;
        fixture.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request => request.Contributor == Contributor
                && request.Project == null && request.Work == null), Arg.Any<CancellationToken>())
            .Returns(_ => revoked ? TimesheetsAuthorizationDecision.Denied("private contributor") : TimesheetsAuthorizationDecision.Allowed());
        fixture.Gateway.Readback = page =>
        {
            bool revokeHere = stage.StartsWith("entry-", StringComparison.Ordinal)
                ? page.AggregateId == entry.Value && page.Metadata.LatestSequence == entrySequence
                : page.AggregateId == owner && page.Metadata.LatestSequence == periodSequence;
            if (revokeHere)
            {
                revoked = true;
                if (stage.EndsWith("-outage", StringComparison.Ordinal))
                {
                    throw new EventStoreGatewayException(503, "readback unavailable");
                }
            }

            return page;
        };

        var result = await fixture.Commands.ApproveAsync(Context(Approver), approve, Token);

        revoked.ShouldBeTrue();
        result.ShouldBe(opaque);
        result.AuthorityResolution.ShouldBeNull();
        result.EntryResults.ShouldBeEmpty();
        (await fixture.EventsAsync(owner)).Length.ShouldBe(periodSequence);
        (await fixture.EventsAsync(entry.Value)).Length.ShouldBe(entrySequence);
    }

    [Theory]
    [InlineData("transport")]
    [InlineData("corrupt")]
    [InlineData("denied")]
    [InlineData("conflict")]
    public async Task AVerifiedSiblingIsRetainedOnlyForTransientLossAndWithCurrentAuthorization(string finalRead)
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId first = new("verified-a");
        TimeEntryId second = new("verified-b");
        var submit = Submission(first, second);
        await fixture.SeedEntryAsync(first, target: TimeEntryTargetReference.ForProject(new("first-target")));
        await fixture.SeedEntryAsync(second);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        var approve = new ApproveTimesheetPeriod(submit.TimesheetPeriodId, new("verified-review"));
        int firstReads = 0;
        bool revoked = false;
        fixture.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request => request.Project != null
                && request.Project.ProjectId == "first-target"), Arg.Any<CancellationToken>())
            .Returns(_ => revoked ? TimesheetsAuthorizationDecision.Denied("private target") : TimesheetsAuthorizationDecision.Allowed());
        fixture.Gateway.Readback = page =>
        {
            if (page.AggregateId != first.Value || page.Metadata.LatestSequence < 3 || ++firstReads == 1 || finalRead == "conflict")
            {
                return page;
            }

            if (finalRead == "corrupt")
            {
                throw new EventStoreGatewayException(500, "incompatible owner history", reasonCode: StreamReplayReasonCodes.CorruptEvent);
            }

            revoked = finalRead == "denied";
            throw new EventStoreGatewayException(503, "transport failed on final read");
        };
        if (finalRead == "conflict")
        {
            fixture.Gateway.BeforeSubmitAsync = async request =>
            {
                if (request.AggregateId == second.Value)
                {
                    await fixture.ConfirmExternallyAsync(first,
                        EntryStepCorrelation(submit.TimesheetPeriodId, approve.TimesheetPeriodApprovalDecisionId, first));
                }
            };
        }

        var result = await fixture.Commands.ApproveAsync(Context(Approver), approve, Token);

        firstReads.ShouldBe(2);
        result.RecoveryStatus.ShouldBe(finalRead == "conflict"
            ? TimesheetPeriodOperationStatus.Conflict : TimesheetPeriodOperationStatus.Unavailable);
        result.PeriodResult.ShouldBeNull();
        result.EntryResults.Select(item => item.TimeEntryId).ShouldBe(finalRead == "transport" ? [first, second] : [second]);
        (await fixture.EventsAsync(owner)).Length.ShouldBe(4);
        (await fixture.EventsAsync(first.Value)).Length.ShouldBe(finalRead == "conflict" ? 4 : 3);
        (await fixture.EventsAsync(second.Value)).Length.ShouldBe(3);
    }

    [Fact]
    public async Task PendingSubmissionPreventsReviewAdmissionEvenAfterGroupedSubmission()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture(pollingTimeout: TimeSpan.FromMilliseconds(250));
        TimeEntryId first = new("pending-a");
        TimeEntryId second = new("pending-b");
        await fixture.SeedEntryAsync(first);
        await fixture.SeedEntryAsync(second);
        var submit = Submission(first, second);
        fixture.Gateway.InterruptBeforeDispatch = request => request.AggregateId == second.Value;
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        fixture.Gateway.InterruptBeforeDispatch = _ => false;
        fixture.Gateway.Client.ClearReceivedCalls();
        var approval = new ApproveTimesheetPeriod(submit.TimesheetPeriodId, new("block-review"));

        var result = await fixture.Commands.ApproveAsync(Context(Approver), approval, Token);

        result.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        result.BlockingGuidance.ShouldHaveSingleItem().Field.ShouldBe("projectionFreshness");
        result.EntryResults.ShouldBeEmpty();
        fixture.Gateway.Client.ReceivedCalls().ShouldNotContain(call => call.GetArguments().OfType<SubmitCommandRequest>().Any());
        (await fixture.EventsAsync(owner)).Length.ShouldBe(2);
        (await fixture.EventsAsync(first.Value)).Length.ShouldBe(2);
        (await fixture.EventsAsync(second.Value)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task DirectReviewEffectsRequireCompleteSubmissionLiveAuthorityAndLocalSubmissionLineage()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture(pollingTimeout: TimeSpan.FromMilliseconds(250));
        TimeEntryId first = new("receiver-entry-a");
        TimeEntryId second = new("receiver-entry-b");
        await fixture.SeedEntryAsync(first);
        await fixture.SeedEntryAsync(second);
        var submit = Submission(first, second);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        var approval = new ApproveTimesheetPeriod(submit.TimesheetPeriodId, new("receiver-review"));
        var decision = approval.TimesheetPeriodApprovalDecisionId;
        fixture.Gateway.InterruptBeforeDispatch = request => request.CommandType == typeof(CommitTimesheetPeriodEffect).FullName;
        (await fixture.Commands.ApproveAsync(Context(Approver), approval, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        fixture.Gateway.InterruptBeforeDispatch = _ => false;
        var grouped = new CommitTimesheetPeriodEffect(Tenant, Approver, Contributor, submit.TimesheetPeriodId, decision, null, 3);
        var effect = grouped with { EntryId = first, ExpectedSequence = 2 };
        string groupedStep = StepCorrelation(submit.TimesheetPeriodId, decision, "period");
        string entryStep = EntryStepCorrelation(submit.TimesheetPeriodId, decision, first);
        fixture.Gateway.Readback = page => page.AggregateId == second.Value ? HideTail(page, 1) : page;

        await SubmitDirectAsync(fixture, owner, groupedStep, grouped);
        await SubmitDirectAsync(fixture, first.Value, entryStep, effect);
        var summary = (await fixture.Reader.ReadAsync(Context(Approver), submit.TimesheetPeriodId, Token)).Summary.ShouldNotBeNull();
        summary.SubmissionStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        summary.ReviewStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        var unavailableReview = await fixture.Commands.ApproveAsync(Context(Approver), approval, Token);
        unavailableReview.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Unavailable);
        unavailableReview.PeriodResult.ShouldBeNull();
        fixture.Gateway.Readback = page => page;

        bool authorityRevoked = true;
        fixture.Authority.ResolveAsync(Arg.Any<ApprovalAuthorityResolutionRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => authorityRevoked
                ? ApprovalAuthorityResolutionResult.Denied(TimesheetsDenialCategory.InsufficientRole, "private role",
                    new(call.Arg<ApprovalAuthorityResolutionRequest>().Action, ApprovalAuthoritySource.TenantAdministrator,
                        ApprovalAuthorityDecisionState.Denied, "review", "v2", ProjectionFreshnessMetadata.Fresh))
                : ApprovalAuthorityResolutionResult.Allowed(new(call.Arg<ApprovalAuthorityResolutionRequest>().Action,
                    ApprovalAuthoritySource.TenantAdministrator, ApprovalAuthorityDecisionState.Allowed, "review", "v2",
                    ProjectionFreshnessMetadata.Fresh)));
        await SubmitDirectAsync(fixture, owner, groupedStep, grouped);
        (await fixture.EventsAsync(owner)).Length.ShouldBe(3);

        authorityRevoked = false;
        fixture.Gateway.InterruptBeforeDispatch = request => request.AggregateId == first.Value;
        (await fixture.Commands.ApproveAsync(Context(Approver), approval, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        fixture.Gateway.InterruptBeforeDispatch = _ => false;
        (await fixture.EventsAsync(owner)).Length.ShouldBe(4);
        authorityRevoked = true;
        await SubmitDirectAsync(fixture, first.Value, entryStep, effect);
        authorityRevoked = false;

        bool targetRevoked = true;
        fixture.Guard.AuthorizeAsync(Arg.Is<TimesheetsAuthorizationRequest>(request => request.Project != null),
            Arg.Any<CancellationToken>()).Returns(_ => targetRevoked
                ? TimesheetsAuthorizationDecision.Denied("private target") : TimesheetsAuthorizationDecision.Allowed());
        await SubmitDirectAsync(fixture, first.Value, entryStep, effect);
        targetRevoked = false;

        fixture.Gateway.BeforeOwnerState = (_, state) =>
        {
            var cut = state.ShouldBeOfType<DomainServiceCurrentState>();
            var events = cut.Events.ToArray();
            var item = events[^1];
            events[^1] = new(item.Metadata with { CorrelationId = "wrong-submission-step" }, item.Payload, item.Extensions);
            return cut with { Events = events };
        };
        await SubmitDirectAsync(fixture, first.Value, entryStep, effect);
        (await fixture.EventsAsync(first.Value)).Length.ShouldBe(2);
        (await fixture.EventsAsync(second.Value)).Length.ShouldBe(2);
        fixture.Gateway.BeforeOwnerState = (_, state) => state;

        var complete = await fixture.Commands.ApproveAsync(Context(Approver), approval, Token);
        complete.IsCompleted.ShouldBeTrue();
        complete.AuthorityResolution!.SourceAttribution!.PolicyVersion.ShouldBe("v1");
        (await fixture.EventsAsync(owner)).Length.ShouldBe(4);
        foreach (var member in new[] { first, second })
        {
            var events = await fixture.EventsAsync(member.Value);
            events.Length.ShouldBe(3);
            Decode<StoredTimeEntryApproved>(events[^1]).Event.AuthoritySource.PolicyVersion.ShouldBe("v1");
        }
    }

    [Fact]
    public async Task ReviewPlannerUsesOneCutPerEntryAndReceiverReadsFreshEvidence()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("one-cut");
        var submit = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).IsCompleted.ShouldBeTrue();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Summary = await fixture.BuildProjectionAsync(owner, submit);
        int reads = 0;
        fixture.Gateway.Readback = page =>
        {
            if (page.AggregateId == entry.Value)
            {
                reads++;
            }

            return page;
        };
        fixture.Gateway.BeforeSubmitAsync = async request =>
        {
            if (request.CommandType == typeof(AdmitTimesheetPeriodOperation).FullName)
            {
                reads.ShouldBe(1);
                // Invalidate the summary only after the caller has planned from its verified cut.
                await fixture.ConfirmExternallyAsync(entry);
            }
        };

        var result = await fixture.Commands.ApproveAsync(Context(Approver), new(submit.TimesheetPeriodId, new("new-cut")), Token);

        result.IsCompleted.ShouldBeFalse();
        reads.ShouldBe(2);
        (await fixture.EventsAsync(owner)).Length.ShouldBe(2);
        (await fixture.EventsAsync(entry.Value)).Length.ShouldBe(3);
    }

    [Fact]
    public async Task PreSubmittedProofMustNameTheLatestSubmissionAtTheAdmittedCut()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture(pollingTimeout: TimeSpan.FromMilliseconds(250));
        TimeEntryId entry = new("resubmitted-member");
        var submit = Submission(entry);
        await fixture.SeedEntryAsync(entry, preSubmitted: true);
        var old = (await fixture.EventsAsync(entry.Value))[^1];
        await fixture.SeedAsync(entry.Value, [new StoredTimeEntryRejected(new(entry, Approver, Tenant, Start,
            new("earlier-decision"), TimeEntryApprovalState.Rejected,
            new(ApprovalAuthorityAction.EntryRejection, ApprovalAuthoritySource.TenantAdministrator,
                ApprovalAuthorityDecisionState.Allowed, "review", "v1", ProjectionFreshnessMetadata.Fresh),
            TimeEntryApprovalScope.IndividualEntry, new("earlier rejection")))]);
        await fixture.CorrectAndResubmitAsync(entry);
        fixture.Gateway.InterruptBeforeDispatch = request => request.CommandType == typeof(CommitTimesheetPeriodEffect).FullName;
        (await fixture.Commands.SubmitAsync(Context(), submit, Token)).RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Pending);
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        fixture.Gateway.InterruptBeforeDispatch = _ => false;
        var originalAdmission = (await fixture.EventsAsync(owner)).ShouldHaveSingleItem();
        var changed = JsonNode.Parse(originalAdmission.Payload)!.AsObject();
        var stale = changed["Entries"]![0]!["PreSubmitted"]!;
        stale["Sequence"] = old.SequenceNumber;
        stale["MessageId"] = old.MessageId;
        stale["CorrelationId"] = old.CorrelationId;
        stale["CausationId"] = old.CausationId;
        stale["UserId"] = old.UserId;
        stale["Event"] = JsonNode.Parse(old.Payload)!["Event"]!.DeepClone();
        byte[] staleAdmission = JsonSerializer.SerializeToUtf8Bytes(changed);
        fixture.Gateway.Readback = page => page.AggregateId == owner ? page with
        {
            Events = [page.Events[0] with { Payload = staleAdmission }]
        } : page;

        var result = await fixture.Commands.SubmitAsync(Context(), submit, Token);
        result.RecoveryStatus.ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        result.PeriodResult.ShouldBeNull();
        (await fixture.Reader.ReadAsync(Context(), submit.TimesheetPeriodId, Token)).Summary!.SubmissionStatus
            .ShouldBe(TimesheetPeriodOperationStatus.Conflict);
        fixture.Gateway.BeforeOwnerState = (_, state) =>
        {
            var cut = state.ShouldBeOfType<DomainServiceCurrentState>();
            var item = cut.Events[0];
            return cut with { Events = [new(item.Metadata, staleAdmission, item.Extensions)] };
        };
        var grouped = new CommitTimesheetPeriodEffect(Tenant, Contributor, Contributor, submit.TimesheetPeriodId, null, null, 1);
        await SubmitDirectAsync(fixture, owner, StepCorrelation(submit.TimesheetPeriodId, null, "period"), grouped);
        SameEvent((await fixture.EventsAsync(owner)).ShouldHaveSingleItem(), originalAdmission);
        (await fixture.EventsAsync(entry.Value)).Length.ShouldBe(5);
    }

    [Fact]
    public async Task ReadbackPollingStopsOnCallerCancellationWithoutRedispatch()
    {
        using var fixture = new TimesheetPeriodRecoveryFixture();
        TimeEntryId entry = new("cancelled-readback");
        var submit = Submission(entry);
        await fixture.SeedEntryAsync(entry);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        int reads = 0;
        fixture.Gateway.Readback = page =>
        {
            if (page.AggregateId!.StartsWith("period-workflow-", StringComparison.Ordinal))
            {
                reads++;
                cancellation.Cancel();
                return HideTail(page, 0);
            }

            return page;
        };

        await Should.ThrowAsync<OperationCanceledException>(() => fixture.Commands.SubmitAsync(Context(), submit, cancellation.Token));

        reads.ShouldBe(1);
        fixture.Gateway.Client.ReceivedCalls().SelectMany(call => call.GetArguments().OfType<SubmitCommandRequest>())
            .ShouldHaveSingleItem();
        string owner = fixture.Storage.Keys.Single(key => key.Owner.StartsWith("period-workflow-", StringComparison.Ordinal)).Owner;
        (await fixture.EventsAsync(owner)).ShouldHaveSingleItem();
        (await fixture.EventsAsync(entry.Value)).ShouldHaveSingleItem();
    }

    private static StreamReadPage HideTail(StreamReadPage page, int visible)
        => page with
        {
            Events = page.Events.Take(visible).ToArray(),
            Metadata = page.Metadata with { LatestSequence = visible, LastSequenceReturned = visible == 0 ? null : visible, EventCount = visible }
        };

    private static ContractEventEnvelope WithMetadata(ContractEventEnvelope item,
        string? messageId = null, long? sequence = null, int? metadataVersion = null)
    {
        var metadata = item.Metadata;
        return new(new EventMetadata(messageId ?? metadata.MessageId, metadata.AggregateId, metadata.AggregateType,
            metadata.TenantId, metadata.Domain, sequence ?? metadata.SequenceNumber, metadata.GlobalPosition,
            metadata.Timestamp, metadata.CorrelationId, metadata.CausationId, metadata.UserId, metadata.DomainServiceVersion,
            metadata.EventTypeName, metadataVersion ?? metadata.MetadataVersion, metadata.SerializationFormat)
        {
            PayloadVersion = metadata.PayloadVersion
        }, item.Payload, item.Extensions);
    }

    private static async Task SubmitDirectAsync(TimesheetPeriodRecoveryFixture fixture, string owner, string correlation,
        object? effect, Type? commandType = null, int expectedEvents = 0)
    {
        string id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        await fixture.Gateway.Client.SubmitWorkloadCommandAsync(new(id, Tenant.TenantId, "timesheets", owner,
            (commandType ?? typeof(CommitTimesheetPeriodEffect)).FullName!, JsonSerializer.SerializeToElement(effect, JsonSerializerOptions.Web),
            correlation), Token);
        (await fixture.Gateway.Client.GetWorkloadCommandStatusAsync(Tenant.TenantId, id, Token))!.EventCount.ShouldBe(expectedEvents);
    }

    private static Task<TimesheetPeriodApprovalCommandResult> ReviewAsync(TimesheetPeriodRecoveryFixture fixture,
        ApproveTimesheetPeriod approve, RejectTimesheetPeriod? reject)
        => reject is null ? fixture.Commands.ApproveAsync(Context(Approver), approve, Token)
            : fixture.Commands.RejectAsync(Context(Approver), reject, Token);

    private static void SameEvent(EventEnvelope actual, EventEnvelope expected)
    {
        actual.MessageId.ShouldBe(expected.MessageId);
        actual.EventTypeName.ShouldBe(expected.EventTypeName);
        actual.SequenceNumber.ShouldBe(expected.SequenceNumber);
        actual.CorrelationId.ShouldBe(expected.CorrelationId);
        actual.CausationId.ShouldBe(expected.CausationId);
        actual.UserId.ShouldBe(expected.UserId);
        actual.Payload.ShouldBe(expected.Payload);
    }
}
