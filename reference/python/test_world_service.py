import asyncio
import json
from pathlib import Path
import tempfile
import time
import unittest

from offline_application import ProfileStore
from offline_server import OfflineGate
from silvernet_frames import MSG_PROTO, FrameError
from silvernet_proto import Envelope
from silvernet_proto import read_fields
from silvernet_protocol import ProtocolCatalog
import test_offline_server as transport_test
from world_service import WorldService
from startup_state import READS
from initial_character import InitialCharacter


class WorldServiceTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory(prefix="qyokala-world-")
        self.addCleanup(self.directory.cleanup)
        self.path = Path(self.directory.name) / "profile.sqlite3"
        self.catalog = ProtocolCatalog()
        self.store = ProfileStore(self.path)
        self.addCleanup(self.store.close)
        self.world = WorldService(self.catalog, self.store, 123, "127.0.0.1", 30014)

    def tearDown(self):
        self.store.close()
        self.directory.cleanup()

    def request(self, name, **fields):
        command = self.catalog.ids[name]
        msg = self.catalog.message(self.catalog.commands[command]["message_type"], **fields)
        replies = self.world.handle(Envelope({1: 1, 2: command}, msg.SerializeToString()))
        return [self.catalog.decode(r.header_fields[2], r.body) for r in replies]

    def login(self):
        account = self.request("CS_ACCOUNT_LOGIN")[0]
        # SC_Account_Login.timestamp is Unix seconds in the recovered schema.
        self.assertLess(abs(account.timestamp - time.time()), 5)
        role = account.brief_role.role_id
        login = self.request("CS_ROLE_LOGIN", role_id=role)[0]
        return role, login.map_id

    def test_ordered_map_entry_uses_build_content_and_male_profile(self):
        role, map_id = self.login()
        ready, entered = self.request("CS_ENTER_MAP", role_id=role, map_id=map_id)
        self.assertEqual((ready.map_id, entered.result), (map_id, 0))
        finished = self.request("CS_FIN_ENTER_MAP", role_id=role, map_id=map_id)[0]
        self.assertEqual(finished.role_info.base_info.gender, self.world.enum("EnmGender", "ENM_GENDER_MALE"))
        characters = self.request("CS_REQ_CHARACTER_LIST")[0]
        self.assertEqual(characters.list[0].character_id, self.world.content.protagonist_male)
        teams = self.request("CS_CHARACTER_TEAMS")[0]
        self.assertEqual(teams.cur_team.team_data.member_data[0].inst_id, characters.list[0].inst_id)

    def test_map_phase_and_identity_are_enforced(self):
        role, map_id = self.login()
        self.assertNotEqual(self.request("CS_FIN_ENTER_MAP", role_id=role, map_id=map_id)[0].result, 0)
        self.assertNotEqual(self.request("CS_ENTER_MAP", role_id=role + 1, map_id=map_id)[0].result, 0)
        self.assertNotEqual(self.request("CS_ENTER_MAP", role_id=role, map_id=map_id + 1)[0].result, 0)

    def test_invalid_team_cannot_change_persistent_state(self):
        self.login()
        team, _ = self.world.team()
        team.member_data[0].inst_id = 99999999
        response = self.request("CS_CHARACTER_UPDATE_TEAM", team_data=team)[0]
        self.assertNotEqual(response.result, 0)
        saved, _ = self.world.team()
        self.assertNotEqual(saved.member_data[0].inst_id, 99999999)

    def test_unsupported_upgrade_returns_a_real_protocol_error(self):
        self.login()
        response = self.request("CS_CHARACTER_LEVEL_BREAK")[0]
        self.assertEqual(response.result, self.world.code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER"))

    def test_team_and_character_identity_survive_reopen(self):
        self.login()
        team, _ = self.world.team()
        instance = team.member_data[0].inst_id
        team.name = b"Saved team"
        self.assertEqual(self.request("CS_CHARACTER_UPDATE_TEAM", team_data=team)[0].result, 0)
        self.store.close()
        self.store = ProfileStore(self.path)
        self.world = WorldService(self.catalog, self.store, 456, "127.0.0.1", 30014)
        team, _ = self.world.team()
        self.assertEqual((team.name, team.member_data[0].inst_id), (b"Saved team", instance))

    def test_startup_requests_have_schema_valid_replies_and_explicit_clock_zero(self):
        self.login()
        for request, (response, _) in READS.items():
            with self.subTest(request=request):
                message = self.request(request)[0]
                self.assertEqual(message.DESCRIPTOR.full_name,
                                 self.catalog.commands[self.catalog.ids[response]]["message_type"])
        command = self.catalog.ids["CS_GAMETIME_ALIGN_REQ"]
        reply = self.world.handle(Envelope({1: 1, 2: command}, b""))[0]
        clock = self.catalog.decode(reply.header_fields[2], reply.body)
        present = {f.number for f in read_fields(reply.body)}
        self.assertTrue({clock.DESCRIPTOR.fields_by_name[n].number for n in ("cur_time", "cur_weather")} <= present)
        self.assertTrue(self.request("CS_HUNT_BOOK_QUERY_REQ")[0].HasField("book"))

    def test_settings_merge_round_trip_and_reopen(self):
        self.login()
        self.assertEqual(self.request("CS_REQ_SET_SETTING", version=7,
            changes=[{"module_type": 1, "sub_version": 2, "settings": [{"key": 1, "value": b"one"}]}],
            custom_settings=[{"key": 5, "value": b"custom", "version": 3}])[0].result, 0)
        self.assertEqual(self.request("CS_REQ_SET_SETTING", version=7,
            changes=[{"module_type": 1, "sub_version": 3, "settings": [{"key": 2, "value": b"two"}]}])[0].result, 0)
        self.store.close()
        self.store = ProfileStore(self.path)
        self.world = WorldService(self.catalog, self.store, 456, "127.0.0.1", 30014)
        self.login()
        response = self.request("CS_REQ_SETTING")[0]
        self.assertEqual((response.version, response.modules[0].sub_version), (7, 3))
        self.assertEqual([(e.key, e.value) for e in response.modules[0].settings], [(1, b"one"), (2, b"two")])
        self.assertEqual(response.custom_settings[0].value, b"custom")

    def test_invalid_and_aggregate_settings_updates_roll_back(self):
        self.login()
        self.world.startup.MAX_MODULES = 1
        first = {"module_type": 1, "settings": [{"key": 1, "value": b"ok"}]}
        self.assertEqual(self.request("CS_REQ_SET_SETTING", version=1, changes=[first])[0].result, 0)
        second = {"module_type": 2, "settings": [{"key": 1, "value": b"reject"}]}
        self.assertNotEqual(self.request("CS_REQ_SET_SETTING", version=2, changes=[second])[0].result, 0)
        duplicate = {"module_type": 1, "settings": [{"key": 1, "value": b"a"}, {"key": 1, "value": b"b"}]}
        self.assertNotEqual(self.request("CS_REQ_SET_SETTING", version=3, changes=[duplicate])[0].result, 0)
        saved = self.request("CS_REQ_SETTING")[0]
        self.assertEqual((saved.version, len(saved.modules), saved.modules[0].settings[0].value), (1, 1, b"ok"))

    def test_initial_attributes_come_from_verified_profile_and_preserve_instance(self):
        self.login()
        characters = self.request("CS_REQ_CHARACTER_LIST")[0].list
        response = self.request("CS_OUTSIDE_ATTRIB_QUERY")[0]
        self.assertEqual(response.result, 0)
        self.assertEqual(response.data[0].inst_id, characters[0].inst_id)
        captured = self.world.initial_character.attributes(characters[0].character_id, characters[0].level)
        self.assertEqual([(a.attrib_type, a.total_base, a.total_add, a.total_multi) for a in response.data[0].attrib_data],
                         [(a["attrib_type"], a["total_base"], a["total_add"], a["total_multi"]) for a in captured])
        self.assertEqual(self.request("CS_GAMETIME_ALIGN_REQ")[0].cur_weather,
                         self.world.initial_character.world_time["cur_weather"])

    def test_unknown_attribute_owner_or_level_cannot_reuse_initial_profile(self):
        self.login()
        self.assertNotEqual(self.request("CS_OUTSIDE_ATTRIB_QUERY", inst_id=[999999])[0].result, 0)
        self.assertIsNone(self.world.initial_character.attributes(self.world.content.protagonist_female, 1))
        self.assertIsNone(self.world.initial_character.attributes(self.world.content.protagonist_male, 2))
        with self.store.connection:
            self.store.connection.execute("UPDATE qy_character SET level=2 WHERE role=?", (self.world.role_id,))
        self.assertEqual(self.request("CS_OUTSIDE_ATTRIB_QUERY")[0].result,
                         self.world.code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER"))

    def test_initial_attribute_content_rejects_corruption_and_other_builds(self):
        source = Path(__file__).resolve().parents[2] / "server/content"
        directory = Path(self.directory.name) / "content"
        directory.mkdir()
        for name in ("initial_character.json", "initial_character_manifest.json"):
            (directory / name).write_bytes((source / name).read_bytes())
        data = directory / "initial_character.json"
        data.write_bytes(data.read_bytes() + b" ")
        with self.assertRaises(FrameError):
            InitialCharacter(directory)
        data.write_bytes((source / data.name).read_bytes())
        manifest = directory / "initial_character_manifest.json"
        value = json.loads(manifest.read_text())
        value["client_sha256"] = "0" * 64
        manifest.write_text(json.dumps(value))
        with self.assertRaises(FrameError):
            InitialCharacter(directory)

    def test_new_story_profile_is_seeded_once_and_progress_survives_reopen(self):
        role, map_id = self.login()
        start = self.world.profile["initial_quest"]
        kind, task = start["task_type"], start["task_id"]
        definition = self.world.content.tasks[(kind, task)]
        self.request("CS_ENTER_MAP", role_id=role, map_id=map_id)
        finished = self.request("CS_FIN_ENTER_MAP", role_id=role, map_id=map_id)[0]
        active = finished.task_data.processing_tasks[0]
        self.assertEqual((active.task_type, active.task_id, active.current_step.step_id),
                         (kind, task, definition["steps"][0]))
        self.assertTrue(active.is_activated)
        with self.store.connection:
            self.store.connection.execute("UPDATE offline_quest SET step=? WHERE role=? AND type=? AND task=?",
                                          (definition["steps"][1], role, kind, task))
        self.store.close()
        self.store = ProfileStore(self.path)
        self.world = WorldService(self.catalog, self.store, 456, "127.0.0.1", 30014)
        self.assertEqual(self.world.quests.data(role, kind, task)[0]["current_step"]["step_id"], definition["steps"][1])


class IndependentNetworkTests(unittest.IsolatedAsyncioTestCase):
    async def test_encrypted_world_entry_and_persistent_inventory(self):
        with tempfile.TemporaryDirectory(prefix="qyokala-wire-") as directory:
            store = ProfileStore(Path(directory) / "profile.sqlite3")
            catalog = ProtocolCatalog()
            events = []
            gate = OfflineGate("127.0.0.1", 0, 0, lambda **row: events.append(row),
                               catalog=catalog, profiles=store, world_service=True)
            await gate.start()
            probe = transport_test.OfflineGateTests("test_fresh_handshake_fragmentation_and_heartbeat")
            probe.gate = gate
            reader = writer = None
            try:
                reader, writer, send, receive, _ = await probe.handshake()

                async def exchange(name, expected, **fields):
                    command = catalog.ids[name]
                    data = catalog.message(catalog.commands[command]["message_type"], **fields)
                    writer.write(send.seal(MSG_PROTO, Envelope({1: 1, 2: command}, data.SerializeToString()).encode()))
                    await writer.drain()
                    # /give all can generate many bounded inventory chunks before its final chat notification.
                    for _ in range(512):
                        kind, wire = await asyncio.wait_for(probe.read_frame(reader), 2)
                        response = Envelope.parse(receive.open(kind, wire))
                        if response.header_fields[2] == catalog.ids[expected]:
                            return catalog.decode(response.header_fields[2], response.body)
                    self.fail("expected response was not received")

                account = await exchange("CS_ACCOUNT_LOGIN", "SC_ACCOUNT_LOGIN")
                role = account.brief_role.role_id
                login = await exchange("CS_ROLE_LOGIN", "SC_ROLE_LOGIN", role_id=role)
                await exchange("CS_ENTER_MAP", "SC_ENTER_MAP", role_id=role, map_id=login.map_id)
                entered = await exchange("CS_FIN_ENTER_MAP", "SC_FIN_ENTER_MAP", role_id=role, map_id=login.map_id)
                self.assertEqual(entered.result, 0)
                teams = await exchange("CS_CHARACTER_TEAMS", "SC_CHARACTER_TEAMS")
                self.assertTrue(teams.cur_team.team_data.member_data)
                await exchange("CS_CHAT_SEND_MSG", "SC_CHAT_MSG_NTF", peer_role_id=1, msg_type=1, content="/give all")
                count = store.connection.execute("SELECT COUNT(*) FROM offline_inventory WHERE role=? AND count>0", (role,)).fetchone()[0]
                self.assertGreater(count, 0)
                await probe.heartbeat(reader, writer, send, receive)
                self.assertFalse(any(r["kind"] == "TCP_REJECTED" for r in events))
            finally:
                if writer is not None:
                    writer.close()
                    await writer.wait_closed()
                await gate.close()
                store.close()
