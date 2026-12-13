"""Build-bound feature state for the independent QyokalaPs-silver application.

Command bindings and messages come from the installed ProtoMsgId.luac and native
descriptors. Empty inventories describe this local profile's initial ownership.
Mutating commands outside this module's explicit handlers remain unimplemented.
"""
from __future__ import annotations

from silvernet_frames import FrameError
from silvernet_proto import Envelope, write_varint

PAIRS = {
    "CS_SET_LANGUAGE_REQ": "SC_SET_LANGUAGE_RSP",
    "CS_CHARACTER_GUIDE_BOOK_REQ": "SC_CHARACTER_GUIDE_BOOK_RSP",
    "CS_CHARACTER_OVERRIDE_LIST_REQ": "SC_CHARACTER_OVERRIDE_LIST_RSP",
    "CS_VEHICLE_DATA_REQ": "SC_VEHICLE_DATA_RSP",
    "CS_VEHICLE_HORSE_PARAM_REQ": "SC_VEHICLE_HORSE_PARAM_RSP",
    "CS_WORLD_SKILL_TREE_DATA_REQ": "SC_WORLD_SKILL_TREE_DATA_RSP",
    "CS_NPC_INTERACT_RECORD_GET_DATA": "SC_NPC_INTERACT_RECORD_GET_DATA",
    "CS_TASK_TRACK_DATA_REQ": "SC_TASK_TRACK_DATA_RSP",
    "CS_CHARGE_DEBT_STATE_REQ": "SC_CHARGE_DEBT_STATE_RSP",
    "CS_BIG_MONTH_CARD_PERIOD_REQ": "SC_BIG_MONTH_CARD_PERIOD_RSP",
    "CS_MONTHLY_CARD_REWARD_STATUS_REQ": "SC_MONTHLY_CARD_REWARD_STATUS_RSP",
    "CS_PATROL_MONSTER_POS_REQ": "SC_PATROL_MONSTER_POS_RES",
    "CS_LOCK_PICKING_DATA_REQ": "SC_LOCK_PICKING_DATA_RSP",
    "CS_FURNITURE_GET_INVENTORY_REQ": "SC_FURNITURE_GET_INVENTORY_RSP",
    "CS_BLINDBOX_ACTIVITY_DATA_REQ": "SC_BLINDBOX_ACTIVITY_DATA_RSP",
    "CS_DISABLE_FUNCTION_LIST": "SC_DISABLE_FUNCTION_LIST",
    "CS_PROFILE_FULL_DATA_REQ": "SC_PROFILE_FULL_DATA_RSP",
    "CS_CHAT_GET_CONV_LIST": "SC_CHAT_GET_CONV_LIST",
    "CS_NEWSPAPER_ALL_REQ": "SC_NEWSPAPER_ALL_RSP",
    "CS_MOTIVE_QUERY": "SC_MOTIVE_QUERY",
    "CS_COLLECTION_GET_LIST": "SC_COLLECTION_GET_LIST",
    "CS_MONTH_CARD_QUERY": "SC_MONTH_CARD_QUERY",
    "CS_ACHIEVEMENT_QUERY": "SC_ACHIEVEMENT_QUERY",
    "CS_SIGN_GIFT_LIST_REQ": "SC_SIGN_GIFT_LIST_RSP",
    "CS_EXPOSE_GET_LINE_DATA": "SC_EXPOSE_GET_LINE_DATA",
    "CS_EXPOSE_GET_REGION_COUNT": "SC_EXPOSE_GET_REGION_COUNT",
    "CS_SHOP_GOODS": "SC_SHOP_GOODS",
    "CS_WANTED_GEM_CHAIN_REQ": "SC_WANTED_GEM_CHAIN_RSP",
    "CS_CHARGE_GOODS_LIST": "SC_CHARGE_GOODS_LIST",
    "CS_NPC_POS_REQ": "SC_NPC_POS_RES",
    "CS_TEXT_MASK_QUERY_REQ": "SC_TEXT_MASK_QUERY_RSP",
    "CS_FRIEND_SETTING_LIST_REQ": "SC_FRIEND_SETTING_LIST_RSP",
    "CS_FRIEND_UPDATE_SETTING_REQ": "SC_FRIEND_UPDATE_SETTING_RSP",
    "CS_FOLLOW_REWARD_REQ": "SC_FOLLOW_REWARD_RSP",
}

# Defaults and value domains: recovered comm_macro.proto EnmFriendSettingType.
FRIEND_SETTING_DEFAULTS = {1: 1, 2: 0, 3: 0, 4: 1, 5: 1, 6: 0, 7: 1, 8: 0}


