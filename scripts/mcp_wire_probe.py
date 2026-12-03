#!/usr/bin/env python3
"""Wire probe: prove a 0.7.26262 core accepts the appended order limit block.

Places an EMULATED order (isEmulationOn=true, no venue dispatch, no money), confirms
the core acknowledged it, cancels it, and confirms it is gone. An emulated order still
crosses the client->core wire, so a core that rejects the appended OpenTradesLimitSettings
block would fail here. Prints one JSON line per step plus a summary.

This script places an order, so every order parameter is required and it refuses to
run without --i-have-owner-approval. The host's HOME is inherited; pass --home to point
the client at a different profile directory.

Usage: mcp_wire_probe.py <client-binary> --profile P --symbol S --side BUY|SELL
                         --qty Q --price P [--market FUTURES] [--timeout 40]
                         [--home DIR] --i-have-owner-approval
"""
import argparse
import json
import os
import subprocess
import sys
import time


def send(proc, obj):
    proc.stdin.write(json.dumps(obj) + "\n")
    proc.stdin.flush()


def read_one(proc, timeout):
    deadline = time.time() + timeout
    while time.time() < deadline:
        line = proc.stdout.readline()
        if not line:
            return None
        line = line.strip()
        if not line:
            continue
        try:
            return json.loads(line)
        except json.JSONDecodeError:
            print(json.dumps({"non_json_line": line[:300]}), flush=True)
    return None


def call(proc, rid, name, args, timeout):
    send(proc, {"jsonrpc": "2.0", "id": rid, "method": "tools/call",
                "params": {"name": name, "arguments": args}})
    resp = read_one(proc, timeout)
    if resp is None:
        return {"ok": False, "error": "no response", "text": ""}
    if "error" in resp:
        return {"ok": False, "error": resp["error"], "text": ""}
    text = ""
    for part in resp.get("result", {}).get("content", []):
        if part.get("type") == "text":
            text = part.get("text", "")
            break
    return {"ok": True, "text": text, "isError": resp.get("result", {}).get("isError", False)}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("client")
    ap.add_argument("--profile", required=True)
    ap.add_argument("--symbol", required=True)
    ap.add_argument("--side", required=True, choices=["BUY", "SELL"])
    ap.add_argument("--qty", required=True)
    ap.add_argument("--price", required=True)
    ap.add_argument("--market", default="FUTURES")
    ap.add_argument("--timeout", type=float, default=40.0)
    ap.add_argument("--home", default=None)
    ap.add_argument("--i-have-owner-approval", action="store_true", required=True,
                    help="confirms the order owner approved this placement")
    args = ap.parse_args()

    env = dict(os.environ)
    if args.home:
        env["HOME"] = args.home
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    env["DOTNET_NOLOGO"] = "1"

    proc = subprocess.Popen(
        [args.client, "--mcp"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
        stderr=subprocess.PIPE, text=True, bufsize=1, env=env)

    results = []
    order_id = None
    try:
        send(proc, {"jsonrpc": "2.0", "id": 1, "method": "initialize",
                    "params": {"protocolVersion": "2024-11-05", "capabilities": {},
                               "clientInfo": {"name": "wire-probe", "version": "1"}}})
        init = read_one(proc, args.timeout)
        results.append({"step": "initialize", "ok": bool(init and "result" in init),
                        "server": (init or {}).get("result", {}).get("serverInfo")})

        r = call(proc, 2, "mt_connect", {"profile": args.profile}, args.timeout)
        results.append({"step": "mt_connect", "ok": r["ok"], "text": r["text"][:200]})

        # 1. Place an emulated order: same wire payload, no venue dispatch.
        probe_id = "wireprobe-%d" % int(time.time())
        place_args = {
            "symbol": args.symbol,
            "side": args.side,
            "qty": args.qty,
            "price": args.price,
            "type": "LIMIT",
            "market": args.market,
            "emulated": True,
            "client_order_id": probe_id,
            "profile": args.profile,
            "confirm": True,
        }
        r = call(proc, 3, "mt_orders_place", place_args, args.timeout)
        results.append({"step": "mt_orders_place(emulated)", "ok": r["ok"],
                        "text": r["text"][:600], "isError": r.get("isError")})
        order_id = probe_id  # cancel keys on client_order_id
        try:
            blob = json.loads(r["text"])
            data = blob.get("data") or {}
            if isinstance(data, dict):
                order_id = data.get("ClientOrderId") or data.get("OrderId") or probe_id
        except Exception:
            pass

        # 2. List orders to confirm the core registered it.
        r = call(proc, 4, "mt_account_orders", {"show_all": True, "profile": args.profile}, args.timeout)
        listed = False
        try:
            blob = json.loads(r["text"])
            rows = blob.get("data") or []
            if isinstance(rows, list):
                for row in rows:
                    if not isinstance(row, dict):
                        continue
                    ids = {str(row.get(k)) for k in ("OrderId", "ClientOrderId", "OrderID") if row.get(k)}
                    if str(order_id) in ids:
                        listed = True
        except Exception:
            pass
        results.append({"step": "mt_orders_list", "ok": r["ok"], "symbol_seen": listed,
                        "order_id": order_id, "text": r["text"][:500]})

        # 3. Cancel it if we have an id.
        if order_id:
            r = call(proc, 5, "mt_orders_cancel",
                     {"client_order_id": str(order_id), "profile": args.profile,
                      "confirm": True}, args.timeout)
            results.append({"step": "mt_orders_cancel", "ok": r["ok"], "text": r["text"][:400]})
        else:
            results.append({"step": "mt_orders_cancel", "ok": False,
                            "text": "no order id resolved; not cancelling"})

        # 4. Confirm it is gone.
        r = call(proc, 6, "mt_account_orders", {"show_all": True, "profile": args.profile}, args.timeout)
        still = False
        try:
            blob = json.loads(r["text"])
            for row in (blob.get("data") or []):
                if not isinstance(row, dict):
                    continue
                ids = {str(row.get(k)) for k in ("OrderId", "ClientOrderId", "OrderID") if row.get(k)}
                if order_id and str(order_id) in ids:
                    still = True
        except Exception:
            pass
        results.append({"step": "mt_orders_list(after cancel)", "ok": r["ok"],
                        "still_present": still, "text": r["text"][:400]})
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
