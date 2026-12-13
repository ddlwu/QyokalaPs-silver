import asyncio
from pathlib import Path
import tempfile
import unittest

from offline_application import ProfileStore
from offline_server import OfflineGate
from silvernet_frames import MSG_PROTO
from silvernet_proto import Envelope
from silvernet_protocol import ProtocolCatalog
import test_offline_server as transport_test
from world_service import WorldService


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
