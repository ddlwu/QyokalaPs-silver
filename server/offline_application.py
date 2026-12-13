"""Local account and role persistence using the recovered client protocol."""

from __future__ import annotations

import sqlite3
from dataclasses import dataclass
from pathlib import Path

from silvernet_frames import FrameError
from silvernet_proto import Envelope, write_varint
from silvernet_protocol import ProtocolCatalog

MAX_ROLE_NAME_BYTES = 1024


@dataclass(frozen=True)
class OfflineWorld:
    # These IDs identify this local server. Client map/content identifiers remain unset.
    world_id: int = 1
    account_id: bytes = b"1"
    initial_map_id: int | None = None
    pak_keys: tuple[dict, ...] | None = None


class ProfileStore:
    def __init__(self, path: Path):
        path.parent.mkdir(parents=True, exist_ok=True)
        self.connection = sqlite3.connect(path, timeout=5)
        self.connection.execute("PRAGMA foreign_keys=ON")
        with self.connection:
            self.connection.execute(
                "CREATE TABLE IF NOT EXISTS local_role ("
                "role_id INTEGER PRIMARY KEY AUTOINCREMENT, "
                "singleton INTEGER NOT NULL UNIQUE CHECK(singleton = 1), "
                "role_name BLOB NOT NULL, second_role_name BLOB NOT NULL)"
            )
            self.connection.execute("CREATE TABLE IF NOT EXISTS local_feature_setting (name TEXT PRIMARY KEY, value BLOB NOT NULL)")

    def setting(self, name: str, default: bytes = b"") -> bytes:
        row = self.connection.execute("SELECT value FROM local_feature_setting WHERE name = ?", (name,)).fetchone()
        if row is None:
            return default
        if not isinstance(row[0], bytes) or len(row[0]) > 4096:
            raise FrameError("local feature setting failed validation")
        return row[0]

    def set_setting(self, name: str, value: bytes) -> None:
        if len(name) > 64 or len(value) > 4096:
            raise FrameError("local feature setting exceeds bounds")
        with self.connection:
            self.connection.execute("INSERT INTO local_feature_setting(name, value) VALUES(?, ?) "
                                    "ON CONFLICT(name) DO UPDATE SET value = excluded.value", (name, value))

    def role(self) -> dict | None:
        row = self.connection.execute(
            "SELECT role_id, role_name, second_role_name FROM local_role WHERE singleton = 1"
        ).fetchone()
        if row is None:
            return None
        role_id, name, second_name = row
        if (not isinstance(role_id, int) or not 0 < role_id < 1 << 63
                or not isinstance(name, bytes) or not isinstance(second_name, bytes)
                or len(name) > MAX_ROLE_NAME_BYTES or len(second_name) > MAX_ROLE_NAME_BYTES):
            raise FrameError("local role data failed validation")
        return {"role_id": role_id, "role_name": name, "second_role_name": second_name}

    def create_role(self, name: bytes, second_name: bytes) -> dict:
        if len(name) > MAX_ROLE_NAME_BYTES or len(second_name) > MAX_ROLE_NAME_BYTES:
            raise FrameError("local role name exceeds the server resource limit")
        with self.connection:
            self.connection.execute(
                "INSERT INTO local_role(singleton, role_name, second_role_name) VALUES(1, ?, ?) "
                "ON CONFLICT(singleton) DO NOTHING", (name, second_name))
        role = self.role()
        if role is None:
            raise FrameError("local role was not committed")
        return role

    def close(self) -> None:
        self.connection.close()


