using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed partial class GameApplication
{
    private List<Envelope> Logout(Message request)
    {
        if (request.I("role_id") != Role || phase is not ("role" or "map_ready" or "entered"))
            return [R("SC_ROLE_LOGOUT", ("result", Invalid), ("role_id", request.I("role_id")))];
        battles.Clear(); issuedBattleData.Clear(); temporaryCharacters.Clear(); activeTemporaryTeam = null; normalTeam = null;
        completedEntryMap = null; departedMap = null; entryTeleport = 0; entrySavepoint = 0;
        Position.CurrentMap = null; Quests.CurrentMap = null; phase = "account";
        Diagnose("ROLE_LOGOUT_ACCEPTED", Message.Of(("role_id", Role), ("position_and_quest_preserved", true)));
        return [R("SC_ROLE_LOGOUT", ("result", 0), ("role_id", Role))];
    }
}
