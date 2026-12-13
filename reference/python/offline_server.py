"""Local SilverNet gate with fresh sessions and explicit application blockers."""

from __future__ import annotations

import asyncio
import argparse
import secrets
from pathlib import Path
from typing import Callable

from silvernet_frames import (
    HEADER, HEADER_LEN, MSG_CLIENT_FINISHED, MSG_CLIENT_HELLO, MSG_HEARTBEAT,
    MSG_PROTO, MSG_SERVER_HELLO, FrameError, encode_frame,
)
from silvernet_proto import Envelope, write_varint
from silvernet_session import CAPTURED_BUILD, GateSession, build_heartbeat_ack

MAX_FRAME_BYTES = 4 * 1024 * 1024


def parse_ports(spec: str) -> list[int]:
    ports = set()
    try:
        for part in spec.split(","):
            bounds = [int(value) for value in part.split("-")]
            if len(bounds) not in (1, 2):
                raise ValueError
            first, last = bounds[0], bounds[-1]
            if not 1 <= first <= last <= 65535 or last - first >= 64:
                raise ValueError
            ports.update(range(first, last + 1))
            if len(ports) > 64:
                raise ValueError
    except ValueError as exc:
        raise argparse.ArgumentTypeError("use up to 64 ports in the range 1-65535") from exc
    return sorted(ports)


