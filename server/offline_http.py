"""Loopback client URL bootstrap and directory for the isolated offline client.

JSON contracts recovered from lt_ClientUrlBootstrap.lua and the server-selection
scripts in this installed build. Server/world IDs are assigned by this local service.
"""
from __future__ import annotations

import argparse
import asyncio
import json
from urllib.parse import urlsplit
from qyokala_brand import SERVER_NAME

MAX_HEADER = 16384
MAX_BODY = 16384


def response_data(path: str, port: int, gate_port: int):
    base = f"http://127.0.0.1:{port}"
    if path.endswith("/query_client_url"):
        return {"ReqResult": "OK", "Data": {"audit": False, "area": "ASIA", "urls": {
            "ASIA": {"worlds": [{"world": 1, "name": SERVER_NAME}], "urls": {
                "HotUpdateUrl": base + "/hotupdate", "ServerUrl": base + "/server_info",
                "AnnouncementUrl": base + "/announcement", "GachaRecordUrl": base + "/records"}}}}}
    if path.endswith("/server_info"):
        address = {"ip": "127.0.0.1", "port": gate_port}
        return {"Code": 200, "ErrorMsg": "", "server_info": [{
            "id": 1, "world_id": 1, "name": SERVER_NAME, "addr": address, "addrs": [address],
            "branch": "1.0", "private": 0, "tag": "Release", "status": 1}],
                "auth_info": {"phone": "", "mail": ""}}
    return None


async def serve(port: int, gate_port: int) -> None:
    async def client(reader, writer):
        try:
            async with asyncio.timeout(10):
                header = await reader.readuntil(b"\r\n\r\n")
                if len(header) > MAX_HEADER:
                    raise ValueError("HTTP header exceeds bound")
                lines = header.decode("ascii").split("\r\n")
                method, target, version = lines[0].split(" ")
                if method not in ("GET", "POST") or version not in ("HTTP/1.0", "HTTP/1.1"):
                    raise ValueError("unsupported HTTP request")
                headers = {}
                for line in lines[1:]:
                    if line:
                        key, value = line.split(":", 1)
                        if key.lower() in headers:
                            raise ValueError("duplicate HTTP header")
                        headers[key.lower()] = value.strip()
                size = int(headers.get("content-length", "0"))
                if "transfer-encoding" in headers or not 0 <= size <= MAX_BODY:
                    raise ValueError("unsupported HTTP body framing")
                if size:
                    await reader.readexactly(size)
                path = urlsplit(target).path
                data = response_data(path, port, gate_port)
                status = "200 OK" if data is not None else "404 Not Found"
                body = json.dumps(data if data is not None else {"error": "route unavailable"}).encode()
                writer.write(f"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {len(body)}\r\nConnection: close\r\n\r\n".encode() + body)
                await writer.drain()
                print(json.dumps({"http_method": method, "path": path, "status": status}), flush=True)
        except (ValueError, UnicodeError, asyncio.IncompleteReadError, asyncio.LimitOverrunError, TimeoutError, OSError):
            pass
        finally:
            writer.close()
            try:
                await writer.wait_closed()
            except OSError:
                pass
    server = await asyncio.start_server(client, "127.0.0.1", port, limit=MAX_HEADER)
    print(f"Offline client bootstrap at 127.0.0.1:{port}, local gate {gate_port}", flush=True)
    async with server:
        await server.serve_forever()


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, default=31080)
    parser.add_argument("--gate-port", type=int, default=30014)
    options = parser.parse_args()
    if not all(1 <= value <= 65535 for value in (options.port, options.gate_port)):
        parser.error("ports must be between 1 and 65535")
    try:
        asyncio.run(serve(options.port, options.gate_port))
    except KeyboardInterrupt:
        pass


if __name__ == "__main__":
    main()
