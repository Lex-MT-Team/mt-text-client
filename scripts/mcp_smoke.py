#!/usr/bin/env python3
"""Live MCP smoke test for the MT Text Client against the bench core.

Spawns the client in --mcp mode, performs the JSON-RPC handshake, lists the
tools, then calls a fixed set of read-only tools against the running core and
validates each tool's payload, not just its envelope. An empty result object,
a missing content block, or a payload without the keys that tool promises is a
failure even if the JSON-RPC call itself succeeded.

Usage: mcp_smoke.py <client-binary> --profile P [--timeout 25] [--home DIR]
       mcp_smoke.py --self-test
"""
import argparse
import json
import os
import re
import subprocess
import sys
import threading
import time

READ_TOOLS = [
    ("mt_core_status", {}),
    ("mt_core_license", {}),
    ("mt_core_readiness", {}),
    ("mt_account_summary", {}),
    ("mt_account_balance", {}),
    ("mt_exchange_pairs", {"limit": 5}),
    ("mt_algos_list", {}),
    ("mt_status", {}),
]


def send(proc, obj):
    proc.stdin.write(json.dumps(obj) + "\n")
    proc.stdin.flush()


def read_one(proc, timeout, expected_id):
    deadline = time.time() + timeout
    while time.time() < deadline:
        box = {}
        reader = threading.Thread(target=lambda: box.setdefault("line", proc.stdout.readline()), daemon=True)
        reader.start()
        reader.join(max(0.0, deadline - time.time()))
        if reader.is_alive():
            return None
        line = box.get("line")
        if not line:
            return None
        line = line.strip()
        if not line:
            continue
        try:
            response = json.loads(line)
        except json.JSONDecodeError:
            print(json.dumps({"non_json_line": line[:300]}), flush=True)
            continue
        if response.get("id") != expected_id:
            print(json.dumps({"unexpected_id": response.get("id"), "expected": expected_id}), flush=True)
            continue
        return response
    return None


def extract_payload(response):
    """Return (payload, reason). payload is a dict only when the tool returned
    a JSON object; an empty envelope is a failure."""
    if not isinstance(response, dict) or "result" not in response:
        return None, "no result object"
    result = response["result"]
    if not isinstance(result, dict):
        return None, "result is not an object"
    if result.get("isError"):
        return None, "isError"
    content = result.get("content")
    if not isinstance(content, list) or not content:
        return None, "no content blocks"
    text = ""
    for part in content:
        if isinstance(part, dict) and part.get("type") == "text":
            text = part.get("text", "")
            break
    if not text.strip():
        return None, "empty text content"
    try:
        payload = json.loads(text)
    except json.JSONDecodeError:
        return None, "text is not JSON"
    if not isinstance(payload, dict):
        return None, "payload is not an object"
    return payload, ""


def _require(payload, keys):
    data = payload.get("data")
    if not isinstance(data, dict):
        return False, "data is not an object"
    missing = [k for k in keys if k not in data]
    if missing:
        return False, "missing data keys: " + ",".join(missing)
    return True, ""