class OfflineGate(asyncio.DatagramProtocol):
    def __init__(self, bind: str, tcp_port: int, udp_port: int,
                 event: Callable[..., None], timeout: float = 45.0,
                 max_clients: int = 16, login_probe_code: int | None = None,
                 catalog=None, profiles=None, world_service: bool = False,
                 udp_heartbeat_echo: bool = False):
        self.bind = bind
        self.tcp_port = tcp_port
        self.udp_port = udp_port
        self.event = event
        self.timeout = timeout
        self.max_clients = max_clients
        self.login_probe_code = login_probe_code
        self.catalog = catalog
        self.profiles = profiles
        self.world_service = world_service
        self.udp_heartbeat_echo = udp_heartbeat_echo
        if world_service and (catalog is None or profiles is None):
            raise ValueError("World service requires a protocol catalog and SQLite profile store")
        self.tcp = None
        self.udp = None
        self.clients: dict[asyncio.Task, asyncio.StreamWriter] = {}
        self.connection_ids: set[int] = set()
        self.sessions = {}
        self.closed = False
        self.udp_reported = False

    async def start(self) -> None:
        try:
            self.tcp = await asyncio.start_server(self._client, self.bind, self.tcp_port)
            self.tcp_port = self.tcp.sockets[0].getsockname()[1]
            self.udp, _ = await asyncio.get_running_loop().create_datagram_endpoint(
                lambda: self, local_addr=(self.bind, self.udp_port))
            self.udp_port = self.udp.get_extra_info("sockname")[1]
        except BaseException:
            await self.close()
            raise
        self.event(kind="OFFLINE_LISTEN", dir="server", tcp=self.tcp_port,
                   udp=self.udp_port, udp_ready=False,
                   client_sha256=CAPTURED_BUILD.client_sha256,
                   login_probe_active=self.login_probe_code is not None,
                   independent_world=self.world_service,
                   role_login_ready=False, world_ready=False)

    async def close(self) -> None:
        self.closed = True
        if self.tcp is not None:
            self.tcp.close()
            await self.tcp.wait_closed()
        if self.udp is not None:
            self.udp.close()
        tasks = list(self.clients)
        for task in tasks:
            self.clients[task].close()
            task.cancel()
        await asyncio.gather(*tasks, return_exceptions=True)

    def datagram_received(self, data: bytes, addr) -> None:
        if 37 <= len(data) <= 1232:
            session = self.sessions.get(int.from_bytes(data[:8], "big"))
            if session is not None:
                try:
                    response, metadata = session.udp_channel.process(data, self.udp_heartbeat_echo)
                    if metadata["duplicate"]:
                        if response is not None:
                            self.udp.sendto(response, addr)
                        return
                    envelope = metadata.pop("envelope", None)
                    if envelope is not None:
                        gameplay = getattr(session, "gameplay", None)
                        if (gameplay is not None and self.catalog is not None
                                and envelope.header_fields.get(2) == self.catalog.ids["CS_LOCATION_SYNC"]
                                and not metadata["out_of_order"]):
                            gameplay.world.handle(envelope)
                            if not getattr(session, "position_reported", False):
                                session.position_reported = True
                                self.event(kind="UDP_LOCATION_PERSISTED", dir="client", conn_id=session.connection_id,
                                           map_id=gameplay.world.current_map, **metadata)
                        return
                except FrameError:
                    return
                if not session.udp_layout_reported:
                    session.udp_layout_reported = True
                    self.event(kind="UDP_LAYOUT_VERIFIED", dir="client", conn_id=session.connection_id,
                               aad_layout="connection_id", **metadata)
                if response is not None:
                    self.udp.sendto(response, addr)
                return
        if not self.udp_reported:
            self.udp_reported = True
            self.event(kind="UDP_INCOMPLETE", dir="client", len=len(data),
                         reason="packet is outside the supported UDP heartbeat schema")

    async def _read(self, reader: asyncio.StreamReader) -> tuple[int, bytes]:
        async with asyncio.timeout(self.timeout):
            header = await reader.readexactly(HEADER_LEN)
            message_type, size = HEADER.unpack(header)
            if size > MAX_FRAME_BYTES:
                raise FrameError("frame exceeds size limit")
            return message_type, await reader.readexactly(size)

    async def _write(self, writer: asyncio.StreamWriter, wire: bytes) -> None:
        writer.write(wire)
        async with asyncio.timeout(self.timeout):
            await writer.drain()

    async def _client(self, reader, writer):
        task = asyncio.current_task()
        if self.closed or len(self.clients) >= self.max_clients:
            writer.close()
            await writer.wait_closed()
            return
        self.clients[task] = writer
        connection_id = None
        try:
            kind, body = await self._read(reader)
            if kind != MSG_CLIENT_HELLO:
                raise FrameError("expected ClientHello")
            connection_id = secrets.randbits(64)
            while not connection_id or connection_id in self.connection_ids:
                connection_id = secrets.randbits(64)
            session = GateSession(body, connection_id, self.udp_port)
            self.connection_ids.add(connection_id)
            await self._write(writer, encode_frame(MSG_SERVER_HELLO, session.server_hello))
            kind, body = await self._read(reader)
            if kind != MSG_CLIENT_FINISHED:
                raise FrameError("expected ClientFinished")
            await self._write(writer, session.finish(body))
            self.sessions[connection_id] = session
            self.event(kind="TRANSPORT_ESTABLISHED", dir="server", conn_id=connection_id,
                       evidence="validated ClientFinished and sent ServerFinished")
            application = features = gameplay = world = None
            if self.profiles is not None:
                from offline_application import LocalApplication
                application = LocalApplication(self.catalog, self.profiles, connection_id, self.bind, self.tcp_port)
                if self.world_service:
                    from new_build_features import NewBuildFeatures
                    from offline_gameplay import OfflineGameplay
                    from world_service import WorldService
                    features = NewBuildFeatures(self.catalog, self.profiles)
                    gameplay = OfflineGameplay(self.catalog, self.profiles)
                    world = WorldService(self.catalog, self.profiles, connection_id, self.bind, self.tcp_port,
                                         content=gameplay.state.content, quests=gameplay.quests)
                    session.gameplay = gameplay
            observed = False
            while not self.closed:
                kind, body = await self._read(reader)
                plaintext = session.receive_application(kind, body)
                if not observed:
                    observed = True
                    self.event(kind="CLIENT_APPLICATION_OBSERVED", dir="client", conn_id=connection_id, type=kind)
                if kind == MSG_HEARTBEAT:
                    acknowledgement = build_heartbeat_ack()
                    await self._write(writer, session.send.seal(MSG_HEARTBEAT, acknowledgement))
                    if not getattr(session, "time_sync_reported", False):
                        session.time_sync_reported = True
                        self.event(kind="TIME_SYNC_SENT", dir="server", conn_id=connection_id,
                                   server_unix_ms=int.from_bytes(acknowledgement[:8], "big"))
                    continue
                if kind != MSG_PROTO:
                    continue
                envelope = Envelope.parse(plaintext)
                if envelope.header_fields.get(1) != 1:
                    raise FrameError("unsupported application protocol version")
                if self.catalog is not None:
                    self.event(kind="APPLICATION_SCHEMA", dir="client", conn_id=connection_id, **self.catalog.summary(envelope))
                if self.login_probe_code is not None and envelope.header_fields.get(2) == CAPTURED_BUILD.observed_login_request_identifier:
                    reply = Envelope({1: 1, 2: CAPTURED_BUILD.observed_login_reply_identifier}, b"\x08" + write_varint(self.login_probe_code))
                    await self._write(writer, session.send.seal(MSG_PROTO, reply.encode()))
                    self.event(kind="LOGIN_REPLY_PROBE", dir="server", conn_id=connection_id,
                               body_field_1=self.login_probe_code, world_verified=False)
                    continue
                replies = None
                if world is not None:
                    replies = gameplay.handle(envelope)
                    if replies is None:
                        reply = features.handle(envelope)
                        replies = [reply] if reply is not None else world.handle(envelope)
                elif application is not None:
                    reply, _ = application.handle(envelope)
                    replies = [reply] if reply is not None else None
                if replies is None:
                    summary = (self.catalog.summary(envelope) if self.catalog is not None
                               else {"command": envelope.header_fields.get(2)})
                    self.event(kind="APPLICATION_INCOMPLETE", dir="client", conn_id=connection_id,
                               **summary)
                    continue
                for reply in replies:
                    if world is not None:
                        reply = gameplay.normalize_world_reply(reply)
                        reply = features.normalize_world_reply(reply)
                        features.observe(reply)
                        gameplay.observe(reply)
                    await self._write(writer, session.send.seal(MSG_PROTO, reply.encode()))
                    self.event(kind="APPLICATION_REPLIED", dir="server", conn_id=connection_id, **self.catalog.summary(reply))
                    if world is not None:
                        for notification in gameplay.quests.drain_notifications():
                            await self._write(writer, session.send.seal(MSG_PROTO, notification.encode()))
                            self.event(kind="QUEST_NOTIFIED", dir="server", conn_id=connection_id, **self.catalog.summary(notification))
        except asyncio.IncompleteReadError as error:
            self.event(kind="TCP_CLOSED", dir="client", conn_id=connection_id, partial_bytes=len(error.partial))
        except (FrameError, TimeoutError, OSError, ValueError) as error:
            self.event(kind="TCP_REJECTED", dir="client", conn_id=connection_id, reason=str(error))
        except Exception as error:
            self.event(kind="APPLICATION_INTERNAL_ERROR", dir="server", conn_id=connection_id,
                       error_type=type(error).__name__)
            raise
        finally:
            if connection_id is not None:
                self.connection_ids.discard(connection_id)
                self.sessions.pop(connection_id, None)
            writer.close()
            try:
                await writer.wait_closed()
            except OSError:
                pass
            finally:
                self.clients.pop(task, None)


async def run(bind, tcp_port, udp_port, event, ports=None, login_probe_code=None,
              udp_heartbeat_echo=False, database=None, stop_after=None):
    from silvernet_protocol import ProtocolCatalog
    from offline_application import ProfileStore
    catalog = ProtocolCatalog()
    profiles = ProfileStore(database or Path(__file__).resolve().parents[2] / "server/state/offline.sqlite3")
    gates = [OfflineGate(bind, p, p, event, catalog=catalog, profiles=profiles,
                         world_service=True, login_probe_code=login_probe_code,
                         udp_heartbeat_echo=udp_heartbeat_echo) for p in (ports or [tcp_port])]
    if not ports:
        gates[0].udp_port = udp_port
    try:
        for gate in gates:
            await gate.start()
        print("QyokalaPs-silver independent gate ready", flush=True)
        if stop_after is None:
            await asyncio.Event().wait()
        else:
            await asyncio.sleep(stop_after)
    finally:
        for gate in gates:
            await gate.close()
        profiles.close()
