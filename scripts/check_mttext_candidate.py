#!/usr/bin/env python3
"""MCP acceptance probe for the mt-text-client candidate build.

Checks the two contracts the refactoring plan makes non-negotiable:

  A. Snapshot previews (mt_config_restore with confirm=false)
       1. valid settings in LIST form   ([{Key,Value}, ...] — what
          `settings get` returns and what mt_config_snapshot writes)
       2. valid settings in OBJECT form ({"Key": value, ...})
       -> both must return status=dry_run with an integer settings_total
          equal to the number of entries in the file, and no error.
       3. invalid snapshot form #1 (settings is a scalar)
       4. invalid snapshot form #2 (list entry without Key)
       -> both must set the MCP error indicator and carry the domain code
          invalid_snapshot in the body, nested error, or envelope.

  B. Invalid order types (mt_orders_place with confirm=false)
       5. a non-enum word ("WEIRD")
       6. a numeric enum value ("1")
       -> both must set the MCP error indicator and carry invalid_order_type
          BEFORE any connection lookup, and must not place anything.

Every call uses confirm=false, so the probe cannot mutate a profile even when
it runs against a live Core.

Usage:
    python3 check_mttext_candidate.py /path/to/candidate/MTTextClient.dll
    python3 scripts/check_mttext_candidate.py --pretty   # built binary, human output

Default output is one JSON object (redirect it to candidate-probe.json).

Exit status: 0 when all six contract cases pass, 1 when any fails, 2 when the
probe could not complete (candidate missing, no .NET runtime, server died).
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
from dataclasses import dataclass, field
from typing import Any

PROTOCOL_VERSION = "2024-11-05"
CLIENT_INFO = {"name": "check_mttext_candidate", "version": "1.0"}


# --------------------------------------------------------------------------- #
# Minimal JSON-RPC / MCP stdio client
# --------------------------------------------------------------------------- #
class McpClient:
    def __init__(self, target: str, timeout: float = 30.0,
                 env: dict[str, str] | None = None) -> None:
        self.timeout = timeout
        self._next_id = 1
        # Accept either a published executable or the release .dll that the
        # plan's invocation shows (python3 check_mttext_candidate.py <dll>).
        cmd = [target] if not target.lower().endswith(".dll") else ["dotnet", target]
        cmd.append("--mcp")
        self.proc = subprocess.Popen(
            cmd,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            bufsize=1,
            env=env if env is not None else os.environ.copy(),
        )

    def _send(self, payload: dict[str, Any]) -> None:
        assert self.proc.stdin is not None
        self.proc.stdin.write(json.dumps(payload) + "\n")
        self.proc.stdin.flush()

    def _read_response(self, want_id: int, deadline: float) -> dict[str, Any]:
        assert self.proc.stdout is not None
        while time.monotonic() < deadline:
            line = self.proc.stdout.readline()
            if line == "":
                raise RuntimeError(
                    "server closed stdout; stderr tail: " + self.stderr_tail()
                )
            line = line.strip()
            if not line:
                continue
            try:
                msg = json.loads(line)
            except json.JSONDecodeError:
                continue  # banner / log line on stdout
            if msg.get("id") == want_id:
                return msg
        raise TimeoutError(f"no response for id={want_id} within {self.timeout}s")

    def request(self, method: str, params: dict[str, Any] | None = None) -> dict[str, Any]:
        msg_id = self._next_id
        self._next_id += 1
        payload: dict[str, Any] = {"jsonrpc": "2.0", "id": msg_id, "method": method}
        if params is not None:
            payload["params"] = params
        self._send(payload)
        return self._read_response(msg_id, time.monotonic() + self.timeout)

    def notify(self, method: str, params: dict[str, Any] | None = None) -> None:
        payload: dict[str, Any] = {"jsonrpc": "2.0", "method": method}
        if params is not None:
            payload["params"] = params
        self._send(payload)

    def handshake(self) -> dict[str, Any]:
        resp = self.request(
            "initialize",
            {
                "protocolVersion": PROTOCOL_VERSION,
                "capabilities": {},
                "clientInfo": CLIENT_INFO,
            },
        )
        self.notify("notifications/initialized", {})
        return resp

    def call_tool(self, name: str, arguments: dict[str, Any]) -> dict[str, Any]:
        return self.request(
            "tools/call", {"name": name, "arguments": arguments}
        )

    def stderr_tail(self, limit: int = 800) -> str:
        if self.proc.stderr is None:
            return ""
        try:
            self.proc.stderr.flush()
        except Exception:
            pass
        try:
            return (self.proc.stderr.read() or "")[-limit:]
        except Exception:
            return ""

    def close(self) -> None:
        try:
            if self.proc.stdin:
                self.proc.stdin.close()
        except Exception:
            pass
        try:
            self.proc.terminate()
            self.proc.wait(timeout=5)
        except Exception:
            try:
                self.proc.kill()
            except Exception:
                pass


# --------------------------------------------------------------------------- #
# Result helpers
# --------------------------------------------------------------------------- #
def result_body(resp: dict[str, Any]) -> tuple[dict[str, Any] | None, str]:
    """Return (parsed_body_or_None, raw_text)."""
    result = resp.get("result") or {}
    content = result.get("content") or []
    raw = ""
    for item in content:
        if isinstance(item, dict) and item.get("type") == "text":
            raw = item.get("text") or ""
            break
    body = None
    if raw:
        try:
            parsed = json.loads(raw)
            if isinstance(parsed, dict):
                body = parsed
        except json.JSONDecodeError:
            pass
    return body, raw


def is_error(resp: dict[str, Any]) -> bool:
    if "error" in resp:
        return True
    result = resp.get("result") or {}
    return bool(result.get("isError"))


def error_code(resp: dict[str, Any]) -> str:
    """Find the domain code anywhere the contract allows it to live."""
    blob: list[str] = []

    if isinstance(resp.get("error"), dict):
        err = resp["error"]
        blob.append(json.dumps(err))
        for key in ("code", "data", "message"):
            val = err.get(key)
            if isinstance(val, str):
                blob.append(val)

    result = resp.get("result") or {}
    for key in ("code", "error", "data"):
        val = result.get(key)
        if isinstance(val, str):
            blob.append(val)
        elif isinstance(val, dict):
            blob.append(json.dumps(val))

    body, raw = result_body(resp)
    if body:
        blob.append(json.dumps(body))
        for key in ("code", "error", "message"):
            val = body.get(key)
            if isinstance(val, str):
                blob.append(val)
    if raw:
        blob.append(raw)
    return " ".join(blob)


def has_code(resp: dict[str, Any], code: str) -> bool:
    return code in error_code(resp)


def nested(body: dict[str, Any] | None, key: str) -> Any:
    if not body:
        return None
    return body.get(key)


# --------------------------------------------------------------------------- #
# Checks
# --------------------------------------------------------------------------- #
@dataclass
class CheckResult:
    name: str
    ok: bool
    detail: str
    extra: dict[str, Any] = field(default_factory=dict)


def write_snapshot(directory: str, name: str, payload: Any) -> str:
    path = os.path.join(directory, name)
    with open(path, "w", encoding="utf-8") as fh:
        json.dump(payload, fh, indent=2)
    return path


def check_preview_list(client: McpClient, tmp: str) -> CheckResult:
    entries = [
        {"Key": "Core.A", "Value": "1"},
        {"Key": "Core.B", "Value": "two"},
        {"Key": "Core.C", "Value": "3.5"},
    ]
    path = write_snapshot(
        tmp, "snapshot_list.json", {"profile": "probe", "settings": entries}
    )
    resp = client.call_tool("mt_config_restore", {"path": path, "confirm": False})
    body, raw = result_body(resp)
    total = nested(body, "settings_total")
    ok = (
        not is_error(resp)
        and isinstance(total, int)
        and total == len(entries)
        and nested(body, "status") == "dry_run"
        and nested(body, "settings_applied") == 0
    )
    return CheckResult(
        "preview: list form reports its entry count",
        ok,
        f"status={nested(body, 'status')} settings_total={total!r} isError={is_error(resp)}"
        + ("" if ok else f" raw={raw[:200]}"),
        {"expected_total": len(entries)},
    )


def check_preview_object(client: McpClient, tmp: str) -> CheckResult:
    settings = {"Core.A": "1", "Core.B": "two"}
    path = write_snapshot(tmp, "snapshot_object.json", {"settings": settings})
    resp = client.call_tool("mt_config_restore", {"path": path, "confirm": False})
    body, raw = result_body(resp)
    total = nested(body, "settings_total")
    ok = (
        not is_error(resp)
        and isinstance(total, int)
        and total == len(settings)
        and nested(body, "status") == "dry_run"
        and nested(body, "settings_applied") == 0
    )
    return CheckResult(
        "preview: object form reports its entry count",
        ok,
        f"status={nested(body, 'status')} settings_total={total!r} isError={is_error(resp)}"
        + ("" if ok else f" raw={raw[:200]}"),
        {"expected_total": len(settings)},
    )


def check_invalid_snapshot_scalar(client: McpClient, tmp: str) -> CheckResult:
    path = write_snapshot(
        tmp, "snapshot_invalid_scalar.json", {"settings": "not-a-settings-block"}
    )
    resp = client.call_tool("mt_config_restore", {"path": path, "confirm": False})
    ok = is_error(resp) and has_code(resp, "invalid_snapshot")
    body, _ = result_body(resp)
    return CheckResult(
        "invalid snapshot: scalar settings block",
        ok,
        f"isError={is_error(resp)} code={nested(body, 'code')!r}",
    )


def check_invalid_snapshot_entry(client: McpClient, tmp: str) -> CheckResult:
    path = write_snapshot(
        tmp,
        "snapshot_invalid_entry.json",
        {"settings": [{"Key": "Core.A", "Value": "1"}, {"Value": "orphan"}]},
    )
    resp = client.call_tool("mt_config_restore", {"path": path, "confirm": False})
    ok = is_error(resp) and has_code(resp, "invalid_snapshot")
    body, _ = result_body(resp)
    return CheckResult(
        "invalid snapshot: list entry without Key",
        ok,
        f"isError={is_error(resp)} code={nested(body, 'code')!r}",
    )


def check_invalid_order_type_word(client: McpClient) -> CheckResult:
    resp = client.call_tool(
        "mt_orders_place",
        {
            "profile": "probe",
            "symbol": "BTCUSDT",
            "side": "BUY",
            "qty": "1",
            "price": "0.5",
            "type": "WEIRD",
            "confirm": False,
        },
    )
    body, raw = result_body(resp)
    ok = is_error(resp) and has_code(resp, "invalid_order_type")
    return CheckResult(
        "invalid order type: 'WEIRD' rejected",
        ok,
        f"isError={is_error(resp)} code={nested(body, 'code')!r}"
        + ("" if ok else f" raw={raw[:200]}"),
    )


def check_invalid_order_type_numeric(client: McpClient) -> CheckResult:
    resp = client.call_tool(
        "mt_orders_place",
        {
            "profile": "probe",
            "symbol": "BTCUSDT",
            "side": "BUY",
            "qty": "1",
            "price": "0.5",
            "type": "1",
            "confirm": False,
        },
    )
    body, raw = result_body(resp)
    ok = is_error(resp) and has_code(resp, "invalid_order_type")
    return CheckResult(
        "invalid order type: numeric '1' rejected",
        ok,
        f"isError={is_error(resp)} code={nested(body, 'code')!r}"
        + ("" if ok else f" raw={raw[:200]}"),
    )


# --------------------------------------------------------------------------- #
# Driver
# --------------------------------------------------------------------------- #
def _sha256(path: str) -> str:
    digest = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def default_binary() -> str:
    here = os.path.dirname(os.path.abspath(__file__))
    root = os.path.dirname(here)
    return os.path.join(root, "bin", "Release", "net8.0", "MTTextClient")


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "target",
        nargs="?",
        default=default_binary(),
        help="MTTextClient.dll from the candidate release (or the executable)",
    )
    parser.add_argument(
        "--pretty", action="store_true", help="print human-readable lines instead of one JSON object"
    )
    parser.add_argument("--timeout", type=float, default=30.0)
    args = parser.parse_args(argv)

    target = args.target
    if not os.path.exists(target):
        print(json.dumps({"error": "candidate_not_found", "target": target}))
        return 2

    # Isolated home + scratch directory: the server must not read or write the
    # operator's real ~/.mt-snapshots, profiles or tokens while the probe runs.
    home = tempfile.mkdtemp(prefix="mttext-probe-home-")
    work = tempfile.mkdtemp(prefix="mttext-probe-files-")
    env = os.environ.copy()
    env.update(
        {
            "HOME": home,
            "USERPROFILE": home,
            "XDG_CONFIG_HOME": os.path.join(home, ".config"),
        }
    )

    client: McpClient | None = None
    results: list[CheckResult] = []
    server_info: dict[str, Any] = {}
    tool_names: list[str] = []
    try:
        client = McpClient(target, timeout=args.timeout, env=env)
        init = client.handshake()
        server_info = (init.get("result") or {}).get("serverInfo") or {}
        tools_resp = client.request("tools/list", {})
        tool_names = sorted(
            t.get("name", "") for t in ((tools_resp.get("result") or {}).get("tools") or [])
        )
        results = [
            check_preview_list(client, work),
            check_preview_object(client, work),
            check_invalid_snapshot_scalar(client, work),
            check_invalid_snapshot_entry(client, work),
            check_invalid_order_type_word(client),
            check_invalid_order_type_numeric(client),
        ]
    except Exception as exc:  # noqa: BLE001 - probe reports, never crashes silently
        print(
            json.dumps(
                {
                    "error": "probe_incomplete",
                    "detail": str(exc),
                    "target": target,
                    "completed_checks": [r.name for r in results],
                }
            )
        )
        return 2
    finally:
        if client is not None:
            client.close()
        shutil.rmtree(home, ignore_errors=True)
        shutil.rmtree(work, ignore_errors=True)

    passed = sum(1 for r in results if r.ok)
    payload = {
        "target": os.path.abspath(target),
        "target_sha256": _sha256(target),
        "server": server_info,
        "tool_count": len(tool_names),
        "catalog_sha256": hashlib.sha256("\n".join(tool_names).encode()).hexdigest(),
        "passed": passed,
        "total": len(results),
        "results": [
            {"name": r.name, "ok": r.ok, "detail": r.detail, **r.extra}
            for r in results
        ],
    }

    if args.pretty:
        for r in results:
            print(f"[{'PASS' if r.ok else 'FAIL'}] {r.name}")
            print(f"       {r.detail}")
        print(f"\n{passed}/{len(results)} checks passed")
    else:
        print(json.dumps(payload, indent=2))
    return 0 if passed == len(results) else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
