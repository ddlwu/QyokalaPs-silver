"""Initial state requested by the 1.0.1.1 client during module construction.

Bindings and nesting follow the recovered protocol and client handlers. Empty
lists mean this local profile owns no entries. They are not official save data.
Time is minutes since midnight; the initial environment comes from the verified
initial-character content. Intelligence capacity 0 retains the client table
fallback (s_CSM_IC_Stamina). No official capacity or weather table is invented.
"""
from __future__ import annotations

from offline_messages import Replies
from silvernet_frames import FrameError


READS = {
    "CS_BUFF_SYNC": ("SC_BUFF_SYNC", {"result": 0}),
    "CS_URBAN_MEMORY_GET_DATA": ("SC_URBAN_MEMORY_GET_DATA", {"result": 0}),
    "CS_URBAN_MEMORY_GET_TRACK_REQ": ("SC_URBAN_MEMORY_GET_TRACK_RSP", {"result": 0, "tracked_core_collection_id": 0}),
    "CS_COMPENDIUM_GET_DATA": ("SC_COMPENDIUM_GET_DATA", {"result": 0}),
    "CS_MAP_GET_ALL_TARGETS": ("SC_MAP_GET_ALL_TARGETS", {"result": 0}),
    "CS_HOUSE_INFO_REQ": ("SC_HOUSE_INFO_RSP", {"result": 0, "house_sys_info": {}}),
    "CS_DUNGEONS_FULL_DATA": ("SC_DUNGEONS_FULL_DATA", {"result": 0, "data": {
        "common_data": {}, "horde_data": {}, "wait_reward_data": {}, "group_state_data": {}, "select_reward_data": {}}}),
    "CS_BATTLE_PASS_DATA": ("SC_BATTLE_PASS_DATA", {"result": 0}),
    "CS_DAILY_MISSION_QUERY": ("SC_DAILY_MISSION_QUERY", {"result": 0, "data": {
        "mission_list_data": {}, "reward_data": {}}}),
    "CS_ACTIVITY_LIST_REQ": ("SC_ACTIVITY_LIST_RES", {"result": 0, "activity_list": {}}),
    "CS_COMPOSE_GET_RECIPES": ("SC_COMPOSE_GET_RECIPES", {"result": 0}),
    "CS_REQ_AFFINITY_INFO": ("SC_RES_AFFINITY_INFO", {"result": 0}),
    "CS_WANTED_TALENT_REQ": ("SC_WANTED_TALENT_RSP", {"result": 0}),
    "CS_BATTLE_VERIFY_SWITCH_QUERY_REQ": ("SC_BATTLE_VERIFY_SWITCH_QUERY_RSP", {"report_enabled": False}),
    "CS_TASK_ACCEPT_INFO_REQ": ("SC_TASK_ACCEPT_INFO_RSP", {"result": 0}),
    "CS_CASE_DATA": ("SC_CASE_DATA", {}),
    "CS_GAMETIME_ALIGN_REQ": ("SC_GAMETIME_ALIGN_RSP", {"cur_time": 0, "cur_weather": 0}),
    "CS_REQ_REGION_PROGRESS": ("SC_RES_REGION_PROGRESS", {"result": 0}),
    "CS_REQ_UNLOCKED_WIND_ROADS": ("SC_RES_UNLOCKED_WIND_ROADS", {"result": 0}),
    "CS_REQ_GUIDE_INFO": ("SC_RES_GUIDE_INFO", {"result": 0}),
    "CS_PATROL_MONSTER_REQ": ("SC_PATROL_MONSTER_RES", {"result": 0}),
    "CS_REQ_HORSE_TRACK_INFO": ("SC_RES_HORSE_TRACK_INFO", {"result": 0}),
    "CS_ROOKIE_GUIDE_INFOS_REQ": ("SC_ROOKIE_GUIDE_INFOS_RES", {"result": 0}),
    "CS_INTERACTSTATE_ALL_DATA_REQ": ("SC_INTERACTSTATE_ALL_DATA_RSP", {}),
    "CS_LETTER_ALL_REQ": ("SC_LETTER_ALL_RSP", {"result": 0, "has_opened_page": False}),
    "CS_HUNT_BOOK_QUERY_REQ": ("SC_HUNT_BOOK_QUERY_RSP", {"result": 0, "book": {}}),
    "CS_INTEL_RISK_VALUE_REQ": ("SC_INTEL_RISK_VALUE_RSP", {
        "result": 0, "risk_value": 0, "full_recover_time": 0, "risk_capacity": 0}),
    "CS_FAVORITE_GAMEPLAY_FULL_REQ": ("SC_FAVORITE_GAMEPLAY_FULL_RSP", {"result": 0}),
    "CS_INTEL_CENTER_INFO_REQ": ("SC_INTEL_CENTER_INFO_RSP", {
        "result": 0, "intel_level": 0, "pending_income": 0, "total_intel_coin_earned": 0}),
}


