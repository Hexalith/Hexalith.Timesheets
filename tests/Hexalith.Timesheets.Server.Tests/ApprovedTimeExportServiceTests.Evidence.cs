using System.Text.Json;

using Hexalith.Timesheets.Contracts.Events.Exports;
using Hexalith.Timesheets.Contracts.Events.Rejections;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Policies;
using Hexalith.Timesheets.Contracts.Queries.Reporting;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.ActivityTypes;
using Hexalith.Timesheets.Server.ApprovedTimeLedger;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.Exports;
using Hexalith.Timesheets.Server.Policies;

using Microsoft.Extensions.Time.Testing;

using NSubstitute;

using Shouldly;

namespace Hexalith.Timesheets.Server.Tests;

public sealed partial class ApprovedTimeExportServiceTests
{
    [Fact]
    public void VersionOneReceiptCommandIdentityMatchesFixedVector()
    {
        var filters = new QueryApprovedTimeLedger { BillableState = BillableState.Billable };
        ApprovedTimeExported receipt = new(new("operator-1"), new("tenant-1"), filters,
            RequestedAtUtc(), RequestedAtUtc().AddSeconds(10), "trace-42", new(filters, 1, false, true),
            ApprovedTimeExportFormat.Csv, "approved-time-export.csv.v1", ProjectionFreshnessState.Fresh, 1, new string('a', 64))
        {
            RequestId = "example-request", OutputRowsHashSha256 = new string('b', 64)
        };
        ApprovedTimeExportReceipt.IsValid(receipt with { Tenant = new("sYsTeM") }, out _).ShouldBeFalse();
        ApprovedTimeExportReceipt.HasValidAttribution(receipt with { Tenant = new("tenant-\uD800") }).ShouldBeFalse();
        ApprovedTimeExportReceipt.IsValid(receipt with { Tenant = new("Tenant-1") }, out string canonical).ShouldBeTrue();
        ApprovedTimeExportReceipt.Owner(canonical, receipt).ShouldBe("finance-export-0N206V26ZTKBPYQKGSTFD0ZYFW");
        ApprovedTimeExportReceipt.MessageId(receipt, "01ARZ3NDEKTSV4RRFFQ69G5FAV").ShouldBe("1RKQNGW1VMP7H1BKE9Z41KR6CZ");
    }

    /// <summary>Checks that rejected filters cannot change identity in serialized preview or generation metadata.</summary>
    [Fact]
    public async Task ReceiptRejectsFilterTextThatCannotRoundTripThroughJson()
    {
        var token = TestContext.Current.CancellationToken;
        var reader = new TrackingLedgerReader(Page([Row("entry", ProjectTarget())]));
        var recorder = new TrackingAuditRecorder();
        var service = Service(new SequencedAccessGuard([]), reader, new TrackingHydrator(), recorder);
        var command = Command();
        var valid = command.LedgerQuery;
        const string Invalid = "id-\uD800";
        QueryApprovedTimeLedger[] malformed =
        [
            valid with { Project = new(Invalid) },
            valid with { Work = new(Invalid) },
            valid with { Contributor = new(Invalid) },
            valid with { ActivityTypeId = new(Invalid) },
            valid with { TenantLocalPeriodKey = Invalid },
            valid with { Cursor = Invalid }
        ];
        foreach (var filters in malformed)
        {
            var result = await service.GenerateAsync(Context(), command with { LedgerQuery = filters }, RequestedAtUtc(), token);
            AssertNoDelivery(result);
            var blocked = result.Export!;
            var preview = (await service.PreviewAsync(Context(), new() { LedgerQuery = filters }, RequestedAtUtc(), token))
                .Preview.ShouldNotBeNull();
            preview.Readiness.ShouldBe(ApprovedTimeExportReadinessState.Blocked);
            preview.Scope.ShouldBe(blocked.Scope);
            preview.Audit.ShouldBe(blocked.Audit);
            blocked.Scope.Filters.ShouldBe(valid);
            blocked.Audit.Filters.ShouldBe(valid);
            blocked.Audit.OutputScope.ShouldBe(blocked.Scope);
            JsonSerializer.Serialize(blocked).ShouldNotContain("id-\\uFFFD");
            JsonSerializer.Serialize(preview).ShouldNotContain("id-\\uFFFD");
        }

        reader.Calls.ShouldBe(0);
        recorder.Events.ShouldBeEmpty();
        (await service.GenerateAsync(Context(), command, RequestedAtUtc(), token)).WasGenerated.ShouldBeTrue();
        var receipt = recorder.Events.ShouldHaveSingleItem();
        ApprovedTimeExportReceipt.IsValid(receipt, out _).ShouldBeTrue();
        foreach (var filters in malformed)
        {
            ApprovedTimeExportReceipt.IsValid(receipt with
            {
                Filters = filters,
                OutputScope = receipt.OutputScope with { Filters = filters }
            }, out _).ShouldBeFalse();
        }

        ApprovedTimeExportReceipt.TryGetOwnerTenant(receipt with { Requester = null }, out var ownerTenant).ShouldBeFalse();
        ownerTenant.ShouldBeEmpty();
    }

