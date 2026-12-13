"""Product-owned display names; upstream dependency provenance stays separate."""
SERVER_NAME = "Qyokala"
PLAYER_NAME = b"Qyokala"
PLAYER_SECOND_NAME = b"Offline"
TEAM_NAME = b"Qyokala"
BOT_NAME = b"Qyokala Bot"


def apply_display_names(catalog,envelope):
    from silvernet_proto import Envelope
    command=envelope.header_fields.get(2)
    if command==catalog.ids["SC_FIN_ENTER_MAP"]:
        message=catalog.decode(command,envelope.body)
        message.role_info.base_info.role_name=PLAYER_NAME
        message.role_info.base_info.second_role_name=PLAYER_SECOND_NAME
    elif command==catalog.ids["SC_CHARACTER_TEAMS"]:
        message=catalog.decode(command,envelope.body)
        for team in message.teams:
            team.name=TEAM_NAME
    else:
        return envelope
    return Envelope(envelope.header_fields,message.SerializeToString())
