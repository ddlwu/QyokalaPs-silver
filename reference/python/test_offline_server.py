"""Regression checks for captured crypto, fresh sessions, and invalid peers."""

from __future__ import annotations

import asyncio
import argparse
import hashlib
import json
import socket
import tempfile
import time
import unittest
from pathlib import Path

from cryptography.hazmat.primitives.asymmetric.x25519 import X25519PrivateKey, X25519PublicKey
from cryptography.hazmat.primitives.serialization import Encoding, PublicFormat

from offline_server import MAX_FRAME_BYTES, OfflineGate, parse_ports
from silvernet_frames import (
    HEADER, MSG_CLIENT_FINISHED, MSG_CLIENT_HELLO, MSG_HEARTBEAT, MSG_PROTO,
    MSG_SERVER_FINISHED, MSG_SERVER_HELLO, FrameError, build_client_hello,
    encode_frame, parse_server_hello,
)
from silvernet_proto import Envelope, read_fields, write_varint
from silvernet_session import CAPTURED_BUILD, CipherState, GateSession, derive_keys
from silvernet_protocol import ProtocolCatalog

ROOT = Path(__file__).resolve().parents[2]


class CryptoTests(unittest.TestCase):
    def test_v3_capture_matches_kdf_and_authenticated_frames(self):
        path = ROOT / "captures" / "gate_mitm_v3.jsonl"
        if not path.exists():
            self.skipTest("local v3 capture is unavailable")
        ch = sh = None
        receive = None
        verified = 0
        sessions = 0
        for line in path.read_text(encoding="utf-8").splitlines():
            row = json.loads(line)
            if row.get("type") == MSG_CLIENT_HELLO:
                ch = bytes.fromhex(row["hex"])
            elif row.get("type") == MSG_SERVER_HELLO:
                sh = bytes.fromhex(row["hex"])
            elif row.get("event") == "keys":
                transcript = hashlib.blake2b(ch + sh, digest_size=32).digest()
                master = bytes.fromhex(row["kx"])
                self.assertEqual(transcript.hex(), row["transcript"])
                for name, key, label in (
                    ("rx_tcp", master[:32], CAPTURED_BUILD.tcp_label),
                    ("tx_tcp", master[32:], CAPTURED_BUILD.tcp_label),
                    ("rx_udp", master[:32], CAPTURED_BUILD.udp_label),
                    ("tx_udp", master[32:], CAPTURED_BUILD.udp_label),
                ):
                    derived = hashlib.blake2b(label + transcript, key=key, digest_size=32).digest()
                    self.assertTrue(derived == bytes.fromhex(row[name]), "captured channel key mismatch")
                receive = CipherState(bytes.fromhex(row["tx_tcp"]))
                send = CipherState(bytes.fromhex(row["tx_tcp"]))
                sessions += 1
            elif row.get("dir") == "C->S" and row.get("type") in (3, 5, 6):
                self.assertIsNotNone(receive)
                plaintext = bytes.fromhex(row["plain"])
                captured = bytes.fromhex(row["hex"])
                rebuilt = send.seal(row["type"], plaintext)[HEADER.size:]
                self.assertEqual(len(rebuilt), row["len"])
                self.assertTrue(rebuilt.startswith(captured), "captured ciphertext prefix mismatch")
                self.assertTrue(receive.open(row["type"], rebuilt) == plaintext)
                verified += 1
        self.assertGreaterEqual(sessions, 4)
        self.assertGreaterEqual(verified, 20)

    def test_replay_tampering_and_header_authentication(self):
        sender = CipherState(bytes(range(32)))
        receiver = CipherState(bytes(range(32)))
        wire = sender.seal(MSG_PROTO, b"test")
        body = wire[HEADER.size:]
        with self.assertRaises(FrameError):
            receiver.open(MSG_HEARTBEAT, body)
        self.assertEqual(receiver.sequence, 0)
        corrupted = body[:-1] + bytes([body[-1] ^ 1])
        with self.assertRaises(FrameError):
            receiver.open(MSG_PROTO, corrupted)
        self.assertEqual(receiver.open(MSG_PROTO, body), b"test")
        with self.assertRaises(FrameError):
            receiver.open(MSG_PROTO, body)

    def test_bad_hello_and_low_order_key(self):
        for hello in (bytes(34), b"\x00\x01" + bytes(32), b"\x00\x01"):
            with self.subTest(length=len(hello)), self.assertRaises(FrameError):
                GateSession(hello, 1, 30014)

    def test_nonce_tail_and_exhaustion(self):
        sender = CipherState(bytes(32))
        body = bytearray(sender.seal(MSG_PROTO, b"")[HEADER.size:])
        body[8] = 1
        with self.assertRaises(FrameError):
            CipherState(bytes(32)).open(MSG_PROTO, bytes(body))
        sender.sequence = 1 << 64
        with self.assertRaises(FrameError):
            sender.seal(MSG_PROTO, b"")