def validate(name, payload):
    """Validate a tool payload. Returns (ok, reason)."""
    if not isinstance(payload, dict):
        return False, "payload is not an object"
    if payload.get("success") is not True:
        return False, "success is not true"
    data = payload.get("data")

    if name == "mt_connect":
        message = payload.get("message") or ""
        if "Connected" not in message or not re.search(r"in \d+ ms", message):
            return False, "connect message does not prove a handshake"
        return True, ""

    if name == "mt_core_status":
        return _require(payload, ["Server", "Exchange", "EndPoint", "UdsStatus"])

    if name == "mt_core_license":
        ok, reason = _require(payload, ["Server", "LicenseName", "BuildVersion", "BuildVersionMatch"])
        if not ok:
            return ok, reason
        if not isinstance(data, dict):
            return False, "data is not an object"
        if not re.fullmatch(r"\d+\.\d+\.\d+", str(data["BuildVersion"])):
            return False, "BuildVersion is not a version string"
        if str(data["BuildVersionMatch"]).upper() != "OK":
            return False, "BuildVersionMatch is not OK"
        return True, ""

    if name == "mt_core_readiness":
        if not isinstance(data, dict) or not isinstance(data.get("readiness"), list) or not data["readiness"]:
            return False, "readiness list is missing or empty"
        phases = {str(item.get("Phase")) for item in data["readiness"] if isinstance(item, dict)}
        if not phases & {"Ready", "Empty", "Syncing"}:
            return False, "no recognised readiness phase"
        return True, ""

    if name == "mt_account_summary":
        ok, reason = _require(payload, ["Server", "Status", "TotalBalanceUSDT", "TradePairs"])
        if not ok:
            return ok, reason
        if not isinstance(data, dict):
            return False, "data is not an object"
        try:
            if int(data["TradePairs"]) <= 0:
                return False, "TradePairs is not positive"
        except (TypeError, ValueError):
            return False, "TradePairs is not an integer"
        return True, ""

    if name == "mt_account_balance":
        if not isinstance(data, list):
            return False, "data is not a balance list"
        for item in data:
            if not isinstance(item, dict) or "Asset" not in item or "Total" not in item:
                return False, "balance row lacks Asset/Total"
        return True, ""

    if name == "mt_exchange_pairs":
        ok, reason = _require(payload, ["Server", "TotalPairs", "Pairs"])
        if not ok:
            return ok, reason
        if not isinstance(data, dict):
            return False, "data is not an object"
        try:
            if int(data["TotalPairs"]) <= 0:
                return False, "TotalPairs is not positive"
        except (TypeError, ValueError):
            return False, "TotalPairs is not an integer"
        pairs = data["Pairs"]
        if not isinstance(pairs, list) or not pairs:
            return False, "pair list is missing or empty"
        for item in pairs:
            if not isinstance(item, dict) or "Symbol" not in item or "BaseAsset" not in item:
                return False, "pair row lacks Symbol/BaseAsset"
        return True, ""

    if name == "mt_algos_list":
        if not isinstance(data, list):
            return False, "data is not an algo list"
        for item in data:
            if not isinstance(item, dict) or "id" not in item or "signature" not in item:
                return False, "algo row lacks id/signature"
        return True, ""

    if name == "mt_status":
        if not isinstance(data, list) or not data:
            return False, "connection list is missing or empty"
        for row in data:
            if not isinstance(row, dict) or "Name" not in row or "Status" not in row:
                return False, "connection row lacks Name/Status"
            # The client emits "✓ CONNECTED" and "✗ DISCONNECTED"; a substring
            # test would accept the disconnected label. Strip the display prefix
            # and require the exact state.
            state = re.sub(r"^[^A-Za-z]+", "", str(row["Status"]).strip()).upper()
            if state != "CONNECTED":
                return False, f"connection state is {state or 'empty'}, not CONNECTED"
        return True, ""

    return False, "no validation rule"


def envelope(text):
    return {"result": {"content": [{"type": "text", "text": json.dumps(text)}]}}


def empty_envelope():
    return {"result": {"content": [{"type": "text", "text": "{}"}]}}


