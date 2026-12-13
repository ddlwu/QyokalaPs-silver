"""Reply to team transitions without inventing temporary-character training data.

The current build waits for SC_SET_TMP_TEAM_RSP to release PddTempTeam's input
pipeline. Missing temporary-team support must return a real protocol error,
not leave the client waiting or report a successful team that was never built.
"""
from __future__ import annotations

from offline_messages import Replies, encode_message
from silvernet_frames import FrameError
from silvernet_proto import Envelope


class OfflineTeams(Replies):
    def __init__(self, catalog):
        super().__init__(catalog)
        self.role = None
        self.normal_team = None
        self.requests = {catalog.ids[name]: name for name in (
            "CS_SET_TMP_TEAM_REQ", "CS_CHARACTER_CUR_TEAM_REQ", "CS_CHARACTER_TMP_TEAM_QUERY")}

    def observe(self, envelope):
        command = envelope.header_fields.get(2)
        if command == self.catalog.ids["SC_ACCOUNT_LOGIN"]:
            message = self.catalog.decode(command, envelope.body)
            self.role = message.brief_role.role_id if message.result == 0 else None
            self.normal_team = None
        elif command == self.catalog.ids["SC_CHARACTER_TEAMS"]:
            message = self.catalog.decode(command, envelope.body)
            none = self.catalog.pool.FindEnumTypeByName("msg.EnmTmpTeamType").values_by_name["ENM_TMP_TEAM_TYPE_NONE"].number
            if message.result == 0 and message.HasField("cur_team") and message.cur_team.team_type == none:
                team = message.cur_team
                members = list(team.team_data.member_data)
                if (not 1 <= len(members) <= 4 or not all(m.inst_id and m.character_id for m in members)
                        or team.using_member_slot not in {m.member_slot_id for m in members}):
                    raise FrameError("normal team received from backend is invalid")
                self.normal_team = type(team)()
                self.normal_team.CopyFrom(team)

    def handle(self, envelope):
        name = self.requests.get(envelope.header_fields.get(2))
        if name is None:
            return None
        if not self.role:
            raise FrameError("team request requires account login")
        request = self.catalog.decode(envelope.header_fields[2], envelope.body)
        # EnmTextCode: the requested team cannot be switched in this state.
        error = self.code("ENM_TEXT_CHARACTER_TEAM_CANNOT_SWITCH_NOW")
        if name == "CS_CHARACTER_TMP_TEAM_QUERY":
            return [self.reply("SC_CHARACTER_TMP_TEAM_QUERY", result=error, team_type=request.team_type)]
        response = "SC_CHARACTER_CUR_TEAM_RSP" if name == "CS_CHARACTER_CUR_TEAM_REQ" else "SC_SET_TMP_TEAM_RSP"
        none = self.catalog.pool.FindEnumTypeByName("msg.EnmTmpTeamType").values_by_name["ENM_TMP_TEAM_TYPE_NONE"].number
        if name == "CS_SET_TMP_TEAM_REQ" and (request.team_type != none or request.team_src.src or request.team_src.src_ext):
            return [self.reply(response, result=error, team_type=request.team_type,
                               team_src={"src": request.team_src.src, "src_ext": request.team_src.src_ext})]
        if self.normal_team is None:
            return [self.reply(response, result=error)]
        command = self.catalog.ids[response]
        message = self.catalog.message(self.catalog.commands[command]["message_type"], result=0)
        message.cur_team.CopyFrom(self.normal_team)
        if name == "CS_SET_TMP_TEAM_REQ":
            message.team_type = none
            message.team_src.SetInParent()
        return [Envelope({1: 1, 2: command}, encode_message(message))]
