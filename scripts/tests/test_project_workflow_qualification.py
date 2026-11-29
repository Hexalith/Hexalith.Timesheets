"""Stub-server unit tests for scripts/qualify_project_workflow.py."""

from __future__ import annotations

import base64
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import io
import json
from pathlib import Path
import sys
import tempfile
import threading
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import qualify_project_workflow as cli


def _make_ledger_rows(
    entry_id: str,
    project_id: str,
    contributor_id: str,
    approver_id: str,
    tenant_id: str,
    activity_type_id: str,
    *,
    current_minutes: int = 75,
    original_minutes: int = 60,
    include_superseded: bool = True,
    disclose_comment: str | None = None,
    disclose_approved_corr_prev_comment: str | None = None,
    disclose_approved_corr_next_comment: str | None = None,
    disclose_prior_corr_comment: str | None = None,
    lineage_ordinals: list[int] | None = None,
    approval_state: str = "Approved",
) -> list[dict]:
    ordinals = lineage_ordinals if lineage_ordinals is not None else [1, 2, 3, 4]
    event_names = {
        1: "TimeEntryRecorded",
        2: "TimeEntrySubmitted",
        3: "TimeEntryApproved",
        4: "TimeEntryApprovedCorrected",
    }
    lineage = [
        {
            "eventName": event_names.get(o, f"Event{o}"),
            "ordinal": o,
            "sourceAuthority": "TimesheetsDomainEvents",
        }
        for o in ordinals
    ]
    approval = {
        "timeEntryId": {"value": entry_id},
        "timeEntryApprovalDecisionId": {"value": "dec-1"},
        "approver": {"partyId": approver_id},
        "tenant": {"tenantId": tenant_id},
        "decidedAtUtc": "2026-11-29T10:00:03Z",
        "approvalState": approval_state,
        "approvalScope": "IndividualEntry",
        "authoritySource": {
            "action": "EntryApproval",
            "source": "ProjectApprover",
            "decisionState": "Allowed",
            "policyKey": "project-workflow-approver",
            "policyVersion": "v1",
            "freshness": {"state": "Fresh"},
        },
        "reason": None,
    }
    approved_correction = {
        "timeEntryId": {"value": entry_id},
        "timeEntryCorrectionId": {"value": "cor-1"},
        "correctedBy": {"partyId": approver_id},
        "tenant": {"tenantId": tenant_id},
        "correctedAtUtc": "2026-11-29T10:00:04Z",
        "reason": {"value": "Sensitive correction reason SECRET-NOTE-99"},
        "sourceApprovalDecisionId": {"value": "dec-1"},
        "sourceApprovalScope": "IndividualEntry",
        "previousValues": {
            "contributor": {"partyId": contributor_id},
            "target": {"targetKind": "Project", "targetId": project_id},
            "serviceDate": "2026-11-28",
            "durationMinutes": original_minutes,
            "activityTypeId": {"value": activity_type_id},
            "activityTypeScope": "Tenant",
            "billableState": "Billable",
            "contributorCategory": "Employee",
            "comment": {"text": disclose_approved_corr_prev_comment} if disclose_approved_corr_prev_comment else None,
        },
        "correctedValues": {
            "contributor": {"partyId": contributor_id},
            "target": {"targetKind": "Project", "targetId": project_id},
            "serviceDate": "2026-11-28",
            "durationMinutes": current_minutes,
            "activityTypeId": {"value": activity_type_id},
            "activityTypeScope": "Tenant",
            "billableState": "Billable",
            "contributorCategory": "Employee",
            "comment": {"text": disclose_approved_corr_next_comment} if disclose_approved_corr_next_comment else None,
        },
        "approvalState": "Approved",
        "correctionState": "Corrected",
    }
    prior_correction = None
    if disclose_prior_corr_comment is not None:
        prior_correction = {
            "timeEntryId": {"value": entry_id},
            "timeEntryCorrectionId": {"value": "pre-cor-1"},
            "correctedBy": {"partyId": contributor_id},
            "tenant": {"tenantId": tenant_id},
            "correctedAtUtc": "2026-11-29T09:59:00Z",
            "rejectionReason": {"value": "Prior rejection reason"},
            "rejectionDecisionId": {"value": "rej-1"},
            "previousValues": {
                "contributor": {"partyId": contributor_id},
                "target": {"targetKind": "Project", "targetId": project_id},
                "serviceDate": "2026-11-28",
                "durationMinutes": original_minutes,
                "activityTypeId": {"value": activity_type_id},
                "activityTypeScope": "Tenant",
                "billableState": "Billable",
                "contributorCategory": "Employee",
                "comment": {"text": disclose_prior_corr_comment},
            },
            "correctedValues": {
                "contributor": {"partyId": contributor_id},
                "target": {"targetKind": "Project", "targetId": project_id},
                "serviceDate": "2026-11-28",
                "durationMinutes": original_minutes,
                "activityTypeId": {"value": activity_type_id},
                "activityTypeScope": "Tenant",
                "billableState": "Billable",
                "contributorCategory": "Employee",
                "comment": None,
            },
            "correctionState": "Corrected",
        }

    current_row = {
        "timeEntryId": {"value": entry_id},
        "contributor": {"partyId": contributor_id},
        "target": {"targetKind": "Project", "targetId": project_id},
        "serviceDate": "2026-11-28",
        "durationMinutes": current_minutes,
        "activityTypeId": {"value": activity_type_id},
        "activityTypeScope": "Tenant",
        "billableState": "Billable",
        "contributorCategory": "Employee",
        "approvalDecision": approval,
        "lockEvidence": {
            "lockState": "LockedFromDirectEdit",
            "sourceApprovalDecisionId": {"value": "dec-1"},
            "sourceApprovalScope": "IndividualEntry",
            "lockedBy": {"partyId": approver_id},
            "lockedAtUtc": "2026-11-29T10:00:03Z",
            "explanation": "Approved entries are locked from direct edits.",
        },
        "rowState": "Current",
        "projectionFreshness": {"state": "Fresh"},
        "approvedCorrection": approved_correction,
        "correction": prior_correction,
        "eventLineage": lineage,
        "commentProjectionState": "Excluded",
        "comment": {"text": disclose_comment} if disclose_comment else None,
    }
    superseded_row = {
        **current_row,
        "durationMinutes": original_minutes,
        "lockEvidence": {
            "lockState": "SupersededLocked",
            "sourceApprovalDecisionId": None,
            "sourceApprovalScope": "Unknown",
            "lockedBy": None,
            "lockedAtUtc": None,
            "explanation": "Superseded entries are locked from direct edits.",
        },
        "rowState": "Superseded",
        "comment": None,
    }
    return [current_row, superseded_row] if include_superseded else [current_row]


