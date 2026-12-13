"""Independent, in-process world application backed exclusively by SQLite.

Game identifiers and response fields come from the build-bound content/schema.
Role, instance, team and slot identifiers below are local server allocations.
This is a partial application, not an implementation of every official system.
"""
from __future__ import annotations

import json
import time
from pathlib import Path

from offline_content import ContentCatalog
from initial_character import InitialCharacter
from offline_quests import OfflineQuests
from offline_state import OfflineState
from offline_messages import Replies
from silvernet_frames import FrameError
from silvernet_session import CAPTURED_BUILD
from startup_state import StartupState


class WorldService(Replies):
    EMPTY_READS = {
        "CS_REQ_REDPOINT_LIST": "SC_RES_REDPOINT_LIST",
        "CS_UNLOCK_DATA_GET": "SC_UNLOCK_DATA_GET",
        "CS_LIMIT_GROUP_REQ": "SC_LIMIT_GROUP_RES",
        "CS_TMP_CHARACTER_LIST_REQ": "SC_TMP_CHARACTER_LIST_RSP",
        "CS_EQUIPMENT_DATA": "SC_EQUIPMENT_DATA",
        "CS_TALENT_QUERY": "SC_TALENT_QUERY",
        "CS_CONSTELLATION_QUERY_REQ": "SC_CONSTELLATION_QUERY_RSP",
    }

    def __init__(self, catalog, store, connection_id, address, port, *, content=None, quests=None):
        super().__init__(catalog)
        self.store, self.db = store, store.connection
        self.connection_id, self.address, self.port = connection_id, address, port
        self.content = content or ContentCatalog()
        self.profile = json.loads((Path(__file__).resolve().parents[2] / "server/build_profile.json").read_text(encoding="utf-8"))
        if self.profile["client_sha256"].lower() != CAPTURED_BUILD.client_sha256.lower():
            raise FrameError("world profile and protocol build identities differ")
        self.allowed_maps = set(self.profile["available_map_ids"])
        if not self.allowed_maps <= set(self.content.maps):
            raise FrameError("world profile contains unknown map IDs")
        self.map_id = self.profile["initial_map_id"]
        start = self.profile["initial_quest"]
        kind, task = start["task_type"], start["task_id"]
        definition = self.content.tasks.get((kind, task))
        if not definition or not definition.get("steps"):
            raise FrameError("initial quest is not present in the build content")
        first = self.content.steps.get((kind, definition["steps"][0]), {})
        arrivals = {a.get("server_param1") for aid in first.get("actions", [])
                    if (a := self.content.actions.get((kind, aid), {})).get("server_target_type") == 4}
        if arrivals != {str(self.map_id)}:
            raise FrameError("initial quest arrival and initial map differ")
        self.quests = quests or OfflineQuests(catalog, OfflineState(store, self.content))
        self.phase = "connected"
        self.role_id = 1337
        with self.db:
            self.db.execute("CREATE TABLE IF NOT EXISTS qy_player (id INTEGER PRIMARY KEY, name BLOB NOT NULL, second_name BLOB NOT NULL, map INTEGER NOT NULL)")
            self.db.execute("CREATE TABLE IF NOT EXISTS qy_character (instance INTEGER PRIMARY KEY AUTOINCREMENT, role INTEGER NOT NULL REFERENCES qy_player(id), character INTEGER NOT NULL, level INTEGER NOT NULL CHECK(level>=1), UNIQUE(role,character))")
            self.db.execute("CREATE TABLE IF NOT EXISTS qy_team (role INTEGER PRIMARY KEY REFERENCES qy_player(id), data BLOB NOT NULL, active_slot INTEGER NOT NULL)")
            created = self.db.execute("INSERT OR IGNORE INTO qy_player VALUES(?,?,?,?)", (self.role_id, b"Qyokala", b"Offline", self.map_id)).rowcount == 1
            self.db.execute("INSERT OR IGNORE INTO qy_character(role,character,level) VALUES(?,?,1)", (self.role_id, self.content.protagonist_male))
            member = self.db.execute("SELECT instance,character FROM qy_character WHERE role=? ORDER BY instance LIMIT 1", (self.role_id,)).fetchone()
            team = self.catalog.message("msg.TeamData", team_id=1, name=b"Qyokala", member_data=[{"member_slot_id": 1, "inst_id": member[0], "character_id": member[1]}])
            self.db.execute("INSERT OR IGNORE INTO qy_team VALUES(?,?,?)", (self.role_id, team.SerializeToString(), 1))
            if created:
                self.quests.begin(self.role_id, kind, task)
        self.initial_character = InitialCharacter()
        if self.initial_character.data["character_id"] != self.content.protagonist_male:
            raise FrameError("initial attributes do not match the protagonist content")
        self.startup = StartupState(catalog, self.db, self.role_id,
                                    world_time=self.initial_character.world_time)

    def enum(self, name, value):
        return self.catalog.pool.FindEnumTypeByName("msg." + name).values_by_name[value].number

    def team(self):
        row = self.db.execute("SELECT data,active_slot FROM qy_team WHERE role=?", (self.role_id,)).fetchone()
        if row is None or len(row[0]) > 65536:
            raise FrameError("stored team is unavailable or oversized")
        data = self.catalog.message("msg.TeamData")
        data.ParseFromString(row[0])
        self.validate_team(data)
        if row[1] not in {m.member_slot_id for m in data.member_data}:
            raise FrameError("stored active slot is unavailable")
        return data, row[1]

    def validate_team(self, team):
        members = list(team.member_data)
        if not 1 <= len(members) <= 4 or not 1 <= team.team_id <= 32 or len(team.name) > 128:
            raise FrameError("team exceeds local server limits")
        if len({m.inst_id for m in members}) != len(members) or len({m.member_slot_id for m in members}) != len(members):
            raise FrameError("team members or slots are duplicated")
        owned = dict(self.db.execute("SELECT instance,character FROM qy_character WHERE role=?", (self.role_id,)))
        if any(not 1 <= m.member_slot_id <= 4 or owned.get(m.inst_id) != m.character_id or m.gem_slots for m in members):
            raise FrameError("team references an unowned character or unsupported gem state")

    def current_team(self):
        data, slot = self.team()
        return {"team_type": self.enum("EnmTmpTeamType", "ENM_TMP_TEAM_TYPE_NONE"),
                "using_member_slot": slot, "team_data": data, "team_src": {}}

    def selected_map(self):
        raw = self.store.setting("quest_initial_map_" + str(self.role_id))
        saved = self.db.execute("SELECT map FROM qy_player WHERE id=?", (self.role_id,)).fetchone()
        if saved is None:
            raise FrameError("stored world profile is unavailable")
        value = int(raw) if raw and raw.isdigit() and len(raw) <= 20 else saved[0]
        if value not in self.allowed_maps:
            raise FrameError("requested map is outside the verified build profile")
        return value

    def task_data(self):
        result = {"processing_tasks": [], "finished_tasks": []}
        for kind, task in self.db.execute("SELECT type,task FROM offline_quest WHERE role=? ORDER BY type,task", (self.role_id,)):
            data, finished = self.quests.data(self.role_id, kind, task)
            result["finished_tasks" if finished else "processing_tasks"].append(data)
        return result

    def handle(self, envelope):
        entry = self.catalog.commands.get(envelope.header_fields.get(2))
        if entry is None or entry["message_type"] is None:
            return None
        name = entry["name"]
        request = self.catalog.decode(envelope.header_fields[2], envelope.body)
        if name == "CS_ACCOUNT_LOGIN":
            self.phase = "account"
            return [self.reply("SC_ACCOUNT_LOGIN", result=0, connect_identify_id=self.connection_id,
                               world_id=1, timestamp=int(time.time()), userid=b"local", brief_role={"role_id": self.role_id})]
        if self.phase == "connected":
            raise FrameError("account login required")
        if name == "CS_ROLE_LOGIN":
            if request.role_id != self.role_id:
                return [self.reply("SC_ROLE_LOGIN", result=self.code("ENM_TEXT_RPC_GET_ROLE_DATA_ERROR"))]
            self.map_id = self.selected_map()
            self.phase = "role"
            return [self.reply("SC_ROLE_LOGIN", result=0, game_svr_url=self.address.encode("ascii"),
                               port=self.port, map_id=self.map_id, current_savepoint=0,
                               login_id=self.connection_id, is_inited_name=True)]
        if name in ("CS_ENTER_MAP", "CS_FIN_ENTER_MAP"):
            response = name.replace("CS_", "SC_", 1)
            valid_phase = self.phase in (("role", "entered") if name == "CS_ENTER_MAP" else ("map_ready",))
            if not valid_phase or request.role_id != self.role_id or request.map_id != self.map_id:
                return [self.reply(response, result=self.code("ENM_TEXT_PARAM_NOT_VALID"))]
            if name == "CS_ENTER_MAP":
                self.phase = "map_ready"
                return [self.reply("SC_MAP_READY_NTF", map_id=self.map_id,
                                   born_pos_type=self.enum("EnmBornPosType", "ENM_BORN_DEFAULT_POS")),
                        self.reply(response, result=0, role_id=self.role_id, map_id=self.map_id, map_info={})]
            self.phase = "entered"
            with self.db:
                self.db.execute("UPDATE qy_player SET map=? WHERE id=?", (self.map_id, self.role_id))
            row = self.db.execute("SELECT name,second_name FROM qy_player WHERE id=?", (self.role_id,)).fetchone()
            return [self.reply(response, result=0, role_id=self.role_id, map_id=self.map_id,
                               born_pos_type=self.enum("EnmBornPosType", "ENM_BORN_DEFAULT_POS"),
                               role_info={"base_info": {"role_id": self.role_id, "role_name": row[0],
                                          "second_role_name": row[1], "gender": self.enum("EnmGender", "ENM_GENDER_MALE"),
                                          "role_name_inited": True, "level_data": {"team_level": 1}},
                                          "map_info": {}, "global_conf": {}}, task_data=self.task_data())]
        if name == "CS_REQ_CHARACTER_LIST":
            characters = [{"inst_id": inst, "character_id": char, "level": level}
                          for inst, char, level in self.db.execute("SELECT instance,character,level FROM qy_character WHERE role=? ORDER BY instance", (self.role_id,))]
            return [self.reply("SC_RES_CHARACTER_LIST", result=0, list=characters)]
        if name == "CS_OUTSIDE_ATTRIB_QUERY":
            owned = {inst: (char, level) for inst, char, level in self.db.execute(
                "SELECT instance,character,level FROM qy_character WHERE role=?", (self.role_id,))}
            requested = list(request.inst_id) or list(owned)
            if len(requested) > 128 or len(set(requested)) != len(requested) or not set(requested) <= owned.keys():
                return [self.reply("SC_OUTSIDE_ATTRIB_QUERY", result=self.code("ENM_TEXT_PARAM_NOT_VALID"))]
            characters = []
            for instance in requested:
                attributes = self.initial_character.attributes(*owned[instance])
                if attributes is None:
                    return [self.reply("SC_OUTSIDE_ATTRIB_QUERY", result=self.code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER"))]
                characters.append({"inst_id": instance, "attrib_data": attributes})
            return [self.reply("SC_OUTSIDE_ATTRIB_QUERY", result=0, data=characters)]
        if name == "CS_CHARACTER_TEAMS":
            data, _ = self.team()
            return [self.reply("SC_CHARACTER_TEAMS", result=0, teams=[data], cur_team=self.current_team())]
        if name == "CS_CHARACTER_UPDATE_TEAM":
            try:
                self.validate_team(request.team_data)
            except FrameError:
                return [self.reply("SC_CHARACTER_UPDATE_TEAM", result=self.code("ENM_TEXT_PARAM_NOT_VALID"))]
            slot = request.team_data.member_data[0].member_slot_id
            with self.db:
                self.db.execute("UPDATE qy_team SET data=?,active_slot=? WHERE role=?", (request.team_data.SerializeToString(), slot, self.role_id))
            return [self.reply("SC_CHARACTER_UPDATE_TEAM", result=0, team_data=request.team_data, using_member_slot=slot),
                    self.reply("SC_CHARACTER_TEAMS", result=0, teams=[request.team_data], cur_team=self.current_team())]
        if name == "CS_PAK_KEY_QUERY":
            return [self.reply("SC_PAK_KEY_NTF", result=0, is_finished=True)]
        if name == "CS_IDLE_STATE_REPORT_REQ":
            return [self.reply("SC_IDLE_STATE_REPORT_RSP", result=0, is_idle=request.is_idle)]
        startup = self.startup.handle(name, request)
        if startup is not None:
            return startup
        if name in self.EMPTY_READS:
            response = self.EMPTY_READS[name]
            return [self.reply(response, result=0)]
        response = name.replace("CS_", "SC_", 1)
        if name.startswith("CS_") and response in self.catalog.ids:
            command = self.catalog.ids[response]
            message_type = self.catalog.commands[command]["message_type"]
            if message_type and "result" in self.catalog.message(message_type).DESCRIPTOR.fields_by_name:
                return [self.reply(response, result=self.code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER"))]
        return None