class LocalApplication:
    def __init__(self, catalog: ProtocolCatalog, store: ProfileStore, connection_id: int,
                 address: str, port: int, world: OfflineWorld = OfflineWorld()):
        self.catalog = catalog
        self.store = store
        self.connection_id = connection_id
        self.address = address
        self.port = port
        self.world = world
        self.account_logged_in = False
        results = catalog.pool.FindEnumTypeByName("msg.EnmTextCode")
        self.results = {name: value.number for name, value in results.values_by_name.items()}

    def reply(self, command_name: str, version: int, **fields) -> Envelope:
        command = self.catalog.ids[command_name]
        message_type = self.catalog.commands[command]["message_type"]
        if message_type is None:
            raise FrameError("response message type is unavailable")
        message = self.catalog.message(message_type, **fields)
        body = message.SerializeToString()
        if fields.get("result") == 0:
            result = message.DESCRIPTOR.fields_by_name["result"]
            body += write_varint(result.number << 3) + b"\x00"
        return Envelope({1: version, 2: command}, body)

    def handle(self, envelope: Envelope) -> tuple[Envelope | None, dict]:
        version = envelope.header_fields.get(1)
        if version != 1:
            raise FrameError("unsupported application protocol version")
        command = envelope.header_fields.get(2)
        entry = self.catalog.commands.get(command)
        if entry is None:
            return None, {"application_ready": False, "reason": "unknown command"}
        name = entry["name"]
        if name not in ("CS_ACCOUNT_LOGIN", "CS_CREATE_ROLE", "CS_ROLE_LOGIN",
                        "CS_IDLE_STATE_REPORT_REQ", "CS_PAK_KEY_QUERY"):
            return None, {"application_ready": False, "reason": "handler unavailable"}
        request = self.catalog.decode(command, envelope.body)
        if name == "CS_ACCOUNT_LOGIN":
            fields = {
                "result": self.results["ENM_TEXT_OK"],
                "connect_identify_id": self.connection_id,
                "world_id": self.world.world_id,
                "userid": self.world.account_id,
            }
            role = self.store.role()
            if role is not None:
                fields["brief_role"] = {"role_id": role["role_id"]}
            if self.world.pak_keys is not None:
                fields["pak_keys"] = self.world.pak_keys
            response = self.reply("SC_ACCOUNT_LOGIN", version, **fields)
            self.account_logged_in = True
            return response, {"account_ready": True, "content_keys_configured": self.world.pak_keys is not None,
                              "world_ready": False}
        if name == "CS_IDLE_STATE_REPORT_REQ":
            return self.reply("SC_IDLE_STATE_REPORT_RSP", version, result=self.results["ENM_TEXT_OK"],
                              is_idle=request.is_idle), {"idle_report_acknowledged": True}
        if name == "CS_PAK_KEY_QUERY":
            return self.reply("SC_PAK_KEY_NTF", version, result=self.results["ENM_TEXT_OK"],
                              pak_keys=self.world.pak_keys or (), is_finished=True), {
                                  "content_keys_configured": self.world.pak_keys is not None,
                                  "world_ready": False}
        if name == "CS_CREATE_ROLE":
            if not self.account_logged_in:
                return self.reply("SC_CREATE_ROLE", version, result=self.results["ENM_TEXT_PARAM_NOT_VALID"]), {
                    "reason": "account login required"}
            role = self.store.create_role(request.role_name, request.second_role_name)
            return self.reply("SC_CREATE_ROLE", version, result=self.results["ENM_TEXT_OK"],
                              brief_role={"role_id": role["role_id"]}), {"local_role_created": True}
        if not self.account_logged_in:
            return self.reply("SC_ROLE_LOGIN", version, result=self.results["ENM_TEXT_PARAM_NOT_VALID"]), {
                "reason": "account login required"}
        role = self.store.role()
        if role is None or request.role_id != role["role_id"]:
            return self.reply("SC_ROLE_LOGIN", version, result=self.results["ENM_TEXT_RPC_GET_ROLE_DATA_ERROR"]), {
                "reason": "local role is unavailable"}
        if self.world.initial_map_id is None or self.world.pak_keys is None:
            return self.reply("SC_ROLE_LOGIN", version, result=self.results["ENM_TEXT_MAP_CONF_NOT_FOUND"]), {
                "world_ready": False, "reason": "verified initial map and content keys are required"}
        return self.reply("SC_ROLE_LOGIN", version, result=self.results["ENM_TEXT_OK"],
                          game_svr_url=self.address.encode("ascii"), port=self.port,
                          map_id=self.world.initial_map_id, login_id=self.connection_id), {
                              "world_ready": False, "reason": "initial world-state handlers remain incomplete"}