class _StubState:
    def __init__(self) -> None:
        self.calls: list[tuple[str, str]] = []
        self.rebuild_actions: list[int] = []
        self.rebuild_owners: list[str] = []
        self.process_commands_seen: list[str] = []
        self.sdk_assertions_seen: list[str] = []
        self.generation: int = 1
        self.stage_marker: str = "pre_restart"
        self.capture_503_once: bool = False
        self.capture_504: bool = False
        self.redirect_capture: bool = False
        self.transient_ledger_404_count: int = 0
        self.paginate_ledger: bool = False
        self.cursor_cycle: bool = False
        self.drift_after_restart: bool = False
        self.drift_after_rebuild: bool = False
        self.sdk_query_mismatch: bool = False
        self.keep_snapshot_id_unchanged_after_rebuild: bool = False
        self.omit_snapshot_id_stage: str | None = None
        self.stale_sdk_snapshot_after_rebuild: bool = False
        self.leak_second_tenant_read: bool = False
        self.leak_second_tenant_write: bool = False
        self.leak_second_tenant_sdk_query: bool = False
        self.leak_second_tenant_sdk_query_metadata: bool = False
        self.leak_second_tenant_sdk_process: bool = False
        self.leak_second_tenant_sdk_process_state: bool = False
        self.duplicate_sdk_denial_route: str | None = None
        self.reject_rebuild_phase: int | None = None
        self.commit_wrong_phase: bool = False
        self.disclose_comment_text: str | None = None
        self.disclose_approved_corr_prev_comment: str | None = None
        self.disclose_approved_corr_next_comment: str | None = None
        self.disclose_prior_corr_comment: str | None = None
        self.require_sign_hook_binding: bool = False


