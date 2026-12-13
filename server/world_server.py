"""Run the independent QyokalaPs-silver application and HTTP bootstrap."""
from __future__ import annotations

import argparse
import asyncio
from datetime import datetime, timezone
import json
from pathlib import Path
import sys
import urllib.request

from offline_http import serve
from offline_server import parse_ports, run

ROOT = Path(__file__).resolve().parents[1]


async def supervise(options):
    log_path = options.capture
    if log_path is None:
        stamp = datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S-%f")
        log_path = ROOT / "logs" / (stamp + "-gate.jsonl")
    log_path.parent.mkdir(parents=True, exist_ok=True)
    marker = ROOT / "server/state/managed_stack.json"
    marker.parent.mkdir(parents=True, exist_ok=True)
    if marker.exists():
        raise RuntimeError("A managed-stack marker already exists. Check the old process before removing a stale marker.")
    with log_path.open("a", encoding="utf-8") as stream:
        def event(**row):
            row["utc"] = datetime.now(timezone.utc).isoformat()
            stream.write(json.dumps(row, separators=(",", ":")) + "\n")
            stream.flush()

        gate_task = asyncio.create_task(run("127.0.0.1", options.gate_port, options.gate_port, event,
                                            options.ports, udp_heartbeat_echo=not options.no_udp_heartbeat_ack,
                                            database=options.database, stop_after=options.stop_after))
        http_task = asyncio.create_task(serve(options.http_port, options.gate_port))
        marker.write_text(json.dumps({"pid": __import__("os").getpid(), "database": str(options.database.resolve()),
                                       "http_port": options.http_port, "gate_port": options.gate_port,
                                       "log": str(log_path.resolve())}, indent=2), encoding="utf-8")
        try:
            print(f"SQLite: {options.database.resolve()}\nLog: {log_path.resolve()}", flush=True)
            done, _ = await asyncio.wait((gate_task, http_task), return_when=asyncio.FIRST_COMPLETED)
            for task in done:
                task.result()
        finally:
            for task in (gate_task, http_task):
                if not task.done():
                    task.cancel()
            await asyncio.gather(gate_task, http_task, return_exceptions=True)
            marker.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ports", default="30000-30060", help="TCP/UDP gate ports, at most 64")
    parser.add_argument("--gate-port", type=int, default=30014, help="gate advertised by HTTP bootstrap")
    parser.add_argument("--http-port", type=int, default=31080)
    parser.add_argument("--database", type=Path, default=ROOT / "server/state/offline.sqlite3")
    parser.add_argument("--capture", type=Path)
    parser.add_argument("--no-udp-heartbeat-ack", action="store_true")
    parser.add_argument("--stop-after", type=float, help="timed local smoke test")
    parser.add_argument("--check", action="store_true", help="check an already running HTTP bootstrap")
    options = parser.parse_args()
    try:
        options.ports = parse_ports(options.ports)
        if options.gate_port not in options.ports or not 1 <= options.http_port <= 65535 or options.http_port in options.ports:
            parser.error("advertised gate must be in --ports; HTTP must use a distinct valid port")
        if options.stop_after is not None and not 1 <= options.stop_after <= 3600:
            parser.error("stop-after must be 1..3600 seconds")
        if options.check:
            with urllib.request.urlopen(f"http://127.0.0.1:{options.http_port}/query_client_url", timeout=3) as response:
                result = json.load(response)
            if result.get("ReqResult") != "OK":
                raise RuntimeError("Unexpected HTTP bootstrap response")
            print(json.dumps({"http_ready": True, "note": "HTTP readiness does not prove client gameplay"}))
        else:
            asyncio.run(supervise(options))
    except KeyboardInterrupt:
        print("QyokalaPs-silver dihentikan.")
    except (OSError, RuntimeError, ValueError) as error:
        print(str(error), file=sys.stderr)
        raise SystemExit(1)


if __name__ == "__main__":
    main()