class StartupState(Replies):
    # These are storage limits chosen by our server, not recovered game limits.
    MAX_MODULES = 32
    MAX_ENTRIES = 256
    MAX_VALUE_BYTES = 4096
    MAX_TOTAL_BYTES = 1024 * 1024

    def __init__(self, catalog, db, role, *, world_time):
        super().__init__(catalog)
        self.db, self.role = db, role
        self.world_time = dict(world_time)
        with db:
            db.execute("CREATE TABLE IF NOT EXISTS qy_setting_version (role INTEGER PRIMARY KEY REFERENCES qy_player(id), version INTEGER NOT NULL)")
            db.execute("CREATE TABLE IF NOT EXISTS qy_setting_module (role INTEGER NOT NULL REFERENCES qy_player(id), module INTEGER NOT NULL, version INTEGER NOT NULL, PRIMARY KEY(role,module))")
            db.execute("CREATE TABLE IF NOT EXISTS qy_setting_entry (role INTEGER NOT NULL, module INTEGER NOT NULL, key INTEGER NOT NULL, value BLOB NOT NULL, PRIMARY KEY(role,module,key), FOREIGN KEY(role,module) REFERENCES qy_setting_module(role,module))")
            db.execute("CREATE TABLE IF NOT EXISTS qy_custom_setting (role INTEGER NOT NULL REFERENCES qy_player(id), key INTEGER NOT NULL, value BLOB NOT NULL, version INTEGER NOT NULL, PRIMARY KEY(role,key))")

    def settings(self):
        row = self.db.execute("SELECT version FROM qy_setting_version WHERE role=?", (self.role,)).fetchone()
        modules = []
        for module, version in self.db.execute("SELECT module,version FROM qy_setting_module WHERE role=? ORDER BY module", (self.role,)):
            entries = [{"key": key, "value": value} for key, value in self.db.execute(
                "SELECT key,value FROM qy_setting_entry WHERE role=? AND module=? ORDER BY key", (self.role, module))]
            modules.append({"module_type": module, "sub_version": version, "settings": entries})
        custom = [{"key": key, "value": value, "version": version} for key, value, version in self.db.execute(
            "SELECT key,value,version FROM qy_custom_setting WHERE role=? ORDER BY key", (self.role,))]
        return {"version": row[0] if row else 0, "modules": modules, "custom_settings": custom}

    def validate_settings(self, fields):
        modules, customs = fields["modules"], fields["custom_settings"]
        if len(modules) > self.MAX_MODULES or len(customs) > self.MAX_ENTRIES:
            raise FrameError("settings exceed local storage limits")
        if len({m["module_type"] for m in modules}) != len(modules) or len({c["key"] for c in customs}) != len(customs):
            raise FrameError("duplicate setting keys or modules")
        total = 0
        for module in modules:
            entries = module["settings"]
            if len(entries) > self.MAX_ENTRIES or len({e["key"] for e in entries}) != len(entries):
                raise FrameError("module settings exceed local storage limits")
            for entry in entries:
                if len(entry["value"]) > self.MAX_VALUE_BYTES:
                    raise FrameError("setting value exceeds local storage limit")
                total += len(entry["value"])
        for entry in customs:
            if len(entry["value"]) > self.MAX_VALUE_BYTES:
                raise FrameError("custom setting exceeds local storage limit")
            total += len(entry["value"])
        if total > self.MAX_TOTAL_BYTES:
            raise FrameError("settings exceed local storage size")

    def save_settings(self, request):
        changes = {"version": request.version, "modules": [], "custom_settings": []}
        for module in request.changes:
            changes["modules"].append({"module_type": module.module_type, "sub_version": module.sub_version,
                "settings": [{"key": e.key, "value": e.value} for e in module.settings]})
        changes["custom_settings"] = [{"key": e.key, "value": e.value, "version": e.version} for e in request.custom_settings]
        self.validate_settings(changes)
        with self.db:
            self.db.execute("INSERT INTO qy_setting_version VALUES(?,?) ON CONFLICT(role) DO UPDATE SET version=excluded.version", (self.role, request.version))
            for module in changes["modules"]:
                kind = module["module_type"]
                self.db.execute("INSERT INTO qy_setting_module VALUES(?,?,?) ON CONFLICT(role,module) DO UPDATE SET version=excluded.version", (self.role, kind, module["sub_version"]))
                for entry in module["settings"]:
                    self.db.execute("INSERT INTO qy_setting_entry VALUES(?,?,?,?) ON CONFLICT(role,module,key) DO UPDATE SET value=excluded.value", (self.role, kind, entry["key"], entry["value"]))
            for entry in changes["custom_settings"]:
                self.db.execute("INSERT INTO qy_custom_setting VALUES(?,?,?,?) ON CONFLICT(role,key) DO UPDATE SET value=excluded.value,version=excluded.version", (self.role, entry["key"], entry["value"], entry["version"]))
            # Validate the merged database before committing, so many small
            # requests cannot bypass the aggregate storage bound.
            self.validate_settings(self.settings())

    def handle(self, name, request):
        if name in READS:
            response, fields = READS[name]
            if name == "CS_GAMETIME_ALIGN_REQ":
                fields = self.world_time
            return [self.reply(response, **fields)]
        if name == "CS_MAIL_GET_LIST":
            return [self.reply("SC_MAIL_GET_LIST", from_mail_id=request.from_mail_id, count=0)]
        if name == "CS_REQ_SETTING":
            fields = self.settings()
            self.validate_settings(fields)
            return [self.reply("SC_RES_SETTING", result=0, **fields)]
        if name == "CS_REQ_SET_SETTING":
            try:
                self.save_settings(request)
            except FrameError:
                return [self.reply("SC_RES_SET_SETTING", result=self.code("ENM_TEXT_PARAM_NOT_VALID"))]
            return [self.reply("SC_RES_SET_SETTING", result=0)]
        return None