def _start_stub_server(state: _StubState, *, contributor_tok: str, approver_tok: str, second_tok: str):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, format, *args):  # noqa: A002
            return

        def _read_json(self) -> dict:
            length = int(self.headers.get("Content-Length", "0"))
            raw = self.rfile.read(length) if length > 0 else b"{}"
            return json.loads(raw.decode("utf-8"))

        def _send(self, code: int, body: bytes = b"", extra_headers: dict[str, str] | None = None):
            self.send_response(code)
            if body:
                self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            for k, v in (extra_headers or {}).items():
                self.send_header(k, v)
            self.end_headers()
            if body:
                self.wfile.write(body)

        def do_POST(self):  # noqa: N802
            auth = self.headers.get("Authorization", "")
            state.calls.append(("POST", self.path))
            payload = self._read_json()

            if self.path == "/__control/set-stage":
                state.stage_marker = payload["stage"]
                if payload["stage"] == "post_restart" and state.keep_snapshot_id_unchanged_after_rebuild:
                    state.generation += 1
                elif payload["stage"] == "post_rebuild" and not state.keep_snapshot_id_unchanged_after_rebuild:
                    state.generation += 1
                self._send(204)
                return

            # Shared rebuild endpoint enforcing real DomainSharedProjectionRebuildResponse
            if self.path == "/project/rebuild/shared/v1":
                action = payload.get("action")
                identity = payload.get("identity", {})
                if payload.get("version") != 1 or identity.get("projectionType") != "approved-time-ledger":
                    self._send(400, b'{"status":3}')
                    return
                if state.reject_rebuild_phase is not None and action == state.reject_rebuild_phase:
                    self._send(
                        200,
                        json.dumps(
                            {
                                "version": 1,
                                "phase": 0,
                                "status": 3,
                                "acceptedAggregateCount": 0,
                                "inventoryFingerprint": "",
                                "batchFingerprint": None,
                                "reasonCode": "rebuild_rejected",
                            }
                        ).encode("utf-8"),
                    )
                    return
                state.rebuild_actions.append(action)
                if action == 1:
                    state.rebuild_owners.append(str(payload.get("aggregateId")))
                phase_map = {0: 0, 1: 0, 2: 1, 3: 2, 4: 3}
                resp_phase = phase_map.get(action, 0)
                if action == 4:
                    if state.commit_wrong_phase:
                        resp_phase = 2
                    else:
                        if not state.keep_snapshot_id_unchanged_after_rebuild:
                            state.generation += 1
                        state.stage_marker = "post_rebuild"
                body = json.dumps(
                    {
                        "version": 1,
                        "phase": resp_phase,
                        "status": 0,
                        "acceptedAggregateCount": len(state.rebuild_owners),
                        "inventoryFingerprint": payload.get("expectedInventoryFingerprint")
                        or payload.get("captureInventoryFingerprint")
                        or "v1:stub",
                        "batchFingerprint": "v1:batch-stub" if action in (3, 4) else None,
                        "reasonCode": None,
                    }
                ).encode("utf-8")
                self._send(200, body)
                return

            # SDK /query enforcing real QueryCallerAuthority and per-envelope assertion binding
            if self.path == "/query":
                authority = payload.get("callerAuthority") or {}
                if (
                    authority.get("origin") != "authenticated-caller"
                    or "roles" not in authority
                    or "permissions" not in authority
                    or "subject" in authority
                    or "scopes" in authority
                ):
                    self._send(400, b'{"success":false}')
                    return
                assertion = self.headers.get("X-Hexalith-Workload-Assertion", "")
                state.sdk_assertions_seen.append(assertion)
                if state.require_sign_hook_binding:
                    expected_prefix = f"signed:domain-service:query:{payload.get('tenantId')}:{payload.get('correlationId')}"
                    if assertion != expected_prefix:
                        self._send(403)
                        return

                tenant = payload.get("tenantId")
                if tenant == "tenant-two":
                    if state.duplicate_sdk_denial_route == "/query":
                        self._send(200, b'{"success":false,"metadata":{"warning":"SECRET-LEAK-DATA"},"metadata":null}')
                        return
                    denial = {"success": False, "payloadBytes": None, "errorMessage": "Forbidden"}
                    if state.leak_second_tenant_sdk_query:
                        denial = {"success": True, "payload": {"items": [{"leaked": "SECRET-LEAK-DATA"}]}}
                    elif state.leak_second_tenant_sdk_query_metadata:
                        denial["metadata"] = {"warning": "SECRET-LEAK-DATA"}
                    self._send(200, json.dumps(denial).encode("utf-8"))
                    return
                inner = json.loads(base64.b64decode(payload["payload"]).decode("utf-8"))
                if "timeEntryId" in inner:
                    self._send(400, b'{"success":false}')
                    return
                paging = payload.get("paging") or {}
                cursor = paging.get("cursor") or inner.get("cursor")
                page = self._build_page(
                    include_superseded=bool(inner.get("includeSupersededRows")),
                    cursor=cursor,
                    is_sdk=True,
                )
                outer = {
                    "success": True,
                    "payloadBytes": base64.b64encode(json.dumps(page).encode("utf-8")).decode("ascii"),
                }
                self._send(200, json.dumps(outer).encode("utf-8"))
                return

            # SDK /process enforcing all four Project commands + EventStoreGatewayVerifiedOrigin extensions
            if self.path == "/process":
                cmd = payload.get("command", {})
                extensions = cmd.get("extensions") or {}
                if (
                    extensions.get("eventstore:verified-origin") != "timesheets"
                    or not extensions.get("eventstore:verified-actor")
                ):
                    self._send(400, b'{"error":"missing verified origin"}')
                    return
                raw_inner = json.loads(base64.b64decode(cmd.get("payload", "")).decode("utf-8"))
                if not isinstance(raw_inner, dict) or "command" not in raw_inner or "tenant" not in raw_inner or "actor" not in raw_inner:
                    self._send(400, b'{"error":"invalid intent payload"}')
                    return
                cmd_type = str(cmd.get("commandType", ""))
                if cmd_type.endswith(".CommitProjectTimeEntryRecord"):
                    capture_id = raw_inner["command"]["timeEntryId"]["value"]
                    if cmd.get("aggregateId") != capture_id:
                        self._send(400)
                        return
                state.process_commands_seen.append(cmd_type)
                if state.require_sign_hook_binding:
                    assertion = self.headers.get("X-Hexalith-Workload-Assertion", "")
                    expected = f"signed:domain-service:process:{cmd.get('tenantId')}:{cmd.get('messageId')}"
                    if assertion != expected:
                        self._send(403)
                        return
                result = {"isRejection": False, "events": [], "resultPayload": None}
                if cmd.get("tenantId") == "tenant-two":
                    if state.duplicate_sdk_denial_route == "/process":
                        self._send(200, b'{"isRejection":false,"events":[],"resultPayload":"SECRET-LEAK-DATA","resultPayload":null}')
                        return
                    if state.leak_second_tenant_sdk_process:
                        result["events"] = [{"eventTypeName": "LeakedEvent"}]
                    if state.leak_second_tenant_sdk_process_state:
                        result["postCommandStateJson"] = "SECRET-LEAK-DATA"
                self._send(200, json.dumps(result).encode("utf-8"))
                return

            # Human routes
            if auth == f"Bearer {second_tok}":
                if self.path.endswith("/submit") and "submissionScope" not in payload:
                    self._send(400, b'{"error":"missing submissionScope"}')
                    return
                if self.path == "/api/timesheets/approved-ledger":
                    if state.leak_second_tenant_read:
                        self._send(404, b'{"error":"LEAKED-BODY-SECRET"}')
                    else:
                        self._send(404)
                    return
                if state.leak_second_tenant_write:
                    self._send(204)
                else:
                    self._send(404)
                return

            if self.path == "/api/timesheets/time-entries":
                if state.redirect_capture:
                    self._send(302, b"", {"Location": "https://evil.example/steal"})
                    return
                if state.capture_504:
                    self._send(504)
                    return
                if state.capture_503_once:
                    state.capture_503_once = False
                    self._send(503, b"", {"Retry-After": "0"})
                    return
                if auth == f"Bearer {contributor_tok}" and self.headers.get("Idempotency-Key"):
                    self._send(204)
                    return
                self._send(404)
                return

            if self.path.endswith("/submit"):
                if (
                    auth == f"Bearer {contributor_tok}"
                    and self.headers.get("Idempotency-Key")
                    and payload.get("submissionScope") == "SelectedEntries"
                    and "scope" not in payload
                ):
                    self._send(204)
                    return
                self._send(404)
                return

            if self.path.endswith("/approve") or self.path.endswith("/corrections"):
                if auth == f"Bearer {approver_tok}" and self.headers.get("Idempotency-Key"):
                    self._send(204)
                    return
                self._send(404)
                return

            if self.path == "/api/timesheets/approved-ledger":
                if auth not in (f"Bearer {approver_tok}", f"Bearer {contributor_tok}"):
                    self._send(404)
                    return
                if "timeEntryId" in payload:
                    self._send(400, b'{"error":"unsupported timeEntryId filter"}')
                    return
                if state.transient_ledger_404_count > 0:
                    state.transient_ledger_404_count -= 1
                    self._send(404)
                    return
                page = self._build_page(
                    include_superseded=bool(payload.get("includeSupersededRows")),
                    cursor=payload.get("cursor"),
                    is_sdk=False,
                )
                self._send(200, json.dumps(page).encode("utf-8"))
                return

            self._send(404)

        def _build_page(self, *, include_superseded: bool, cursor: str | None, is_sdk: bool) -> dict:
            if state.cursor_cycle:
                return {
                    "items": [],
                    "nextCursor": "repeat-cursor",
                    "projectionFreshness": {"state": "Fresh"},
                    "canUseForExport": True,
                    "exportReadinessDetail": "Ready",
                    "exportSnapshotId": f"snap-gen-{state.generation}",
                }
            if state.paginate_ledger and cursor is None:
                other_rows = _make_ledger_rows(
                    entry_id="other-entry-page-1",
                    project_id="project-68",
                    contributor_id="alice.contributor@example.invalid",
                    approver_id="bob.approver@example.invalid",
                    tenant_id="tenant-one",
                    activity_type_id="activity-68",
                    include_superseded=False,
                )
                return {
                    "items": other_rows,
                    "nextCursor": "page-2-cursor",
                    "projectionFreshness": {"state": "Fresh"},
                    "canUseForExport": True,
                    "exportReadinessDetail": "Ready",
                    "exportSnapshotId": f"snap-gen-{state.generation}",
                }

            current_minutes = 75
            lineage_ordinals = [1, 2, 3, 4]
            if state.drift_after_restart and state.stage_marker == "post_restart":
                current_minutes = 99
            if state.drift_after_rebuild and state.stage_marker == "post_rebuild":
                lineage_ordinals = [1, 2, 3]
            if is_sdk and state.sdk_query_mismatch:
                current_minutes = 88
            generation = state.generation
            if is_sdk and state.stale_sdk_snapshot_after_rebuild and state.stage_marker == "post_rebuild":
                generation -= 1
            rows = _make_ledger_rows(
                entry_id="entry-68",
                project_id="project-68",
                contributor_id="alice.contributor@example.invalid",
                approver_id="bob.approver@example.invalid",
                tenant_id="tenant-one",
                activity_type_id="activity-68",
                current_minutes=current_minutes,
                include_superseded=include_superseded,
                disclose_comment=state.disclose_comment_text,
                disclose_approved_corr_prev_comment=state.disclose_approved_corr_prev_comment,
                disclose_approved_corr_next_comment=state.disclose_approved_corr_next_comment,
                disclose_prior_corr_comment=state.disclose_prior_corr_comment,
                lineage_ordinals=lineage_ordinals,
            )
            return {
                "items": rows,
                "nextCursor": None,
                "projectionFreshness": {"state": "Fresh"},
                "canUseForExport": True,
                "exportReadinessDetail": "Ready",
                "exportSnapshotId": (
                    None if state.omit_snapshot_id_stage == state.stage_marker
                    else f"snap-gen-{generation}"
                ),
            }

    server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    return server, thread


