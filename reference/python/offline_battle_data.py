"""Explicit unsupported-data replies; never fabricate encrypted battle rows."""
from offline_messages import Replies
from silvernet_frames import FrameError


class OfflineBattleData(Replies):
    def __init__(self, catalog):
        super().__init__(catalog)
        self.role = None
        self.commands = {catalog.ids[name]: name for name in (
            "CS_GET_BATTLE_DATA_REQ", "CS_CLEAR_BATTLE_DATA_REQ", "CS_ALL_BATTLE_DATA_REQ")}

    def observe(self, envelope):
        if envelope.header_fields.get(2) == self.catalog.ids["SC_ACCOUNT_LOGIN"]:
            message = self.catalog.decode(envelope.header_fields[2], envelope.body)
            self.role = message.brief_role.role_id if message.result == 0 else None

    def handle(self, envelope):
        name = self.commands.get(envelope.header_fields.get(2))
        if name is None:
            return None
        if not self.role:
            raise FrameError("battle data request requires account login")
        message = self.catalog.decode(envelope.header_fields[2], envelope.body)
        invalid = self.code("ENM_TEXT_PARAM_NOT_VALID")
        if name == "CS_GET_BATTLE_DATA_REQ":
            valid = (message.battle_key > 0 and message.HasField("play_data")
                     and 0 < len(message.play_data.attr_ids) <= 20
                     and len(message.play_data.monsters) <= 1024)
            return [self.reply("SC_GET_BATTLE_DATA_RSP", battle_key=message.battle_key,
                               result=self.code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER") if valid else invalid,
                               play_data={"type": message.play_data.type, "id": message.play_data.id})]
        if name == "CS_CLEAR_BATTLE_DATA_REQ":
            valid = len(message.battle_keys) <= 128 and all(key > 0 for key in message.battle_keys)
            return [self.reply("SC_CLEAR_BATTLE_DATA_RSP", result=0 if valid else invalid, remaining_count=0)]
        return [self.reply("SC_ALL_BATTLE_DATA_RSP", result=0)]