    /// <summary>Checks that service evaluation and receipt admission reject the same invalid snapshot evidence.</summary>
    /// <param name="fault">The invalid checkpoint, cursor or timestamp to supply.</param>
    [Theory]
    [InlineData("checkpoint")]
    [InlineData("empty-checkpoint")]
    [InlineData("blank-checkpoint")]
    [InlineData("cursor")]
    [InlineData("default-time")]
    public async Task InvalidSnapshotBlocksPreviewAndRecording(string fault)
    {
        var token = TestContext.Current.CancellationToken;
        var page = Page([Row("entry", ProjectTarget())]);
        var recorder = new TrackingAuditRecorder();
        var service = Service(new SequencedAccessGuard([]), new TrackingLedgerReader(page), new TrackingHydrator(), recorder);
        (await service.GenerateAsync(Context(), Command(), RequestedAtUtc(), token)).WasGenerated.ShouldBeTrue();
        var valid = recorder.Events.ShouldHaveSingleItem();
        var invalid = valid.OutputScope with
        {
            LedgerCheckpoint = fault switch
            {
                "checkpoint" => "head-\uD800",
                "empty-checkpoint" => "",
                "blank-checkpoint" => "  ",
                _ => page.ExportSnapshotId
            },
            LedgerCursor = fault == "cursor" ? "v-\uDC00" : page.ProjectionFreshness.Cursor,
            LedgerAsOfUtc = fault == "default-time" ? default(DateTimeOffset) : null
        };
        ApprovedTimeExportReceipt.IsValid(valid with { OutputScope = invalid }, out _).ShouldBeFalse();
        page = page with
        {
            ExportSnapshotId = invalid.LedgerCheckpoint,
            ProjectionFreshness = page.ProjectionFreshness with { Cursor = invalid.LedgerCursor, AsOfUtc = invalid.LedgerAsOfUtc }
        };
        service = Service(new SequencedAccessGuard([]), new TrackingLedgerReader(page), new TrackingHydrator(), recorder);
        (await service.PreviewAsync(Context(), new(), RequestedAtUtc(), token)).Preview!.Readiness
            .ShouldBe(ApprovedTimeExportReadinessState.Blocked);
        AssertNoDelivery(await service.GenerateAsync(Context(), Command(), RequestedAtUtc(), token));
        recorder.Events.ShouldHaveSingleItem();
    }

    /// <summary>Verifies that a custom recorder retains its own tenant naming rules.</summary>
    [Fact]
    public async Task CustomRecorderPreservesTenantOutsideEventStoreNamingRules()
    {
        const string Tenant = "équipe_finance";
        var context = Context() with { Tenant = new(Tenant), CorrelationId = new string('a', 300) };
        var row = Row("entry", ProjectTarget());
        row = row with { ApprovalDecision = row.ApprovalDecision with { Tenant = context.Tenant! } };
        var recorder = new TrackingAuditRecorder();
        var service = Service(new SequencedAccessGuard([]), new TrackingLedgerReader(Page([row])), new TrackingHydrator(),
            recorder, FinanceExportTestPolicy.Configured with
            {
                ExportCommentsAllowedByTenant = new Dictionary<string, bool>(StringComparer.Ordinal) { [Tenant] = true }
            });

        (await service.GenerateAsync(context, Command(), RequestedAtUtc(), TestContext.Current.CancellationToken))
            .WasGenerated.ShouldBeTrue();
        var receipt = recorder.Events.ShouldHaveSingleItem();
        receipt.Tenant.ShouldBe(context.Tenant);
        receipt.CorrelationId.ShouldBe(context.CorrelationId);
        ApprovedTimeExportReceipt.TryGetOwnerTenant(receipt, out _).ShouldBeFalse();
    }

