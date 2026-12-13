from __future__ import annotations

import tempfile
import unittest
from pathlib import Path

from offline_application import ProfileStore
from offline_gameplay import OfflineGameplay
from offline_messages import encode_message
from offline_state import BOT_ROLE_ID
from silvernet_frames import FrameError
from silvernet_proto import Envelope,read_fields
from silvernet_protocol import ProtocolCatalog


class GameplayTests(unittest.TestCase):
    def setUp(self):
        self.directory=tempfile.TemporaryDirectory(prefix="silverpalace-gameplay-")
        self.path=Path(self.directory.name)/"profile.sqlite3"
        self.store=ProfileStore(self.path)
        self.catalog=ProtocolCatalog()
        self.game=OfflineGameplay(self.catalog,self.store)
        self.login()

    def tearDown(self):
        self.store.close()
        self.directory.cleanup()

    def envelope(self,name,**fields):
        command=self.catalog.ids[name]
        return Envelope({1:1,2:command},self.catalog.message(self.catalog.commands[command]["message_type"],**fields).SerializeToString())

    def login(self):
        self.game.observe(self.envelope("SC_ACCOUNT_LOGIN",result=0,brief_role={"role_id":1337}))
        self.game.observe(self.envelope("SC_FIN_ENTER_MAP",role_info={"base_info":{"role_id":1337,"role_name":b"Offline","level_data":{"team_level":1,"world_level_max":1}}}))

    def request(self,name,**fields):
        replies=self.game.handle(self.envelope(name,**fields))
        return [(self.catalog.commands[e.header_fields[2]]["name"],self.catalog.decode(e.header_fields[2],e.body)) for e in replies]

    def chat(self,text,**fields):
        return self.request("CS_CHAT_SEND_MSG",peer_role_id=fields.get("peer_role_id",BOT_ROLE_ID),msg_type=1,content=text)

    def test_chat_dependencies_have_profiles_friend_and_bot_conversation(self):
        _,profile=self.request("CS_PROFILE_QUERY_REQ",uid_list=[1337,BOT_ROLE_ID])[0]
        self.assertEqual([r.profile_data.uid for r in profile.query_result_list],[1337,BOT_ROLE_ID])
        self.assertTrue(all(r.result==0 for r in profile.query_result_list))
        _,friends=self.request("CS_FRIEND_LIST_REQ")[0]
        self.assertEqual(friends.friend_list[0].profile_data.name,b"Qyokala Bot")
        _,convs=self.request("CS_CHAT_GET_CONV_LIST")[0]
        self.assertEqual(convs.convs[0].peer_role_id,BOT_ROLE_ID)

    def test_give_all_is_persistent_idempotent_and_within_every_real_hold_limit(self):
        responses=self.chat("/give all")
        self.assertEqual(responses[0][0],"SC_CHAT_SEND_MSG")
        self.assertEqual(responses[-1][0],"SC_CHAT_MSG_NTF")
        changes=[item for name,msg in responses if name=="SC_ITEM_BAG_CHANGE_NTF" for item in msg.items]
        self.assertEqual(len(changes),len(self.game.state.content.items))
        for item in changes:
            self.assertGreater(item.item_num,0)
            self.assertLessEqual(item.item_num,self.game.state.content.items[item.item_id]["HoldLimit"])
        self.assertFalse(any(name=="SC_ITEM_BAG_CHANGE_NTF" for name,_ in self.chat("/give all")))
        self.store.close()
        self.store=ProfileStore(self.path)
        self.game=OfflineGameplay(self.catalog,self.store)
        self.login()
        _,bag=self.request("CS_ITEM_BAG_GET_LIST")[0]
        self.assertEqual(len(bag.items),len(changes))

    def test_invalid_commands_and_other_peer_cannot_mutate_inventory(self):
        for text in ["/give 4294967295 10","/give 1 99999999999999999999","/give 1 -3"]:
            self.assertEqual(self.chat(text)[-1][0],"SC_CHAT_MSG_NTF")
        self.chat("/give all",peer_role_id=999)
        self.assertEqual(self.game.state.items(1337),[])

    def test_chat_pagination_read_cursor_and_delete_recreate(self):
        self.chat("/help")
        self.chat("/inventory")
        _,latest=self.request("CS_CHAT_GET_MSG_LIST",peer_role_id=BOT_ROLE_ID,count=2)[0]
        self.assertTrue(latest.has_more)
        self.assertEqual(len(latest.msgs),2)
        _,older=self.request("CS_CHAT_GET_MSG_LIST",peer_role_id=BOT_ROLE_ID,count=20,from_seq=latest.msgs[0].seq)[0]
        self.assertTrue(all(m.seq<latest.msgs[0].seq for m in older.msgs))
        _,read=self.request("CS_CHAT_CLEAR_UNREAD",peer_role_id=BOT_ROLE_ID)[0]
        self.assertGreaterEqual(read.last_read_seq,latest.msgs[-1].seq)
        self.request("CS_CHAT_DEL_CONV",peer_role_id=BOT_ROLE_ID)
        self.assertFalse(self.request("CS_CHAT_GET_CONV_LIST")[0][1].convs)
        self.request("CS_CHAT_CREATE_CONV",peer_role_id=BOT_ROLE_ID)
        self.assertTrue(self.request("CS_CHAT_GET_CONV_LIST")[0][1].convs)

    def test_quest_start_and_explicit_next_follow_recovered_steps(self):
        definition=next(r for (kind,_),r in self.game.state.content.tasks.items() if kind==1 and len(r.get("steps",[]))>1 and all((kind,s) in self.game.state.content.steps for s in r["steps"][:2]))
        task=definition["ID"]
        responses=self.chat(f"/quest start {task}")
        self.assertTrue(any(name=="SC_NTF_TASK_PROGRESS_UPDATE" for name,_ in responses))
        _,tasks=self.request("CS_REQ_TASK_LIST")[0]
        self.assertEqual(tasks.task_data.processing_tasks[0].current_step.step_id,definition["steps"][0])
        self.chat(f"/quest next {task}")
        _,tasks=self.request("CS_REQ_TASK_LIST")[0]
        self.assertEqual(tasks.task_data.processing_tasks[0].current_step.step_id,definition["steps"][1])
        self.assertFalse(self.request("CS_TASK_GET_REQ",task=[{"task_id":0,"task_type":1}])[0][1].tasks[0].result==0)

    def test_login_required_and_result_zero_is_encoded_at_nested_levels(self):
        game=OfflineGameplay(self.catalog,self.store)
        with self.assertRaises(FrameError):
            game.handle(self.envelope("CS_CHAT_GET_CONV_LIST"))
        message=self.catalog.message("msg.SC_Profile_Query_Rsp",result=0,query_result_list=[{"result":0,"profile_data":{"uid":1337}}])
        fields=read_fields(encode_message(message))
        self.assertTrue(any(f.number==1 and f.value==0 for f in fields))
        child=next(f.value for f in fields if f.number==2)
        self.assertTrue(any(f.number==1 and f.value==0 for f in read_fields(child)))

    def test_qyokala_names_and_real_quest_initial_map(self):
        from qyokala_brand import apply_display_names
        e=apply_display_names(self.catalog,self.envelope("SC_FIN_ENTER_MAP",role_info={"base_info":{"role_name":b"legacy","second_role_name":b"legacy"}}))
        msg=self.catalog.decode(e.header_fields[2],e.body)
        self.assertEqual(msg.role_info.base_info.role_name,b"Qyokala")
        self.chat("/quest start 10001")
        reply=self.game.normalize_world_reply(self.envelope("SC_ROLE_LOGIN",map_id=520001001001,current_savepoint=1101))
        msg=self.catalog.decode(reply.header_fields[2],reply.body)
        self.assertEqual((msg.map_id,msg.current_savepoint),(205001001001,0))
        self.game.observe(self.envelope("SC_FIN_ENTER_MAP",map_id=205001001001))
        data,_=self.game.quests.data(1337,1,10001)
        steps=self.game.state.content.tasks[(1,10001)]["steps"]
        self.assertEqual(data["current_step"]["step_id"],steps[1])

    def set_quest_step(self, task, step):
        self.game.quests.begin(1337,1,task)
        with self.store.connection:
            self.store.connection.execute("UPDATE offline_quest SET step=? WHERE role=1337 AND type=1 AND task=?",(step,task))

    def test_intro_map_notification_and_cutscene_settlement_are_ordered_and_idempotent(self):
        self.game.quests.begin(1337,1,10001)
        self.game.observe(self.envelope("SC_FIN_ENTER_MAP",map_id=205001001001))
        pending=self.game.quests.drain_notifications()
        self.assertEqual(len(pending),1)
        self.assertEqual(self.catalog.decode(pending[0].header_fields[2],pending[0].body).updated_data.current_step.step_id,1000110)
        self.assertEqual(self.game.quests.drain_notifications(),[])
        # The second action cannot be used to skip the scene-list completion.
        self.assertNotEqual(self.request("CS_TASK_ACTION_UPDATE",action_id=100011300,task_type=1,progress=1)[0][1].result,0)
        responses=self.request("CS_TASK_ACTION_UPDATE",action_id=100011000,task_type=1,progress=1)
        self.assertEqual(responses[0][1].result,0)
        self.assertEqual(self.game.quests.data(1337,1,10001)[0]["current_step"]["step_id"],1000113)
        repeated=self.request("CS_TASK_ACTION_UPDATE",action_id=100011000,task_type=1,progress=1)
        self.assertEqual(len(repeated),1)
        self.assertEqual(repeated[0][1].result,0)

    def test_optional_only_step_and_late_sibling_do_not_stall_or_advance_twice(self):
        self.set_quest_step(10001,1000116)
        self.request("CS_TASK_ACTION_UPDATE",action_id=100011600,task_type=1,progress=1)
        self.assertEqual(self.game.quests.data(1337,1,10001)[0]["current_step"]["step_id"],1000117)
        late=self.request("CS_TASK_ACTION_UPDATE",action_id=100011601,task_type=1,progress=1)
        self.assertEqual(late[0][1].result,0)
        self.assertEqual(len(late),1)
        self.assertEqual(self.game.quests.data(1337,1,10001)[0]["current_step"]["step_id"],1000117)

    def test_unresolved_server_travel_objective_is_not_completed_by_client_claim(self):
        self.set_quest_step(10001,1000195)
        response=self.request("CS_TASK_ACTION_UPDATE",action_id=100019504,task_type=1,progress=1)
        self.assertNotEqual(response[0][1].result,0)
        self.assertFalse(self.game.quests.data(1337,1,10001)[1])

    def test_quest_chain_uses_configured_successors_once(self):
        self.set_quest_step(10001,1000195)
        _,notifications=self.game.quests.advance(1337,1,10001)
        self.assertEqual(len(notifications),2)
        self.assertEqual(self.game.quests.data(1337,1,11001)[0]["current_step"]["step_id"],1100140)
        with self.assertRaises(ValueError):self.game.quests.advance(1337,1,10001)

    def test_local_variables_distinguish_session_values_persistence_and_real_definition(self):
        self.game.quests.begin(1337,1,11002)
        self.assertEqual(self.game.quests.variables(1337,1,11002),[{"var_id":10010,"value":10086}])
        args={"task_type":1,"task_id":11002,"var_id":10010}
        self.request("CS_TASK_LOCAL_VAR_UPDATE_REQ",**args,value=-42,persist=True)
        self.request("CS_TASK_LOCAL_VAR_UPDATE_REQ",**args,value=73,persist=False)
        self.assertEqual(self.game.quests.variables(1337,1,11002)[0]["value"],73)
        self.assertNotEqual(self.request("CS_TASK_LOCAL_VAR_UPDATE_REQ",task_type=1,task_id=11002,var_id=999,value=1,persist=True)[0][1].result,0)
        self.game=OfflineGameplay(self.catalog,self.store)
        self.login()
        self.assertEqual(self.game.quests.variables(1337,1,11002)[0]["value"],-42)

    def test_quest_tracking_persists_and_reset_respects_the_recovered_flag(self):
        self.game.quests.begin(1337,1,10001)
        args={"task":{"task_type":1,"task_id":10001},"world_map_id":205}
        self.assertEqual(self.request("CS_TASK_TRACK_REQ",**args)[0][1].result,0)
        self.assertEqual(len(self.request("CS_TASK_TRACK_DATA_REQ")[0][1].tracked),1)
        result=self.request("CS_TASK_RESET_REQ",tasks=[args["task"]])[0][1]
        self.assertNotEqual(result.results[0].result,0)
        self.game=OfflineGameplay(self.catalog,self.store)
        self.login()
        self.assertEqual(len(self.request("CS_TASK_TRACK_DATA_REQ")[0][1].tracked),1)
        self.request("CS_TASK_CANCEL_TRACK_REQ",**args)
        self.assertEqual(len(self.request("CS_TASK_TRACK_DATA_REQ")[0][1].tracked),0)

    def test_tracking_uses_parent_world_ids_and_rejects_subregion_map_ids(self):
        self.game.quests.begin(1337,1,10001)
        task={"task_type":1,"task_id":10001}
        self.assertEqual(self.request("CS_TASK_TRACK_REQ",world_map_id=205,task=task)[0][1].result,0)
        tracked=self.request("CS_TASK_TRACK_DATA_REQ")[0][1].tracked
        self.assertEqual(tracked[0].world_map_id,205)
        self.assertNotEqual(self.request("CS_TASK_TRACK_REQ",world_map_id=205001001001,task=task)[0][1].result,0)
        self.assertNotEqual(self.request("CS_TASK_TRACK_REQ",world_map_id=999999,task=task)[0][1].result,0)

    def test_all_four_task_types_follow_build_table_routing(self):
        for kind in (1,2,3,4):
            definition=next(row for (task_type,_),row in self.game.state.content.tasks.items() if task_type==kind)
            data=self.game.quests.begin(1337,kind,definition["ID"])
            self.assertEqual(data["current_step"]["step_id"],definition["steps"][0])
        with self.assertRaises(ValueError):self.game.quests.begin(1337,0,10001001)

    def test_unsupported_temporary_team_returns_error_without_faking_completion(self):
        self.set_quest_step(10001,1000139)
        responses=self.request("CS_SET_TMP_TEAM_REQ",team_type=6,team_src={"src":100010146,"src_ext":1})
        self.assertEqual(responses[0][0],"SC_SET_TMP_TEAM_RSP")
        self.assertEqual(responses[0][1].result,self.game.teams.code("ENM_TEXT_CHARACTER_TEAM_CANNOT_SWITCH_NOW"))
        self.assertFalse(responses[0][1].HasField("cur_team"))
        self.assertEqual(self.game.quests.data(1337,1,10001)[0]["current_step"]["step_id"],1000139)
        self.assertNotEqual(self.request("CS_CHARACTER_TMP_TEAM_QUERY",team_type=6,team_src=[{"src":100010146,"src_ext":1}])[0][1].result,0)

    def test_normal_team_query_uses_the_actual_backend_snapshot(self):
        self.assertNotEqual(self.request("CS_CHARACTER_CUR_TEAM_REQ")[0][1].result,0)
        self.game.observe(self.envelope("SC_CHARACTER_TEAMS",result=0,cur_team={"team_type":0,"using_member_slot":1,
            "team_data":{"team_id":1,"name":b"Qyokala","member_data":[{"member_slot_id":1,"inst_id":21,"character_id":1001}]},
            "attrib_data":[{"inst_id":21,"attrib_data":[{"attrib_type":1,"total_base":100}]}]}))
        _,response=self.request("CS_CHARACTER_CUR_TEAM_REQ")[0]
        self.assertEqual(response.result,0)
        self.assertEqual(response.cur_team.team_data.member_data[0].inst_id,21)
        self.assertEqual(response.cur_team.attrib_data[0].attrib_data[0].total_base,100)
        self.assertEqual(self.request("CS_SET_TMP_TEAM_REQ",team_type=0,team_src={})[0][1].result,0)


if __name__=="__main__":
    unittest.main()
