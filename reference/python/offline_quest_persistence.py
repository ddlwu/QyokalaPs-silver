"""Quest variable and tracking contracts recovered from this build's cs_task.proto."""
from __future__ import annotations


class QuestPersistence:
    def variables(self, role, kind, task):
        values = {row["ID"]: row.get("VarValue", 0)
                  for (task_type, _), row in self.state.content.task_variables.items()
                  if task_type == kind and row["TaskID"] == task}
        values.update(self.state.db.execute(
            "SELECT var,value FROM offline_quest_variable WHERE role=? AND type=? AND task=?",
            (role, kind, task),
        ))
        values.update({var: value for (r, k, t, var), value in self.session_variables.items()
                       if (r, k, t) == (role, kind, task)})
        return [{"var_id": var, "value": value} for var, value in sorted(values.items())]

    def handle_persistence(self, name, request):
        if name == "CS_TASK_LOCAL_VAR_UPDATE_REQ":
            return self.update_variable(request)
        if name == "CS_TASK_RESET_REQ":
            return self.reset(request)
        if name in ("CS_TASK_TRACK_DATA_REQ", "CS_TASK_TRACK_REQ", "CS_TASK_CANCEL_TRACK_REQ"):
            return self.track(name, request)
        return None

    def update_variable(self, request):
        key = (self.role, request.task_type, request.task_id, request.var_id)
        definition = self.state.content.task_variables.get((request.task_type, request.var_id))
        state = self.data(self.role, request.task_type, request.task_id)
        valid = definition is not None and definition["TaskID"] == request.task_id and state is not None and not state[1]
        if valid:
            if request.persist:
                with self.state.db:
                    self.state.db.execute(
                        "INSERT INTO offline_quest_variable VALUES(?,?,?,?,?) "
                        "ON CONFLICT(role,type,task,var) DO UPDATE SET value=excluded.value", (*key, request.value),
                    )
                self.session_variables.pop(key, None)
            else:
                self.session_variables[key] = request.value
        return [self.reply("SC_TASK_LOCAL_VAR_UPDATE_RSP", result=0 if valid else self.code("ENM_TEXT_PARAM_NOT_VALID"),
                           task_type=request.task_type, task_id=request.task_id, var_id=request.var_id,
                           value=request.value if valid else 0)]

    def reset(self, request):
        invalid = self.code("ENM_TEXT_PARAM_NOT_VALID")
        if len(request.tasks) > 128:
            return [self.reply("SC_TASK_RESET_RSP", result=invalid)]
        results, notifications, seen = [], [], set()
        for task in request.tasks:
            pair = (task.task_type, task.task_id)
            if pair in seen:
                continue
            seen.add(pair)
            definition = self.state.content.tasks.get(pair)
            valid = (definition is not None and definition.get("Resettable") == 1
                     and self.data(self.role, *pair) is not None)
            results.append({"result": 0 if valid else invalid,
                            "task": {"task_id": task.task_id, "task_type": task.task_type}})
            if valid:
                with self.state.db:
                    self.state.db.execute("DELETE FROM offline_quest_action WHERE role=? AND type=? AND task=?", (self.role, *pair))
                    self.state.db.execute("UPDATE offline_quest SET step=?,finished=0 WHERE role=? AND type=? AND task=?",
                                          (definition["steps"][0], self.role, *pair))
                notifications.append(self.notification(self.data(self.role, *pair)[0], "ETASK_ACTION_UPDATE_TYPE_RESET"))
        return [self.reply("SC_TASK_RESET_RSP", result=0, results=results), *notifications]

    def track(self, name, request):
        if name == "CS_TASK_TRACK_DATA_REQ":
            tracked = [{"world_map_id": map_id, "task": {"task_type": kind, "task_id": task}}
                       for map_id, kind, task in self.state.db.execute(
                           "SELECT map,type,task FROM offline_quest_track WHERE role=? ORDER BY map", (self.role,))]
            return [self.reply("SC_TASK_TRACK_DATA_RSP", tracked=tracked)]
        pair = (request.task.task_type, request.task.task_id)
        state = self.data(self.role, *pair)
        # s_CSM_TN_TaskNavSystem_Network:GetCurParentWorldID sends C_WorldData.ID
        # (or BelongWorldID), not P_MapDataTable.ID. Preserve that exact wire ID.
        known_worlds=set(self.state.content.worlds)
        known_worlds.update(row["BelongWorldID"] for row in self.state.content.worlds.values() if row.get("BelongWorldID"))
        valid = request.world_map_id in known_worlds and state is not None and not state[1]
        if valid:
            with self.state.db:
                if name == "CS_TASK_TRACK_REQ":
                    self.state.db.execute("INSERT INTO offline_quest_track VALUES(?,?,?,?) "
                                          "ON CONFLICT(role,map) DO UPDATE SET type=excluded.type,task=excluded.task",
                                          (self.role, request.world_map_id, *pair))
                else:
                    self.state.db.execute("DELETE FROM offline_quest_track WHERE role=? AND map=? AND type=? AND task=?",
                                          (self.role, request.world_map_id, *pair))
        return [self.reply(name.replace("CS_", "SC_", 1).replace("_REQ", "_RSP"),
                           result=0 if valid else self.code("ENM_TEXT_PARAM_NOT_VALID"),
                           task={"task_type": pair[0], "task_id": pair[1]}, world_map_id=request.world_map_id)]
