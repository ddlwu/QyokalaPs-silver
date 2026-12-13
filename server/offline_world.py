"""Resume validated map positions; recover the known prologue scene exit once.

UE coordinates are centimeters, Z up. CS_LOCATION_SYNC supplies integer world
coordinates without rotation. Scene rotations use pitch, yaw, roll in degrees.
"""
from __future__ import annotations

import math

from offline_messages import Replies
from silvernet_frames import FrameError


POSITION_LIMIT = 10_000_000  # Local validation limit, not an inferred game constant.


class OfflineWorld(Replies):
    def __init__(self, catalog, state):
        super().__init__(catalog)
        self.state = state
        self.role = None
        self.current_map = None

    def observe(self, envelope):
        command = envelope.header_fields.get(2)
        if command == self.catalog.ids["SC_ACCOUNT_LOGIN"]:
            message = self.catalog.decode(command, envelope.body)
            self.role = message.brief_role.role_id if message.result == 0 else None
            self.current_map = None
        elif command == self.catalog.ids["SC_FIN_ENTER_MAP"]:
            message = self.catalog.decode(command, envelope.body)
            self.current_map = message.map_id if message.result == 0 else None

    def position(self, map_id):
        if not self.role:
            return None
        row = self.state.db.execute("SELECT x,y,z FROM offline_position WHERE role=? AND map=?",
                                    (self.role, map_id)).fetchone()
        if row is not None:
            if any(abs(value) > POSITION_LIMIT for value in row):
                raise FrameError("persisted position exceeds local world bounds")
            return {"position": row, "source": "location_sync"}
        world = self.state.content.maps.get(map_id, {}).get("WorldID")
        for checkpoint in self.state.content.resume_checkpoints:
            if checkpoint["world_id"] != world:
                continue
            kind, task = checkpoint["task_type"], checkpoint["task_id"]
            quest = self.state.db.execute("SELECT step,finished FROM offline_quest WHERE role=? AND type=? AND task=?",
                                          (self.role, kind, task)).fetchone()
            action = self.state.db.execute("SELECT progress FROM offline_quest_action WHERE role=? AND type=? AND task=? AND action=?",
                                           (self.role, kind, task, checkpoint["completed_action"])).fetchone()
            if quest and not quest[1] and quest[0] in checkpoint["valid_steps"] and action and action[0] == 1:
                if any(not math.isfinite(value) or abs(value) > POSITION_LIMIT
                       for value in checkpoint["position"] + checkpoint["rotation"]):
                    raise FrameError("recovered scene transform is invalid")
                return {"position": tuple(math.floor(v) for v in checkpoint["position"]),
                        "rotation": checkpoint["rotation"], "source": "scene_exit",
                        "scene": checkpoint["scene"]}
        return None

    def handle(self, envelope):
        if envelope.header_fields.get(2) != self.catalog.ids["CS_LOCATION_SYNC"]:
            return None
        request = self.catalog.decode(envelope.header_fields[2], envelope.body)
        if (not self.role or self.current_map is None or request.map_id != self.current_map
                or request.map_id not in self.state.content.maps or not request.HasField("location")):
            raise FrameError("position sync does not match the authenticated current map")
        values = (request.location.x, request.location.y, request.location.z)
        if any(abs(value) > POSITION_LIMIT for value in values):
            raise FrameError("position sync exceeds local world bounds")
        with self.state.db:
            self.state.db.execute("INSERT INTO offline_position VALUES(?,?,?,?,?) ON CONFLICT(role,map) DO UPDATE SET x=excluded.x,y=excluded.y,z=excluded.z WHERE x!=excluded.x OR y!=excluded.y OR z!=excluded.z",
                                  (self.role, request.map_id, *values))
        return []  # CS_LOCATION_SYNC is a one-way client report.
