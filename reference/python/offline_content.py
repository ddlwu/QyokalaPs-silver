"""Build-bound content recovered from the installed client tables."""
from __future__ import annotations

import hashlib
import json
from pathlib import Path

from silvernet_frames import FrameError
from silvernet_session import CAPTURED_BUILD


class ContentCatalog:
    def __init__(self, directory: Path | None = None):
        directory = directory or Path(__file__).resolve().parents[2] / "server/content"
        manifest = json.loads((directory / "manifest.json").read_text(encoding="utf-8"))
        path = directory / "catalog.json"
        if path.stat().st_size > 16 * 1024 * 1024:
            raise FrameError("offline content exceeds bounds")
        encoded = path.read_bytes()
        if (manifest["client_sha256"] != CAPTURED_BUILD.client_sha256
                or manifest["catalog_sha256"] != hashlib.sha256(encoded).hexdigest()):
            raise FrameError("offline content identity failed")
        self.tables = json.loads(encoded)
        self.items = self._index("p_itemtable")
        self.characters = self._index("p_charactertable")
        self.maps = self._index("p_mapdatatable",maximum=1<<64)
        self.worlds = self._index("c_worlddata")
        self.resume_checkpoints = self.tables["qyokala_resume_checkpoints"]
        constants={row["Key"]:row["Value"] for row in self.tables["p_characterconstconfig"]}
        self.protagonist_male=constants["MaleMainCharacterID"]
        self.protagonist_female=constants["FemaleMainCharacterID"]
        if self.protagonist_male not in self.characters or self.protagonist_female not in self.characters:
            raise FrameError("protagonist configuration does not match character content")
        self.tasks, self.steps, self.actions = {}, {}, {}
        self.task_types = self._index("c_taskconfigreadtarget")
        self.task_ui = self._index("c_tasktaskuitable")
        self.task_text = {row["ID"]: row["TransInfo"] for row in self.tables["c_task_en"]}
        self.task_variables = {}
        for suffix in ("", "_questmain", "_poiquest", "_wanted", "_dailytask"):
            for target, table in ((self.tasks, "p_taskslist"), (self.steps, "p_tasksteps"), (self.actions, "p_taskactions")):
                for row in self.tables[table + suffix]:
                    key = (row.get("TaskType", 0), row["ID"])
                    if key in target and target[key] != row:
                        raise FrameError("conflicting task definitions")
                    target[key] = row
            if suffix:
                for row in self.tables["p_tasklocalvar" + suffix]:
                    self.task_variables[(row["TaskType"], row["ID"])] = row

    def _index(self, name,maximum=1<<32):
        rows = self.tables[name]
        result = {row["ID"]: row for row in rows}
        if len(result) != len(rows) or not all(isinstance(key, int) and 0 < key < maximum for key in result):
            raise FrameError("invalid offline content IDs")
        return result
