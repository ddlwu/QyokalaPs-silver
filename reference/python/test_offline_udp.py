from __future__ import annotations

import unittest
from unittest.mock import patch

from cryptography.hazmat.primitives.ciphers.aead import AESGCM

from silvernet_frames import FrameError
from silvernet_udp import UdpHeartbeatChannel
from silvernet_protocol import ProtocolCatalog


class UdpTests(unittest.TestCase):
    def setUp(self):
        self.connection = (42).to_bytes(8, "big")
        self.receive_key, self.send_key = bytes(range(32)), bytes(reversed(range(32)))
        self.channel = UdpHeartbeatChannel(42, self.receive_key, self.send_key)
        self.payload = b"\x02" + (1797132819996).to_bytes(8, "big") + bytes(8)

    def packet(self, sequence, payload=None):
        nonce = sequence.to_bytes(8, "little") + bytes(4)
        return self.connection + nonce + AESGCM(self.receive_key).encrypt(nonce, payload or self.payload, self.connection)

    def test_echo_is_gated_and_uses_the_other_direction_key(self):
        wire, metadata = self.channel.process(self.packet(0))
        self.assertIsNone(wire)
        self.assertEqual(metadata["word_1_be64"], 1797132819996)
        server_time_ms = 1797172664000
        with patch("silvernet_udp.time.time_ns", return_value=server_time_ms * 1_000_000):
            wire, _ = self.channel.process(self.packet(1), echo=True)
        self.assertEqual(len(wire), 53)
        acknowledgement = AESGCM(self.send_key).decrypt(wire[8:20], wire[20:], self.connection)
        self.assertEqual(acknowledgement, b"\x03" + self.payload[1:9] + server_time_ms.to_bytes(8, "big"))
        duplicate, metadata = self.channel.process(self.packet(1), echo=True)
        self.assertEqual(duplicate, wire)
        self.assertTrue(metadata["duplicate"])
        self.assertEqual(self.channel.send_sequence, 1)

    def test_tampering_nonce_collision_and_out_of_order_replay_window(self):
        wire = self.packet(0)
        with self.assertRaises(FrameError):
            self.channel.process(wire[:-1] + bytes([wire[-1] ^ 1]), echo=True)
        self.assertEqual(self.channel.highest_received, -1)
        self.channel.process(wire, echo=True)
        with self.assertRaises(FrameError):
            self.channel.process(self.packet(0, b"\x02" + bytes(16)), echo=True)
        for i in [64, *range(1, 64), 65]:
            self.channel.process(self.packet(i), echo=True)
        self.assertLessEqual(len(self.channel.seen), 64)
        _, duplicate = self.channel.process(self.packet(64), echo=True)
        self.assertTrue(duplicate["duplicate"])
        with self.assertRaises(FrameError):
            self.channel.process(wire, echo=True)

    def test_captured_application_datagram_decodes_as_position_and_never_echoes(self):
        # Authenticated bytes observed from the official 1.0.1.1 staged client.
        payload = bytes.fromhex("01121610a9908cd8fb05280118010a0708bb041007186320020a0810a29c0118010801")
        response, metadata = self.channel.process(self.packet(7, payload), echo=True)
        self.assertIsNone(response)
        envelope = metadata["envelope"]
        catalog = ProtocolCatalog()
        self.assertEqual(envelope.header_fields[2], catalog.ids["CS_LOCATION_SYNC"])
        message = catalog.decode(envelope.header_fields[2], envelope.body)
        self.assertEqual(message.map_id, 205001001001)
        self.assertEqual((message.location.x, message.location.y, message.location.z), (571, 7, 99))
        _, duplicate = self.channel.process(self.packet(7, payload))
        self.assertTrue(duplicate["duplicate"])
        self.assertNotIn("envelope", duplicate)
        _, older = self.channel.process(self.packet(6, payload))
        self.assertTrue(older["out_of_order"])


if __name__ == "__main__":
    unittest.main()