class EnvelopeTests(unittest.TestCase):
    def test_recovered_catalog_matches_captured_login(self):
        catalog = ProtocolCatalog()
        self.assertEqual(catalog.ids["CS_ACCOUNT_LOGIN"], 10001)
        self.assertEqual(catalog.ids["SC_ACCOUNT_LOGIN"], 10002)
        self.assertEqual(catalog.result_name(208), "ENM_TEXT_NOT_IN_WHITE_LIST")
        self.assertEqual(catalog.result_name(0), "ENM_TEXT_OK")
        path = ROOT / "captures" / "login_req.bin"
        if not path.exists():
            self.skipTest("local login request is unavailable")
        envelope = Envelope.parse(path.read_bytes())
        request = catalog.decode(10001, envelope.body)
        fields = {field.number for field, _ in request.ListFields()}
        expected = {field.number for field in read_fields(envelope.body)}
        self.assertEqual(fields, expected)
        before = request.SerializeToString(deterministic=True)
        request.DiscardUnknownFields()
        self.assertTrue(request.SerializeToString(deterministic=True) == before)
        response = catalog.message("msg.SC_Account_Login", result=208)
        self.assertEqual(response.SerializeToString(), b"\x08\xd0\x01")

    def test_encoder_matches_recorded_server_reply(self):
        capture = ROOT / "captures" / "gate_relay_v1.jsonl"
        if not capture.exists():
            self.skipTest("local relay capture is unavailable")
        responses = [json.loads(line) for line in capture.read_text(encoding="utf8").splitlines()]
        observed = [row for row in responses
                    if row.get("dir") == "Srv->Proxy" and row.get("type") == MSG_PROTO]
        self.assertTrue(observed)
        for row in observed:
            plaintext = bytes.fromhex(row["plain"])
            parsed = Envelope.parse(plaintext)
            self.assertEqual(parsed.encode(), plaintext)
            self.assertEqual(parsed.header_fields, {1: 1, 2: 10002})
            self.assertEqual(parsed.body, b"\x08" + write_varint(208))

    def test_integer_encoding_limits(self):
        for value in (0, 127, 128, 208, (1 << 64) - 1):
            encoded = Envelope({1: value}, b"").encode()
            self.assertEqual(Envelope.parse(encoded).header_fields, {1: value})
        for value in (-1, 1 << 64):
            with self.assertRaises(FrameError):
                write_varint(value)

    def test_bounded_port_ranges(self):
        self.assertEqual(parse_ports("30014,30014-30016"), [30014, 30015, 30016])
        for value in ("", "0", "65536", "30016-30014", "1-65535", "1-2-3"):
            with self.subTest(value=value), self.assertRaises(argparse.ArgumentTypeError):
                parse_ports(value)

    def test_login_capture_structure(self):
        path = ROOT / "captures" / "login_req.bin"
        if not path.exists():
            self.skipTest("local login request is unavailable")
        envelope = Envelope.parse(path.read_bytes())
        self.assertEqual(envelope.header_fields, {3: 1, 2: 10001, 1: 1})
        self.assertEqual(len(envelope.body), 2412)
        summary = envelope.summary()
        self.assertEqual(set(summary), {"header_fields", "body_bytes"})

    def test_followup_capture(self):
        envelope = Envelope.parse(bytes.fromhex("0a08180110b19c010801"))
        self.assertEqual(envelope.header_fields, {3: 1, 2: 20017, 1: 1})
        self.assertEqual(envelope.body, b"")

    def test_malformed_protobuf(self):
        for data in (b"\x00", b"\x08\x80", b"\x0a\x08abc", b"\x09abc",
                     b"\x08" + b"\xff" * 10, b"\x0b", b"\x82" * 11):
            with self.subTest(data=data), self.assertRaises(FrameError):
                read_fields(data)
        for data in (b"", b"\x0a\x00\x0a\x00", b"\x0a\x04\x08\x01\x08\x02"):
            with self.subTest(data=data), self.assertRaises(FrameError):
                Envelope.parse(data)


class OfflineGateTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        self.events = []
        self.gate = OfflineGate("127.0.0.1", 0, 0, lambda **kw: self.events.append(kw), timeout=1)
        await self.gate.start()

    async def asyncTearDown(self):
        await self.gate.close()
        self.assertFalse(self.gate.clients)
        self.assertFalse(self.gate.connection_ids)

    async def connect(self):
        return await asyncio.open_connection("127.0.0.1", self.gate.tcp_port)

    async def read_frame(self, reader):
        async with asyncio.timeout(2):
            header = await reader.readexactly(HEADER.size)
            message_type, size = HEADER.unpack(header)
            return message_type, await reader.readexactly(size)

    async def handshake(self, fragmented=False):
        reader, writer = await self.connect()
        private = X25519PrivateKey.generate()
        public = private.public_key().public_bytes(Encoding.Raw, PublicFormat.Raw)
        hello = build_client_hello(public)
        wire = encode_frame(MSG_CLIENT_HELLO, hello)
        if fragmented:
            writer.write(wire[:2])
            await writer.drain()
            await asyncio.sleep(0.01)
            writer.write(wire[2:])
        else:
            writer.write(wire)
        await writer.drain()
        message_type, server_hello = await self.read_frame(reader)
        self.assertEqual(message_type, MSG_SERVER_HELLO)
        parsed = parse_server_hello(server_hello)
        shared = private.exchange(X25519PublicKey.from_public_bytes(parsed["server_pub"]))
        keys = derive_keys(hello, server_hello, shared)
        send, receive = CipherState(keys.client_tx_tcp), CipherState(keys.client_rx_tcp)
        writer.write(send.seal(MSG_CLIENT_FINISHED, CAPTURED_BUILD.client_finished))
        await writer.drain()
        message_type, body = await self.read_frame(reader)
        self.assertEqual(message_type, MSG_SERVER_FINISHED)
        finished = receive.open(message_type, body)
        self.assertEqual(finished, bytes(4) + parsed["conn_id"].to_bytes(8, "big") + bytes(8))
        return reader, writer, send, receive, parsed

    async def heartbeat(self, reader, writer, send, receive):
        writer.write(send.seal(MSG_HEARTBEAT, b""))
        await writer.drain()
        message_type, body = await self.read_frame(reader)
        self.assertEqual(message_type, MSG_HEARTBEAT)
        acknowledgement = receive.open(message_type, body)
        self.assertEqual(len(acknowledgement), 12)
        self.assertLess(abs(int.from_bytes(acknowledgement[:8], "big") - time.time_ns() // 1_000_000), 5000)
        self.assertEqual(acknowledgement[8:], bytes(4))

    async def test_fresh_handshake_fragmentation_and_heartbeat(self):
        reader, writer, send, receive, hello = await self.handshake(fragmented=True)
        self.assertEqual(hello["udp_port"], self.gate.udp_port)
        await self.heartbeat(reader, writer, send, receive)
        await self.heartbeat(reader, writer, send, receive)
        writer.close()
        await writer.wait_closed()

    async def test_encrypted_account_keys_and_role_persistence(self):
        from offline_application import ProfileStore
        with tempfile.TemporaryDirectory(prefix="silvernet-integration-") as directory:
            store = ProfileStore(Path(directory) / "profile.sqlite3")
            self.gate.catalog = ProtocolCatalog()
            self.gate.profiles = store
            try:
                reader, writer, send, receive, _ = await self.handshake()
                async def request(name, **fields):
                    catalog = self.gate.catalog
                    command = catalog.ids[name]
                    message = catalog.message(catalog.commands[command]["message_type"], **fields)
                    envelope = Envelope({1: 1, 2: command}, message.SerializeToString())
                    writer.write(send.seal(MSG_PROTO, envelope.encode()))
                    await writer.drain()
                    message_type, body = await self.read_frame(reader)
                    self.assertEqual(message_type, MSG_PROTO)
                    reply = Envelope.parse(receive.open(message_type, body))
                    return catalog.decode(reply.header_fields[2], reply.body)
                login = await request("CS_ACCOUNT_LOGIN")
                self.assertEqual(login.result, 0)
                keys = await request("CS_PAK_KEY_QUERY")
                self.assertTrue(keys.is_finished)
                role = await request("CS_CREATE_ROLE", role_name=b"Local")
                self.assertEqual(role.result, 0)
                login = await request("CS_ACCOUNT_LOGIN")
                self.assertEqual(login.brief_role.role_id, role.brief_role.role_id)
                await self.heartbeat(reader, writer, send, receive)
                writer.close()
                await writer.wait_closed()
                await self.gate.close()
            finally:
                store.close()

    async def test_two_independent_sessions(self):
        first = await self.handshake()
        second = await self.handshake()
        self.assertNotEqual(first[4]["conn_id"], second[4]["conn_id"])
        self.assertNotEqual(first[4]["server_pub"], second[4]["server_pub"])
        for reader, writer, send, receive, _ in (first, second):
            await self.heartbeat(reader, writer, send, receive)
            writer.close()
            await writer.wait_closed()

    async def test_unknown_application_remains_explicit_and_heartbeats_continue(self):
        reader, writer, send, receive, _ = await self.handshake()
        writer.write(send.seal(MSG_PROTO, bytes.fromhex("0a08180110b19c010801")))
        await writer.drain()
        await self.heartbeat(reader, writer, send, receive)
        self.assertTrue(any(row.get("kind") == "APPLICATION_INCOMPLETE" for row in self.events))
        self.assertTrue(all("plain" not in row and "key" not in row for row in self.events))
        writer.close()
        await writer.wait_closed()

    async def test_recorded_reply_probe_keeps_incomplete_status(self):
        self.gate.login_probe_code = CAPTURED_BUILD.observed_login_reply_value
        reader, writer, send, receive, _ = await self.handshake()
        writer.write(send.seal(MSG_PROTO, Envelope({1: 1, 2: 10001, 3: 1}, b"").encode()))
        await writer.drain()
        message_type, body = await self.read_frame(reader)
        self.assertEqual(message_type, MSG_PROTO)
        reply = Envelope.parse(receive.open(message_type, body))
        self.assertEqual(reply.header_fields, {1: 1, 2: 10002})
        self.assertEqual(reply.body, b"\x08" + write_varint(208))
        self.assertTrue(any(event["kind"] == "LOGIN_REPLY_PROBE" for event in self.events))
        self.assertEqual(CAPTURED_BUILD.role_login_response_schema, "msg.SC_Role_Login")
        self.assertFalse(self.events[0]["role_login_ready"])
        await self.heartbeat(reader, writer, send, receive)
        writer.close()
        await writer.wait_closed()

    async def test_replayed_sequence_closes_only_its_session(self):
        reader, writer, send, receive, _ = await self.handshake()
        wire = send.seal(MSG_HEARTBEAT, b"")
        writer.write(wire)
        await writer.drain()
        message_type, body = await self.read_frame(reader)
        receive.open(message_type, body)
        writer.write(wire)
        await writer.drain()
        self.assertEqual(await asyncio.wait_for(reader.read(1), 2), b"")
        writer.close()
        await writer.wait_closed()
        other = await self.handshake()
        await self.heartbeat(*other[:4])
        other[1].close()
        await other[1].wait_closed()

    async def test_oversized_and_out_of_order_handshakes(self):
        for wire in (HEADER.pack(MSG_CLIENT_HELLO, MAX_FRAME_BYTES + 1),
                     encode_frame(MSG_PROTO, b"")):
            reader, writer = await self.connect()
            writer.write(wire)
            await writer.drain()
            self.assertEqual(await asyncio.wait_for(reader.read(1), 2), b"")
            writer.close()
            await writer.wait_closed()

    async def test_partial_handshake_times_out(self):
        reader, writer = await self.connect()
        writer.write(b"\x01")
        await writer.drain()
        self.assertEqual(await asyncio.wait_for(reader.read(1), 2), b"")
        writer.close()
        await writer.wait_closed()

    async def test_shutdown_closes_idle_peer(self):
        reader, writer = await self.connect()
        await asyncio.sleep(0.01)
        await self.gate.close()
        self.assertEqual(await asyncio.wait_for(reader.read(1), 2), b"")
        writer.close()
        await writer.wait_closed()

    async def test_connection_limit_keeps_existing_session_usable(self):
        self.gate.max_clients = 1
        first = await self.handshake()
        reader, writer = await self.connect()
        self.assertEqual(await asyncio.wait_for(reader.read(1), 2), b"")
        writer.close()
        await writer.wait_closed()
        await self.heartbeat(*first[:4])
        first[1].close()
        await first[1].wait_closed()

    async def test_malformed_application_closes_only_its_session(self):
        reader, writer, send, receive, _ = await self.handshake()
        writer.write(send.seal(MSG_PROTO, b"\x00"))
        await writer.drain()
        self.assertEqual(await asyncio.wait_for(reader.read(1), 2), b"")
        writer.close()
        await writer.wait_closed()
        other = await self.handshake()
        await self.heartbeat(*other[:4])
        other[1].close()
        await other[1].wait_closed()

    async def test_udp_bind_failure_rolls_back_tcp_listener(self):
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as occupied:
            occupied.bind(("127.0.0.1", 0))
            second = OfflineGate("127.0.0.1", 0, occupied.getsockname()[1], lambda **kw: None)
            with self.assertRaises(OSError):
                await second.start()
            self.assertFalse(second.tcp.is_serving())


if __name__ == "__main__":
    unittest.main(verbosity=2)
