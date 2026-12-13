"""Local feature dispatcher shared by chat, inventory and quest handlers."""
from functools import lru_cache

from offline_content import ContentCatalog
from offline_quests import OfflineQuests
from offline_social import OfflineSocial
from offline_state import OfflineState
from offline_teams import OfflineTeams
from offline_world import OfflineWorld
from offline_battle_data import OfflineBattleData
from silvernet_frames import FrameError
from silvernet_proto import Envelope
from offline_messages import encode_message


@lru_cache(maxsize=1)
def content_catalog():
    return ContentCatalog()


class OfflineGameplay:
    def __init__(self,catalog,store):
        self.state=OfflineState(store,content_catalog())
        self.quests=OfflineQuests(catalog,self.state)
        self.social=OfflineSocial(catalog,self.state,self.quests)
        self.teams=OfflineTeams(catalog)
        self.world=OfflineWorld(catalog,self.state)
        self.battle_data=OfflineBattleData(catalog)

    def observe(self,envelope):
        self.quests.observe(envelope)
        self.social.observe(envelope)
        self.teams.observe(envelope)
        self.world.observe(envelope)
        self.battle_data.observe(envelope)

    def handle(self,envelope):
        battle_responses=self.battle_data.handle(envelope)
        if battle_responses is not None:return battle_responses
        world_responses=self.world.handle(envelope)
        if world_responses is not None:return world_responses
        team_responses=self.teams.handle(envelope)
        if team_responses is not None:return team_responses
        responses=self.social.handle(envelope)
        return self.quests.handle(envelope) if responses is None else responses

    def normalize_world_reply(self,envelope):
        if not self.social.role:return envelope
        raw=self.state.store.setting("quest_initial_map_"+str(self.social.role))
        catalog=self.social.catalog
        command=envelope.header_fields.get(2)
        names={catalog.ids[name] for name in ("SC_ROLE_LOGIN","SC_MAP_READY_NTF","SC_ENTER_MAP","SC_FIN_ENTER_MAP")}
        if command not in names:return envelope
        message=catalog.decode(command,envelope.body)
        if raw and (not raw.isdigit() or len(raw)>20):raise FrameError("invalid persisted quest map")
        target=int(raw) if raw else message.map_id
        if target not in {205001001001,520001001001,900001001001}:raise FrameError("quest map assets have not been verified")
        message.map_id=target
        if "world_map_id" in message.DESCRIPTOR.fields_by_name:message.world_map_id=target
        for field in ("current_savepoint","savepoint_id"):
            if field in message.DESCRIPTOR.fields_by_name:setattr(message,field,0)
        if "born_pos_type" in message.DESCRIPTOR.fields_by_name:
            enum=message.DESCRIPTOR.fields_by_name["born_pos_type"].enum_type
            message.born_pos_type=enum.values_by_name["ENM_BORN_DEFAULT_POS"].number
            position=self.world.position(target)
            if position is not None:
                message.born_pos_type=enum.values_by_name["ENM_BORN_POSITION"].number
                message.last_logout_location.x,message.last_logout_location.y,message.last_logout_location.z=position["position"]
                if "rotation" in message.DESCRIPTOR.fields_by_name and "rotation" in position:
                    message.rotation.x,message.rotation.y,message.rotation.z=(round(v) for v in position["rotation"])
        if "task_data" in message.DESCRIPTOR.fields_by_name:
            message.task_data.Clear()
            for kind,task in self.state.db.execute("SELECT type,task FROM offline_quest WHERE role=? ORDER BY type,task",(self.social.role,)):
                data,finished=self.quests.data(self.social.role,kind,task)
                rows=message.task_data.finished_tasks if finished else message.task_data.processing_tasks
                rows.add(**data)
        return Envelope(envelope.header_fields,encode_message(message))
