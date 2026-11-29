#!/usr/bin/env python3
"""Repeatable deployed-target qualification CLI for the Story 6.7 Project workflow.

Exercises the Story 6.7 human routes, SDK approved-ledger query route, restart hook,
shared owner-event rebuild (`/project/rebuild/shared/v1` or operator hook), deterministic
row-ID / effective-value / lineage comparison across pre-restart, post-restart, and
post-rebuild snapshots, and repeated second-tenant negative write/read probes.

Emits sanitized JSON and Markdown reports containing zero tokens, secrets, PII,
comment text, correction reason text, or raw request/response payloads.
"""

from __future__ import annotations

import argparse
import base64
import binascii
from dataclasses import dataclass, field
from datetime import datetime, timedelta, timezone
import hashlib
import http.client
import json
import math
import os
from pathlib import Path
import re
import secrets
import shlex
import struct
import subprocess
import sys
import time
from typing import Any
import urllib.error
import urllib.parse
import urllib.request

EXIT_OK = 0
EXIT_FAILED = 1
EXIT_UNAVAILABLE = 2

MAX_LEDGER_PAGES = 100
ENTRY_ID_RE = re.compile(r"^[A-Za-z0-9._-]{1,256}$")
ISO_TIMESTAMP_RE = re.compile(
    r"^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:\.(\d{1,7}))?(Z|[+-]\d{2}:\d{2})$"
)

HUMAN_ROUTES = (
    ("POST", "/api/timesheets/time-entries"),
    ("POST", "/api/timesheets/time-entries/{id}/submit"),
    ("POST", "/api/timesheets/time-entries/{id}/approve"),
    ("POST", "/api/timesheets/time-entries/{id}/corrections"),
    ("POST", "/api/timesheets/approved-ledger"),
)
SDK_QUERY_ROUTE = ("POST", "/query")
SDK_PROCESS_ROUTE = ("POST", "/process")
SHARED_REBUILD_ROUTE = ("POST", "/project/rebuild/shared/v1")

ENV_CONTRIBUTOR_TOKEN = "TIMESHEETS_QUALIFY_CONTRIBUTOR_TOKEN"
ENV_APPROVER_TOKEN = "TIMESHEETS_QUALIFY_APPROVER_TOKEN"
ENV_SECOND_TENANT_TOKEN = "TIMESHEETS_QUALIFY_SECOND_TENANT_TOKEN"
ENV_SDK_QUERY_ASSERTION = "TIMESHEETS_QUALIFY_SDK_QUERY_ASSERTION"
ENV_SECOND_TENANT_SDK_QUERY_ASSERTION = "TIMESHEETS_QUALIFY_SECOND_TENANT_SDK_QUERY_ASSERTION"
ENV_SDK_PROCESS_ASSERTION = "TIMESHEETS_QUALIFY_SDK_PROCESS_ASSERTION"
ENV_SECOND_TENANT_SDK_PROCESS_ASSERTION = "TIMESHEETS_QUALIFY_SECOND_TENANT_SDK_PROCESS_ASSERTION"
ENV_REBUILD_ASSERTION = "TIMESHEETS_QUALIFY_REBUILD_ASSERTION"
ENV_DAPR_APP_TOKEN = "TIMESHEETS_QUALIFY_DAPR_APP_TOKEN"
ENV_CATALOG_ROOT = "TIMESHEETS_QUALIFY_CATALOG_ROOT"
ENV_CATALOG_EPOCH = "TIMESHEETS_QUALIFY_CATALOG_EPOCH"

VERIFIED_ORIGIN_EXTENSION_KEY = "eventstore:verified-origin"
VERIFIED_ACTOR_EXTENSION_KEY = "eventstore:verified-actor"

FALLBACK_ERROR_JSON = (
    '{"schema_version":1,"story":"6.8","status":"failed",'
    '"reason_code":"report_emit_failed",'
    '"summary":"Sanitized qualification report could not be emitted."}\n'
)


class QualificationUnavailableError(Exception):
    """Raised when deployed target endpoints, options, or credentials are missing or invalid."""

    def __init__(self, reason_code: str, summary: str, missing_prerequisites: list[dict[str, str]]):
        super().__init__(summary)
        self.reason_code = reason_code
        self.summary = summary
        self.missing_prerequisites = missing_prerequisites


class QualificationFailureError(Exception):
    """Raised when an exercised workflow, diff, or isolation check fails."""

    def __init__(self, reason_code: str, summary: str, details: dict[str, Any] | None = None):
        super().__init__(summary)
        self.reason_code = reason_code
        self.summary = summary
        self.details = details or {}


