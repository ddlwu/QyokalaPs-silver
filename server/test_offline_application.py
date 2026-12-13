from __future__ import annotations

import tempfile
import unittest
from pathlib import Path

from offline_application import LocalApplication, ProfileStore
from silvernet_proto import Envelope
from silvernet_protocol import ProtocolCatalog


class ApplicationTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory(prefix="silvernet-profile-")
        self.path = Path(self.directory.name) / "profile.sqlite3"
        self.catalog = ProtocolCatalog()
        self.store = ProfileStore(self.path)
        self.application = LocalApplication(self.catalog, self.store, 42, "127.0.0.1", 30014)

    def tearDown(self):
        self.store.close()
        self.directory.cleanup()

    def request(self, name, **fields):
        command = self.catalog.ids[name]
        message = self.catalog.message(self.catalog.commands[command]["message_type"], **fields)
        reply, status = self.application.handle(Envelope({1: 1, 2: command, 3: 1}, message.SerializeToString()))
        self.assertIsNotNone(reply)
        response = self.catalog.decode(reply.header_fields[2], reply.body)
        return response, status

    def test_account_creation_retry_and_persistence(self):
        login, status = self.request("CS_ACCOUNT_LOGIN")
        self.assertEqual(login.result, 0)
        self.assertEqual(login.userid, b"1")
        self.assertFalse(status["world_ready"])
        role, _ = self.request("CS_CREATE_ROLE", role_name=b"Local", second_role_name=b"Player")
        retried, _ = self.request("CS_CREATE_ROLE", role_name=b"Changed")
        self.assertEqual(retried.brief_role.role_id, role.brief_role.role_id)
        self.assertEqual(self.store.role()["role_name"], b"Local")
        self.store.close()
        self.store = ProfileStore(self.path)
        self.application = LocalApplication(self.catalog, self.store, 43, "127.0.0.1", 30014)
        login, _ = self.request("CS_ACCOUNT_LOGIN")
        self.assertEqual(login.brief_role.role_id, role.brief_role.role_id)

    def test_role_login_requires_account_and_verified_world_configuration(self):
        response, _ = self.request("CS_ROLE_LOGIN", role_id=1)
        self.assertNotEqual(response.result, 0)
        self.request("CS_ACCOUNT_LOGIN")
        role, _ = self.request("CS_CREATE_ROLE")
        response, status = self.request("CS_ROLE_LOGIN", role_id=role.brief_role.role_id)
        self.assertEqual(response.result, self.application.results["ENM_TEXT_MAP_CONF_NOT_FOUND"])
        self.assertFalse(status["world_ready"])

    def test_key_notification_and_idle_ack_are_typed(self):
        self.request("CS_ACCOUNT_LOGIN")
        keys, status = self.request("CS_PAK_KEY_QUERY")
        self.assertEqual(keys.result, 0)
        self.assertTrue(keys.is_finished)
        self.assertEqual(len(keys.pak_keys), 0)
        self.assertFalse(status["content_keys_configured"])
        idle, _ = self.request("CS_IDLE_STATE_REPORT_REQ", is_idle=True)
        self.assertTrue(idle.is_idle)
        self.assertEqual(idle.result, 0)


if __name__ == "__main__":
    unittest.main()
