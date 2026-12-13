from __future__ import annotations

import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace

from cryptography.hazmat.primitives.ciphers.aead import AESGCM

from offline_application import ProfileStore
from offline_gameplay import OfflineGameplay
from silvernet_frames import FrameError
from silvernet_proto import Envelope
from silvernet_protocol import ProtocolCatalog
from silvernet_udp import UdpHeartbeatChannel
from offline_server import OfflineGate


class ResumeTests(unittest.TestCase):
    def test_position_resumes_without_a_quest_map_override(self):
        self.store.set_setting("quest_initial_map_1337", b"")
        self.game.observe(self.envelope("SC_FIN_ENTER_MAP", map_id=205001001001))
        self.game.handle(self.envelope("CS_LOCATION_SYNC", map_id=205001001001,
                                      location={"x": -3400, "y": -700, "z": 1100}))
        response = self.game.normalize_world_reply(self.envelope("SC_MAP_READY_NTF", map_id=205001001001))
        message = self.catalog.decode(response.header_fields[2], response.body)
        self.assertEqual(message.map_id, 205001001001)
        self.assertEqual((message.last_logout_location.x, message.last_logout_location.y,
                          message.last_logout_location.z), (-3400, -700, 1100))

    def setUp(self):
        self.directory = tempfile.TemporaryDirectory(prefix="qyokala-resume-")
        self.path = Path(self.directory.name) / "state.sqlite3"
        self.store = ProfileStore(self.path)
        self.catalog = ProtocolCatalog()
        self.game = OfflineGameplay(self.catalog, self.store)
        self.game.observe(self.envelope("SC_ACCOUNT_LOGIN", brief_role={"role_id": 1337}))
        self.store.set_setting("quest_initial_map_1337", b"205001001001")

    def tearDown(self):
        self.store.close()
        self.directory.cleanup()

    def envelope(self, name, **values):
        command = self.catalog.ids[name]
        message = self.catalog.message(self.catalog.commands[command]["message_type"], **values)
        return Envelope({1: 1, 2: command}, message.SerializeToString())

    def normalized(self, name):
        envelope = self.game.normalize_world_reply(self.envelope(name, map_id=520001001001))
        return self.catalog.decode(envelope.header_fields[2], envelope.body)

    def scene_completed(self, step=1000143):
        with self.store.connection:
            self.store.connection.execute("INSERT INTO offline_quest VALUES(1337,1,10001,?,1,0)", (step,))
            self.store.connection.execute("INSERT INTO offline_quest_action VALUES(1337,1,10001,100013900,1)")

    def test_completed_cutscene_restores_authored_exit_without_changing_quest(self):
        self.scene_completed()
        for name in ("SC_MAP_READY_NTF", "SC_FIN_ENTER_MAP"):
            message = self.normalized(name)
            self.assertEqual(message.born_pos_type, 1)  # Recovered ENM_BORN_POSITION.
            self.assertEqual((message.last_logout_location.x, message.last_logout_location.y,
                              message.last_logout_location.z), (-3472, -100, 1027))
        self.assertEqual(message.task_data.processing_tasks[0].current_step.step_id, 1000143)
        self.assertEqual(self.store.connection.execute("SELECT step FROM offline_quest").fetchone()[0], 1000143)

    def test_fallback_requires_completion_and_stops_after_next_arrival_objective(self):
        self.scene_completed(1000145)
        self.assertIsNone(self.game.world.position(205001001001))
        with self.store.connection:
            self.store.connection.execute("UPDATE offline_quest SET step=1000143")
            self.store.connection.execute("DELETE FROM offline_quest_action")
        self.assertIsNone(self.game.world.position(205001001001))
        self.assertIsNone(self.game.world.position(520001001001))

    def test_synced_position_survives_reopening_and_takes_precedence(self):
        self.scene_completed()
        self.game.observe(self.envelope("SC_FIN_ENTER_MAP", map_id=205001001001))
        request = self.envelope("CS_LOCATION_SYNC", map_id=205001001001,
                                location={"x": -3410, "y": -600, "z": 1030})
        self.assertEqual(self.game.handle(request), [])
        self.store.close()
        self.store = ProfileStore(self.path)
        self.game = OfflineGameplay(self.catalog, self.store)
        self.game.observe(self.envelope("SC_ACCOUNT_LOGIN", brief_role={"role_id": 1337}))
        self.assertEqual(self.game.world.position(205001001001)["position"], (-3410, -600, 1030))
        self.assertEqual(self.normalized("SC_FIN_ENTER_MAP").last_logout_location.y, -600)

    def test_wrong_map_unauthenticated_missing_and_extreme_positions_do_not_save(self):
        self.game.observe(self.envelope("SC_FIN_ENTER_MAP", map_id=205001001001))
        for values in ({"map_id": 520001001001, "location": {"x": 100}},
                       {"map_id": 205001001001},
                       {"map_id": 205001001001, "location": {"z": 20_000_000}}):
            with self.assertRaises(FrameError):
                self.game.handle(self.envelope("CS_LOCATION_SYNC", **values))
        self.game.world.role = None
        with self.assertRaises(FrameError):
            self.game.handle(self.envelope("CS_LOCATION_SYNC", map_id=205001001001, location={"x": 100}))
        self.assertEqual(self.store.connection.execute("SELECT COUNT(*) FROM offline_position").fetchone()[0], 0)

    def test_gate_persists_authenticated_udp_and_drops_older_or_invalid_positions(self):
        self.game.observe(self.envelope("SC_FIN_ENTER_MAP", map_id=205001001001))
        key = bytes(range(32))
        connection = (42).to_bytes(8, "big")
        channel = UdpHeartbeatChannel(42, key, bytes(reversed(key)))
        events = []
        gate = OfflineGate("127.0.0.1", 0, 0, lambda **event: events.append(event), catalog=self.catalog)
        gate.sessions[42] = SimpleNamespace(connection_id=42, udp_channel=channel,
                                            udp_layout_reported=False, gameplay=self.game)

        def report(sequence, y, map_id=205001001001, corrupt=False):
            nonce = sequence.to_bytes(8, "little") + bytes(4)
            body = b"\x01" + self.envelope("CS_LOCATION_SYNC", map_id=map_id,
                                          location={"x": -3400, "y": y, "z": 1100}).encode()
            packet = connection + nonce + AESGCM(key).encrypt(nonce, body, connection)
            if corrupt:
                packet = packet[:-1] + bytes([packet[-1] ^ 1])
            gate.datagram_received(packet, ("127.0.0.1", 1234))

        report(10, -700)
        self.assertEqual(self.game.world.position(205001001001)["position"], (-3400, -700, 1100))
        report(9, -500)
        report(10, -700)
        report(11, -300, corrupt=True)
        report(12, -300, map_id=520001001001)
        self.assertEqual(self.game.world.position(205001001001)["position"], (-3400, -700, 1100))
        self.assertEqual([event["kind"] for event in events], ["UDP_LOCATION_PERSISTED"])