class _NoRedirectHandler(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        raise urllib.error.HTTPError(req.full_url, code, "Redirects are refused.", headers, fp)


def _build_opener() -> urllib.request.OpenerDirector:
    # Refuse environment proxies and HTTP redirects so credentials never leak off-target.
    return urllib.request.build_opener(urllib.request.ProxyHandler({}), _NoRedirectHandler())


def _is_loopback_host(host: str | None) -> bool:
    return host in ("127.0.0.1", "localhost", "::1")


def _validate_endpoint_url(name: str, raw_url: str, allow_loopback_http: bool) -> str:
    parsed = urllib.parse.urlsplit(raw_url.strip())
    if parsed.scheme not in ("https", "http") or not parsed.netloc:
        raise QualificationUnavailableError(
            "invalid_endpoint_url",
            f"Endpoint '{name}' must be a valid absolute URL.",
            [{"item": name, "owner": "Platform / Release owner", "status": "invalid"}],
        )
    if parsed.scheme != "https":
        if not (allow_loopback_http and _is_loopback_host(parsed.hostname)):
            raise QualificationUnavailableError(
                "insecure_endpoint_url",
                f"Endpoint '{name}' requires HTTPS unless --allow-loopback-http is set for loopback testing.",
                [{"item": name, "owner": "Platform", "status": "requires-https"}],
            )
    return raw_url.strip().rstrip("/")


def _sha256_hex(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def _b64url(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).decode("ascii").rstrip("=")


def _hash_identifier(value: Any) -> str | None:
    if value is None:
        return None
    return _sha256_hex(str(value).encode("utf-8"))[:16]


def _nested_value(obj: Any, *keys: str) -> Any:
    current = obj
    for key in keys:
        if not isinstance(current, dict):
            return None
        current = current.get(key)
    return current


def _http_post_json(
    url: str,
    payload: dict[str, Any],
    headers: dict[str, str],
    timeout_seconds: float,
) -> tuple[int, bytes, dict[str, str]]:
    body = json.dumps(payload, separators=(",", ":"), sort_keys=False).encode("utf-8")
    req_headers = {"Content-Type": "application/json", "Accept": "application/json", **headers}
    request = urllib.request.Request(url=url, data=body, headers=req_headers, method="POST")
    opener = _build_opener()
    try:
        with opener.open(request, timeout=timeout_seconds) as response:
            status = int(response.getcode())
            raw = response.read()
            resp_headers = {k.lower(): v for k, v in response.headers.items()}
            return status, raw, resp_headers
    except urllib.error.HTTPError as exc:
        try:
            raw = exc.read() if exc.fp is not None else b""
            resp_headers = {k.lower(): v for k, v in (exc.headers.items() if exc.headers else [])}
            return int(exc.code), raw, resp_headers
        finally:
            exc.close()
    except (urllib.error.URLError, TimeoutError, http.client.HTTPException, OSError) as exc:
        raise QualificationFailureError(
            "transport_error",
            f"HTTP request failed with transport error: {type(exc).__name__}.",
        ) from exc


def _post_human_mutation(
    base_url: str,
    path: str,
    route_label: str,
    token: str,
    idempotency_key: str,
    payload: dict[str, Any],
    timeout_seconds: float,
    max_retries: int = 3,
) -> dict[str, Any]:
    headers = {
        "Authorization": f"Bearer {token}",
        "Idempotency-Key": idempotency_key,
    }
    started = time.monotonic()
    for attempt in range(1, max_retries + 1):
        status, raw, resp_headers = _http_post_json(base_url + path, payload, headers, timeout_seconds)
        if status == 204 and len(raw) == 0:
            return {
                "route": f"POST {route_label}",
                "status_code": status,
                "attempts": attempt,
                "elapsed_ms": round((time.monotonic() - started) * 1000, 2),
                "passed": True,
            }
        # 503 with Retry-After is retryable; terminal 504 (unknown outcome) is strictly non-retryable.
        if status == 503 and attempt < max_retries:
            retry_after = resp_headers.get("retry-after", "1")
            delay = min(max(float(retry_after) if retry_after.isdigit() else 1.0, 0.01), 5.0)
            time.sleep(delay)
            continue
        raise QualificationFailureError(
            "human_mutation_failed",
            f"Human mutation POST {route_label} returned unexpected HTTP {status} (body_bytes={len(raw)}).",
            {"route": f"POST {route_label}", "status_code": status, "body_bytes": len(raw)},
        )
    raise QualificationFailureError("human_mutation_exhausted", f"Human mutation POST {route_label} exhausted retries.")


def _build_ledger_query_payload(
    *,
    project_id: str,
    contributor_id: str,
    activity_type_id: str,
    service_date: str,
    include_superseded: bool,
    cursor: str | None = None,
) -> dict[str, Any]:
    payload: dict[str, Any] = {
        "project": {"projectId": project_id},
        "contributor": {"partyId": contributor_id},
        "activityTypeId": {"value": activity_type_id},
        "serviceDateFrom": service_date,
        "serviceDateTo": service_date,
        "includeSupersededRows": include_superseded,
        "pageSize": 50,
    }
    if cursor is not None:
        payload["cursor"] = cursor
    return payload


def _post_human_ledger_all_pages(
    base_url: str,
    token: str,
    *,
    project_id: str,
    contributor_id: str,
    activity_type_id: str,
    service_date: str,
    include_superseded: bool,
    timeout_seconds: float,
) -> tuple[dict[str, Any], dict[str, Any]]:
    headers = {"Authorization": f"Bearer {token}"}
    started = time.monotonic()
    cursor: str | None = None
    visited_cursors: set[str] = set()
    all_items: list[Any] = []
    first_page: dict[str, Any] | None = None
    pages_fetched = 0

    while True:
        if pages_fetched >= MAX_LEDGER_PAGES:
            raise QualificationFailureError(
                "ledger_pagination_limit_exceeded",
                f"Human ledger pagination exceeded maximum of {MAX_LEDGER_PAGES} pages.",
            )
        payload = _build_ledger_query_payload(
            project_id=project_id,
            contributor_id=contributor_id,
            activity_type_id=activity_type_id,
            service_date=service_date,
            include_superseded=include_superseded,
            cursor=cursor,
        )
        status, raw, _ = _http_post_json(
            base_url + "/api/timesheets/approved-ledger", payload, headers, timeout_seconds
        )
        if status != 200:
            raise QualificationFailureError(
                "human_ledger_read_failed",
                f"Human ledger read returned unexpected HTTP {status}.",
                {"route": "POST /api/timesheets/approved-ledger", "status_code": status},
            )
        try:
            parsed = json.loads(raw.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError) as exc:
            raise QualificationFailureError("invalid_ledger_json", "Human ledger response was not valid JSON.") from exc
        if not isinstance(parsed, dict) or not isinstance(parsed.get("items"), list):
            raise QualificationFailureError("invalid_ledger_shape", "Human ledger response omitted required items array.")
        if first_page is None:
            first_page = parsed
        all_items.extend(parsed["items"])
        pages_fetched += 1
        next_cursor = parsed.get("nextCursor")
        if not next_cursor:
            break
        if not isinstance(next_cursor, str) or next_cursor in visited_cursors:
            raise QualificationFailureError(
                "ledger_cursor_cycle",
                "Human ledger pagination returned a repeated or invalid cursor.",
            )
        visited_cursors.add(next_cursor)
        cursor = next_cursor

    assert first_page is not None
    combined = {**first_page, "items": all_items, "nextCursor": None}
    meta = {
        "route": "POST /api/timesheets/approved-ledger",
        "include_superseded": include_superseded,
        "status_code": 200,
        "pages": pages_fetched,
        "row_count": len(all_items),
        "elapsed_ms": round((time.monotonic() - started) * 1000, 2),
    }
    return combined, meta


def _build_sdk_query_envelope(
    *,
    tenant_id: str,
    project_id: str,
    actor_id: str,
    contributor_id: str,
    activity_type_id: str,
    service_date: str,
    include_superseded: bool,
    correlation_id: str,
    cursor: str | None = None,
) -> dict[str, Any]:
    inner_query = _build_ledger_query_payload(
        project_id=project_id,
        contributor_id=contributor_id,
        activity_type_id=activity_type_id,
        service_date=service_date,
        include_superseded=include_superseded,
        cursor=cursor,
    )
    payload_b64 = base64.b64encode(json.dumps(inner_query, separators=(",", ":")).encode("utf-8")).decode("ascii")
    paging = {"pageSize": 50, "cursor": cursor} if cursor is not None else None
    return {
        "tenantId": tenant_id,
        "domain": "timesheets",
        "aggregateId": project_id,
        "queryType": "QueryApprovedTimeLedger",
        "payload": payload_b64,
        "correlationId": correlation_id,
        "userId": actor_id,
        "entityId": project_id,
        "bypassCache": False,
        "projectionType": None,
        "originalActorId": actor_id,
        "authenticationScheme": "timesheets-qualification",
        "isServiceAccount": False,
        "paging": paging,
        "etag": None,
        "callerAuthority": {"origin": "authenticated-caller", "roles": [], "permissions": []},
    }


def _workload_headers(
    assertion: str | None,
    dapr_token: str | None,
    catalog_root: str | None,
    catalog_epoch: str | None,
) -> dict[str, str]:
    headers: dict[str, str] = {}
    if assertion:
        headers["X-Hexalith-Workload-Assertion"] = assertion
    if dapr_token:
        headers["dapr-api-token"] = dapr_token
    if catalog_root:
        headers["X-Hexalith-Route-Catalog-Root"] = catalog_root
    if catalog_epoch:
        headers["X-Hexalith-Route-Catalog-Epoch"] = catalog_epoch
    return headers


def _invoke_sdk_sign_hook(
    argv: list[str],
    operation: str,
    envelope: dict[str, Any],
    timeout_seconds: float,
    forbidden: list[str],
) -> str:
    hook_input = json.dumps({"operation": operation, "envelope": envelope}, separators=(",", ":"))
    try:
        completed = subprocess.run(
            argv,
            input=hook_input,
            check=False,
            capture_output=True,
            text=True,
            timeout=timeout_seconds,
        )
    except OSError as exc:
        raise QualificationFailureError(
            "sdk_sign_hook_error",
            f"SDK sign hook failed to execute: {type(exc).__name__}.",
        ) from exc
    except subprocess.TimeoutExpired as exc:
        raise QualificationFailureError(
            "sdk_sign_hook_timeout",
            f"SDK sign hook timed out after {timeout_seconds}s.",
        ) from exc

    if completed.returncode != 0:
        raise QualificationFailureError(
            "sdk_sign_hook_nonzero_exit",
            f"SDK sign hook exited with code {completed.returncode}.",
            {"exit_code": completed.returncode},
        )
    assertion = completed.stdout.strip()
    if not assertion:
        raise QualificationFailureError("sdk_sign_hook_empty", "SDK sign hook returned an empty assertion.")
    if len(assertion) >= 4 and assertion not in forbidden:
        forbidden.append(assertion)
    return assertion


def _resolve_sdk_headers(
    *,
    operation: str,
    envelope: dict[str, Any],
    static_assertion: str | None,
    sign_hook: list[str],
    dapr_token: str | None,
    catalog_root: str | None,
    catalog_epoch: str | None,
    timeout_seconds: float,
    forbidden: list[str],
) -> dict[str, str]:
    assertion = (
        _invoke_sdk_sign_hook(sign_hook, operation, envelope, timeout_seconds, forbidden)
        if sign_hook
        else static_assertion
    )
    return _workload_headers(assertion, dapr_token, catalog_root, catalog_epoch)


def _extract_sdk_query_page(outer: dict[str, Any]) -> dict[str, Any]:
    payload_bytes = outer.get("payloadBytes")
    if isinstance(payload_bytes, str) and payload_bytes:
        try:
            decoded = json.loads(base64.b64decode(payload_bytes).decode("utf-8"))
        except (ValueError, UnicodeDecodeError, binascii.Error) as exc:
            raise QualificationFailureError("invalid_sdk_payload_bytes", "SDK query payloadBytes could not be decoded.") from exc
        if isinstance(decoded, dict) and isinstance(decoded.get("items"), list):
            return decoded
    payload = outer.get("payload")
    if isinstance(payload, dict) and isinstance(payload.get("items"), list):
        return payload
    raise QualificationFailureError("invalid_sdk_ledger_shape", "SDK query response lacked a valid ledger payload.")


def _post_sdk_ledger_query_all_pages(
    cfg: QualificationConfig,
    *,
    stage: str,
    actor_id: str,
    include_superseded: bool,
) -> tuple[dict[str, Any], dict[str, Any]]:
    started = time.monotonic()
    cursor: str | None = None
    visited_cursors: set[str] = set()
    all_items: list[Any] = []
    first_page: dict[str, Any] | None = None
    pages_fetched = 0

    while True:
        if pages_fetched >= MAX_LEDGER_PAGES:
            raise QualificationFailureError(
                "sdk_ledger_pagination_limit_exceeded",
                f"SDK ledger pagination exceeded maximum of {MAX_LEDGER_PAGES} pages.",
            )
        correlation_id = f"qualify-sdk-query-{stage}-primary-p{pages_fetched}"
        envelope = _build_sdk_query_envelope(
            tenant_id=cfg.tenant_id,
            project_id=cfg.project_id,
            actor_id=actor_id,
            contributor_id=cfg.contributor_id,
            activity_type_id=cfg.activity_type_id,
            service_date=cfg.service_date,
            include_superseded=include_superseded,
            correlation_id=correlation_id,
            cursor=cursor,
        )
        headers = _resolve_sdk_headers(
            operation="domain-service:query",
            envelope=envelope,
            static_assertion=cfg.sdk_query_assertion,
            sign_hook=cfg.sdk_sign_hook,
            dapr_token=cfg.dapr_app_token,
            catalog_root=cfg.catalog_root,
            catalog_epoch=cfg.catalog_epoch,
            timeout_seconds=cfg.timeout_seconds,
            forbidden=cfg.forbidden_values,
        )
        status, raw, _ = _http_post_json(cfg.sdk_query_url, envelope, headers, cfg.timeout_seconds)
        if status != 200:
            raise QualificationFailureError(
                "sdk_ledger_query_failed",
                f"SDK ledger query returned unexpected HTTP {status}.",
                {"route": "POST /query", "status_code": status},
            )
        try:
            outer = json.loads(raw.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError) as exc:
            raise QualificationFailureError("invalid_sdk_query_json", "SDK query response was not valid JSON.") from exc
        if not isinstance(outer, dict) or outer.get("success") is not True:
            raise QualificationFailureError("sdk_ledger_query_unsuccessful", "SDK ledger query returned success=false.")
        page = _extract_sdk_query_page(outer)
        if first_page is None:
            first_page = page
        all_items.extend(page["items"])
        pages_fetched += 1
        next_cursor = page.get("nextCursor")
        if not next_cursor:
            break
        if not isinstance(next_cursor, str) or next_cursor in visited_cursors:
            raise QualificationFailureError(
                "sdk_ledger_cursor_cycle",
                "SDK ledger pagination returned a repeated or invalid cursor.",
            )
        visited_cursors.add(next_cursor)
        cursor = next_cursor

    assert first_page is not None
    combined = {**first_page, "items": all_items, "nextCursor": None}
    meta = {
        "route": "POST /query",
        "include_superseded": include_superseded,
        "status_code": 200,
        "pages": pages_fetched,
        "row_count": len(all_items),
        "elapsed_ms": round((time.monotonic() - started) * 1000, 2),
    }
    return combined, meta


def _normalize_correction_values(values: Any) -> dict[str, Any] | None:
    if not isinstance(values, dict):
        return None
    if values.get("comment") is not None:
        raise QualificationFailureError(
            "unexpected_comment_disclosure",
            "Ledger correction values unexpectedly disclosed a comment payload.",
        )
    return {
        "contributor_hash": _hash_identifier(_nested_value(values, "contributor", "partyId")),
        "target_kind": _nested_value(values, "target", "targetKind"),
        "target_id_hash": _hash_identifier(_nested_value(values, "target", "targetId")),
        "serviceDate": values.get("serviceDate"),
        "durationMinutes": values.get("durationMinutes"),
        "activityTypeId_hash": _hash_identifier(_nested_value(values, "activityTypeId", "value")),
        "activityTypeScope": values.get("activityTypeScope"),
        "billableState": values.get("billableState"),
        "contributorCategory": values.get("contributorCategory"),
    }


def _normalize_authority_source(authority: Any) -> dict[str, Any] | None:
    if not isinstance(authority, dict):
        return None
    freshness = authority.get("freshness")
    return {
        "action": authority.get("action"),
        "source": authority.get("source"),
        "decisionState": authority.get("decisionState"),
        "policyKey": authority.get("policyKey"),
        "policyVersion": authority.get("policyVersion"),
        "freshnessState": freshness.get("state") if isinstance(freshness, dict) else freshness,
    }


def normalize_ledger_page(page: dict[str, Any], expected_entry_id: str | None = None) -> dict[str, Any]:
    """Canonicalizes an approved ledger page using exact C# contract fields.

    Never retains comment text, correction reason text, or raw actor/tenant identifiers in output.
    Fails closed if any comment text is unexpectedly disclosed in current, approvedCorrection,
    or correction values.
    """
    items = page.get("items")
    if not isinstance(items, list):
        raise QualificationFailureError("invalid_ledger_items", "Ledger page missing items list.")

    normalized_rows: list[dict[str, Any]] = []
    for row in items:
        if not isinstance(row, dict):
            raise QualificationFailureError("invalid_ledger_row", "Ledger item was not a JSON object.")
        if row.get("comment") is not None:
            raise QualificationFailureError(
                "unexpected_comment_disclosure",
                "Ledger row unexpectedly disclosed comment text.",
            )
        entry_id = _nested_value(row, "timeEntryId", "value")
        if expected_entry_id is not None and entry_id != expected_entry_id:
            continue

        approval = row.get("approvalDecision") or {}
        approved_correction = row.get("approvedCorrection")
        approved_correction_summary = None
        if isinstance(approved_correction, dict):
            approved_correction_summary = {
                "correction_id_hash": _hash_identifier(_nested_value(approved_correction, "timeEntryCorrectionId", "value")),
                "corrected_by_hash": _hash_identifier(_nested_value(approved_correction, "correctedBy", "partyId")),
                "tenant_hash": _hash_identifier(_nested_value(approved_correction, "tenant", "tenantId")),
                "correctedAtUtc": approved_correction.get("correctedAtUtc"),
                "reason_hash": _hash_identifier(_nested_value(approved_correction, "reason", "value")),
                "source_approval_decision_hash": _hash_identifier(
                    _nested_value(approved_correction, "sourceApprovalDecisionId", "value")
                ),
                "sourceApprovalScope": approved_correction.get("sourceApprovalScope"),
                "previousValues": _normalize_correction_values(approved_correction.get("previousValues")),
                "correctedValues": _normalize_correction_values(approved_correction.get("correctedValues")),
                "approvalState": approved_correction.get("approvalState"),
                "correctionState": approved_correction.get("correctionState"),
            }

        prior_correction = row.get("correction")
        prior_correction_summary = None
        if isinstance(prior_correction, dict):
            prior_correction_summary = {
                "correction_id_hash": _hash_identifier(_nested_value(prior_correction, "timeEntryCorrectionId", "value")),
                "corrected_by_hash": _hash_identifier(_nested_value(prior_correction, "correctedBy", "partyId")),
                "tenant_hash": _hash_identifier(_nested_value(prior_correction, "tenant", "tenantId")),
                "correctedAtUtc": prior_correction.get("correctedAtUtc"),
                "rejection_reason_hash": _hash_identifier(_nested_value(prior_correction, "rejectionReason", "value")),
                "rejection_decision_hash": _hash_identifier(
                    _nested_value(prior_correction, "rejectionDecisionId", "value")
                ),
                "previousValues": _normalize_correction_values(prior_correction.get("previousValues")),
                "correctedValues": _normalize_correction_values(prior_correction.get("correctedValues")),
                "correctionState": prior_correction.get("correctionState"),
            }

        raw_lineage = row.get("eventLineage") or []
        lineage = [
            {
                "eventName": item.get("eventName"),
                "ordinal": item.get("ordinal"),
                "sourceAuthority": item.get("sourceAuthority"),
            }
            for item in raw_lineage
            if isinstance(item, dict)
        ]

        lock_evidence = row.get("lockEvidence")
        normalized_rows.append(
            {
                "row_id": {
                    "time_entry_id_hash": _hash_identifier(entry_id),
                    "rowState": row.get("rowState"),
                },
                "effective_values": {
                    "contributor_hash": _hash_identifier(_nested_value(row, "contributor", "partyId")),
                    "target_kind": _nested_value(row, "target", "targetKind"),
                    "target_id_hash": _hash_identifier(_nested_value(row, "target", "targetId")),
                    "serviceDate": row.get("serviceDate"),
                    "durationMinutes": row.get("durationMinutes"),
                    "activityTypeId_hash": _hash_identifier(_nested_value(row, "activityTypeId", "value")),
                    "activityTypeScope": row.get("activityTypeScope"),
                    "billableState": row.get("billableState"),
                    "contributorCategory": row.get("contributorCategory"),
                    "lockState": lock_evidence.get("lockState") if isinstance(lock_evidence, dict) else lock_evidence,
                    "commentProjectionState": row.get("commentProjectionState"),
                },
                "approval_lineage": {
                    "decision_id_hash": _hash_identifier(_nested_value(approval, "timeEntryApprovalDecisionId", "value")),
                    "approver_hash": _hash_identifier(_nested_value(approval, "approver", "partyId")),
                    "tenant_hash": _hash_identifier(_nested_value(approval, "tenant", "tenantId")),
                    "decidedAtUtc": approval.get("decidedAtUtc"),
                    "approvalState": approval.get("approvalState"),
                    "approvalScope": approval.get("approvalScope"),
                    "authoritySource": _normalize_authority_source(approval.get("authoritySource")),
                },
                "correction_lineage": approved_correction_summary,
                "prior_correction_lineage": prior_correction_summary,
                "event_lineage": lineage,
            }
        )

    normalized_rows.sort(
        key=lambda item: (
            str(item["row_id"]["time_entry_id_hash"]),
            str(item["row_id"]["rowState"]),
        )
    )
    freshness = page.get("projectionFreshness")
    freshness_state = freshness.get("state") if isinstance(freshness, dict) else freshness
    canonical = {
        "row_count": len(normalized_rows),
        "freshness_state": freshness_state,
        "canUseForExport": page.get("canUseForExport"),
        "rows": normalized_rows,
    }
    digest = _sha256_hex(json.dumps(canonical, sort_keys=True, separators=(",", ":")).encode("utf-8"))
    snapshot_id = page.get("exportSnapshotId")
    return {
        "digest": digest,
        "canonical": canonical,
        "export_snapshot_id_hash": _hash_identifier(snapshot_id) if isinstance(snapshot_id, str) and snapshot_id.strip() else None,
    }


def diff_normalized_snapshots(baseline: dict[str, Any], candidate: dict[str, Any], label: str) -> list[str]:
    """Returns sanitized structural diff paths between two normalized ledger snapshots."""
    diffs: list[str] = []
    base = baseline["canonical"]
    cand = candidate["canonical"]
    if base["row_count"] != cand["row_count"]:
        diffs.append(f"{label}.row_count: baseline={base['row_count']} candidate={cand['row_count']}")
        return diffs
    for field_name in ("freshness_state", "canUseForExport"):
        if base[field_name] != cand[field_name]:
            diffs.append(f"{label}.{field_name}: mismatch")
    for idx, (b_row, c_row) in enumerate(zip(base["rows"], cand["rows"])):
        for section in (
            "row_id",
            "effective_values",
            "approval_lineage",
            "correction_lineage",
            "prior_correction_lineage",
            "event_lineage",
        ):
            if b_row[section] != c_row[section]:
                if isinstance(b_row[section], dict) and isinstance(c_row[section], dict):
                    keys = sorted(set(b_row[section].keys()) | set(c_row[section].keys()))
                    for key in keys:
                        if b_row[section].get(key) != c_row[section].get(key):
                            diffs.append(f"{label}.rows[{idx}].{section}.{key}: mismatch")
                else:
                    diffs.append(f"{label}.rows[{idx}].{section}: mismatch")
    return diffs


def parse_dotnet_timestamp_ticks_and_offset(raw: str) -> tuple[int, int]:
    """Parses an explicit-offset ISO-8601 timestamp into exact .NET UtcTicks (100ns) and offset minutes."""
    if not isinstance(raw, str):
        raise ValueError("Timestamp must be a string.")
    match = ISO_TIMESTAMP_RE.match(raw)
    if match is None:
        raise ValueError("Timestamp must be ISO-8601 with up to 7 fractional digits and an explicit offset or 'Z'.")
    year, month, day, hour, minute, second, frac, tz_str = match.groups()
    if tz_str == "Z":
        offset_minutes = 0
    else:
        sign = 1 if tz_str[0] == "+" else -1
        tz_hours = int(tz_str[1:3])
        tz_mins = int(tz_str[4:6])
        if tz_hours > 14 or tz_mins >= 60:
            raise ValueError("Timestamp timezone offset is out of range.")
        offset_minutes = sign * (tz_hours * 60 + tz_mins)
    tz = timezone(timedelta(minutes=offset_minutes))
    whole_dt = datetime(int(year), int(month), int(day), int(hour), int(minute), int(second), tzinfo=tz)
    utc_dt = whole_dt.astimezone(timezone.utc)
    delta = utc_dt - datetime(1, 1, 1, tzinfo=timezone.utc)
    subsecond_ticks = int((frac or "").ljust(7, "0"))
    utc_ticks = (delta.days * 86400 + delta.seconds) * 10_000_000 + subsecond_ticks
    return utc_ticks, offset_minutes


def _pack_int64(value: int) -> bytes:
    return struct.pack(">q", value)


def _pack_bytes(value: bytes) -> bytes:
    return struct.pack(">i", len(value)) + value


def _pack_string(value: str) -> bytes:
    return _pack_bytes(value.encode("utf-8"))


def _pack_optional(value: Any, encode) -> bytes:
    return _pack_int64(0) if value is None else _pack_int64(1) + encode(value)


def compute_owner_history_fingerprint(
    aggregate_id: str, events: list[dict[str, Any]], is_erased: bool = False
) -> str:
    """Computes the exact EventStore SDK v2 owner-history fingerprint (100ns UtcTicks precision)."""
    history = (
        b"hexalith-shared-projection-history-v2"
        + _pack_string(aggregate_id)
        + _pack_int64(1 if is_erased else 0)
        + _pack_int64(len(events))
    )
    for item in events:
        utc_ticks, offset_minutes = parse_dotnet_timestamp_ticks_and_offset(item["timestamp"])
        history += (
            _pack_string(str(item["eventTypeName"]))
            + _pack_bytes(base64.b64decode(str(item["payload"])))
            + _pack_string(str(item["serializationFormat"]))
            + _pack_int64(int(item["sequenceNumber"]))
            + _pack_int64(utc_ticks)
            + _pack_int64(offset_minutes)
            + _pack_string(str(item["correlationId"]))
            + _pack_optional(item.get("messageId"), _pack_string)
            + _pack_optional(item.get("userId"), _pack_string)
            + _pack_int64(int(item["globalPosition"]))
        )
        for field_name, encode in (
            ("metadataVersion", lambda v: _pack_int64(int(v))),
            ("storedEventContractType", _pack_string),
            ("storedPayloadVersion", lambda v: _pack_int64(int(v))),
            ("storedSerializationFormat", _pack_string),
            ("effectiveEventContractType", _pack_string),
            ("effectivePayloadVersion", lambda v: _pack_int64(int(v))),
            ("effectiveSerializationFormat", _pack_string),
            ("effectivePayload", lambda v: _pack_bytes(base64.b64decode(str(v)))),
            ("storedEventTypeName", _pack_string),
            ("storedDigest", lambda v: _pack_bytes(base64.b64decode(str(v)))),
            ("registryFingerprint", _pack_string),
            ("isAdapted", lambda v: _pack_int64(1 if bool(v) else 0)),
        ):
            history += _pack_optional(item.get(field_name), encode)

    return "v2:" + _b64url(hashlib.sha256(history).digest())


def compute_multi_owner_rebuild_inventory(owners: list[dict[str, Any]]) -> tuple[list[str], str]:
    """Computes per-owner v2 history fingerprints and the rolling v1 inventory fingerprint."""
    inventory = "v1:" + _b64url(hashlib.sha256(b"hexalith-shared-projection-rebuild-inventory-v1").digest())
    history_fingerprints: list[str] = []
    for ordinal, owner in enumerate(owners):
        history_fp = compute_owner_history_fingerprint(
            str(owner["aggregateId"]),
            list(owner["events"]),
            bool(owner.get("isErased", False)),
        )
        history_fingerprints.append(history_fp)
        inventory = "v1:" + _b64url(
            hashlib.sha256(_pack_string(inventory) + _pack_int64(ordinal) + _pack_string(history_fp)).digest()
        )
    return history_fingerprints, inventory


def compute_shared_rebuild_fingerprints(
    aggregate_id: str, events: list[dict[str, Any]], is_erased: bool = False
) -> tuple[str, str]:
    """Computes EventStore SDK v2 history and v1 inventory fingerprints for one owner stream."""
    history_fps, inventory = compute_multi_owner_rebuild_inventory(
        [{"aggregateId": aggregate_id, "events": events, "isErased": is_erased}]
    )
    return history_fps[0], inventory


def _load_rebuild_owners(owner_events_file: str, default_entry_id: str) -> list[dict[str, Any]]:
    try:
        raw = json.loads(Path(owner_events_file).read_text(encoding="utf-8"))
    except (OSError, UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise QualificationFailureError(
            "owner_events_unreadable",
            f"Could not read owner events file for shared rebuild: {type(exc).__name__}.",
        ) from exc
    if not isinstance(raw, list) or not raw:
        raise QualificationFailureError("owner_events_invalid", "Owner events file must contain a non-empty JSON array.")

    if isinstance(raw[0], dict) and "aggregateId" in raw[0] and "events" in raw[0]:
        owners: list[dict[str, Any]] = []
        for idx, item in enumerate(raw):
            if (
                not isinstance(item, dict)
                or not isinstance(item.get("aggregateId"), str)
                or not item["aggregateId"].strip()
                or not isinstance(item.get("events"), list)
            ):
                raise QualificationFailureError(
                    "owner_events_invalid",
                    f"Owner entry at index {idx} must include string aggregateId and events array.",
                )
            owners.append(
                {
                    "aggregateId": item["aggregateId"],
                    "events": item["events"],
                    "isErased": bool(item.get("isErased", False)),
                }
            )
        return owners

    if isinstance(raw[0], dict) and "eventTypeName" in raw[0]:
        return [{"aggregateId": default_entry_id, "events": raw, "isErased": False}]

    raise QualificationFailureError(
        "owner_events_invalid",
        "Owner events file must be a list of {aggregateId, events} objects or event objects.",
    )


def run_http_shared_rebuild(
    rebuild_url: str,
    tenant_id: str,
    owners: list[dict[str, Any]],
    catalog_fingerprint: str,
    headers: dict[str, str],
    timeout_seconds: float,
) -> dict[str, Any]:
    """Drives the 5-phase `/project/rebuild/shared/v1` protocol across all authoritative owners."""
    if not owners:
        raise QualificationFailureError("empty_rebuild_events", "Shared rebuild requires at least one owner history.")
    try:
        _, inventory = compute_multi_owner_rebuild_inventory(owners)
        high_watermarks: dict[str, int] = {}
        erased_owners: list[str] = []
        total_events = 0
        for owner in owners:
            agg_id = str(owner["aggregateId"])
            evts = owner["events"]
            total_events += len(evts)
            if owner.get("isErased"):
                erased_owners.append(agg_id)
            elif evts:
                high_watermarks[agg_id] = max(int(e["globalPosition"]) for e in evts)
            else:
                raise ValueError(f"Non-erased owner '{agg_id}' has empty event list.")
    except (KeyError, TypeError, ValueError, binascii.Error) as exc:
        raise QualificationFailureError(
            "owner_events_invalid",
            f"Invalid owner event data for shared rebuild: {type(exc).__name__}.",
        ) from exc

    operation_id = "qualify-ledger-rebuild-" + secrets.token_hex(8)
    identity = {
        "tenantId": tenant_id,
        "domain": "timesheets",
        "projectionType": "approved-time-ledger",
        "operationId": operation_id,
        "catalogFingerprint": catalog_fingerprint,
    }
    phases: list[dict[str, Any]] = []
    started = time.monotonic()

    def transition(action: int, phase_name: str, **details: Any) -> dict[str, Any]:
        body = {"version": 1, "action": action, "identity": identity, **details}
        status, raw, _ = _http_post_json(rebuild_url, body, headers, timeout_seconds)
        if status != 200:
            raise QualificationFailureError(
                "shared_rebuild_http_error",
                f"Shared rebuild phase '{phase_name}' returned HTTP {status}.",
                {"phase": phase_name, "status_code": status},
            )
        try:
            result = json.loads(raw.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError) as exc:
            raise QualificationFailureError("shared_rebuild_invalid_json", "Shared rebuild response was invalid JSON.") from exc
        if not isinstance(result, dict) or result.get("status") not in (0, 1):
            raise QualificationFailureError(
                "shared_rebuild_transition_rejected",
                f"Shared rebuild phase '{phase_name}' did not succeed.",
                {"phase": phase_name, "sdk_status": result.get("status") if isinstance(result, dict) else None},
            )
        phases.append(
            {
                "phase": phase_name,
                "action": action,
                "status_code": status,
                "sdk_status": result.get("status"),
                "sdk_phase": result.get("phase"),
            }
        )
        return result

    begin_details: dict[str, Any] = {
        "captureInventoryFingerprint": inventory,
        "sourceHighWatermarks": high_watermarks,
    }
    if erased_owners:
        begin_details["erasedOwnerIds"] = erased_owners
    transition(0, "Begin", **begin_details)

    for ordinal, owner in enumerate(owners):
        transition(
            1,
            f"Accumulate[{ordinal}]",
            aggregateOrdinal=ordinal,
            aggregateId=str(owner["aggregateId"]),
            isErased=bool(owner.get("isErased", False)),
            events=owner["events"],
        )

    transition(2, "Finalize", expectedAggregateCount=len(owners), expectedInventoryFingerprint=inventory)
    transition(3, "Stage")
    commit_result = transition(4, "Commit")
    if commit_result.get("phase") != 3:
        raise QualificationFailureError(
            "shared_rebuild_not_committed",
            f"Shared rebuild Commit returned phase={commit_result.get('phase')} instead of 3 (Committed).",
            {"phase": commit_result.get("phase")},
        )

    return {
        "mode": "http_shared_rebuild_v1",
        "route": "POST /project/rebuild/shared/v1",
        "operation_id_hash": _hash_identifier(operation_id),
        "owner_count": len(owners),
        "owner_event_count": total_events,
        "phases": phases,
        "phase": commit_result.get("phase"),
        "accepted_aggregate_count": commit_result.get("acceptedAggregateCount"),
        "batch_fingerprint": commit_result.get("batchFingerprint"),
        "inventory_fingerprint": commit_result.get("inventoryFingerprint"),
        "elapsed_ms": round((time.monotonic() - started) * 1000, 2),
        "passed": True,
    }


def _run_operator_hook(hook_command: str, stage_name: str, timeout_seconds: float) -> dict[str, Any]:
    try:
        argv = shlex.split(hook_command)
    except ValueError as exc:
        raise QualificationUnavailableError(
            "invalid_hook_command",
            f"Operator hook for '{stage_name}' has invalid shell quoting.",
            [{"item": f"--{stage_name}-hook", "owner": "Platform / Release owner", "status": "invalid"}],
        ) from exc
    if not argv:
        raise QualificationUnavailableError(
            "empty_hook_command",
            f"Operator hook for '{stage_name}' is empty.",
            [{"item": stage_name, "owner": "Platform / Release owner", "status": "missing"}],
        )
    started = time.monotonic()
    try:
        completed = subprocess.run(
            argv,
            check=False,
            capture_output=True,
            text=True,
            timeout=timeout_seconds,
        )
    except OSError as exc:
        raise QualificationFailureError(
            "hook_execution_error",
            f"Operator hook for '{stage_name}' failed to execute: {type(exc).__name__}.",
        ) from exc
    except subprocess.TimeoutExpired as exc:
        raise QualificationFailureError(
            "hook_timeout",
            f"Operator hook for '{stage_name}' timed out after {timeout_seconds}s.",
        ) from exc

    if completed.returncode != 0:
        raise QualificationFailureError(
            "hook_nonzero_exit",
            f"Operator hook for '{stage_name}' exited with code {completed.returncode}.",
            {"stage": stage_name, "exit_code": completed.returncode},
        )
    return {
        "mode": "operator_hook",
        "stage": stage_name,
        "exit_code": completed.returncode,
        "elapsed_ms": round((time.monotonic() - started) * 1000, 2),
        "passed": True,
    }


def _unique_json_object(pairs: list[tuple[str, Any]]) -> dict[str, Any]:
    obj = dict(pairs)
    if len(obj) != len(pairs):
        raise ValueError("Duplicate response property.")
    return obj


def _run_second_tenant_probes(cfg: QualificationConfig, stage: str) -> dict[str, Any]:
    checks: list[dict[str, Any]] = []
    headers_base = {"Authorization": f"Bearer {cfg.second_tenant_token}"}
    quoted_entry = urllib.parse.quote(cfg.entry_id, safe="")
    capture_id = f"qualify-second-{stage}-{_hash_identifier(cfg.entry_id)}"

    capture_cmd = {
        "timeEntryId": {"value": capture_id},
        "target": {"targetKind": "Project", "targetId": cfg.project_id},
        "contributor": {"partyId": cfg.contributor_id},
        "activityTypeId": {"value": cfg.activity_type_id},
        "serviceDate": cfg.service_date,
        "durationMinutes": cfg.initial_minutes,
        "billableState": "Billable",
        "contributorCategory": "Employee",
    }
    submit_cmd = {
        "timeEntrySubmissionId": {"value": f"sub-2nd-{stage}"},
        "timeEntryIds": [{"value": cfg.entry_id}],
        "submissionScope": "SelectedEntries",
    }
    approve_cmd = {
        "timeEntryId": {"value": cfg.entry_id},
        "timeEntryApprovalDecisionId": {"value": f"dec-2nd-{stage}"},
    }
    correct_cmd = {
        "timeEntryId": {"value": cfg.entry_id},
        "timeEntryCorrectionId": {"value": f"cor-2nd-{stage}"},
        "target": {"targetKind": "Project", "targetId": cfg.project_id},
        "contributor": {"partyId": cfg.contributor_id},
        "activityTypeId": {"value": cfg.activity_type_id},
        "serviceDate": cfg.service_date,
        "durationMinutes": cfg.corrected_minutes,
        "billableState": "Billable",
        "contributorCategory": "Employee",
        "reason": {"value": "Unauthorized correction probe"},
    }

    human_mutations = [
        ("/api/timesheets/time-entries", "/api/timesheets/time-entries", f"qualify-2nd-capture-{stage}", capture_cmd),
        (
            f"/api/timesheets/time-entries/{quoted_entry}/submit",
            "/api/timesheets/time-entries/{id}/submit",
            f"qualify-2nd-submit-{stage}",
            submit_cmd,
        ),
        (
            f"/api/timesheets/time-entries/{quoted_entry}/approve",
            "/api/timesheets/time-entries/{id}/approve",
            f"qualify-2nd-approve-{stage}",
            approve_cmd,
        ),
        (
            f"/api/timesheets/time-entries/{quoted_entry}/corrections",
            "/api/timesheets/time-entries/{id}/corrections",
            f"qualify-2nd-correct-{stage}",
            correct_cmd,
        ),
    ]

    for path, route_label, idem_key, payload in human_mutations:
        status, raw, _ = _http_post_json(
            cfg.timesheets_url + path,
            payload,
            {**headers_base, "Idempotency-Key": idem_key},
            cfg.timeout_seconds,
        )
        passed = status == 404 and len(raw) == 0
        checks.append({"route": f"POST {route_label}", "status_code": status, "body_bytes": len(raw), "passed": passed})
        if not passed:
            raise QualificationFailureError(
                "second_tenant_human_write_violation",
                f"Second-tenant write probe POST {route_label} at stage '{stage}' did not fail closed with empty 404 (status={status}, body_bytes={len(raw)}).",
                {"stage": stage, "route": f"POST {route_label}", "status_code": status, "body_bytes": len(raw)},
            )

    # Human ledger read refusal
    ledger_status, ledger_raw, _ = _http_post_json(
        cfg.timesheets_url + "/api/timesheets/approved-ledger",
        _build_ledger_query_payload(
            project_id=cfg.project_id,
            contributor_id=cfg.contributor_id,
            activity_type_id=cfg.activity_type_id,
            service_date=cfg.service_date,
            include_superseded=True,
        ),
        headers_base,
        cfg.timeout_seconds,
    )
    ledger_passed = ledger_status == 404 and len(ledger_raw) == 0
    checks.append(
        {
            "route": "POST /api/timesheets/approved-ledger",
            "status_code": ledger_status,
            "body_bytes": len(ledger_raw),
            "passed": ledger_passed,
        }
    )
    if not ledger_passed:
        raise QualificationFailureError(
            "second_tenant_human_read_violation",
            f"Second-tenant ledger read at stage '{stage}' did not fail closed with empty 404 (status={ledger_status}, body_bytes={len(ledger_raw)}).",
            {"stage": stage, "route": "POST /api/timesheets/approved-ledger", "status_code": ledger_status, "body_bytes": len(ledger_raw)},
        )

    # SDK /query refusal
    envelope = _build_sdk_query_envelope(
        tenant_id=cfg.second_tenant_id,
        project_id=cfg.project_id,
        actor_id=cfg.approver_id,
        contributor_id=cfg.contributor_id,
        activity_type_id=cfg.activity_type_id,
        service_date=cfg.service_date,
        include_superseded=True,
        correlation_id=f"qualify-sdk-query-{stage}-second",
    )
    q_headers = _resolve_sdk_headers(
        operation="domain-service:query",
        envelope=envelope,
        static_assertion=cfg.second_tenant_sdk_query_assertion or cfg.sdk_query_assertion,
        sign_hook=cfg.sdk_sign_hook,
        dapr_token=cfg.dapr_app_token,
        catalog_root=cfg.catalog_root,
        catalog_epoch=cfg.catalog_epoch,
        timeout_seconds=cfg.timeout_seconds,
        forbidden=cfg.forbidden_values,
    )
    q_status, q_raw, _ = _http_post_json(cfg.sdk_query_url, envelope, q_headers, cfg.timeout_seconds)
    q_passed = False
    if q_status in (403, 404) and len(q_raw) == 0:
        q_passed = True
    elif q_status == 200:
        try:
            q_obj = json.loads(q_raw.decode("utf-8"), object_pairs_hook=_unique_json_object)
        except ValueError:
            q_obj = {}
        q_passed = (
            isinstance(q_obj, dict)
            and q_obj.keys() <= {"success", "payloadBytes", "payload", "errorMessage", "projectionType", "metadata"}
            and q_obj.get("success") is False
            and q_obj.get("payloadBytes") in (None, "")
            and q_obj.get("payload") is None
            and q_obj.get("errorMessage") in (None, "Forbidden", "safe-denial")
            and q_obj.get("projectionType") is None
            and q_obj.get("metadata") is None
        )
    checks.append({"route": "POST /query", "status_code": q_status, "passed": q_passed})
    if not q_passed:
        raise QualificationFailureError(
            "second_tenant_sdk_query_violation",
            f"Second-tenant SDK /query at stage '{stage}' did not fail closed without disclosure (status={q_status}).",
            {"stage": stage, "route": "POST /query", "status_code": q_status},
        )

    # SDK /process refusal for all four Project commands
    process_evidence_fields = {"resultPayload", "postCommandStateJson", "writerMode", "registryFingerprint"}
    sdk_commands = (
        ("CommitProjectTimeEntryRecord", capture_cmd, cfg.contributor_id, capture_id),
        ("CommitProjectTimeEntrySubmit", submit_cmd, cfg.contributor_id, cfg.entry_id),
        ("CommitProjectTimeEntryApprove", approve_cmd, cfg.approver_id, cfg.entry_id),
        ("CommitProjectTimeEntryCorrect", correct_cmd, cfg.approver_id, cfg.entry_id),
    )
    for cmd_short, inner_cmd, verified_actor, owner_id in sdk_commands:
        full_type = f"Hexalith.Timesheets.Server.TimeEntries.Commands.{cmd_short}"
        intent_payload = {
            "command": inner_cmd,
            "tenant": {"tenantId": cfg.second_tenant_id},
            "actor": {"partyId": verified_actor},
        }
        command_envelope = {
            "messageId": f"qualify-2nd-{cmd_short.lower()}-{stage}",
            "tenantId": cfg.second_tenant_id,
            "domain": "timesheets",
            "aggregateId": owner_id,
            "commandType": full_type,
            "payload": base64.b64encode(
                json.dumps(intent_payload, separators=(",", ":")).encode("utf-8")
            ).decode("ascii"),
            "correlationId": f"qualify-2nd-{cmd_short.lower()}-{stage}",
            "causationId": None,
            "userId": verified_actor,
            "extensions": {
                VERIFIED_ORIGIN_EXTENSION_KEY: "timesheets",
                VERIFIED_ACTOR_EXTENSION_KEY: verified_actor,
            },
        }
        process_body = {"command": command_envelope, "currentState": None}
        p_headers = _resolve_sdk_headers(
            operation="domain-service:process",
            envelope=process_body,
            static_assertion=cfg.second_tenant_sdk_process_assertion or cfg.sdk_process_assertion,
            sign_hook=cfg.sdk_sign_hook,
            dapr_token=cfg.dapr_app_token,
            catalog_root=cfg.catalog_root,
            catalog_epoch=cfg.catalog_epoch,
            timeout_seconds=cfg.timeout_seconds,
            forbidden=cfg.forbidden_values,
        )
        p_status, p_raw, _ = _http_post_json(cfg.sdk_process_url, process_body, p_headers, cfg.timeout_seconds)
        p_passed = False
        if p_status in (403, 404) and len(p_raw) == 0:
            p_passed = True
        elif p_status == 200:
            try:
                p_obj = json.loads(p_raw.decode("utf-8"), object_pairs_hook=_unique_json_object)
            except ValueError:
                p_obj = {}
            p_passed = (
                isinstance(p_obj, dict)
                and p_obj.keys() <= process_evidence_fields | {"isRejection", "events"}
                and p_obj.get("isRejection") is False
                and p_obj.get("events") == []
                and all(p_obj.get(field) is None for field in process_evidence_fields)
            )
        checks.append({"route": f"POST /process ({cmd_short})", "status_code": p_status, "passed": p_passed})
        if not p_passed:
            raise QualificationFailureError(
                "second_tenant_sdk_process_violation",
                f"Second-tenant SDK /process ({cmd_short}) at stage '{stage}' did not return NoOp/opaque denial (status={p_status}).",
                {"stage": stage, "route": f"POST /process ({cmd_short})", "status_code": p_status},
            )

    return {"stage": stage, "passed": True, "checks": checks}


def _collect_forbidden_secrets(values: list[str | None]) -> list[str]:
    result: list[str] = []
    for raw in values:
        if not isinstance(raw, str):
            continue
        stripped = raw.strip()
        if len(stripped) >= 4 and stripped not in result:
            result.append(stripped)
    return result


def _verify_sanitized(serialized: str, forbidden: list[str]) -> None:
    for secret in forbidden:
        if secret in serialized:
            raise QualificationFailureError(
                "sanitization_guard_triggered",
                "Qualification report failed sanitization check and was withheld.",
            )


def render_markdown_report(report: dict[str, Any]) -> str:
    """Renders a concise sanitized Markdown report from the structured qualification result."""
    lines = [
        "# Story 6.8 Project Workflow Qualification Report",
        "",
        f"- **Timestamp (UTC):** `{report['timestamp_utc']}`",
        f"- **Status:** `{report['status']}`",
        f"- **Reason code:** `{report['reason_code']}`",
        f"- **Summary:** {report['summary']}",
        "",
    ]
    if report.get("exercised_routes"):
        lines.append("## Exercised Entry Points")
        lines.append("")
        for route in report["exercised_routes"]:
            lines.append(f"- `{route}`")
        lines.append("")

    if report.get("snapshots"):
        lines.append("## Snapshot Comparison")
        lines.append("")
        lines.append("| Stage | Surface | Rows | Digest (SHA-256) |")
        lines.append("| --- | --- | --- | --- |")
        for stage, surfaces in report["snapshots"].items():
            for surface_name, info in surfaces.items():
                lines.append(
                    f"| `{stage}` | `{surface_name}` | `{info['row_count']}` | `{info['digest'][:16]}...` |"
                )
        lines.append("")

    if report.get("diffs"):
        lines.append("## Snapshot Diffs")
        lines.append("")
        for diff in report["diffs"]:
            lines.append(f"- `{diff}`")
        lines.append("")

    if report.get("second_tenant_probes"):
        lines.append("## Second-Tenant Negative Probes")
        lines.append("")
        lines.append("| Stage | Checks | Passed |")
        lines.append("| --- | --- | --- |")
        for probe in report["second_tenant_probes"]:
            lines.append(f"| `{probe['stage']}` | `{len(probe['checks'])}` | `{probe['passed']}` |")
        lines.append("")
        lines.append(report["second_tenant_evidence_scope"])
        lines.append("")

    if report.get("missing_prerequisites"):
        lines.append("## Unavailable Prerequisites")
        lines.append("")
        lines.append("| Prerequisite | Owner | Status |")
        lines.append("| --- | --- | --- |")
        for prereq in report["missing_prerequisites"]:
            lines.append(f"| `{prereq['item']}` | {prereq['owner']} | `{prereq['status']}` |")
        lines.append("")

    return "\n".join(lines)


@dataclass
class QualificationConfig:
    """Validated non-secret parameters and secret tokens loaded from environment variables."""

    timesheets_url: str
    tenant_id: str
    project_id: str
    activity_type_id: str
    contributor_id: str
    approver_id: str
    second_tenant_id: str
    entry_id: str
    service_date: str
    initial_minutes: int
    corrected_minutes: int
    correction_reason: str
    contributor_token: str
    approver_token: str
    second_tenant_token: str
    restart_hook: str | None
    rebuild_hook: str | None
    sdk_sign_hook: list[str]
    sdk_query_url: str
    sdk_process_url: str
    shared_rebuild_url: str | None
    owner_events_file: str | None
    catalog_fingerprint: str | None
    has_http_rebuild: bool
    sdk_query_assertion: str | None
    second_tenant_sdk_query_assertion: str | None
    sdk_process_assertion: str | None
    second_tenant_sdk_process_assertion: str | None
    rebuild_assertion: str | None
    dapr_app_token: str | None
    catalog_root: str | None
    catalog_epoch: str | None
    timeout_seconds: float
    convergence_timeout_seconds: float
    convergence_poll_interval: float
    json_out: str | None
    markdown_out: str | None
    forbidden_values: list[str] = field(default_factory=list)


def _validate_positive_finite(name: str, value: float) -> float:
    if not isinstance(value, (int, float)) or not math.isfinite(value) or value <= 0:
        raise QualificationUnavailableError(
            "invalid_numeric_option",
            f"Option '{name}' must be a finite positive number.",
            [{"item": name, "owner": "Release owner", "status": "invalid"}],
        )
    return float(value)


def _load_config(args: argparse.Namespace, env: dict[str, str]) -> QualificationConfig:
    missing: list[dict[str, str]] = []
    required_args = [
        ("timesheets_url", "--timesheets-url", "Platform / Release owner"),
        ("sdk_query_url", "--sdk-query-url", "Platform / Release owner"),
        ("sdk_process_url", "--sdk-process-url", "Platform / Release owner"),
        ("tenant_id", "--tenant-id", "Tenant owner"),
        ("project_id", "--project-id", "Tenant owner"),
        ("activity_type_id", "--activity-type-id", "Tenant owner"),
        ("contributor_id", "--contributor-id", "Tenant owner"),
        ("approver_id", "--approver-id", "Tenant owner"),
        ("second_tenant_id", "--second-tenant-id", "Platform / Tenant owner"),
    ]
    for attr, flag, owner in required_args:
        if not getattr(args, attr, None):
            missing.append({"item": flag, "owner": owner, "status": "missing"})

    contributor_token = env.get(ENV_CONTRIBUTOR_TOKEN, "").strip()
    approver_token = env.get(ENV_APPROVER_TOKEN, "").strip()
    second_tenant_token = env.get(ENV_SECOND_TENANT_TOKEN, "").strip()
    for env_name, val, owner in (
        (ENV_CONTRIBUTOR_TOKEN, contributor_token, "Tenant owner / Identity provider"),
        (ENV_APPROVER_TOKEN, approver_token, "Tenant owner / Identity provider"),
        (ENV_SECOND_TENANT_TOKEN, second_tenant_token, "Platform / Tenant owner"),
    ):
        if not val:
            missing.append({"item": env_name, "owner": owner, "status": "missing"})

    if not args.restart_hook:
        missing.append({"item": "--restart-hook", "owner": "Platform / Release owner", "status": "missing"})

    has_http_rebuild = bool(args.shared_rebuild_url and args.owner_events_file and args.catalog_fingerprint)
    has_hook_rebuild = bool(args.rebuild_hook)
    if not (has_http_rebuild or has_hook_rebuild):
        missing.append(
            {
                "item": "--rebuild-hook or (--shared-rebuild-url + --owner-events-file + --catalog-fingerprint)",
                "owner": "Platform / Release owner",
                "status": "missing",
            }
        )

    if missing:
        raise QualificationUnavailableError(
            "target_or_credentials_unavailable",
            "Deployed target endpoints, hooks, or credentials are unavailable; no remote mutation was attempted.",
            missing,
        )

    timeout_seconds = _validate_positive_finite("--timeout-seconds", args.timeout_seconds)
    convergence_timeout = _validate_positive_finite(
        "--convergence-timeout-seconds", args.convergence_timeout_seconds
    )
    convergence_poll = _validate_positive_finite(
        "--convergence-poll-interval", args.convergence_poll_interval
    )
    if args.initial_minutes <= 0 or args.corrected_minutes <= 0:
        raise QualificationUnavailableError(
            "invalid_duration_minutes",
            "--initial-minutes and --corrected-minutes must be positive integers.",
            [{"item": "--initial-minutes / --corrected-minutes", "owner": "Release owner", "status": "invalid"}],
        )
    if args.initial_minutes == args.corrected_minutes:
        raise QualificationUnavailableError(
            "identical_correction_minutes",
            "--corrected-minutes must differ from --initial-minutes to verify additive correction.",
            [{"item": "--corrected-minutes", "owner": "Release owner", "status": "invalid"}],
        )

    entry_id = args.entry_id or ("qualify-entry-" + secrets.token_hex(6))
    if not ENTRY_ID_RE.match(entry_id):
        raise QualificationUnavailableError(
            "invalid_entry_id",
            "--entry-id must match ^[A-Za-z0-9._-]{1,256}$.",
            [{"item": "--entry-id", "owner": "Release owner", "status": "invalid"}],
        )

    timesheets_url = _validate_endpoint_url("timesheets_url", args.timesheets_url, args.allow_loopback_http)
    sdk_query_url = _validate_endpoint_url("sdk_query_url", args.sdk_query_url, args.allow_loopback_http)
    sdk_process_url = _validate_endpoint_url("sdk_process_url", args.sdk_process_url, args.allow_loopback_http)
    shared_rebuild_url = (
        _validate_endpoint_url("shared_rebuild_url", args.shared_rebuild_url, args.allow_loopback_http)
        if args.shared_rebuild_url
        else None
    )

    if args.tenant_id == args.second_tenant_id:
        raise QualificationUnavailableError(
            "invalid_second_tenant",
            "--second-tenant-id must differ from --tenant-id.",
            [{"item": "--second-tenant-id", "owner": "Platform / Tenant owner", "status": "invalid"}],
        )

    sdk_query_assertion = env.get(ENV_SDK_QUERY_ASSERTION, "").strip() or None
    second_sdk_query_assertion = env.get(ENV_SECOND_TENANT_SDK_QUERY_ASSERTION, "").strip() or None
    sdk_process_assertion = env.get(ENV_SDK_PROCESS_ASSERTION, "").strip() or None
    second_sdk_process_assertion = env.get(ENV_SECOND_TENANT_SDK_PROCESS_ASSERTION, "").strip() or None
    rebuild_assertion = env.get(ENV_REBUILD_ASSERTION, "").strip() or None
    dapr_app_token = env.get(ENV_DAPR_APP_TOKEN, "").strip() or None
    catalog_root = env.get(ENV_CATALOG_ROOT, "").strip() or None
    catalog_epoch = env.get(ENV_CATALOG_EPOCH, "").strip() or None
    try:
        sdk_sign_hook = shlex.split(args.sdk_sign_hook or "")
    except ValueError as exc:
        raise QualificationUnavailableError(
            "invalid_hook_command",
            "SDK sign hook command has invalid shell quoting.",
            [{"item": "--sdk-sign-hook", "owner": "Platform / Release owner", "status": "invalid"}],
        ) from exc
    loopback_fixture = args.allow_loopback_http and all(
        _is_loopback_host(urllib.parse.urlsplit(url).hostname)
        for url in (timesheets_url, sdk_query_url, sdk_process_url)
    )
    has_fixture_assertions = (
        loopback_fixture
        and sdk_query_assertion is not None
        and (second_sdk_process_assertion or sdk_process_assertion) is not None
    )
    if not sdk_sign_hook and not has_fixture_assertions:
        missing.append({"item": "--sdk-sign-hook", "owner": "Platform / Release owner", "status": "missing"})
    if not dapr_app_token:
        missing.append({"item": ENV_DAPR_APP_TOKEN, "owner": "Platform", "status": "missing"})
    if has_http_rebuild and not rebuild_assertion:
        missing.append({"item": ENV_REBUILD_ASSERTION, "owner": "Platform / Release owner", "status": "missing"})
    if missing:
        raise QualificationUnavailableError(
            "target_or_credentials_unavailable",
            "SDK signing or receiver credentials are unavailable. No target requests were sent.",
            missing,
        )

    correction_reason = args.correction_reason or "Duration correction qualification"
    forbidden = _collect_forbidden_secrets(
        [
            contributor_token,
            approver_token,
            second_tenant_token,
            sdk_query_assertion,
            second_sdk_query_assertion,
            sdk_process_assertion,
            second_sdk_process_assertion,
            rebuild_assertion,
            dapr_app_token,
            correction_reason,
            args.contributor_id,
            args.approver_id,
            args.tenant_id,
            args.second_tenant_id,
            args.project_id,
            entry_id,
        ]
    )

    return QualificationConfig(
        timesheets_url=timesheets_url,
        tenant_id=args.tenant_id,
        project_id=args.project_id,
        activity_type_id=args.activity_type_id,
        contributor_id=args.contributor_id,
        approver_id=args.approver_id,
        second_tenant_id=args.second_tenant_id,
        entry_id=entry_id,
        service_date=args.service_date,
        initial_minutes=args.initial_minutes,
        corrected_minutes=args.corrected_minutes,
        correction_reason=correction_reason,
        contributor_token=contributor_token,
        approver_token=approver_token,
        second_tenant_token=second_tenant_token,
        restart_hook=args.restart_hook,
        rebuild_hook=args.rebuild_hook,
        sdk_sign_hook=sdk_sign_hook,
        sdk_query_url=sdk_query_url,
        sdk_process_url=sdk_process_url,
        shared_rebuild_url=shared_rebuild_url,
        owner_events_file=args.owner_events_file,
        catalog_fingerprint=args.catalog_fingerprint,
        has_http_rebuild=has_http_rebuild,
        sdk_query_assertion=sdk_query_assertion,
        second_tenant_sdk_query_assertion=second_sdk_query_assertion,
        sdk_process_assertion=sdk_process_assertion,
        second_tenant_sdk_process_assertion=second_sdk_process_assertion,
        rebuild_assertion=rebuild_assertion,
        dapr_app_token=dapr_app_token,
        catalog_root=catalog_root,
        catalog_epoch=catalog_epoch,
        timeout_seconds=timeout_seconds,
        convergence_timeout_seconds=convergence_timeout,
        convergence_poll_interval=convergence_poll,
        json_out=args.json_out,
        markdown_out=args.markdown_out,
        forbidden_values=forbidden,
    )


def _assert_baseline_semantics(
    cfg: QualificationConfig,
    stage: str,
    norm_all: dict[str, Any],
    norm_current: dict[str, Any],
) -> None:
    canon_all = norm_all["canonical"]
    if canon_all["freshness_state"] != "Fresh":
        raise QualificationFailureError(
            "ledger_not_fresh",
            f"Stage '{stage}' ledger reported non-Fresh state.",
            {"stage": stage},
        )
    if canon_all["canUseForExport"] is not True:
        raise QualificationFailureError(
            "ledger_not_export_ready",
            f"Stage '{stage}' ledger reported canUseForExport != true.",
            {"stage": stage},
        )
    rows = canon_all["rows"]
    current_rows = [r for r in rows if r["row_id"]["rowState"] == "Current"]
    superseded_rows = [r for r in rows if r["row_id"]["rowState"] == "Superseded"]
    if len(current_rows) != 1 or len(superseded_rows) != 1:
        raise QualificationFailureError(
            "unexpected_ledger_row_states",
            f"Stage '{stage}' expected 1 Current and 1 Superseded row.",
            {"stage": stage, "current": len(current_rows), "superseded": len(superseded_rows)},
        )
    current_row = current_rows[0]
    superseded_row = superseded_rows[0]
    if current_row["effective_values"]["durationMinutes"] != cfg.corrected_minutes:
        raise QualificationFailureError(
            "unexpected_current_duration",
            f"Stage '{stage}' Current row duration did not match corrected duration.",
            {"stage": stage},
        )
    if superseded_row["effective_values"]["durationMinutes"] != cfg.initial_minutes:
        raise QualificationFailureError(
            "unexpected_superseded_duration",
            f"Stage '{stage}' Superseded row duration did not match initial duration.",
            {"stage": stage},
        )
    for row in (current_row, superseded_row):
        corr = row.get("correction_lineage")
        if not isinstance(corr, dict):
            raise QualificationFailureError(
                "missing_correction_lineage",
                f"Stage '{stage}' ledger row omitted approvedCorrection lineage.",
                {"stage": stage},
            )
        prev_vals = corr.get("previousValues") or {}
        corr_vals = corr.get("correctedValues") or {}
        if prev_vals.get("durationMinutes") != cfg.initial_minutes or corr_vals.get("durationMinutes") != cfg.corrected_minutes:
            raise QualificationFailureError(
                "correction_lineage_values_mismatch",
                f"Stage '{stage}' approvedCorrection previous/corrected durations did not match expected values.",
                {"stage": stage},
            )

    canon_cur = norm_current["canonical"]
    if (
        canon_cur["row_count"] != 1
        or canon_cur["rows"][0]["row_id"]["rowState"] != "Current"
        or canon_cur["rows"][0]["effective_values"]["durationMinutes"] != cfg.corrected_minutes
    ):
        raise QualificationFailureError(
            "unexpected_current_only_ledger",
            f"Stage '{stage}' current-only ledger did not contain the expected single Current row.",
            {"stage": stage},
        )


def _poll_until_converged(
    cfg: QualificationConfig,
    read_fn,
    expected_rows: int,
    stage: str,
    surface: str,
) -> tuple[dict[str, Any], dict[str, Any]]:
    deadline = time.monotonic() + cfg.convergence_timeout_seconds
    last_exc: QualificationFailureError | None = None
    while True:
        try:
            page, meta = read_fn()
            norm = normalize_ledger_page(page, cfg.entry_id)
            if norm["canonical"]["row_count"] == expected_rows:
                return norm, meta
            last_exc = QualificationFailureError(
                "unexpected_ledger_row_count",
                f"Stage '{stage}' {surface} ledger returned {norm['canonical']['row_count']} rows; expected {expected_rows}.",
                {"stage": stage, "surface": surface, "row_count": norm["canonical"]["row_count"]},
            )
        except QualificationFailureError as exc:
            # Fail immediately on privacy/disclosure violations or structural corruption; poll only transient catch-up.
            transient_status = exc.details.get("status_code") in (404, 503)
            if exc.reason_code in ("human_ledger_read_failed", "sdk_ledger_query_failed") and transient_status:
                last_exc = exc
            elif exc.reason_code == "sdk_ledger_query_unsuccessful":
                last_exc = exc
            else:
                raise
        if time.monotonic() >= deadline:
            assert last_exc is not None
            raise last_exc
        time.sleep(min(cfg.convergence_poll_interval, max(deadline - time.monotonic(), 0.01)))


def _capture_stage_snapshots(
    cfg: QualificationConfig,
    stage: str,
) -> tuple[dict[str, dict[str, Any]], dict[str, dict[str, Any]]]:
    raw_snapshots: dict[str, dict[str, Any]] = {}
    summary: dict[str, dict[str, Any]] = {}

    norm_all, human_all_meta = _poll_until_converged(
        cfg,
        lambda: _post_human_ledger_all_pages(
            cfg.timesheets_url,
            cfg.approver_token,
            project_id=cfg.project_id,
            contributor_id=cfg.contributor_id,
            activity_type_id=cfg.activity_type_id,
            service_date=cfg.service_date,
            include_superseded=True,
            timeout_seconds=cfg.timeout_seconds,
        ),
        expected_rows=2,
        stage=stage,
        surface="human_primary_all",
    )
    norm_current, human_cur_meta = _poll_until_converged(
        cfg,
        lambda: _post_human_ledger_all_pages(
            cfg.timesheets_url,
            cfg.approver_token,
            project_id=cfg.project_id,
            contributor_id=cfg.contributor_id,
            activity_type_id=cfg.activity_type_id,
            service_date=cfg.service_date,
            include_superseded=False,
            timeout_seconds=cfg.timeout_seconds,
        ),
        expected_rows=1,
        stage=stage,
        surface="human_primary_current",
    )
    _assert_baseline_semantics(cfg, stage, norm_all, norm_current)

    norm_member, member_meta = _poll_until_converged(
        cfg,
        lambda: _post_human_ledger_all_pages(
            cfg.timesheets_url,
            cfg.contributor_token,
            project_id=cfg.project_id,
            contributor_id=cfg.contributor_id,
            activity_type_id=cfg.activity_type_id,
            service_date=cfg.service_date,
            include_superseded=True,
            timeout_seconds=cfg.timeout_seconds,
        ),
        expected_rows=2,
        stage=stage,
        surface="human_member_all",
    )
    member_diff = diff_normalized_snapshots(norm_all, norm_member, f"{stage}.primary_vs_member")
    if member_diff:
        raise QualificationFailureError(
            "human_member_snapshot_mismatch",
            f"Stage '{stage}' contributor ledger snapshot diverged from approver ledger.",
            {"stage": stage, "diffs": member_diff},
        )

    raw_snapshots["human_primary_all"] = norm_all
    summary["human_primary_all"] = {
        "row_count": norm_all["canonical"]["row_count"],
        "digest": norm_all["digest"],
        "pages": human_all_meta["pages"],
        "status_code": human_all_meta["status_code"],
        "elapsed_ms": human_all_meta["elapsed_ms"],
    }
    raw_snapshots["human_primary_current"] = norm_current
    summary["human_primary_current"] = {
        "row_count": norm_current["canonical"]["row_count"],
        "digest": norm_current["digest"],
        "pages": human_cur_meta["pages"],
        "status_code": human_cur_meta["status_code"],
        "elapsed_ms": human_cur_meta["elapsed_ms"],
    }
    raw_snapshots["human_member_all"] = norm_member
    summary["human_member_all"] = {
        "row_count": norm_member["canonical"]["row_count"],
        "digest": norm_member["digest"],
        "pages": member_meta["pages"],
        "status_code": member_meta["status_code"],
        "elapsed_ms": member_meta["elapsed_ms"],
    }

    norm_sdk, sdk_meta = _poll_until_converged(
        cfg,
        lambda: _post_sdk_ledger_query_all_pages(
            cfg, stage=stage, actor_id=cfg.approver_id, include_superseded=True
        ),
        expected_rows=2,
        stage=stage,
        surface="sdk_primary_all",
    )
    human_vs_sdk = diff_normalized_snapshots(norm_all, norm_sdk, f"{stage}.human_vs_sdk")
    if human_vs_sdk:
        raise QualificationFailureError(
            "human_sdk_snapshot_mismatch",
            f"Stage '{stage}' human and SDK ledger snapshots diverged.",
            {"stage": stage, "diffs": human_vs_sdk},
        )
    if norm_all["export_snapshot_id_hash"] != norm_sdk["export_snapshot_id_hash"]:
        raise QualificationFailureError(
            "human_sdk_snapshot_id_mismatch",
            f"Stage '{stage}' human and SDK ledger snapshot IDs differed.",
            {"stage": stage},
        )
    raw_snapshots["sdk_primary_all"] = norm_sdk
    summary["sdk_primary_all"] = {
        "row_count": norm_sdk["canonical"]["row_count"],
        "digest": norm_sdk["digest"],
        "pages": sdk_meta["pages"],
        "status_code": sdk_meta["status_code"],
        "elapsed_ms": sdk_meta["elapsed_ms"],
    }

    return raw_snapshots, summary


def run_qualification(cfg: QualificationConfig) -> dict[str, Any]:
    """Executes the full Story 6.8 qualification sequence against the supplied target."""
    exercised_routes = [f"{method} {path}" for method, path in (*HUMAN_ROUTES, SDK_QUERY_ROUTE, SDK_PROCESS_ROUTE)]
    if cfg.has_http_rebuild:
        exercised_routes.append(f"{SHARED_REBUILD_ROUTE[0]} {SHARED_REBUILD_ROUTE[1]}")

    rebuild_headers = _workload_headers(
        cfg.rebuild_assertion, cfg.dapr_app_token, cfg.catalog_root, cfg.catalog_epoch
    )

    run_nonce = secrets.token_hex(6)
    quoted_entry = urllib.parse.quote(cfg.entry_id, safe="")
    capture_payload = {
        "timeEntryId": {"value": cfg.entry_id},
        "target": {"targetKind": "Project", "targetId": cfg.project_id},
        "contributor": {"partyId": cfg.contributor_id},
        "activityTypeId": {"value": cfg.activity_type_id},
        "serviceDate": cfg.service_date,
        "durationMinutes": cfg.initial_minutes,
        "billableState": "Billable",
        "contributorCategory": "Employee",
    }
    submit_payload = {
        "timeEntrySubmissionId": {"value": f"sub-{run_nonce}"},
        "timeEntryIds": [{"value": cfg.entry_id}],
        "submissionScope": "SelectedEntries",
    }
    approve_payload = {
        "timeEntryId": {"value": cfg.entry_id},
        "timeEntryApprovalDecisionId": {"value": f"dec-{run_nonce}"},
    }
    correction_payload = {
        "timeEntryId": {"value": cfg.entry_id},
        "timeEntryCorrectionId": {"value": f"cor-{run_nonce}"},
        "target": {"targetKind": "Project", "targetId": cfg.project_id},
        "contributor": {"partyId": cfg.contributor_id},
        "activityTypeId": {"value": cfg.activity_type_id},
        "serviceDate": cfg.service_date,
        "durationMinutes": cfg.corrected_minutes,
        "billableState": "Billable",
        "contributorCategory": "Employee",
        "reason": {"value": cfg.correction_reason},
    }

    # Stage 1: Capture -> Submit -> Approve -> Correct
    mutations = [
        _post_human_mutation(
            cfg.timesheets_url,
            "/api/timesheets/time-entries",
            "/api/timesheets/time-entries",
            cfg.contributor_token,
            f"qualify-capture-{run_nonce}",
            capture_payload,
            cfg.timeout_seconds,
        ),
        _post_human_mutation(
            cfg.timesheets_url,
            f"/api/timesheets/time-entries/{quoted_entry}/submit",
            "/api/timesheets/time-entries/{id}/submit",
            cfg.contributor_token,
            f"qualify-submit-{run_nonce}",
            submit_payload,
            cfg.timeout_seconds,
        ),
        _post_human_mutation(
            cfg.timesheets_url,
            f"/api/timesheets/time-entries/{quoted_entry}/approve",
            "/api/timesheets/time-entries/{id}/approve",
            cfg.approver_token,
            f"qualify-approve-{run_nonce}",
            approve_payload,
            cfg.timeout_seconds,
        ),
        _post_human_mutation(
            cfg.timesheets_url,
            f"/api/timesheets/time-entries/{quoted_entry}/corrections",
            "/api/timesheets/time-entries/{id}/corrections",
            cfg.approver_token,
            f"qualify-correct-{run_nonce}",
            correction_payload,
            cfg.timeout_seconds,
        ),
    ]

    snapshots_summary: dict[str, dict[str, Any]] = {}
    second_tenant_probes: list[dict[str, Any]] = []

    pre_raw, snapshots_summary["pre_restart"] = _capture_stage_snapshots(cfg, "pre_restart")
    second_tenant_probes.append(_run_second_tenant_probes(cfg, "pre_restart"))

    # Stage 2: Restart host/actor and compare snapshots
    restart_result = _run_operator_hook(cfg.restart_hook or "", "restart", cfg.timeout_seconds)
    second_tenant_probes.append(_run_second_tenant_probes(cfg, "post_restart"))
    post_restart_raw, snapshots_summary["post_restart"] = _capture_stage_snapshots(cfg, "post_restart")
    diffs: list[str] = []
    for surface in pre_raw:
        diffs.extend(diff_normalized_snapshots(pre_raw[surface], post_restart_raw[surface], f"post_restart.{surface}"))
    if diffs:
        raise QualificationFailureError(
            "post_restart_snapshot_mismatch",
            "Post-restart ledger snapshots did not match pre-restart baseline.",
            {"diffs": diffs},
        )
    # Stage 3: Shared owner-event rebuild and compare snapshots
    pre_rebuild_snapshot_id = post_restart_raw["human_primary_all"]["export_snapshot_id_hash"]
    if not pre_rebuild_snapshot_id:
        raise QualificationFailureError(
            "rebuild_snapshot_id_missing",
            "The pre-rebuild ledger read omitted exportSnapshotId.",
        )
    if cfg.has_http_rebuild:
        assert cfg.shared_rebuild_url and cfg.owner_events_file and cfg.catalog_fingerprint
        owners = _load_rebuild_owners(cfg.owner_events_file, cfg.entry_id)
        rebuild_result = run_http_shared_rebuild(
            cfg.shared_rebuild_url,
            cfg.tenant_id,
            owners,
            cfg.catalog_fingerprint,
            rebuild_headers,
            cfg.timeout_seconds,
        )
    else:
        rebuild_result = _run_operator_hook(cfg.rebuild_hook or "", "rebuild", cfg.timeout_seconds)

    post_rebuild_raw, snapshots_summary["post_rebuild"] = _capture_stage_snapshots(cfg, "post_rebuild")
    for surface in pre_raw:
        diffs.extend(diff_normalized_snapshots(pre_raw[surface], post_rebuild_raw[surface], f"post_rebuild.{surface}"))
    if diffs:
        raise QualificationFailureError(
            "post_rebuild_snapshot_mismatch",
            "Post-rebuild ledger snapshots did not match pre-restart baseline.",
            {"diffs": diffs},
        )

    post_rebuild_snapshot_id = post_rebuild_raw["human_primary_all"]["export_snapshot_id_hash"]
    if not post_rebuild_snapshot_id:
        raise QualificationFailureError(
            "rebuild_snapshot_id_missing",
            "The post-rebuild ledger read omitted exportSnapshotId.",
        )
    if pre_rebuild_snapshot_id == post_rebuild_snapshot_id:
        raise QualificationFailureError(
            "rebuild_snapshot_id_unchanged",
            "Post-rebuild exportSnapshotId did not change from the pre-rebuild generation.",
        )

    second_tenant_probes.append(_run_second_tenant_probes(cfg, "post_rebuild"))

    return {
        "schema_version": 1,
        "story": "6.8",
        "timestamp_utc": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "status": "passed",
        "reason_code": "qualified",
        "summary": "Capture, submit, approve, correction, restart, shared rebuild, and repeated second-tenant denials all passed.",
        "entry_hash": _hash_identifier(cfg.entry_id),
        "primary_scope_hash": _hash_identifier(cfg.tenant_id),
        "secondary_scope_hash": _hash_identifier(cfg.second_tenant_id),
        "exercised_routes": exercised_routes,
        "mutations": mutations,
        "restart": restart_result,
        "rebuild": rebuild_result,
        "rebuild_snapshot_ids": {"before_hash": pre_rebuild_snapshot_id, "after_hash": post_rebuild_snapshot_id},
        "snapshots": snapshots_summary,
        "diffs": diffs,
        "second_tenant_probes": second_tenant_probes,
        "second_tenant_evidence_scope": (
            "The probes verify HTTP and SDK responses. The release owner verifies zero persisted events in EventStore."
        ),
        "missing_prerequisites": [],
    }


def _write_reports(
    report: dict[str, Any], forbidden: list[str], json_out: str | None, markdown_out: str | None
) -> tuple[str, str]:
    json_text = json.dumps(report, indent=2, sort_keys=True) + "\n"
    md_text = render_markdown_report(report) + "\n"
    _verify_sanitized(json_text, forbidden)
    _verify_sanitized(md_text, forbidden)
    if json_out:
        out_path = Path(json_out)
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(json_text, encoding="utf-8")
    if markdown_out:
        out_path = Path(markdown_out)
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(md_text, encoding="utf-8")
    return json_text, md_text


def _safe_emit_reports(
    report: dict[str, Any],
    forbidden: list[str],
    json_out: str | None,
    markdown_out: str | None,
    exit_code: int,
) -> int:
    try:
        json_text, _ = _write_reports(report, forbidden, json_out, markdown_out)
        sys.stdout.write(json_text)
        return exit_code
    except (QualificationFailureError, OSError):
        sys.stdout.write(FALLBACK_ERROR_JSON)
        return EXIT_FAILED


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Repeatable deployed-target qualification CLI for the Story 6.7 Project workflow."
    )
    parser.add_argument("--timesheets-url", help="HTTPS origin of the deployed Timesheets HTTP host.")
    parser.add_argument("--sdk-query-url", help="Required HTTPS URL for SDK POST /query verification.")
    parser.add_argument("--sdk-process-url", help="Required HTTPS URL for second-tenant SDK POST /process probes.")
    parser.add_argument("--sdk-sign-hook", help="Deployed signer receiving {operation,envelope} JSON on stdin and returning a signed assertion on stdout.")
    parser.add_argument("--shared-rebuild-url", help="Optional HTTPS URL for HTTP POST /project/rebuild/shared/v1.")
    parser.add_argument("--owner-events-file", help="Path to JSON array of {aggregateId, events} owner histories or single-owner event list.")
    parser.add_argument("--catalog-fingerprint", help="Route catalog fingerprint for HTTP /project/rebuild/shared/v1.")
    parser.add_argument("--tenant-id", help="Enrolled primary tenant identifier.")
    parser.add_argument("--project-id", help="Enrolled Project identifier.")
    parser.add_argument("--activity-type-id", help="Eligible Activity Type identifier.")
    parser.add_argument("--contributor-id", help="Authenticated contributor Party identifier.")
    parser.add_argument("--approver-id", help="Configured Project approver Party identifier.")
    parser.add_argument("--second-tenant-id", help="Second tenant identifier for negative isolation checks.")
    parser.add_argument("--entry-id", help="Optional explicit Time Entry identifier.")
    parser.add_argument("--service-date", default="2026-11-28", help="Service date (YYYY-MM-DD).")
    parser.add_argument("--initial-minutes", type=int, default=60, help="Initial captured duration in minutes.")
    parser.add_argument("--corrected-minutes", type=int, default=75, help="Corrected duration in minutes.")
    parser.add_argument("--correction-reason", default="Duration correction qualification", help="Correction reason text (never logged).")
    parser.add_argument("--restart-hook", help="Operator command to restart host/actor between stages 1 and 2.")
    parser.add_argument("--rebuild-hook", help="Operator command to rebuild approved-time-ledger between stages 2 and 3.")
    parser.add_argument("--timeout-seconds", type=float, default=30.0, help="Per-request and hook timeout in seconds.")
    parser.add_argument("--convergence-timeout-seconds", type=float, default=10.0, help="Max seconds to poll ledger reads for async projection convergence.")
    parser.add_argument("--convergence-poll-interval", type=float, default=0.25, help="Seconds between ledger convergence polls.")
    parser.add_argument("--allow-loopback-http", action="store_true", help="Allow http:// only on loopback addresses for local stub tests.")
    parser.add_argument("--json-out", help="Path to write sanitized JSON qualification report.")
    parser.add_argument("--markdown-out", help="Path to write sanitized Markdown qualification report.")
    return parser


def main(argv: list[str] | None = None, env: dict[str, str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    effective_env = dict(os.environ if env is None else env)
    forbidden = _collect_forbidden_secrets(
        [
            effective_env.get(ENV_CONTRIBUTOR_TOKEN),
            effective_env.get(ENV_APPROVER_TOKEN),
            effective_env.get(ENV_SECOND_TENANT_TOKEN),
            effective_env.get(ENV_SDK_QUERY_ASSERTION),
            effective_env.get(ENV_SECOND_TENANT_SDK_QUERY_ASSERTION),
            effective_env.get(ENV_SDK_PROCESS_ASSERTION),
            effective_env.get(ENV_SECOND_TENANT_SDK_PROCESS_ASSERTION),
            effective_env.get(ENV_REBUILD_ASSERTION),
            effective_env.get(ENV_DAPR_APP_TOKEN),
            args.correction_reason,
            args.contributor_id,
            args.approver_id,
            args.tenant_id,
            args.second_tenant_id,
            args.project_id,
            args.entry_id,
        ]
    )

    try:
        cfg = _load_config(args, effective_env)
        forbidden = cfg.forbidden_values
        report = run_qualification(cfg)
        return _safe_emit_reports(report, forbidden, cfg.json_out, cfg.markdown_out, EXIT_OK)
    except QualificationUnavailableError as exc:
        report = {
            "schema_version": 1,
            "story": "6.8",
            "timestamp_utc": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
            "status": "unavailable",
            "reason_code": exc.reason_code,
            "summary": exc.summary,
            "exercised_routes": [],
            "diffs": [],
            "second_tenant_probes": [],
            "missing_prerequisites": exc.missing_prerequisites,
        }
        return _safe_emit_reports(report, forbidden, args.json_out, args.markdown_out, EXIT_UNAVAILABLE)
    except QualificationFailureError as exc:
        report = {
            "schema_version": 1,
            "story": "6.8",
            "timestamp_utc": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
            "status": "failed",
            "reason_code": exc.reason_code,
            "summary": exc.summary,
            "details": exc.details,
            "diffs": exc.details.get("diffs", []),
            "missing_prerequisites": [],
        }
        return _safe_emit_reports(report, forbidden, args.json_out, args.markdown_out, EXIT_FAILED)


if __name__ == "__main__":
    raise SystemExit(main())
