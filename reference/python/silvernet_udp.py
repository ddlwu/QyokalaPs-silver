"""Authenticated UDP heartbeats and position reports for the captured build.

Observed in local authenticated transport traces: connection ID BE64, nonce LE64 with
four zero bytes, connection ID as GCM AAD, and a 17-byte plaintext starting with 2.
The worker options at RVA 0x4949b20 select request type 2 and reply type 3.
The reply decoder at RVA 0x4959730 accepts two BE64 words after the type byte.
The first echoes the client timestamp for RTT; the second supplies server time.
RVA 0x494a220 calculates Unix milliseconds (FDateTime epoch 1970, scale 1000).
Provenance: analysis/udp_worker_region.asm, captured client A100D60C...0B45.
Application type 1: logs/20261213-124929-716272-gate.jsonl authenticated
probe, decoded with the build-matched CS_LocationSync descriptor.
"""
from __future__ import annotations

import hashlib
import time

from cryptography.exceptions import InvalidTag
from cryptography.hazmat.primitives.ciphers.aead import AESGCM

from silvernet_frames import FrameError
from silvernet_proto import Envelope

HEARTBEAT_PLAINTEXT_BYTES = 17
OBSERVED_HEARTBEAT_TYPE = 2
HEARTBEAT_REPLY_TYPE = 3
REPLAY_WINDOW = 64


class UdpHeartbeatChannel:
    def __init__(self, connection_id: int, receive_key: bytes, send_key: bytes):
        self.connection = connection_id.to_bytes(8, "big")
        self.receive = AESGCM(receive_key)
        self.send = AESGCM(send_key)
        self.send_sequence = 0
        self.highest_received = -1
        self.seen = {}

    def process(self, packet: bytes, echo: bool = False) -> tuple[bytes | None, dict]:
        if not 37 <= len(packet) <= 1232 or packet[:8] != self.connection:
            raise FrameError("UDP packet exceeds supported authenticated bounds")
        nonce = packet[8:20]
        if nonce[8:] != bytes(4):
            raise FrameError("UDP nonce tail differs from the observed layout")
        sequence = int.from_bytes(nonce[:8], "little")
        digest = hashlib.sha256(packet).digest()
        if sequence in self.seen:
            original, cached = self.seen[sequence]
            if original != digest:
                raise FrameError("UDP nonce reused for different ciphertext")
            return cached, {"sequence": sequence, "duplicate": True}
        if sequence <= self.highest_received - REPLAY_WINDOW:
            raise FrameError("UDP packet is outside the replay window")
        try:
            plaintext = self.receive.decrypt(nonce, packet[20:], self.connection)
        except InvalidTag as error:
            raise FrameError("UDP authentication failed") from error
        envelope = None
        if plaintext[0] == 1:
            # Actual build capture: 20261213-124929-716272, authenticated UDP
            # type 1 contains the same protobuf envelope as TCP type 5.
            envelope = Envelope.parse(plaintext[1:])
        elif len(plaintext) != HEARTBEAT_PLAINTEXT_BYTES or plaintext[0] != OBSERVED_HEARTBEAT_TYPE:
            raise FrameError("UDP plaintext is outside the captured schemas")
        response = None
        if echo and envelope is None:
            if self.send_sequence >= 1 << 64:
                raise FrameError("UDP send sequence exhausted")
            send_nonce = self.send_sequence.to_bytes(8, "little") + bytes(4)
            server_time_ms = time.time_ns() // 1_000_000
            acknowledgement = (bytes([HEARTBEAT_REPLY_TYPE]) + plaintext[1:9]
                               + server_time_ms.to_bytes(8, "big"))
            response = self.connection + send_nonce + self.send.encrypt(send_nonce, acknowledgement, self.connection)
            self.send_sequence += 1
        out_of_order = sequence < self.highest_received
        self.highest_received = max(self.highest_received, sequence)
        self.seen[sequence] = (digest, response)
        for old in list(self.seen):
            if old <= self.highest_received - REPLAY_WINDOW:
                del self.seen[old]
        metadata = {"sequence": sequence, "duplicate": False, "out_of_order": out_of_order,
                    "payload_type": plaintext[0], "payload_bytes": len(plaintext)}
        if envelope is not None:
            metadata["envelope"] = envelope
        else:
            metadata.update(word_1_be64=int.from_bytes(plaintext[1:9], "big"),
                            word_2_be64=int.from_bytes(plaintext[9:17], "big"))
        return response, metadata
