"""Verified initial-character attributes captured from this client's calculation.

This is a narrowly bound level-one profile, not a guessed progression formula.
Unknown characters or levels must not reuse these attributes.
"""
from __future__ import annotations

import hashlib
import json
from pathlib import Path

from silvernet_frames import FrameError
from silvernet_session import CAPTURED_BUILD


class InitialCharacter:
    def __init__(self, directory=None):
        directory = directory or Path(__file__).resolve().parents[2] / "server/content"
        encoded = (directory / "initial_character.json").read_bytes()
        manifest = json.loads((directory / "initial_character_manifest.json").read_text(encoding="utf-8"))
        if (len(encoded) > 65536 or manifest["client_sha256"].lower() != CAPTURED_BUILD.client_sha256.lower()
                or hashlib.sha256(encoded).hexdigest() != manifest["initial_character_sha256"]):
            raise FrameError("initial character content identity failed")
        self.data = json.loads(encoded)
        if self.data["client_sha256"].lower() != CAPTURED_BUILD.client_sha256.lower():
            raise FrameError("initial character content build differs")
        for field in ("character_id", "level"):
            if type(self.data[field]) is not int or not 0 < self.data[field] < 1 << 32:
                raise FrameError("initial character identity is invalid")
        if type(self.data["break_level"]) is not int or self.data["break_level"] != 0:
            raise FrameError("initial character break level is unsupported")
        attributes = self.data["attributes"]
        if not 1 <= len(attributes) <= 256 or len({r["attrib_type"] for r in attributes}) != len(attributes):
            raise FrameError("initial character attribute count is invalid")
        for row in attributes:
            if set(row) != {"attrib_type", "total_base", "total_add", "total_multi"}:
                raise FrameError("initial character attribute shape is invalid")
            if any(type(v) is not int or not -(1 << 31) <= v < 1 << 31 for v in row.values()):
                raise FrameError("initial character attribute exceeds wire bounds")
            if row["attrib_type"] <= 0:
                raise FrameError("initial character attribute type is invalid")
        clock = self.data["world_time"]
        if (type(clock["minutes"]) is not int or not 0 <= clock["minutes"] < 1440
                or type(clock["weather"]) is not int or not 0 < clock["weather"] < 1 << 32):
            raise FrameError("initial environment data is invalid")

    def attributes(self, character_id, level, break_level=0):
        if (character_id, level, break_level) != (self.data["character_id"], self.data["level"], self.data["break_level"]):
            return None
        return [dict(row) for row in self.data["attributes"]]

    @property
    def world_time(self):
        return {"cur_time": self.data["world_time"]["minutes"], "cur_weather": self.data["world_time"]["weather"]}
