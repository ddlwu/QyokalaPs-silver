"""SilverNet session crypto recovered from this workspace's client and captures."""

from __future__ import annotations

import hashlib
import hmac
import time
from dataclasses import dataclass

from cryptography.exceptions import InvalidTag
from cryptography.hazmat.primitives.asymmetric.x25519 import X25519PrivateKey, X25519PublicKey
from cryptography.hazmat.primitives.ciphers.aead import AESGCM
from cryptography.hazmat.primitives.serialization import Encoding, PublicFormat

from silvernet_frames import (
    AEAD_OVERHEAD, HEADER, MSG_CLIENT_FINISHED, MSG_HEARTBEAT,
    MSG_PROTO, MSG_SERVER_FINISHED, FrameError, build_server_hello,
)


@dataclass(frozen=True)
class BuildProfile:
    client_sha256: str
    client_file_bytes: int
    hello_prefix: bytes
    tcp_label: bytes
    udp_label: bytes
    client_finished: bytes
    server_finished_prefix: bytes
    server_finished_suffix: bytes
    heartbeat_ack: bytes
    observed_login_request_identifier: int
    observed_login_reply_identifier: int
    observed_login_reply_value: int
    account_login_response_schema: str | None = "msg.SC_Account_Login"
    role_login_response_schema: str | None = "msg.SC_Role_Login"
    world_state_schema: str | None = None
    udp_nonce_layout: str | None = None


# Artifact identity, not a claim of compatibility with other client versions.
# KDF evidence: analysis/kdf_disasm.txt and agent2_decomp/OnPktServerHello_confirmed.c.
# Message templates and header AAD are validated against captures/gate_mitm_v3.jsonl.
# The eight-byte ServerFinished connection ID placement comes from gate_mitm.py;
# the remaining fields' meanings have not been recovered.
CAPTURED_BUILD = BuildProfile(
    client_sha256="A100D60C3FD46452060778BCB6931C290382A3A83080717EE4E717EEBCDA0B45",
    client_file_bytes=222_477_112,
    hello_prefix=b"\x00\x01",
    tcp_label=b"silver-gate-v1/tcp",
    udp_label=b"silver-gate-v1/udp",
    client_finished=b"\x01" + bytes(16),
    server_finished_prefix=bytes(4),
    server_finished_suffix=bytes(8),
    heartbeat_ack=bytes(12),
    # captures/gate_relay_v1.jsonl: request header field 2 = 10001,
    # reply header field 2 = 10002, reply body field 1 = 208.
    # Native metadata identifies body field 1 as SC_Account_Login.result.
    # Successful world entry remains unverified.
    observed_login_request_identifier=10001,
    observed_login_reply_identifier=10002,
    observed_login_reply_value=208,
)