class QualifyProjectWorkflowTests(unittest.TestCase):
    CONTRIB_TOKEN = "tok-contributor-secret-xyz-111"
    APPROVER_TOKEN = "tok-approver-secret-xyz-222"
    SECOND_TOKEN = "tok-second-tenant-secret-xyz-333"
    SDK_QUERY_ASSERTION = "assertion-sdk-query-secret-444"
    SECOND_SDK_QUERY_ASSERTION = "assertion-second-sdk-query-secret-445"
    SDK_PROCESS_ASSERTION = "assertion-sdk-process-secret-555"
    SECOND_SDK_PROCESS_ASSERTION = "assertion-second-sdk-process-secret-556"
    REBUILD_ASSERTION = "assertion-rebuild-secret-666"
    DAPR_TOKEN = "dapr-internal-token-secret-777"
    CORRECTION_REASON = "Confidential duration adjustment note 888"
    CONTRIB_PII = "alice.contributor@example.invalid"
    APPROVER_PII = "bob.approver@example.invalid"

    def _base_env(self) -> dict[str, str]:
        return {
            cli.ENV_CONTRIBUTOR_TOKEN: f"  {self.CONTRIB_TOKEN}  ",
            cli.ENV_APPROVER_TOKEN: self.APPROVER_TOKEN,
            cli.ENV_SECOND_TENANT_TOKEN: self.SECOND_TOKEN,
            cli.ENV_SDK_QUERY_ASSERTION: self.SDK_QUERY_ASSERTION,
            cli.ENV_SECOND_TENANT_SDK_QUERY_ASSERTION: self.SECOND_SDK_QUERY_ASSERTION,
            cli.ENV_SDK_PROCESS_ASSERTION: self.SDK_PROCESS_ASSERTION,
            cli.ENV_SECOND_TENANT_SDK_PROCESS_ASSERTION: self.SECOND_SDK_PROCESS_ASSERTION,
            cli.ENV_REBUILD_ASSERTION: self.REBUILD_ASSERTION,
            cli.ENV_DAPR_APP_TOKEN: self.DAPR_TOKEN,
            cli.ENV_CATALOG_ROOT: "catalog-root-digest-1",
            cli.ENV_CATALOG_EPOCH: "1",
        }

    def _write_multi_owner_events(self, tmpdir: str) -> str:
        owners = [
            {
                "aggregateId": "existing-entry-1",
                "isErased": False,
                "events": [
                    {
                        "eventTypeName": "StoredTimeEntryRecorded",
                        "payload": base64.b64encode(b'{"seq":1}').decode("ascii"),
                        "serializationFormat": "json",
                        "sequenceNumber": 1,
                        "timestamp": "2026-11-28T09:00:01.1234567+00:00",
                        "correlationId": "corr-existing-1",
                        "messageId": "msg-existing-1",
                        "userId": self.CONTRIB_PII,
                        "globalPosition": 5,
                    }
                ],
            },
            {
                "aggregateId": "entry-68",
                "isErased": False,
                "events": [
                    {
                        "eventTypeName": "StoredTimeEntryRecorded",
                        "payload": base64.b64encode(b'{"seq":1}').decode("ascii"),
                        "serializationFormat": "json",
                        "sequenceNumber": 1,
                        "timestamp": "2026-11-29T10:00:01.0000007Z",
                        "correlationId": "corr-1",
                        "messageId": "msg-1",
                        "userId": self.CONTRIB_PII,
                        "globalPosition": 11,
                    },
                    {
                        "eventTypeName": "StoredTimeEntrySubmitted",
                        "payload": base64.b64encode(b'{"seq":2}').decode("ascii"),
                        "serializationFormat": "json",
                        "sequenceNumber": 2,
                        "timestamp": "2026-11-29T10:00:02.0000000Z",
                        "correlationId": "corr-2",
                        "messageId": "msg-2",
                        "userId": self.CONTRIB_PII,
                        "globalPosition": 12,
                    },
                    {
                        "eventTypeName": "StoredTimeEntryApproved",
                        "payload": base64.b64encode(b'{"seq":3}').decode("ascii"),
                        "serializationFormat": "json",
                        "sequenceNumber": 3,
                        "timestamp": "2026-11-29T10:00:03.0000000Z",
                        "correlationId": "corr-3",
                        "messageId": "msg-3",
                        "userId": self.APPROVER_PII,
                        "globalPosition": 13,
                    },
                    {
                        "eventTypeName": "StoredTimeEntryApprovedCorrected",
                        "payload": base64.b64encode(b'{"seq":4}').decode("ascii"),
                        "serializationFormat": "json",
                        "sequenceNumber": 4,
                        "timestamp": "2026-11-29T10:00:04.0000000Z",
                        "correlationId": "corr-4",
                        "messageId": "msg-4",
                        "userId": self.APPROVER_PII,
                        "globalPosition": 14,
                    },
                ],
            },
        ]
        path = Path(tmpdir) / "multi-owner-events.json"
        path.write_text(json.dumps(owners), encoding="utf-8")
        return str(path)

    def _stage_hook_cmd(self, base_url: str, stage_name: str) -> str:
        code = (
            "import json, urllib.request; "
            f"req=urllib.request.Request('{base_url}/__control/set-stage', "
            f"data=json.dumps({{'stage':'{stage_name}'}}).encode(), "
            "headers={'Content-Type':'application/json'}, method='POST'); "
            "urllib.request.urlopen(req).read()"
        )
        return f'{sys.executable} -c "{code}"'

    def _sdk_sign_hook_cmd(self) -> str:
        code = (
            "import json, sys; data=json.load(sys.stdin); op=data['operation']; env=data['envelope']; "
            "obj=env['command'] if 'command' in env else env; "
            "ident=obj.get('messageId') or obj.get('correlationId'); "
            "tid=obj.get('tenantId'); "
            "print('signed:' + op + ':' + tid + ':' + ident)"
        )
        return f'{sys.executable} -c "{code}"'

    def _assert_zero_sensitive_material(self, *texts: str) -> None:
        forbidden = [
            self.CONTRIB_TOKEN,
            self.APPROVER_TOKEN,
            self.SECOND_TOKEN,
            self.SDK_QUERY_ASSERTION,
            self.SECOND_SDK_QUERY_ASSERTION,
            self.SDK_PROCESS_ASSERTION,
            self.SECOND_SDK_PROCESS_ASSERTION,
            self.REBUILD_ASSERTION,
            self.DAPR_TOKEN,
            self.CORRECTION_REASON,
            self.CONTRIB_PII,
            self.APPROVER_PII,
            "tenant-one",
            "tenant-two",
            "project-68",
            "entry-68",
            "SECRET-NOTE-99",
            "LEAKED-BODY-SECRET",
            "SECRET-LEAK-DATA",
            "SECRET-COMMENT-TEXT",
            "signed:domain-service:",
        ]
        for text in texts:
            for item in forbidden:
                self.assertNotIn(item, text, f"Sanitization violation: found forbidden material '{item}'")

    def _run_cli(self, argv: list[str], env: dict[str, str]) -> tuple[int, str]:
        buf = io.StringIO()
        with patch.object(sys, "stdout", buf):
            code = cli.main(argv, env=env)
        return code, buf.getvalue()

    def _base_argv(self, base: str, **overrides: str | None) -> list[str]:
        opts = {
            "--timesheets-url": base,
            "--sdk-query-url": base + "/query",
            "--sdk-process-url": base + "/process",
            "--tenant-id": "tenant-one",
            "--project-id": "project-68",
            "--activity-type-id": "activity-68",
            "--contributor-id": self.CONTRIB_PII,
            "--approver-id": self.APPROVER_PII,
            "--second-tenant-id": "tenant-two",
            "--entry-id": "entry-68",
            "--correction-reason": self.CORRECTION_REASON,
            "--restart-hook": self._stage_hook_cmd(base, "post_restart"),
            "--rebuild-hook": self._stage_hook_cmd(base, "post_rebuild"),
            "--convergence-timeout-seconds": "1.0",
            "--convergence-poll-interval": "0.02",
        }
        opts.update(overrides)
        argv: list[str] = []
        for k, v in opts.items():
            if v is not None:
                argv.extend([k, v])
        argv.append("--allow-loopback-http")
        return argv

    def test_full_qualification_with_multi_owner_http_rebuild_pagination_and_sign_hook_passes(self):
        state = _StubState()
        state.capture_503_once = True
        state.transient_ledger_404_count = 2
        state.paginate_ledger = True
        state.require_sign_hook_binding = True
        server, thread = _start_stub_server(
            state,
            contributor_tok=self.CONTRIB_TOKEN,
            approver_tok=self.APPROVER_TOKEN,
            second_tok=self.SECOND_TOKEN,
        )
        try:
            base = f"http://127.0.0.1:{server.server_port}"
            with tempfile.TemporaryDirectory() as tmpdir:
                events_file = self._write_multi_owner_events(tmpdir)
                json_out = str(Path(tmpdir) / "report.json")
                md_out = str(Path(tmpdir) / "report.md")
                argv = self._base_argv(
                    base,
                    **{
                        "--rebuild-hook": None,
                        "--sdk-query-url": base + "/query",
                        "--sdk-process-url": base + "/process",
                        "--sdk-sign-hook": self._sdk_sign_hook_cmd(),
                        "--shared-rebuild-url": base + "/project/rebuild/shared/v1",
                        "--owner-events-file": events_file,
                        "--catalog-fingerprint": "fp-test-1",
                        "--json-out": json_out,
                        "--markdown-out": md_out,
                    },
                )
                code, stdout = self._run_cli(argv, self._base_env())
                self.assertEqual(code, cli.EXIT_OK, stdout)
                report = json.loads(Path(json_out).read_text(encoding="utf-8"))
                md = Path(md_out).read_text(encoding="utf-8")

                self.assertEqual(report["status"], "passed")
                self.assertEqual(report["diffs"], [])
                self.assertEqual(state.rebuild_actions, [0, 1, 1, 2, 3, 4])
                self.assertEqual(state.rebuild_owners, ["existing-entry-1", "entry-68"])
                self.assertEqual(report["rebuild"]["phase"], 3)
                self.assertEqual(report["rebuild"]["owner_count"], 2)
                self.assertEqual(report["rebuild"]["accepted_aggregate_count"], 2)
                self.assertNotIn("generation", report["rebuild"])
                self.assertNotEqual(report["rebuild_snapshot_ids"]["before_hash"], report["rebuild_snapshot_ids"]["after_hash"])
                self.assertIn(report["second_tenant_evidence_scope"], md)
                self.assertEqual(len(report["second_tenant_probes"]), 3)
                for probe in report["second_tenant_probes"]:
                    self.assertTrue(probe["passed"])
                    # 4 human writes + 1 human read + 1 SDK query + 4 SDK process commands = 10 checks
                    self.assertEqual(len(probe["checks"]), 10)
                self.assertEqual(len(state.process_commands_seen), 12)
                for surface in ("human_primary_all", "human_primary_current", "human_member_all", "sdk_primary_all"):
                    self.assertEqual(report["snapshots"]["pre_restart"][surface]["pages"], 2)
                    d1 = report["snapshots"]["pre_restart"][surface]["digest"]
                    d2 = report["snapshots"]["post_restart"][surface]["digest"]
                    d3 = report["snapshots"]["post_rebuild"][surface]["digest"]
                    self.assertEqual(d1, d2)
                    self.assertEqual(d1, d3)
                self.assertEqual(report["mutations"][0]["attempts"], 2)
                self._assert_zero_sensitive_material(stdout, json.dumps(report), md)
        finally:
            server.shutdown()
            server.server_close()
            thread.join(timeout=2)

    def test_operator_rebuild_hook_does_not_claim_shared_rebuild_route_when_only_url_is_passed(self):
        state = _StubState()
        server, thread = _start_stub_server(
            state,
            contributor_tok=self.CONTRIB_TOKEN,
            approver_tok=self.APPROVER_TOKEN,
            second_tok=self.SECOND_TOKEN,
        )
        try:
            base = f"http://127.0.0.1:{server.server_port}"
            argv = self._base_argv(base, **{"--shared-rebuild-url": base + "/project/rebuild/shared/v1"})
            code, stdout = self._run_cli(argv, self._base_env())
            self.assertEqual(code, cli.EXIT_OK, stdout)
            report = json.loads(stdout)
            self.assertEqual(report["rebuild"]["mode"], "operator_hook")
            self.assertNotIn("POST /project/rebuild/shared/v1", report["exercised_routes"])
            self._assert_zero_sensitive_material(stdout)
        finally:
            server.shutdown()
            server.server_close()
            thread.join(timeout=2)

    def test_post_restart_effective_value_drift_fails_nonzero(self):
        state = _StubState()
        state.drift_after_restart = True
        server, thread = _start_stub_server(
            state, contributor_tok=self.CONTRIB_TOKEN, approver_tok=self.APPROVER_TOKEN, second_tok=self.SECOND_TOKEN
        )
        try:
            base = f"http://127.0.0.1:{server.server_port}"
            code, stdout = self._run_cli(self._base_argv(base), self._base_env())
            self.assertEqual(code, cli.EXIT_FAILED)
            report = json.loads(stdout)
            self.assertEqual(report["reason_code"], "unexpected_current_duration")
            self._assert_zero_sensitive_material(stdout)
        finally:
            server.shutdown()
            server.server_close()
            thread.join(timeout=2)

    def test_post_rebuild_lineage_drift_or_unverified_generation_fail_nonzero(self):
        for flag, value, expected in (
            ("drift_after_rebuild", True, "post_rebuild_snapshot_mismatch"),
            ("keep_snapshot_id_unchanged_after_rebuild", True, "rebuild_snapshot_id_unchanged"),
            ("omit_snapshot_id_stage", "post_restart", "rebuild_snapshot_id_missing"),
            ("omit_snapshot_id_stage", "post_rebuild", "rebuild_snapshot_id_missing"),
            ("stale_sdk_snapshot_after_rebuild", True, "human_sdk_snapshot_id_mismatch"),
        ):
            with self.subTest(flag=flag, value=value):
                state = _StubState()
                setattr(state, flag, value)
                server, thread = _start_stub_server(
                    state,
                    contributor_tok=self.CONTRIB_TOKEN,
                    approver_tok=self.APPROVER_TOKEN,
                    second_tok=self.SECOND_TOKEN,
                )
                try:
                    base = f"http://127.0.0.1:{server.server_port}"
                    code, stdout = self._run_cli(self._base_argv(base), self._base_env())
                    self.assertEqual(code, cli.EXIT_FAILED)
                    report = json.loads(stdout)
                    self.assertEqual(report["reason_code"], expected)
                    if state.omit_snapshot_id_stage == "post_restart":
                        self.assertEqual(state.stage_marker, "post_restart")
                    self._assert_zero_sensitive_material(stdout)
                finally:
                    server.shutdown()
                    server.server_close()
                    thread.join(timeout=2)

    def test_human_sdk_snapshot_mismatch_fails_nonzero(self):
        state = _StubState()
        state.sdk_query_mismatch = True
        server, thread = _start_stub_server(
            state, contributor_tok=self.CONTRIB_TOKEN, approver_tok=self.APPROVER_TOKEN, second_tok=self.SECOND_TOKEN
        )
        try:
            base = f"http://127.0.0.1:{server.server_port}"
            argv = self._base_argv(base, **{"--sdk-query-url": base + "/query"})
            code, stdout = self._run_cli(argv, self._base_env())
            self.assertEqual(code, cli.EXIT_FAILED)
            report = json.loads(stdout)
            self.assertEqual(report["reason_code"], "human_sdk_snapshot_mismatch")
            self._assert_zero_sensitive_material(stdout)
        finally:
            server.shutdown()
            server.server_close()
            thread.join(timeout=2)

    def test_second_tenant_violations_across_all_surfaces_fail_nonzero(self):
        for flag, value, expected_code in (
            ("leak_second_tenant_read", True, "second_tenant_human_read_violation"),
            ("leak_second_tenant_write", True, "second_tenant_human_write_violation"),
            ("leak_second_tenant_sdk_query", True, "second_tenant_sdk_query_violation"),
            ("leak_second_tenant_sdk_query_metadata", True, "second_tenant_sdk_query_violation"),
            ("duplicate_sdk_denial_route", "/query", "second_tenant_sdk_query_violation"),
            ("leak_second_tenant_sdk_process", True, "second_tenant_sdk_process_violation"),
            ("leak_second_tenant_sdk_process_state", True, "second_tenant_sdk_process_violation"),
            ("duplicate_sdk_denial_route", "/process", "second_tenant_sdk_process_violation"),
        ):
            with self.subTest(flag=flag, value=value):
                state = _StubState()
                setattr(state, flag, value)
                server, thread = _start_stub_server(
                    state,
                    contributor_tok=self.CONTRIB_TOKEN,
                    approver_tok=self.APPROVER_TOKEN,
                    second_tok=self.SECOND_TOKEN,
                )
                try:
                    base = f"http://127.0.0.1:{server.server_port}"
                    argv = self._base_argv(
                        base, **{"--sdk-query-url": base + "/query", "--sdk-process-url": base + "/process"}
                    )
                    code, stdout = self._run_cli(argv, self._base_env())
                    self.assertEqual(code, cli.EXIT_FAILED)
                    report = json.loads(stdout)
                    self.assertEqual(report["reason_code"], expected_code)
                    self._assert_zero_sensitive_material(stdout)
                finally:
                    server.shutdown()
                    server.server_close()
                    thread.join(timeout=2)

    def test_comment_disclosure_in_any_row_or_correction_values_fails_without_echoing_comment(self):
        for flag in (
            "disclose_comment_text",
            "disclose_approved_corr_prev_comment",
            "disclose_approved_corr_next_comment",
            "disclose_prior_corr_comment",
        ):
            with self.subTest(field=flag):
                state = _StubState()
                setattr(state, flag, "SECRET-COMMENT-TEXT")
                server, thread = _start_stub_server(
                    state,
                    contributor_tok=self.CONTRIB_TOKEN,
                    approver_tok=self.APPROVER_TOKEN,
                    second_tok=self.SECOND_TOKEN,
                )
                try:
                    base = f"http://127.0.0.1:{server.server_port}"
                    code, stdout = self._run_cli(self._base_argv(base), self._base_env())
                    self.assertEqual(code, cli.EXIT_FAILED)
                    report = json.loads(stdout)
                    self.assertEqual(report["reason_code"], "unexpected_comment_disclosure")
                    self._assert_zero_sensitive_material(stdout)
                finally:
                    server.shutdown()
                    server.server_close()
                    thread.join(timeout=2)

    def test_shared_rebuild_rejection_and_uncommitted_phase_fail_nonzero(self):
        for cfg_flag, expected_code in (
            (("reject_rebuild_phase", 2), "shared_rebuild_transition_rejected"),
            (("commit_wrong_phase", True), "shared_rebuild_not_committed"),
        ):
            with self.subTest(case=expected_code):
                state = _StubState()
                setattr(state, cfg_flag[0], cfg_flag[1])
                server, thread = _start_stub_server(
                    state,
                    contributor_tok=self.CONTRIB_TOKEN,
                    approver_tok=self.APPROVER_TOKEN,
                    second_tok=self.SECOND_TOKEN,
                )
                try:
                    base = f"http://127.0.0.1:{server.server_port}"
                    with tempfile.TemporaryDirectory() as tmpdir:
                        events_file = self._write_multi_owner_events(tmpdir)
                        argv = self._base_argv(
                            base,
                            **{
                                "--rebuild-hook": None,
                                "--shared-rebuild-url": base + "/project/rebuild/shared/v1",
                                "--owner-events-file": events_file,
                                "--catalog-fingerprint": "fp-test-1",
                            },
                        )
                        code, stdout = self._run_cli(argv, self._base_env())
                        self.assertEqual(code, cli.EXIT_FAILED)
                        report = json.loads(stdout)
                        self.assertEqual(report["reason_code"], expected_code)
                        self._assert_zero_sensitive_material(stdout)
                finally:
                    server.shutdown()
                    server.server_close()
                    thread.join(timeout=2)

    def test_failing_restart_and_rebuild_hooks_and_bad_shlex_fail_cleanly(self):
        state = _StubState()
        server, thread = _start_stub_server(
            state, contributor_tok=self.CONTRIB_TOKEN, approver_tok=self.APPROVER_TOKEN, second_tok=self.SECOND_TOKEN
        )
        try:
            base = f"http://127.0.0.1:{server.server_port}"
            code, stdout = self._run_cli(
                self._base_argv(base, **{"--restart-hook": f"{sys.executable} -c 'raise SystemExit(7)'"}),
                self._base_env(),
            )
            self.assertEqual(code, cli.EXIT_FAILED)
            self.assertEqual(json.loads(stdout)["reason_code"], "hook_nonzero_exit")

            code, stdout = self._run_cli(
                self._base_argv(base, **{"--rebuild-hook": f"{sys.executable} -c 'raise SystemExit(9)'"}),
                self._base_env(),
            )
            self.assertEqual(code, cli.EXIT_FAILED)
            self.assertEqual(json.loads(stdout)["reason_code"], "hook_nonzero_exit")

            code, stdout = self._run_cli(
                self._base_argv(base, **{"--restart-hook": 'unclosed "quote'}),
                self._base_env(),
            )
            self.assertEqual(code, cli.EXIT_UNAVAILABLE)
            self.assertEqual(json.loads(stdout)["reason_code"], "invalid_hook_command")
        finally:
            server.shutdown()
            server.server_close()
            thread.join(timeout=2)

    def test_terminal_504_is_never_retried_and_cursor_cycle_fails_closed(self):
        state = _StubState()
        state.capture_504 = True
        server, thread = _start_stub_server(
            state, contributor_tok=self.CONTRIB_TOKEN, approver_tok=self.APPROVER_TOKEN, second_tok=self.SECOND_TOKEN
        )
        try:
            base = f"http://127.0.0.1:{server.server_port}"
            code, stdout = self._run_cli(self._base_argv(base), self._base_env())
            self.assertEqual(code, cli.EXIT_FAILED)
            self.assertEqual(json.loads(stdout)["details"]["status_code"], 504)
            self.assertEqual(state.calls.count(("POST", "/api/timesheets/time-entries")), 1)
        finally:
            server.shutdown()
            server.server_close()
            thread.join(timeout=2)

        state2 = _StubState()
        state2.cursor_cycle = True
        server2, thread2 = _start_stub_server(
            state2, contributor_tok=self.CONTRIB_TOKEN, approver_tok=self.APPROVER_TOKEN, second_tok=self.SECOND_TOKEN
        )
        try:
            base2 = f"http://127.0.0.1:{server2.server_port}"
            code, stdout = self._run_cli(self._base_argv(base2), self._base_env())
            self.assertEqual(code, cli.EXIT_FAILED)
            self.assertEqual(json.loads(stdout)["reason_code"], "ledger_cursor_cycle")
        finally:
            server2.shutdown()
            server2.server_close()
            thread2.join(timeout=2)

    def test_timestamp_ticks_7_digit_precision_and_naive_rejection(self):
        t1, off1 = cli.parse_dotnet_timestamp_ticks_and_offset("2026-11-29T10:00:01.1234567Z")
        t2, off2 = cli.parse_dotnet_timestamp_ticks_and_offset("2026-11-29T10:00:01.1234560Z")
        self.assertEqual(off1, 0)
        self.assertEqual(off2, 0)
        self.assertEqual(t1 - t2, 7)

        t_plus, off_plus = cli.parse_dotnet_timestamp_ticks_and_offset("2026-11-29T12:00:01.1234567+02:00")
        self.assertEqual(t_plus, t1)
        self.assertEqual(off_plus, 120)

        with self.assertRaises(ValueError):
            cli.parse_dotnet_timestamp_ticks_and_offset("2026-11-29T10:00:01")
        with self.assertRaises(ValueError):
            cli.parse_dotnet_timestamp_ticks_and_offset("2026-11-29T10:00:01.12345678Z")

    def test_sanitization_guard_and_safe_emit_fallback(self):
        with self.assertRaises(cli.QualificationFailureError) as ctx:
            cli._verify_sanitized('{"summary":"leaked tok-secret-999"}', ["tok-secret-999"])
        self.assertEqual(ctx.exception.reason_code, "sanitization_guard_triggered")

        buf = io.StringIO()
        with patch.object(sys, "stdout", buf):
            code = cli._safe_emit_reports(
                {
                    "timestamp_utc": "2026-11-29T00:00:00Z",
                    "status": "failed",
                    "reason_code": "test",
                    "summary": "contains tok-secret-999",
                },
                ["tok-secret-999"],
                None,
                None,
                cli.EXIT_FAILED,
            )
        self.assertEqual(code, cli.EXIT_FAILED)
        self.assertNotIn("tok-secret-999", buf.getvalue())
        self.assertEqual(json.loads(buf.getvalue())["reason_code"], "report_emit_failed")

    def test_invalid_cli_args_and_malformed_owner_events_fail_cleanly(self):
        base = "https://deployed.example.invalid"
        for bad_overrides, expected_reason in (
            ({"--entry-id": "../escape"}, "invalid_entry_id"),
            ({"--sdk-sign-hook": "unclosed '"}, "invalid_hook_command"),
            ({"--timeout-seconds": "nan"}, "invalid_numeric_option"),
            ({"--timeout-seconds": "-5"}, "invalid_numeric_option"),
            ({"--initial-minutes": "60", "--corrected-minutes": "60"}, "identical_correction_minutes"),
            ({"--initial-minutes": "0"}, "invalid_duration_minutes"),
        ):
            with self.subTest(bad=bad_overrides):
                argv = self._base_argv(base, **bad_overrides)
                code, stdout = self._run_cli(argv, self._base_env())
                self.assertEqual(code, cli.EXIT_UNAVAILABLE)
                self.assertEqual(json.loads(stdout)["reason_code"], expected_reason)

        with tempfile.TemporaryDirectory() as tmpdir:
            bad_file = Path(tmpdir) / "bad.json"
            bad_file.write_text("{not-json", encoding="utf-8")
            with self.assertRaises(cli.QualificationFailureError) as ctx:
                cli._load_rebuild_owners(str(bad_file), "entry-68")
            self.assertEqual(ctx.exception.reason_code, "owner_events_unreadable")

    def test_missing_sdk_endpoint_or_credentials_prevent_any_request_or_hook(self):
        base = "https://deployed.example.invalid"
        for missing in ("--sdk-query-url", "--sdk-process-url", "--sdk-sign-hook", cli.ENV_DAPR_APP_TOKEN):
            with self.subTest(missing=missing):
                overrides = {"--sdk-sign-hook": self._sdk_sign_hook_cmd()}
                env = self._base_env()
                if missing.startswith("--"):
                    overrides[missing] = None
                else:
                    del env[missing]
                argv = self._base_argv(base, **overrides)
                with patch.object(cli, "_http_post_json") as post, patch.object(cli, "_run_operator_hook") as hook:
                    code, stdout = self._run_cli(argv, env)
                post.assert_not_called()
                hook.assert_not_called()
                self.assertEqual(code, cli.EXIT_UNAVAILABLE)
                report = json.loads(stdout)
                self.assertEqual(report["reason_code"], "target_or_credentials_unavailable")
                self.assertEqual([item["item"] for item in report["missing_prerequisites"]], [missing])
                self._assert_zero_sensitive_material(stdout)

    def test_missing_target_non_https_and_redirect_refusal(self):
        with tempfile.TemporaryDirectory() as tmpdir:
            json_out = str(Path(tmpdir) / "unavailable.json")
            md_out = str(Path(tmpdir) / "unavailable.md")
            code, _ = self._run_cli(["--json-out", json_out, "--markdown-out", md_out], env={})
            self.assertEqual(code, cli.EXIT_UNAVAILABLE)
            report = json.loads(Path(json_out).read_text(encoding="utf-8"))
            self.assertEqual(report["status"], "unavailable")
            self.assertGreaterEqual(len(report["missing_prerequisites"]), 10)

        code, stdout = self._run_cli(
            self._base_argv("http://deployed.example.invalid"),
            self._base_env(),
        )
        self.assertEqual(code, cli.EXIT_UNAVAILABLE)
        self.assertEqual(json.loads(stdout)["reason_code"], "insecure_endpoint_url")

        state = _StubState()
        state.redirect_capture = True
        server, thread = _start_stub_server(
            state, contributor_tok=self.CONTRIB_TOKEN, approver_tok=self.APPROVER_TOKEN, second_tok=self.SECOND_TOKEN
        )
        try:
            base = f"http://127.0.0.1:{server.server_port}"
            code, stdout = self._run_cli(self._base_argv(base), self._base_env())
            self.assertEqual(code, cli.EXIT_FAILED)
            self.assertEqual(json.loads(stdout)["details"]["status_code"], 302)
        finally:
            server.shutdown()
            server.server_close()
            thread.join(timeout=2)


if __name__ == "__main__":
    unittest.main()
