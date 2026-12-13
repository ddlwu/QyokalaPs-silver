import unittest

from offline_battle_data import OfflineBattleData
from silvernet_frames import FrameError
from silvernet_proto import Envelope
from silvernet_protocol import ProtocolCatalog


class BattleDataTests(unittest.TestCase):
    def setUp(self):
        self.catalog = ProtocolCatalog()
        self.handler = OfflineBattleData(self.catalog)
        self.handler.observe(self.envelope("SC_ACCOUNT_LOGIN", brief_role={"role_id": 1337}))

    def envelope(self, name, **fields):
        command = self.catalog.ids[name]
        return Envelope({1: 1, 2: command}, self.catalog.message(self.catalog.commands[command]["message_type"], **fields).SerializeToString())

    def request(self, name, **fields):
        result = self.handler.handle(self.envelope(name, **fields))[0]
        return self.catalog.decode(result.header_fields[2], result.body)

    def test_unavailable_encrypted_rows_return_an_error_without_fabricated_data(self):
        result = self.request("CS_GET_BATTLE_DATA_REQ", battle_key=1,
                              play_data={"type": 1, "id": 1000001, "attr_ids": [1, 2]})
        self.assertEqual(result.result, self.handler.code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER"))
        self.assertEqual(result.battle_key, 1)
        self.assertFalse(result.data)
        self.assertEqual(result.play_data.id, 1000001)
        self.assertFalse(result.play_data.attr_ids)

    def test_clear_and_reconnect_inventory_report_no_issued_encrypted_rows(self):
        for fields in ({"clear_all": True}, {"battle_keys": [1, 2]}, {"battle_keys": [1, 2]}):
            result = self.request("CS_CLEAR_BATTLE_DATA_REQ", **fields)
            self.assertEqual(result.result, 0)
            self.assertEqual(result.remaining_count, 0)
        result = self.request("CS_ALL_BATTLE_DATA_REQ")
        self.assertEqual(result.result, 0)
        self.assertFalse(result.entries)

    def test_authentication_and_request_bounds(self):
        result = self.request("CS_GET_BATTLE_DATA_REQ", battle_key=-1,
                              play_data={"attr_ids": list(range(21))})
        self.assertEqual(result.result, self.handler.code("ENM_TEXT_PARAM_NOT_VALID"))
        self.assertNotEqual(self.request("CS_CLEAR_BATTLE_DATA_REQ", battle_keys=[-1]).result, 0)
        self.handler.role = None
        with self.assertRaises(FrameError):
            self.request("CS_ALL_BATTLE_DATA_REQ")