def build_heartbeat_ack():
    """TCP decoder RVA 0x4956d00: BE64 Unix ms, BE32 RTT microseconds.

    The former zero template was a capture fixture, not a usable server clock.
    RTT is unknown for an empty request and remains zero rather than fabricated.
    """
    return (time.time_ns() // 1_000_000).to_bytes(8, "big") + bytes(4)


@dataclass(frozen=True)
class SessionKeys:
    client_rx_tcp: bytes
    client_tx_tcp: bytes
    client_rx_udp: bytes
    client_tx_udp: bytes


def derive_keys(client_hello: bytes, server_hello: bytes, shared: bytes) -> SessionKeys:
    if len(client_hello) != 34 or len(server_hello) != 48 or len(shared) != 32:
        raise FrameError("invalid key derivation input lengths")
    transcript = hashlib.blake2b(client_hello + server_hello, digest_size=32).digest()
    master = hashlib.blake2b(shared + client_hello[2:34] + server_hello[16:48], digest_size=64).digest()

    def channel(key: bytes, label: bytes) -> bytes:
        return hashlib.blake2b(label + transcript, key=key, digest_size=32).digest()

    profile = CAPTURED_BUILD
    return SessionKeys(
        channel(master[:32], profile.tcp_label),
        channel(master[32:], profile.tcp_label),
        channel(master[:32], profile.udp_label),
        channel(master[32:], profile.udp_label),
    )


class CipherState:
    def __init__(self, key: bytes):
        self.aes = AESGCM(key)
        self.sequence = 0

    def seal(self, message_type: int, plaintext: bytes) -> bytes:
        if self.sequence >= 1 << 64:
            raise FrameError("send sequence exhausted")
        header = HEADER.pack(message_type, len(plaintext) + AEAD_OVERHEAD)
        nonce = self.sequence.to_bytes(8, "little") + bytes(4)
        ciphertext = self.aes.encrypt(nonce, plaintext, header)
        self.sequence += 1
        return header + nonce + ciphertext

    def open(self, message_type: int, body: bytes) -> bytes:
        if len(body) < AEAD_OVERHEAD:
            raise FrameError("encrypted frame is shorter than its nonce and tag")
        if self.sequence >= 1 << 64:
            raise FrameError("receive sequence exhausted")
        expected = self.sequence.to_bytes(8, "little") + bytes(4)
        if not hmac.compare_digest(body[:12], expected):
            raise FrameError("unexpected receive sequence or nonce")
        header = HEADER.pack(message_type, len(body))
        try:
            plaintext = self.aes.decrypt(body[:12], body[12:], header)
        except InvalidTag as exc:
            raise FrameError("frame authentication failed") from exc
        self.sequence += 1
        return plaintext


class GateSession:
    def __init__(self, client_hello: bytes, connection_id: int, udp_port: int):
        if len(client_hello) != 34 or client_hello[:2] != CAPTURED_BUILD.hello_prefix:
            raise FrameError("ClientHello does not match the captured build")
        if not 0 < connection_id < 1 << 64 or not 0 < udp_port < 65536:
            raise FrameError("invalid connection ID or UDP port")
        private = X25519PrivateKey.generate()
        public = private.public_key().public_bytes(Encoding.Raw, PublicFormat.Raw)
        self.server_hello = build_server_hello(connection_id, udp_port, public)
        try:
            shared = private.exchange(X25519PublicKey.from_public_bytes(client_hello[2:34]))
        except ValueError as exc:
            raise FrameError("invalid client X25519 public key") from exc
        keys = derive_keys(client_hello, self.server_hello, shared)
        self.receive = CipherState(keys.client_tx_tcp)
        self.send = CipherState(keys.client_rx_tcp)
        self.udp_receive = AESGCM(keys.client_tx_udp)
        self.udp_send = AESGCM(keys.client_rx_udp)
        self.udp_layout_reported = False
        from silvernet_udp import UdpHeartbeatChannel
        self.udp_channel = UdpHeartbeatChannel(connection_id, keys.client_tx_udp, keys.client_rx_udp)
        self.connection_id = connection_id
        self.established = False

    def finish(self, body: bytes) -> bytes:
        if self.established:
            raise FrameError("duplicate ClientFinished")
        plaintext = self.receive.open(MSG_CLIENT_FINISHED, body)
        if not hmac.compare_digest(plaintext, CAPTURED_BUILD.client_finished):
            raise FrameError("unsupported ClientFinished or session resumption")
        response = (CAPTURED_BUILD.server_finished_prefix
                    + self.connection_id.to_bytes(8, "big")
                    + CAPTURED_BUILD.server_finished_suffix)
        wire = self.send.seal(MSG_SERVER_FINISHED, response)
        self.established = True
        return wire

    def receive_application(self, message_type: int, body: bytes) -> bytes:
        if not self.established or message_type not in (MSG_HEARTBEAT, MSG_PROTO):
            raise FrameError("unexpected message for this handshake state")
        plaintext = self.receive.open(message_type, body)
        if message_type == MSG_HEARTBEAT and plaintext:
            raise FrameError("heartbeat differs from the captured empty request")
        return plaintext