def self_test():
    """Pin the empty-envelope negative control and the valid-shape controls."""
    cases = []

    def case(label, name, response, expected):
        payload, reason = extract_payload(response)
        if payload is None:
            cases.append((label, expected is False, reason))
            return
        ok, why = validate(name, payload)
        cases.append((label, ok == expected, why))

    case("empty envelope fails", "mt_core_status", empty_envelope(), False)
    case("empty text fails", "mt_core_status", {"result": {"content": [{"type": "text", "text": ""}]}}, False)
    case("isError fails", "mt_status", {"result": {"isError": True, "content": []}}, False)
    case("no content fails", "mt_account_balance", {"result": {"content": []}}, False)
    case("success false fails", "mt_core_status", envelope({"success": False, "data": {"Server": "x"}}), False)
    case("valid empty algo list passes", "mt_algos_list", envelope({"success": True, "data": []}), True)
    case("valid empty balance list passes", "mt_account_balance", envelope({"success": True, "data": []}), True)
    case("valid status passes", "mt_status", envelope({"success": True, "data": [
        {"Name": "bench", "Status": "CONNECTED"}]}), True)
    case("status without rows fails", "mt_status", envelope({"success": True, "data": []}), False)
    case("disconnected status fails", "mt_status", envelope({"success": True, "data": [
        {"Name": "bench", "Status": "\u2717 DISCONNECTED"}]}), False)
    case("not-connected status fails", "mt_status", envelope({"success": True, "data": [
        {"Name": "bench", "Status": "NOT CONNECTED"}]}), False)
    case("stale status fails", "mt_status", envelope({"success": True, "data": [
        {"Name": "bench", "Status": "STALE"}]}), False)
    case("prefixed connected passes", "mt_status", envelope({"success": True, "data": [
        {"Name": "bench", "Status": "\u2713 CONNECTED"}]}), True)
    case("valid license passes", "mt_core_license", envelope({"success": True, "data": {
        "Server": "bench", "LicenseName": "MASTER", "BuildVersion": "0.7.26262",
        "BuildVersionMatch": "OK"}}), True)
    case("license version mismatch fails", "mt_core_license", envelope({"success": True, "data": {
        "Server": "bench", "LicenseName": "MASTER", "BuildVersion": "0.7.26262",
        "BuildVersionMatch": "MISMATCH"}}), False)
    case("valid pairs pass", "mt_exchange_pairs", envelope({"success": True, "data": {
        "Server": "bench", "TotalPairs": 5,
        "Pairs": [{"Symbol": "BTCUSDT", "BaseAsset": "BTC"}]}}), True)
    case("empty pair list fails", "mt_exchange_pairs", envelope({"success": True, "data": {
        "Server": "bench", "TotalPairs": 0, "Pairs": []}}), False)
    case("valid readiness passes", "mt_core_readiness", envelope({"success": True, "data": {
        "readiness": [{"Domain": "status", "Phase": "Ready"}]}}), True)
    case("valid summary passes", "mt_account_summary", envelope({"success": True, "data": {
        "Server": "bench", "Status": "CONNECTED", "TotalBalanceUSDT": "$1.00", "TradePairs": 5}}), True)

    failed = [c for c in cases if not c[1]]
    for label, ok, why in cases:
        print(json.dumps({"self_test": label, "ok": ok, "reason": why}), flush=True)
    print(json.dumps({"self_test_summary": {"cases": len(cases), "failed": len(failed)}}), flush=True)
    return 0 if not failed else 1


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("client", nargs="?")
    ap.add_argument("--profile", default=None)
    ap.add_argument("--timeout", type=float, default=30.0)
    ap.add_argument("--home", default=None)
    ap.add_argument("--self-test", action="store_true")
    args = ap.parse_args()

    if args.self_test:
        return self_test()
    if not args.client or not args.profile:
        ap.error("client and --profile are required unless --self-test is used")

    env = dict(os.environ)
    if args.home:
        env["HOME"] = args.home
        env["MTC_HOME"] = args.home
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    env["DOTNET_NOLOGO"] = "1"

    proc = subprocess.Popen(
        [args.client, "--mcp"],
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
        bufsize=1,
        env=env,
    )

    results = []
    try:
        send(proc, {"jsonrpc": "2.0", "id": 1, "method": "initialize",
                    "params": {"protocolVersion": "2024-11-05",
                               "capabilities": {},
                               "clientInfo": {"name": "bench-smoke", "version": "1"}}})
        init = read_one(proc, args.timeout, 1)
        init_ok = bool(init and "result" in init)
        results.append({"step": "initialize", "ok": init_ok,
                        "server": (init or {}).get("result", {}).get("serverInfo")})
        if init_ok:
            send(proc, {"jsonrpc": "2.0", "id": 2, "method": "tools/list", "params": {}})
            listing = read_one(proc, args.timeout, 2)
            tools = (listing or {}).get("result", {}).get("tools", [])
            list_ok = len(tools) > 0
            results.append({"step": "tools/list", "ok": list_ok, "count": len(tools)})
            if list_ok:
                read_tools = [("mt_connect", {"profile": args.profile})] + READ_TOOLS
                for i, (name, arguments) in enumerate(read_tools, start=10):
                    send(proc, {"jsonrpc": "2.0", "id": i, "method": "tools/call",
                                "params": {"name": name, "arguments": arguments}})
                    resp = read_one(proc, args.timeout, i)
                    if resp is None:
                        results.append({"step": name, "ok": False, "error": "no response"})
                        break
                    payload, extract_reason = extract_payload(resp)
                    if payload is None:
                        results.append({"step": name, "ok": False, "reason": extract_reason})
                        continue
                    ok, reason = validate(name, payload)
                    data = payload.get("data")
                    shape = None
                    if isinstance(data, dict):
                        shape = "keys:" + ",".join(sorted(data.keys()))
                    elif isinstance(data, list):
                        shape = f"list[{len(data)}]"
                    results.append({"step": name, "ok": ok, "reason": reason,
                                    "data_shape": shape,
                                    "text": json.dumps(payload)[:400]})
    finally:
        try:
            send(proc, {"jsonrpc": "2.0", "id": 99, "method": "shutdown", "params": {}})
        except Exception:
            pass
        try:
            proc.stdin.close()
        except Exception:
            pass
        try:
            proc.wait(timeout=10)
        except subprocess.TimeoutExpired:
            proc.kill()

    for r in results:
        print(json.dumps(r), flush=True)

    ok = sum(1 for r in results if r.get("ok"))
    print(json.dumps({"summary": {"steps": len(results), "ok": ok,
                                  "failed": len(results) - ok}}), flush=True)
    return 0 if ok == len(results) else 1


if __name__ == "__main__":
    sys.exit(main())
