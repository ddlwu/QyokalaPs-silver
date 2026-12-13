from __future__ import annotations

import tempfile
import unittest
from pathlib import Path

from new_build_features import NewBuildFeatures, PAIRS
from offline_application import ProfileStore
from silvernet_frames import FrameError
from silvernet_proto import Envelope
from silvernet_protocol import ProtocolCatalog


class FeatureTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="silverpalace-features-")
        self.store = ProfileStore(Path(self.temporary.name) / "profile.db")
        self.catalog = ProtocolCatalog()
        self.features = NewBuildFeatures(self.catalog, self.store)
        self.observe("SC_ACCOUNT_LOGIN", result=0, brief_role={"role_id": 1337})
        self.observe("SC_FIN_ENTER_MAP", role_info={"base_info": {
            "role_id": 1337, "role_name": b"Offline", "level_data": {"team_level": 1, "world_level_max": 1}}})
        self.observe("SC_RES_CHARACTER_LIST", list=[{"inst_id": 1, "character_id": 101}])

    def tearDown(self):
        self.store.close()
        self.temporary.cleanup()

    def envelope(self, name, **fields):
        command = self.catalog.ids[name]
        message = self.catalog.message(self.catalog.commands[command]["message_type"], **fields)
        return Envelope({1: 1, 2: command}, message.SerializeToString())

    def observe(self, name, **fields):
        self.features.observe(self.envelope(name, **fields))

    def test_all_initial_queries_match_actual_client_bindings(self):
        for request, response in PAIRS.items():
            with self.subTest(request=request):
                fields = {"setting_type": 1, "value": 1} if request == "CS_FRIEND_UPDATE_SETTING_REQ" else {}
                reply = self.features.handle(self.envelope(request, **fields))
                self.assertEqual(reply.header_fields[2], self.catalog.ids[response])
                message = self.catalog.decode(reply.header_fields[2], reply.body)
                if "result" in message.DESCRIPTOR.fields_by_name:
                    self.assertEqual(message.result, 0)
        reply = self.features.handle(self.envelope("CS_PROFILE_FULL_DATA_REQ"))
        profile = self.catalog.decode(reply.header_fields[2], reply.body).profile_data
        self.assertEqual((profile.uid, profile.name, profile.character_unlock_count), (1337, b"Offline", 1))

    def test_language_is_persisted_and_account_is_required(self):
        self.features.handle(self.envelope("CS_SET_LANGUAGE_REQ", language=b"Indonesian"))
        self.assertEqual(self.store.setting("language"), b"Indonesian")
        self.store.close()
        self.store = ProfileStore(Path(self.temporary.name) / "profile.db")
        self.assertEqual(self.store.setting("language"), b"Indonesian")
        features = NewBuildFeatures(self.catalog, self.store)
        with self.assertRaises(FrameError):
            features.handle(self.envelope("CS_PROFILE_FULL_DATA_REQ"))

    def test_friend_setting_update_persists_and_rejects_invalid_values(self):
        for kind, value, expected in [(6, 2, 0), (6, 3, 207), (0, 0, 6421)]:
            reply = self.features.handle(self.envelope("CS_FRIEND_UPDATE_SETTING_REQ", setting_type=kind, value=value))
            message = self.catalog.decode(reply.header_fields[2], reply.body)
            self.assertEqual(message.result, expected)
        self.store.close()
        self.store = ProfileStore(Path(self.temporary.name) / "profile.db")
        self.features.store = self.store
        reply = self.features.handle(self.envelope("CS_FRIEND_SETTING_LIST_REQ"))
        settings = self.catalog.decode(reply.header_fields[2], reply.body).setting_list
        self.assertEqual({row.setting_type: row.value for row in settings}[6], 2)

    def test_current_dungeon_response_has_select_reward_data(self):
        response = self.features.normalize_world_reply(self.envelope(
            "SC_DUNGEONS_FULL_DATA", data={"common_data": {}, "horde_data": {},
                                           "wait_reward_data": {}, "group_state_data": {}}))
        message = self.catalog.decode(response.header_fields[2], response.body)
        self.assertTrue(message.data.HasField("select_reward_data"))


if __name__ == "__main__":
    unittest.main()
