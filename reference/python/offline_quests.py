"""Local quest state from recovered task/step/action IDs.

Cutscenes and local objectives run in the original client quest system. Server
objective types other than the observed intro map arrival remain gated.
"""
from __future__ import annotations

from offline_messages import Replies
from offline_quest_persistence import QuestPersistence
from silvernet_frames import FrameError

COMMANDS = {"CS_REQ_TASK_LIST", "CS_TASK_GET_REQ", "CS_TASK_ACCEPT_REQ", "CS_TASK_ACTIVATE_REQ", "CS_TASK_ACTION_UPDATE",
            "CS_TASK_LOCAL_VAR_UPDATE_REQ", "CS_TASK_RESET_REQ", "CS_TASK_TRACK_DATA_REQ", "CS_TASK_TRACK_REQ", "CS_TASK_CANCEL_TRACK_REQ"}


class OfflineQuests(QuestPersistence, Replies):
    def __init__(self,catalog,state):
        super().__init__(catalog)
        self.state,self.role = state,None
        self.commands = {catalog.ids[name]:name for name in COMMANDS}
        self.current_map=None
        self.pending_notifications=[]
        self.session_variables={}

    def observe(self,envelope):
        if envelope.header_fields.get(2)==self.catalog.ids["SC_ACCOUNT_LOGIN"]:
            msg=self.catalog.decode(envelope.header_fields[2],envelope.body)
            self.role=msg.brief_role.role_id if msg.result==0 else None
            self.session_variables.clear()
        elif envelope.header_fields.get(2)==self.catalog.ids["SC_FIN_ENTER_MAP"]:
            self.current_map=self.catalog.decode(envelope.header_fields[2],envelope.body).map_id
            self.settle_map_objectives()

    def settle_map_objectives(self):
        if not self.role or self.current_map is None:return
        for kind,task,step in self.state.db.execute("SELECT type,task,step FROM offline_quest WHERE role=? AND finished=0",(self.role,)).fetchall():
            definition=self.state.content.steps.get((kind,step),{})
            required=[self.state.content.actions.get((kind,action)) for action in definition.get("actions",[]) if self.state.content.actions.get((kind,action),{}).get("necessary")]
            matched=[a for a in required if a and a.get("server_target_type")==4 and a.get("server_param1")==str(self.current_map)]
            if matched:
                with self.state.db:
                    self.state.db.executemany("INSERT INTO offline_quest_action VALUES(?,?,?,?,1) ON CONFLICT(role,type,task,action) DO UPDATE SET progress=1",
                                              [(self.role,kind,task,a["ID"]) for a in matched])
                progress=dict(self.state.db.execute("SELECT action,progress FROM offline_quest_action WHERE role=? AND type=? AND task=?",(self.role,kind,task)))
                if all(a and progress.get(a["ID"],0)>=1 for a in required):
                    _,notifications=self.advance(self.role,kind,task)
                    self.pending_notifications.extend(notifications)

    def drain_notifications(self):
        notifications,self.pending_notifications=self.pending_notifications,[]
        return notifications

    def data(self,role,kind,task):
        row=self.state.db.execute("SELECT step,activated,finished FROM offline_quest WHERE role=? AND type=? AND task=?",(role,kind,task)).fetchone()
        if row is None:
            return None
        progress=dict(self.state.db.execute("SELECT action,progress FROM offline_quest_action WHERE role=? AND type=? AND task=?",(role,kind,task)))
        definition=self.state.content.steps.get((kind,row[0]),{})
        actions=[{"action_id":action,"progress":progress.get(action,0),"max_progress":1} for action in definition.get("actions",[])]
        return {"task_id":task,"task_type":kind,"is_activated":bool(row[1]),"current_step":{"step_id":row[0],"actions":actions},
                "local_variables":self.variables(role,kind,task)},bool(row[2])

    def begin(self,role,kind,task):
        definition=self.state.content.tasks.get((kind,task))
        if kind not in self.state.content.task_types or definition is None or not definition.get("steps"):
            raise ValueError("Quest was not found in this build's data.")
        first=definition["steps"][0]
        step=self.state.content.steps.get((kind,first))
        if step is None or step.get("origin_task_id")!=task:
            raise ValueError("The initial quest step definition is incomplete.")
        with self.state.db:
            self.state.db.execute("INSERT INTO offline_quest VALUES(?,?,?,?,?,0) ON CONFLICT(role,type,task) DO NOTHING",(role,kind,task,first,int(definition.get("ActiveState",0)==1)))
        return self.data(role,kind,task)[0]

    def notification(self,data,event):
        value=self.catalog.pool.FindEnumTypeByName("msg.EnmTaskActionUpdateType").values_by_name[event].number
        return self.reply("SC_NTF_TASK_PROGRESS_UPDATE",updated_data=data,updateType=value)

    def handle(self,envelope):
        name=self.commands.get(envelope.header_fields.get(2))
        if name is None:
            return None
        if not self.role:
            raise FrameError("quest request requires account login")
        request=self.catalog.decode(envelope.header_fields[2],envelope.body)
        invalid=self.code("ENM_TEXT_PARAM_NOT_VALID")
        extra=self.handle_persistence(name,request)
        if extra is not None:return extra
        if name=="CS_REQ_TASK_LIST":
            active,finished=[],[]
            for kind,task in self.state.db.execute("SELECT type,task FROM offline_quest WHERE role=? ORDER BY type,task",(self.role,)):
                data,done=self.data(self.role,kind,task)
                (finished if done else active).append(data)
            return [self.reply("SC_RES_TASK_LIST",result=0,task_data={"processing_tasks":active,"finished_tasks":finished})]
        if name=="CS_TASK_GET_REQ":
            if len(request.task)>128:
                return [self.reply("SC_TASK_GET_RSP",result=invalid)]
            rows=[]
            for task in request.task:
                state=self.data(self.role,task.task_type,task.task_id)
                rows.append({"result":0 if state else self.code("ENM_TEXT_TASK_ID_NOT_FOUND"),"task":state[0] if state else {"task_id":task.task_id,"task_type":task.task_type},"finished":state[1] if state else False})
            return [self.reply("SC_TASK_GET_RSP",result=0,tasks=rows)]
        if name in ("CS_TASK_ACCEPT_REQ","CS_TASK_ACTIVATE_REQ"):
            try:
                existing=self.data(self.role,request.task_type,request.task_id)
                if existing and existing[1] or name=="CS_TASK_ACTIVATE_REQ" and existing is None:
                    raise ValueError("The quest is not active or has already finished.")
                data=self.begin(self.role,request.task_type,request.task_id)
                with self.state.db:
                    self.state.db.execute("UPDATE offline_quest SET activated=1 WHERE role=? AND type=? AND task=?",(self.role,request.task_type,request.task_id))
                data["is_activated"]=True
                replies=[self.reply(name.replace("CS_","SC_",1).replace("_REQ","_RSP"),result=0,task_id=request.task_id,task_type=request.task_type)]
                if existing is None or name=="CS_TASK_ACTIVATE_REQ":
                    replies.append(self.notification(data,"ETASK_ACTION_UPDATE_TYPE_NEW" if existing is None else "ETASK_ACTION_UPDATE_TYPE_ACTIVATE"))
                return replies
            except ValueError:
                return [self.reply(name.replace("CS_","SC_",1).replace("_REQ","_RSP"),result=invalid,task_id=request.task_id,task_type=request.task_type)]
        action=self.state.content.actions.get((request.task_type,request.action_id))
        # Repeated client settlement may arrive after the server advanced. Acknowledge
        # its recorded progress without advancing a second time or replaying a scene.
        if action and not action.get("server_target_type",0) and request.progress in (0,1):
            old=self.state.db.execute("SELECT progress FROM offline_quest_action WHERE role=? AND type=? AND action=?",(self.role,request.task_type,request.action_id)).fetchone()
            if old and old[0]>=request.progress:
                return [self.reply("SC_TASK_ACTION_UPDATE",result=0,action_id=request.action_id,task_type=request.task_type,progress=old[0],max_progress=1)]
        found=None
        if action and request.progress in (0,1) and not action.get("server_target_type",0):
            for task,step in self.state.db.execute("SELECT task,step FROM offline_quest WHERE role=? AND type=? AND finished=0",(self.role,request.task_type)):
                definition=self.state.content.steps.get((request.task_type,step),{})
                if request.action_id in definition.get("actions",[]) and action.get("origin_step")==step:
                    found=(task,step,definition)
                    break
            if found is None:
                # Optional siblings can report settlement after a necessary action
                # already advanced this step. Record them without moving the quest.
                for task,step,finished in self.state.db.execute("SELECT task,step,finished FROM offline_quest WHERE role=? AND type=?",(self.role,request.task_type)):
                    steps=self.state.content.tasks[(request.task_type,task)]["steps"]
                    origin=action.get("origin_step")
                    if origin in steps and request.action_id in self.state.content.steps[(request.task_type,origin)].get("actions",[]) and (finished or steps.index(origin)<steps.index(step)):
                        with self.state.db:
                            self.state.db.execute("INSERT INTO offline_quest_action VALUES(?,?,?,?,?) ON CONFLICT(role,type,task,action) DO UPDATE SET progress=MAX(progress,excluded.progress)",(self.role,request.task_type,task,request.action_id,request.progress))
                        return [self.reply("SC_TASK_ACTION_UPDATE",result=0,action_id=request.action_id,task_type=request.task_type,progress=request.progress,max_progress=1)]
        if found is None:
            return [self.reply("SC_TASK_ACTION_UPDATE",result=invalid,action_id=request.action_id,task_type=request.task_type,progress=0,max_progress=1)]
        task,step,definition=found
        with self.state.db:
            self.state.db.execute("INSERT INTO offline_quest_action VALUES(?,?,?,?,?) ON CONFLICT(role,type,task,action) DO UPDATE SET progress=MAX(progress,excluded.progress)",
                                  (self.role,request.task_type,task,request.action_id,request.progress))
        data,_=self.data(self.role,request.task_type,task)
        replies=[self.reply("SC_TASK_ACTION_UPDATE",result=0,action_id=request.action_id,task_type=request.task_type,progress=max(request.progress,next(a["progress"] for a in data["current_step"]["actions"] if a["action_id"]==request.action_id)),max_progress=1)]
        # Advance only when all necessary actions are client-owned and complete.
        required=[a for a in definition.get("actions",[]) if self.state.content.actions.get((request.task_type,a),{}).get("necessary",False)]
        progress={a["action_id"]:a["progress"] for a in data["current_step"]["actions"]}
        # CheckStepAllActionSettlementOver in this build settles optional siblings
        # when an action finishes; optional-only steps must not stay on the server.
        complete=(all(progress.get(a,0)>=1 for a in required) if required else request.progress==1)
        if complete:
            _,notifications=self.advance(self.role,request.task_type,task)
            replies.extend(notifications)
        return replies

    def advance(self,role,kind,task):
        current=self.data(role,kind,task)
        if current is None or current[1]:
            raise ValueError("No active quest was found.")
        steps=self.state.content.tasks[(kind,task)]["steps"]
        index=steps.index(current[0]["current_step"]["step_id"])
        finished=index+1>=len(steps)
        next_step=steps[index] if finished else steps[index+1]
        if (kind,next_step) not in self.state.content.steps:
            raise ValueError("The next quest step definition is unavailable.")
        with self.state.db:
            self.state.db.execute("UPDATE offline_quest SET step=?,finished=? WHERE role=? AND type=? AND task=?",(next_step,int(finished),role,kind,task))
        data,_=self.data(role,kind,task)
        event="ETASK_ACTION_UPDATE_TYPE_FINISH" if finished else "ETASK_ACTION_UPDATE_TYPE_NORMAL"
        notifications=[self.notification(data,event)]
        if finished:
            with self.state.db:
                self.state.db.execute("DELETE FROM offline_quest_track WHERE role=? AND type=? AND task=?",(role,kind,task))
            for next_task in dict.fromkeys(self.state.content.tasks[(kind,task)].get("next_tasks",[])):
                if self.data(role,kind,next_task) is None:
                    successor=self.begin(role,kind,next_task)
                    notifications.append(self.notification(successor,"ETASK_ACTION_UPDATE_TYPE_NEW"))
        return f"Quest {task}: {'finished (quest rewards are not implemented)' if finished else 'step '+str(next_step)}.",notifications

    def command(self,role,parts):
        if parts==["list"]:
            active=self.state.db.execute("SELECT type,task,step FROM offline_quest WHERE role=? AND finished=0 ORDER BY type,task LIMIT 8",(role,)).fetchall()
            return ("Active quests: "+", ".join(f"{t} (type {k}, step {s})" for k,t,s in active) if active else "No active quests. /quest start <id> [type]; /quest next <id> [type]."),[]
        if len(parts) in (2,3) and parts[0] in ("start","next") and all(x.isdigit() and len(x)<=10 for x in parts[1:]):
            task=int(parts[1]);kind=int(parts[2]) if len(parts)==3 else 1
            if parts[0]=="start":
                existing=self.data(role,kind,task)
                if existing and existing[1]:raise ValueError("The quest has already finished; progress was preserved.")
                data=self.begin(role,kind,task)
                actions=self.state.content.steps[(kind,data["current_step"]["step_id"])].get("actions",[])
                # This profile includes three concrete map packages verified by the
                # staged IoStore inventory; other destinations remain unavailable.
                available_maps={205001001001,520001001001,900001001001}
                destinations={int(a["server_param1"]) for aid in actions if (a:=self.state.content.actions.get((kind,aid))) and a.get("server_target_type")==4 and a.get("server_param1","").isdigit()}
                note=""
                if len(destinations)==1 and next(iter(destinations)) in available_maps:
                    destination=next(iter(destinations))
                    self.state.store.set_setting("quest_initial_map_"+str(role),str(destination).encode())
                    note=f" Log in again to load map {destination}."
                return f"Quest {task} is ready for testing.{note} Cutscenes require the original resources.",([] if existing else [self.notification(data,"ETASK_ACTION_UPDATE_TYPE_NEW")])
            text,notifications=self.advance(role,kind,task)
            return "DEBUG: quest step skipped manually. "+text,notifications
        return "/quest list | /quest start <id> [type] | /quest next <id> [type] (debug: skip a step)",[]