    [Fact]
    public async Task NullLedgerFiltersRespectCancellationAndAuthorizationBeforeReportingInvalidInput()
    {
        var token = TestContext.Current.CancellationToken;
        var context = Context();
        var command = Command() with { RequestId = "retry-key", LedgerQuery = null! };
        var reader = new TrackingLedgerReader(Page([]));
        var recorder = new TrackingAuditRecorder();
        var service = Service(new SequencedAccessGuard([TimesheetsAuthorizationDecision.Denied("No export role.")]),
            reader, new TrackingHydrator(), recorder);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => service.GenerateAsync(context, command, RequestedAtUtc(), cancelled.Token).AsTask());
        (await service.GenerateAsync(context, command, RequestedAtUtc(), token)).Export.ShouldBeNull();
        var blocked = await service.GenerateAsync(context, command, RequestedAtUtc(), token);
        AssertNoDelivery(blocked);
        blocked.Export!.Audit.RequestId.ShouldBe("retry-key");
        var preview = await service.PreviewAsync(context, new() { LedgerQuery = null! }, RequestedAtUtc(), token);
        preview.Preview!.Readiness.ShouldBe(ApprovedTimeExportReadinessState.Blocked);
        reader.Calls.ShouldBe(0);
        recorder.Events.ShouldBeEmpty();
    }

    [Fact]
    public async Task CancellationDuringExportEvaluationPropagatesBeforeDenial()
    {
        using var cancelled = new CancellationTokenSource();
        var guard = Substitute.For<ITimesheetsAccessGuard>();
        guard.AuthorizeAsync(Arg.Any<TimesheetsAuthorizationRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            cancelled.Cancel();
            return ValueTask.FromResult(TimesheetsAuthorizationDecision.Denied("No export role."));
        });
        var reader = new TrackingLedgerReader(Page([]));
        var recorder = new TrackingAuditRecorder();
        var service = new ApprovedTimeExportService(guard, new(guard, reader, new TrackingHydrator()), recorder,
            FinanceExportTestPolicy.Configured);

        await Should.ThrowAsync<OperationCanceledException>(() =>
            service.GenerateAsync(Context(), Command(), RequestedAtUtc(), cancelled.Token).AsTask());
        reader.Calls.ShouldBe(0);
        recorder.Events.ShouldBeEmpty();
    }

    [Fact]
    public async Task ExplicitRequestIdsAreBoundedControlFreeAndWellFormed()
    {
        var token = TestContext.Current.CancellationToken;
        var reader = new TrackingLedgerReader(Page([Row("entry", ProjectTarget())]));
        var recorder = new TrackingAuditRecorder();
        var service = Service(new SequencedAccessGuard([]), reader, new TrackingHydrator(), recorder);
        foreach (var id in new[] { "", "  ", "bad\nkey", "bad\uD800key", "bad\uDC00key", new string('x', 257) })
        {
            var blocked = await service.GenerateAsync(Context(), Command() with { RequestId = id }, RequestedAtUtc(), token);
            AssertNoDelivery(blocked);
            blocked.Export!.Audit.RequestId.ShouldBeNull();
        }
        reader.Calls.ShouldBe(0);
        recorder.Events.ShouldBeEmpty();
        (await service.GenerateAsync(Context(), Command() with { RequestId = new string('x', 256) }, RequestedAtUtc(), token)).WasGenerated.ShouldBeTrue();
        (await service.GenerateAsync(Context(), Command() with { RequestId = "finance-\U0001F4C4" }, RequestedAtUtc(), token)).WasGenerated.ShouldBeTrue();
    }

    [Theory]
    [InlineData(true, true, true, false)]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, false, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, true, true)]
    public async Task PreviewAndSerializedOutputRequireTenantAndIndividualValuePermission(
        bool tenantAllows, bool currentAllows, bool historicalAllows, bool hostAllows)
    {
        TimeEntryComment Comment(string marker, bool allowed) => CommentWithExportDecision(marker, allowed
            ? TimesheetsCommentPolicyDecision.Allowed : TimesheetsCommentPolicyDecision.Excluded);
        ApprovedTimeLedgerRowReadModel row = RowWithCorrections(Comment, currentAllows, historicalAllows);
        TrackingAuditRecorder recorder = new();
        ApprovedTimeExportService service = Service(new SequencedAccessGuard([]), new TrackingLedgerReader(Page([row])),
            new TrackingHydrator(), recorder, FinanceExportTestPolicy.Configured with
            {
                ExportCommentsAllowed = hostAllows,
                ExportCommentsAllowedByTenant = new Dictionary<string, bool> { ["tenant-1"] = tenantAllows }
            });
        CancellationToken token = TestContext.Current.CancellationToken;
        ApprovedTimeExportPreviewReadModel preview = (await service.PreviewAsync(Context(),
            new() { LedgerQuery = Command().LedgerQuery }, RequestedAtUtc(), token)).Preview.ShouldNotBeNull();
        recorder.Events.ShouldBeEmpty();
        preview.Readiness.ShouldBe(ApprovedTimeExportReadinessState.Ready);
        bool currentVisible = hostAllows && tenantAllows && currentAllows;
        bool historyVisible = hostAllows && tenantAllows && historicalAllows;
        preview.CommentExportPolicy.ShouldBe(currentVisible && historyVisible
            ? TimesheetsCommentPolicyDecision.Allowed : TimesheetsCommentPolicyDecision.Excluded);
        (preview.ReadinessDetail == "Comments are permitted for some values only.").ShouldBe(currentVisible != historyVisible);
        JsonSerializer.Serialize(preview).ShouldNotContain("-marker");

        ApprovedTimeExportResult result = await service.GenerateAsync(Context(), Command(), RequestedAtUtc(), token);
        result.WasGenerated.ShouldBeTrue();
        ApprovedTimeExportReadModel export = result.Export.ShouldNotBeNull();
        export.CsvContent.ShouldNotBeNull().Contains("current-marker", StringComparison.Ordinal).ShouldBe(currentVisible);
        string serialized = JsonSerializer.Serialize(export.Rows);
        foreach (string marker in new[] { "current-marker", "approved-new-marker", "rejected-new-marker" })
        {
            serialized.Contains(marker, StringComparison.Ordinal).ShouldBe(currentVisible);
        }
        foreach (string marker in new[] { "approved-old-marker", "rejected-old-marker" })
        {
            serialized.Contains(marker, StringComparison.Ordinal).ShouldBe(historyVisible);
        }
        serialized.ShouldContain("approved-correction-id");
        serialized.ShouldContain("rejected-correction-id");
        serialized.ShouldContain("TimeEntryRecorded");
        JsonSerializer.Serialize(recorder.Events.ShouldHaveSingleItem()).ShouldNotContain("-marker");
    }

    /// <summary>Validates only published export text, including nested values and lineage, before custom recording.</summary>
    [Fact]
    public async Task GenerationChecksUtf16AfterRedactionAndBeforeCustomRecording()
    {
        var row = RowWithCorrections((marker, _) => AllowedExportComment(marker), true, true);
        var correction = row.Correction!;
        var recorder = new TrackingAuditRecorder();
        const string Malformed = "bad\uD800text";

        foreach (var invalid in new[]
        {
            row with { Comment = AllowedExportComment(Malformed) },
            row with { EventLineage = [new(Malformed, 1, default)] },
            row with { Correction = correction with { RejectionReason = new(Malformed) } },
            row with { Correction = correction with
            {
                PreviousValues = correction.PreviousValues with { Comment = AllowedExportComment(Malformed) }
            } }
        })
        {
            var result = await GenerateAsync(invalid);
            AssertNoDelivery(result);
            result.Export!.ReadinessDetail.ShouldBe("Export audit evidence is invalid.");
        }

        recorder.Events.ShouldBeEmpty();
        var excluded = CommentWithExportDecision(Malformed, TimesheetsCommentPolicyDecision.Excluded);
        var redacted = await GenerateAsync(row with
        {
            Comment = excluded,
            Correction = correction with { PreviousValues = correction.PreviousValues with { Comment = excluded } }
        });
        redacted.WasGenerated.ShouldBeTrue();
        var delivered = redacted.Export!.Rows.Single(item => item.TimeEntryId == row.TimeEntryId);
        delivered.Comment.ShouldBeNull();
        delivered.Correction!.PreviousValues.Comment.ShouldBeNull();
        delivered.Correction.CorrectedValues.Comment!.Text.ShouldBe("rejected-new-marker");
        recorder.Events.ShouldHaveSingleItem();

        ValueTask<ApprovedTimeExportResult> GenerateAsync(ApprovedTimeLedgerRowReadModel item)
        {
            var reader = new SequentialPagedLedgerReader(
                [Page([Row("earlier", ProjectTarget())]) with { NextCursor = "next" }, Page([item])]);
            var service = Service(new SequencedAccessGuard([]), reader, new TrackingHydrator(), recorder);
            return service.GenerateAsync(Context(), Command(), RequestedAtUtc(), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task ExportWithholdsPublishedValuesThatStillRequireRedaction()
    {
        var row = RowWithCorrections((marker, allowed) =>
        {
            TimeEntryComment comment = AllowedExportComment(marker);
            return allowed ? comment : new(comment.Text, comment.Policy with
            {
                RedactionRequirement = TimesheetsCommentRedactionRequirement.RequiredBeforeExport
            });
        }, currentAllowed: false, historicalAllowed: true);
        TrackingAuditRecorder recorder = new();
        var service = Service(new SequencedAccessGuard([]), new TrackingLedgerReader(Page([row])),
            new TrackingHydrator(), recorder);
        CancellationToken token = TestContext.Current.CancellationToken;

        var preview = (await service.PreviewAsync(Context(), new(), RequestedAtUtc(), token)).Preview.ShouldNotBeNull();
        preview.Readiness.ShouldBe(ApprovedTimeExportReadinessState.Ready);
        preview.CommentExportPolicy.ShouldBe(TimesheetsCommentPolicyDecision.Excluded);
        preview.ReadinessDetail.ShouldBe("Comments are permitted for some values only.");
        recorder.Events.ShouldBeEmpty();

        var export = (await service.GenerateAsync(Context(), Command(), RequestedAtUtc(), token)).Export.ShouldNotBeNull();
        export.CsvContent.ShouldNotBeNull().ShouldNotContain("current-marker");
        string json = JsonSerializer.Serialize(export.Rows);
        json.ShouldNotContain("current-marker");
        json.ShouldNotContain("approved-new-marker");
        json.ShouldNotContain("rejected-new-marker");
        json.ShouldContain("approved-old-marker");
        json.ShouldContain("rejected-old-marker");
    }

    [Fact]
    public async Task HistoricalScopeRevocationDuringAuditWithholdsTheExport()
    {
        var row = RowWithCorrections((marker, _) => AllowedExportComment(marker), true, true);
        var correction = row.ApprovedCorrection!;
        row = row with
        {
            ApprovedCorrection = correction with
            {
                PreviousValues = correction.PreviousValues with { Target = WorkTarget() }
            }
        };
        bool revoked = false;
        ITimesheetsAccessGuard guard = Substitute.For<ITimesheetsAccessGuard>();
        guard.AuthorizeAsync(Arg.Any<TimesheetsAuthorizationRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var request = call.Arg<TimesheetsAuthorizationRequest>();
            return ValueTask.FromResult(revoked && request.Work?.WorkId == "work-1"
                ? TimesheetsAuthorizationDecision.Denied(TimesheetsDenialCategory.InsufficientRole, "Access denied.")
                : TimesheetsAuthorizationDecision.Allowed());
        });
        IApprovedTimeExportAuditRecorder recorder = Substitute.For<IApprovedTimeExportAuditRecorder>();
        recorder.RecordAcceptedExportAsync(Arg.Any<ApprovedTimeExported>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            revoked = true;
            return ValueTask.FromResult(TimesheetsDomainResult.Success([call.Arg<ApprovedTimeExported>()]));
        });
        var service = Service(guard, new TrackingLedgerReader(Page([row])), new TrackingHydrator(), recorder);

        var result = await service.GenerateAsync(Context(), Command(), RequestedAtUtc(), TestContext.Current.CancellationToken);

        revoked.ShouldBeTrue();
        result.Authorization.DenialCategory.ShouldBe(TimesheetsDenialCategory.InsufficientRole);
        result.Export.ShouldBeNull();
        result.AuditResult.ShouldBeNull();
    }

    [Fact]
    public async Task PreviewSummarizesCorrectionPermissionsWithoutReadingExportLineage()
    {
        var lineage = Substitute.For<IReadOnlyList<TimeEntryEventLineageItem>>();
        var row = RowWithCorrections((marker, allowed) => CommentWithExportDecision(marker,
            allowed ? TimesheetsCommentPolicyDecision.Allowed : TimesheetsCommentPolicyDecision.Excluded),
            currentAllowed: false, historicalAllowed: true) with { EventLineage = lineage };
        var service = Service(new SequencedAccessGuard([]), new TrackingLedgerReader(Page([row])), new TrackingHydrator());
        var preview = (await service.PreviewAsync(Context(), new(), RequestedAtUtc(),
            TestContext.Current.CancellationToken)).Preview.ShouldNotBeNull();
        preview.CommentExportPolicy.ShouldBe(TimesheetsCommentPolicyDecision.Excluded);
        preview.ReadinessDetail.ShouldBe("Comments are permitted for some values only.");
        lineage.ReceivedCalls().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(true, 0)]
    [InlineData(true, 99)]
    [InlineData(false, 2)]
    public async Task DirectQueryRechecksEveryStoredCommentBeforeDisclosure(bool hostAllows, int version)
    {
        TimeEntryComment Comment(string text, bool allowed) => new(text, TimeEntryCommentPolicy.SensitiveDefault with
        {
            ProjectionInclusion = allowed ? TimesheetsCommentPolicyDecision.Excluded : TimesheetsCommentPolicyDecision.Allowed,
            ServerProjectionInclusion = allowed ? TimesheetsCommentPolicyDecision.Allowed : TimesheetsCommentPolicyDecision.Excluded,
            ServerPublicationVersion = version
        });
        ApprovedTimeLedgerRowReadModel row = RowWithCorrections(Comment, true, false);
        ApprovedTimeLedgerQueryService service = new(new SequencedAccessGuard([]), new TrackingLedgerReader(Page([row])),
            new TrackingHydrator(), FinanceExportTestPolicy.Configured with { ProjectionCommentsAllowed = hostAllows });
        ApprovedTimeLedgerQueryResult result = await service.QueryAsync(Context(), Command().LedgerQuery,
            TestContext.Current.CancellationToken);
        string json = JsonSerializer.Serialize(result.Page.ShouldNotBeNull().Items.ShouldHaveSingleItem());
        foreach (string marker in new[] { "current-marker", "approved-new-marker", "rejected-new-marker" })
        {
            json.Contains(marker, StringComparison.Ordinal).ShouldBe(hostAllows && version is 1 or 2);
        }
        json.ShouldNotContain("approved-old-marker");
        json.ShouldNotContain("rejected-old-marker");
        json.ShouldContain("approved-correction-id");
        json.ShouldContain("rejected-correction-id");
    }

    [Theory]
    [InlineData("missing-tenant")]
    [InlineData("wrong-case")]
    [InlineData("missing-retention")]
    [InlineData("missing-sensitivity")]
    public async Task AuthorizedMissingPolicyBlocksBeforeProtectedReads(string fault)
    {
        TimesheetsEvidencePolicyOptions options = fault switch
        {
            "missing-tenant" => FinanceExportTestPolicy.Configured with { ExportCommentsAllowedByTenant = new Dictionary<string, bool>() },
            "wrong-case" => FinanceExportTestPolicy.Configured with
            {
                ExportCommentsAllowedByTenant = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { ["TENANT-1"] = true }
            },
            "missing-retention" => FinanceExportTestPolicy.Configured with { LegalHoldPolicyConfigured = false },
            _ => FinanceExportTestPolicy.Configured with { CommentSensitivityPolicyConfigured = false }
        };
        TrackingLedgerReader reader = new(Page([Row("entry", ProjectTarget())]));
        TrackingAuditRecorder recorder = new();
        ApprovedTimeExportService service = Service(new SequencedAccessGuard([]), reader, new TrackingHydrator(), recorder, options);
        CancellationToken token = TestContext.Current.CancellationToken;
        ApprovedTimeExportPreviewReadModel preview = (await service.PreviewAsync(Context(), new(), RequestedAtUtc(), token)).Preview.ShouldNotBeNull();
        preview.Readiness.ShouldBe(ApprovedTimeExportReadinessState.Blocked);
        preview.CommentExportPolicy.ShouldBe(TimesheetsCommentPolicyDecision.PolicyRequired);
        AssertNoDelivery(await service.GenerateAsync(Context(), Command(), RequestedAtUtc(), token));
        reader.Calls.ShouldBe(0);
        recorder.Events.ShouldBeEmpty();
    }

    /// <summary>Verifies that invalid evidence cannot reach a custom recorder or appear as valid audit metadata.</summary>
    /// <param name="fault">The attribution or timestamp fault to inject.</param>
    [Theory]
    [InlineData("missing-requester")]
    [InlineData("invalid-requester")]
    [InlineData("control-requester")]
    [InlineData("invalid-tenant")]
    [InlineData("control-tenant")]
    [InlineData("null-correlation")]
    [InlineData("empty-correlation")]
    [InlineData("control-correlation")]
    [InlineData("trailing-surrogate")]
    [InlineData("blank-correlation")]
    [InlineData("invalid-correlation")]
    [InlineData("missing-request-time")]
    [InlineData("generation-before-request")]
    public async Task InvalidAuditEvidenceNeverReachesCustomRecorder(string fault)
    {
        var context = fault switch
        {
            "missing-requester" => Context() with { Actor = null },
            "invalid-requester" => Context() with { Actor = new("operator-\uD800") },
            "control-requester" => Context() with { Actor = new("operator\n1") },
            "invalid-tenant" => Context() with { Tenant = new("tenant-\uD800") },
            "control-tenant" => Context() with { Tenant = new("tenant\t1") },
            "null-correlation" => Context() with { CorrelationId = null! },
            "empty-correlation" => Context() with { CorrelationId = "" },
            "control-correlation" => Context() with { CorrelationId = "trace\u0085id" },
            "trailing-surrogate" => Context() with { CorrelationId = "trace\uDC00" },
            "blank-correlation" => Context() with { CorrelationId = " " },
            "invalid-correlation" => Context() with { CorrelationId = "trace\uD800" },
            _ => Context()
        };
        var requested = fault == "missing-request-time" ? default : RequestedAtUtc();
        var clock = new FakeTimeProvider(fault == "generation-before-request" ? requested.AddSeconds(-1) : RequestedAtUtc());
        var guard = new SequencedAccessGuard([]);
        var recorder = new TrackingAuditRecorder();
        var reader = new TrackingLedgerReader(Page([Row("entry", ProjectTarget())]));
        var service = new ApprovedTimeExportService(guard, new(guard, reader, new TrackingHydrator()), recorder,
            FinanceExportTestPolicy.Configured, clock);

        var token = TestContext.Current.CancellationToken;
        var result = await service.GenerateAsync(context, Command(), requested, token);
        AssertNoDelivery(result);
        var blocked = result.Export!;
        blocked.ReadinessDetail.ShouldBe("Export audit evidence is invalid.");
        if (fault != "generation-before-request")
        {
            var preview = (await service.PreviewAsync(context, new() { LedgerQuery = Command().LedgerQuery }, requested, token)).Preview.ShouldNotBeNull();
            preview.Readiness.ShouldBe(ApprovedTimeExportReadinessState.Blocked);
            preview.ReadinessDetail.ShouldBe(blocked.ReadinessDetail);
            preview.Audit.ShouldBe(blocked.Audit);
            reader.Calls.ShouldBe(0);
        }

        if (fault.EndsWith("requester", StringComparison.Ordinal))
        {
            blocked.Audit.Requester.ShouldBeNull();
        }

        if (fault.EndsWith("tenant", StringComparison.Ordinal))
        {
            blocked.Audit.Tenant.ShouldBeNull();
        }

        if (fault.EndsWith("correlation", StringComparison.Ordinal) || fault == "trailing-surrogate")
        {
            blocked.Audit.CorrelationId.ShouldBeEmpty();
        }
        recorder.Events.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("default")]
    [InlineData("in-memory")]
    [InlineData("rejected")]
    [InlineData("no-op")]
    [InlineData("wrong-event")]
    [InlineData("extra-event")]
    [InlineData("mismatch")]
    [InlineData("mismatched-checkpoint")]
    [InlineData("non-utc-request")]
    [InlineData("null-scope")]
    [InlineData("legacy-no-snapshot")]
    [InlineData("legacy-cursor-only")]
    [InlineData("legacy-wrong-cursor")]
    [InlineData("legacy-wrong-snapshot")]
    [InlineData("legacy-missing-checkpoint")]
    [InlineData("non-utc-receipt")]
    [InlineData("non-utc-snapshot")]
    [InlineData("explicit-request-missing-row-hash")]
    [InlineData("missing-cursor")]
    [InlineData("missing-snapshot-time")]
    [InlineData("uncertain")]
    [InlineData("timeout")]
    public async Task UnverifiedAcknowledgementWithholdsAllDelivery(string fault)
    {
        IApprovedTimeExportAuditRecorder recorder = Substitute.For<IApprovedTimeExportAuditRecorder>();
        recorder.RecordAcceptedExportAsync(Arg.Any<ApprovedTimeExported>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                ApprovedTimeExported evidence = call.Arg<ApprovedTimeExported>();
                var scope = evidence.OutputScope;
                TimesheetsDomainResult Legacy(ApprovedTimeExportScope acknowledged)
                    => TimesheetsDomainResult.Success([evidence with { OutputRowsHashSha256 = null, OutputScope = acknowledged }]);

                return ValueTask.FromResult(fault switch
                {
                    "rejected" => TimesheetsDomainResult.Rejection([new(TimesheetsRejectionCode.PolicyDenied, "Rejected", [])]),
                    "wrong-event" => TimesheetsDomainResult.Success([evidence.OutputScope]),
                    "extra-event" => TimesheetsDomainResult.Success([evidence, evidence]),
                    "mismatch" => TimesheetsDomainResult.Success([evidence with { OutputContentHashSha256 = "wrong" }]),
                    "mismatched-checkpoint" => TimesheetsDomainResult.Success([evidence with
                    {
                        OutputScope = evidence.OutputScope with { LedgerCheckpoint = "101" }
                    }]),
                    "non-utc-request" => TimesheetsDomainResult.Success([evidence with
                    {
                        RequestedAtUtc = evidence.RequestedAtUtc.ToOffset(TimeSpan.FromHours(1))
                    }]),
                    "null-scope" => TimesheetsDomainResult.Success([evidence with { OutputScope = null! }]),
                    "legacy-no-snapshot" => Legacy(scope with { LedgerCursor = null, LedgerAsOfUtc = null }),
                    "legacy-cursor-only" => Legacy(scope with { LedgerAsOfUtc = null }),
                    "legacy-wrong-cursor" => Legacy(scope with { LedgerCursor = "101" }),
                    "legacy-wrong-snapshot" => Legacy(scope with { LedgerCursor = null, LedgerAsOfUtc = RequestedAtUtc().AddMinutes(1) }),
                    "legacy-missing-checkpoint" => Legacy(scope with { LedgerCursor = null, LedgerCheckpoint = null }),
                    "non-utc-receipt" => TimesheetsDomainResult.Success([evidence with
                    {
                        GeneratedAtUtc = evidence.GeneratedAtUtc.ToOffset(TimeSpan.FromHours(1))
                    }]),
                    "non-utc-snapshot" => TimesheetsDomainResult.Success([evidence with
                    {
                        OutputScope = evidence.OutputScope with { LedgerAsOfUtc = RequestedAtUtc().ToOffset(TimeSpan.FromHours(1)) }
                    }]),
                    "explicit-request-missing-row-hash" => TimesheetsDomainResult.Success([evidence with { OutputRowsHashSha256 = null }]),
                    "missing-cursor" => TimesheetsDomainResult.Success([evidence with
                    {
                        OutputScope = evidence.OutputScope with { LedgerCursor = null }
                    }]),
                    "missing-snapshot-time" => TimesheetsDomainResult.Success([evidence with
                    {
                        OutputScope = evidence.OutputScope with { LedgerAsOfUtc = null }
                    }]),
                    "uncertain" => throw new TimeoutException(),
                    "timeout" => throw new OperationCanceledException(),
                    _ => TimesheetsDomainResult.NoOp()
                });
            });
        SequencedAccessGuard guard = new([]);
        var page = Page([Row("entry", ProjectTarget())]);
        page = page with { ProjectionFreshness = page.ProjectionFreshness with { AsOfUtc = RequestedAtUtc() } };
        ApprovedTimeExportService service = new(guard, new ApprovedTimeLedgerQueryService(guard,
            new TrackingLedgerReader(page), new TrackingHydrator()),
            fault switch { "default" => null, "in-memory" => new DomainEventApprovedTimeExportAuditRecorder(), _ => recorder },
            FinanceExportTestPolicy.Configured);
        var command = fault == "explicit-request-missing-row-hash" ? Command() with { RequestId = "finance-request" } : Command();
        AssertNoDelivery(await service.GenerateAsync(Context(), command, RequestedAtUtc(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ExportNormalizesRequestInstantsBeforeRecordingAndComparingReceipts()
    {
        DateTimeOffset local = RequestedAtUtc().ToOffset(TimeSpan.FromHours(4));
        TrackingAuditRecorder recorder = new();
        ApprovedTimeExportService service = Service(new SequencedAccessGuard([]),
            new TrackingLedgerReader(Page([Row("entry", ProjectTarget())])), new TrackingHydrator(), recorder);
        CancellationToken token = TestContext.Current.CancellationToken;
        var preview = (await service.PreviewAsync(Context(), new(), local, token)).Preview.ShouldNotBeNull();
        preview.Audit.RequestedAtUtc.Offset.ShouldBe(TimeSpan.Zero);
        ApprovedTimeExportResult result = await service.GenerateAsync(Context(), Command(), local, token);
        result.WasGenerated.ShouldBeTrue();
        var receipt = recorder.Events.ShouldHaveSingleItem();
        receipt.RequestedAtUtc.Offset.ShouldBe(TimeSpan.Zero);
        receipt.GeneratedAtUtc.Offset.ShouldBe(TimeSpan.Zero);
        receipt.RequestedAtUtc.ShouldBe(local);
    }

    /// <summary>Accepts a legacy acknowledgement that retains the checkpoint and snapshot time.</summary>
    /// <param name="passThroughScope">Whether the recorder passes through the scope or reconstructs it.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyCustomRecorderCanAcknowledgeAnExportWithoutNewReceiptFields(bool passThroughScope)
    {
        var recorder = Substitute.For<IApprovedTimeExportAuditRecorder>();
        recorder.RecordAcceptedExportAsync(Arg.Any<ApprovedTimeExported>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var evidence = call.Arg<ApprovedTimeExported>();
            var scope = passThroughScope ? evidence.OutputScope : new ApprovedTimeExportScope(evidence.Filters, evidence.RowCount,
                evidence.OutputScope.IncludesSupersededRows, evidence.OutputScope.CurrentRowsOnly)
                {
                    LedgerCheckpoint = evidence.OutputScope.LedgerCheckpoint,
                    LedgerAsOfUtc = evidence.OutputScope.LedgerAsOfUtc
                };
            var receipt = new ApprovedTimeExported(evidence.Requester, evidence.Tenant, evidence.Filters,
                evidence.RequestedAtUtc, evidence.GeneratedAtUtc, evidence.CorrelationId, scope, evidence.Format,
                evidence.FormatVersion, evidence.FreshnessState, evidence.RowCount, evidence.OutputContentHashSha256);
            return ValueTask.FromResult(TimesheetsDomainResult.Success([receipt]));
        });
        var guard = new SequencedAccessGuard([]);
        var reader = new TrackingLedgerReader(Page([Row("entry", ProjectTarget())]) with
        {
            ProjectionFreshness = ProjectionFreshnessMetadata.Fresh with { Cursor = "ledger-head", AsOfUtc = RequestedAtUtc() }
        });
        var service = new ApprovedTimeExportService(guard, new(guard, reader, new TrackingHydrator()), recorder,
            FinanceExportTestPolicy.Configured);

        var result = await service.GenerateAsync(Context(), Command(), RequestedAtUtc(), TestContext.Current.CancellationToken);
        result.WasGenerated.ShouldBeTrue();
        result.Export!.Audit.OutputRowsHashSha256.ShouldBeNull();
        result.Export.Audit.OutputScope.LedgerCursor.ShouldBe(passThroughScope ? "ledger-head" : null);
        result.Export.Audit.OutputScope.LedgerAsOfUtc.ShouldBe(RequestedAtUtc());
        result.Export.Audit.OutputScope.LedgerCheckpoint.ShouldBe("fixture-snapshot");
        result.Export.Scope.LedgerAsOfUtc.ShouldBe(RequestedAtUtc());
        result.Export.Scope.LedgerCursor.ShouldBe("ledger-head");
    }

    [Theory]
    [InlineData("approval-tenant")]
    [InlineData("approval-entry")]
    [InlineData("approval-state")]
    [InlineData("approved-correction-tenant")]
    [InlineData("approved-correction-entry")]
    [InlineData("correction-tenant")]
    [InlineData("correction-entry")]
    public async Task ContradictoryOwnerEvidenceIsOpaqueBeforeHydration(string contradiction)
    {
        var row = RowWithCorrections((marker, _) => AllowedExportComment(marker), true, true);
        row = contradiction switch
        {
            "approval-tenant" => row with { ApprovalDecision = row.ApprovalDecision with { Tenant = new("other") } },
            "approval-entry" => row with { ApprovalDecision = row.ApprovalDecision with { TimeEntryId = new("other") } },
            "approval-state" => row with { ApprovalDecision = row.ApprovalDecision with { ApprovalState = TimeEntryApprovalState.Rejected } },
            "approved-correction-tenant" => row with { ApprovedCorrection = row.ApprovedCorrection! with { Tenant = new("other") } },
            "approved-correction-entry" => row with { ApprovedCorrection = row.ApprovedCorrection! with { TimeEntryId = new("other") } },
            "correction-tenant" => row with { Correction = row.Correction! with { Tenant = new("other") } },
            _ => row with { Correction = row.Correction! with { TimeEntryId = new("other") } }
        };
        TrackingHydrator hydrator = new();
        var ledger = new ApprovedTimeLedgerQueryService(new SequencedAccessGuard([]), new TrackingLedgerReader(Page([row])), hydrator);
        var result = await ledger.QueryAsync(Context(), Command().LedgerQuery, TestContext.Current.CancellationToken);
        result.Authorization.IsAuthorized.ShouldBeFalse();
        result.Page.ShouldBeNull();
        hydrator.Calls.ShouldBe(0);
    }

    [Theory]
    [InlineData(TimesheetsDenialCategory.None, null)]
    [InlineData(TimesheetsDenialCategory.InsufficientRole, "approved-previous")]
    [InlineData(TimesheetsDenialCategory.InsufficientRole, "approved-corrected")]
    [InlineData(TimesheetsDenialCategory.CrossTenantTarget, "rejected-previous")]
    [InlineData(TimesheetsDenialCategory.CrossTenantTarget, "rejected-corrected")]
    public async Task LedgerChecksDistinctHistoricalTargetAndContributorScopes(
        TimesheetsDenialCategory denial, string? deniedContributor)
    {
        var row = RowWithCorrections((marker, _) => AllowedExportComment(marker), true, true);
        var approved = row.ApprovedCorrection!;
        var rejected = row.Correction!;
        row = row with
        {
            ApprovedCorrection = approved with
            {
                PreviousValues = approved.PreviousValues with { Target = WorkTarget(), Contributor = new("approved-previous") },
                CorrectedValues = approved.CorrectedValues with { Target = WorkTarget(), Contributor = new("approved-corrected") }
            },
            Correction = rejected with
            {
                PreviousValues = rejected.PreviousValues with { Target = WorkTarget(), Contributor = new("rejected-previous") },
                CorrectedValues = rejected.CorrectedValues with { Target = WorkTarget(), Contributor = new("rejected-corrected") }
            }
        };
        List<TimesheetsAuthorizationRequest> requests = [];
        ITimesheetsAccessGuard guard = Substitute.For<ITimesheetsAccessGuard>();
        guard.AuthorizeAsync(Arg.Any<TimesheetsAuthorizationRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var request = call.Arg<TimesheetsAuthorizationRequest>();
            requests.Add(request);
            return ValueTask.FromResult(request.Work?.WorkId == "work-1" && request.Contributor?.PartyId == deniedContributor
                ? TimesheetsAuthorizationDecision.Denied(denial, "History withheld.") : TimesheetsAuthorizationDecision.Allowed());
        });
        TrackingHydrator hydrator = new();
        var ledger = new ApprovedTimeLedgerQueryService(guard, new TrackingLedgerReader(Page([row])), hydrator);
        var result = await ledger.QueryAsync(Context(), Command().LedgerQuery, TestContext.Current.CancellationToken);
        switch (denial)
        {
            case TimesheetsDenialCategory.None:
                result.Page.ShouldNotBeNull().Items.ShouldHaveSingleItem();
                requests.Where(request => request.Work?.WorkId == "work-1").Select(request => request.Contributor?.PartyId)
                    .ShouldBe(["approved-previous", "approved-corrected", "rejected-previous", "rejected-corrected"], ignoreOrder: true);
                hydrator.Calls.ShouldBe(1);
                break;
            case TimesheetsDenialCategory.InsufficientRole:
                result.Page.ShouldNotBeNull().Items.ShouldBeEmpty();
                hydrator.Calls.ShouldBe(0);
                break;
            default:
                result.Page.ShouldBeNull();
                hydrator.Calls.ShouldBe(0);
                break;
        }
    }

    [Fact]
    public async Task CallerCancellationDuringAcknowledgementPropagates()
    {
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        IApprovedTimeExportAuditRecorder recorder = Substitute.For<IApprovedTimeExportAuditRecorder>();
        recorder.RecordAcceptedExportAsync(Arg.Any<ApprovedTimeExported>(), cancellation.Token)
            .Returns(call =>
            {
                cancellation.Cancel();
                return ValueTask.FromResult(TimesheetsDomainResult.Success([call.Arg<ApprovedTimeExported>()]));
            });
        ApprovedTimeExportService service = Service(new SequencedAccessGuard([]),
            new TrackingLedgerReader(Page([Row("entry", ProjectTarget())])), new TrackingHydrator(), recorder);
        await Should.ThrowAsync<OperationCanceledException>(() =>
            service.GenerateAsync(Context(), Command(), RequestedAtUtc(), cancellation.Token).AsTask());
    }

    private static void AssertNoDelivery(ApprovedTimeExportResult result)
    {
        result.WasGenerated.ShouldBeFalse();
        ApprovedTimeExportReadModel blocked = result.Export.ShouldNotBeNull();
        blocked.Readiness.ShouldBe(ApprovedTimeExportReadinessState.Blocked);
        result.AuditResult.ShouldBeNull();
        blocked.ReadinessDetail.ShouldNotBeNullOrWhiteSpace();
        blocked.Audit.BlockedReason.ShouldBe(blocked.ReadinessDetail);
        blocked.Audit.GeneratedAtUtc.ShouldBeNull();
        blocked.Audit.OutputRowsHashSha256.ShouldBeNull();
        blocked.Rows.ShouldBeEmpty();
        blocked.Scope.RowCount.ShouldBe(0);
        blocked.CsvContent.ShouldBeNull();
        blocked.Audit.OutputContentHashSha256.ShouldBeNull();
        blocked.Audit.RowCount.ShouldBe(0);
    }

    private static ApprovedTimeLedgerRowReadModel RowWithCorrections(
        Func<string, bool, TimeEntryComment> comment, bool currentAllowed, bool historicalAllowed)
    {
        ApprovedTimeLedgerRowReadModel row = Row("entry", ProjectTarget());
        TimeEntryCorrectionValues values = new(row.Target, row.Contributor, row.ActivityTypeId, row.ServiceDate,
            row.DurationMinutes, row.BillableState, row.ContributorCategory, null);
        return row with
        {
            Comment = comment("current-marker", currentAllowed),
            ApprovedCorrection = new(row.TimeEntryId, new("approved-correction-id"), row.Contributor, new("tenant-1"),
                RequestedAtUtc(), new("duration"), new("approval"), TimeEntryApprovalScope.IndividualEntry,
                values with { Comment = comment("approved-old-marker", historicalAllowed) },
                values with { Comment = comment("approved-new-marker", currentAllowed) },
                TimeEntryApprovalState.Approved, TimeEntryCorrectionState.Corrected),
            Correction = new(row.TimeEntryId, new("rejected-correction-id"), row.Contributor, new("tenant-1"),
                RequestedAtUtc(), new("duration"), new("rejection"),
                values with { Comment = comment("rejected-old-marker", historicalAllowed) },
                values with { Comment = comment("rejected-new-marker", currentAllowed) },
                TimeEntryCorrectionState.Corrected)
        };
    }
}