class NewBuildFeatures:
    def __init__(self, catalog, store):
        self.catalog, self.store = catalog, store
        self.requests = {catalog.ids[request]: response for request, response in PAIRS.items()}
        self.role_id = None
        self.profile = {}
        self.characters = {}
        for response in PAIRS.values():
            entry = catalog.commands[catalog.ids[response]]
            if entry["message_type"] is None:
                raise FrameError("new-build response schema is unavailable")

    def observe(self, envelope: Envelope) -> None:
        command = envelope.header_fields.get(2)
        if command == self.catalog.ids["SC_ACCOUNT_LOGIN"]:
            message = self.catalog.decode(command, envelope.body)
            self.role_id = message.brief_role.role_id if message.result == 0 else None
        elif command == self.catalog.ids["SC_FIN_ENTER_MAP"]:
            message = self.catalog.decode(command, envelope.body)
            base = message.role_info.base_info
            self.profile = {"uid": base.role_id, "name": base.role_name, "name_code": base.name_code,
                            "level": base.level_data.team_level, "world_level": base.level_data.world_level_max,
                            "gender": base.gender}
        elif command == self.catalog.ids["SC_RES_CHARACTER_LIST"]:
            message = self.catalog.decode(command, envelope.body)
            self.characters = {row.inst_id: row.character_id for row in message.list}

    def normalize_world_reply(self, envelope: Envelope) -> Envelope:
        if envelope.header_fields.get(2) == self.catalog.ids["SC_DUNGEONS_FULL_DATA"]:
            message = self.catalog.decode(envelope.header_fields[2], envelope.body)
            # Required by this client build. The current Lua handler indexes
            # select_reward_data.list without a nil check (s_CSM_RDS_Common.lua).
            if message.result == 0:
                message.data.select_reward_data.SetInParent()
                return Envelope(envelope.header_fields, message.SerializeToString())
        return envelope

    def handle(self, envelope: Envelope) -> Envelope | None:
        command = envelope.header_fields.get(2)
        response_name = self.requests.get(command)
        if response_name is None:
            return None
        if not self.role_id:
            raise FrameError("new-build feature request requires local account login")
        request = self.catalog.decode(command, envelope.body)
        fields = {}
        response_id = self.catalog.ids[response_name]
        response_type = self.catalog.commands[response_id]["message_type"]
        descriptor = self.catalog.pool.FindMessageTypeByName(response_type)
        if "result" in descriptor.fields_by_name:
            fields["result"] = 0
        if "ret" in descriptor.fields_by_name:
            fields["ret"] = 0
        if response_name == "SC_SET_LANGUAGE_RSP":
            self.store.set_setting("language", request.language)
            fields["language"] = self.store.setting("language")
        elif response_name == "SC_CHARACTER_GUIDE_BOOK_RSP":
            fields.update(character_id=next(iter(self.characters.values()), 0), material_switch_state=False)
        elif response_name == "SC_VEHICLE_DATA_RSP":
            fields.update(equipped={}, vehicle_data={})
        elif response_name == "SC_VEHICLE_HORSE_PARAM_RSP":
            fields["butler"] = {}
        elif response_name == "SC_BIG_MONTH_CARD_PERIOD_RSP":
            fields["period"] = {}
        elif response_name == "SC_LOCK_PICKING_DATA_RSP":
            fields["info"] = {}
        elif response_name == "SC_BLINDBOX_ACTIVITY_DATA_RSP":
            fields["info"] = {}
        elif response_name == "SC_PROFILE_FULL_DATA_RSP":
            fields["profile_data"] = {"uid": self.role_id, **self.profile,
                                       "character_unlock_count": len(self.characters), "platform_data": {}}
        elif response_name == "SC_MOTIVE_QUERY":
            fields.update(page_cur=max(1, request.page), page_max=max(1, request.page))
        elif response_name == "SC_ACHIEVEMENT_QUERY":
            fields["data"] = {}
        elif response_name == "SC_WANTED_GEM_CHAIN_RSP":
            fields["gem_chain"] = {}
        elif response_name == "SC_SHOP_GOODS":
            fields["shop_id"] = request.shop_id
        elif response_name == "SC_FRIEND_SETTING_LIST_RSP":
            fields["setting_list"] = [
                {"setting_type": kind, "value": self._friend_setting(kind)}
                for kind in FRIEND_SETTING_DEFAULTS]
        elif response_name == "SC_FRIEND_UPDATE_SETTING_RSP":
            kind = request.setting_type
            if kind not in FRIEND_SETTING_DEFAULTS:
                fields["result"] = self._text_code("ENM_TEXT_FRIEND_SETTING_TYPE_INVALID")
            else:
                allowed = (0, 1, 2) if kind == 6 else (0, 1)
                if request.value not in allowed:
                    fields["result"] = self._text_code("ENM_TEXT_PARAM_NOT_VALID")
                else:
                    self.store.set_setting("friend_setting_" + str(kind), bytes([request.value]))
                fields["setting_data"] = {"setting_type": kind, "value": self._friend_setting(kind)}
        message = self.catalog.message(response_type, **fields)
        body = message.SerializeToString()
        if fields.get("result") == 0:
            body += write_varint(descriptor.fields_by_name["result"].number << 3) + b"\x00"
        if fields.get("ret") == 0:
            body += write_varint(descriptor.fields_by_name["ret"].number << 3) + b"\x00"
        return Envelope({1: 1, 2: response_id}, body)

    def _text_code(self, name: str) -> int:
        return self.catalog.pool.FindEnumTypeByName("msg.EnmTextCode").values_by_name[name].number

    def _friend_setting(self, kind: int) -> int:
        value = self.store.setting("friend_setting_" + str(kind), bytes([FRIEND_SETTING_DEFAULTS[kind]]))
        if len(value) != 1 or value[0] not in ((0, 1, 2) if kind == 6 else (0, 1)):
            raise FrameError("persisted friend setting failed validation")
        return value[0]
