"""Verified client descriptors and command IDs, with metadata-only logging."""

from __future__ import annotations

import hashlib
import json
from pathlib import Path

from google.protobuf import descriptor_pb2, descriptor_pool, message_factory
from google.protobuf.message import DecodeError

from silvernet_frames import FrameError
from silvernet_proto import Envelope
from silvernet_session import CAPTURED_BUILD

PROTOCOL_DIRECTORY = Path(__file__).resolve().parents[2] / "server/protocol"


class ProtocolCatalog:
    def __init__(self, directory: Path = PROTOCOL_DIRECTORY):
        manifest = json.loads((directory / "manifest.json").read_text(encoding="utf-8"))
        encoded = (directory / "client_protocol.pb").read_bytes()
        commands = (directory / "commands.json").read_bytes()
        if (manifest["client_sha256"] != CAPTURED_BUILD.client_sha256
                or hashlib.sha256(encoded).hexdigest() != manifest["descriptor_sha256"]
                or hashlib.sha256(commands).hexdigest() != manifest["commands_sha256"]):
            raise FrameError("protocol data failed its build or content identity checks")
        if len(encoded) > 16 * 1024 * 1024 or len(commands) > 4 * 1024 * 1024:
            raise FrameError("protocol data exceeds size limits")
        bundle = descriptor_pb2.FileDescriptorSet.FromString(encoded)
        if len(bundle.file) != 1:
            raise FrameError("unexpected descriptor container")
        self.pool = descriptor_pool.DescriptorPool()
        self.pool.Add(bundle.file[0])
        self.commands = {int(number): row for number, row in json.loads(commands).items()}
        self.ids = {row["name"]: number for number, row in self.commands.items()}

    def message(self, message_name: str, **fields):
        descriptor = self.pool.FindMessageTypeByName(message_name)
        return message_factory.GetMessageClass(descriptor)(**fields)

    def decode(self, command: int, body: bytes):
        entry = self.commands.get(command)
        if entry is None or entry["message_type"] is None:
            raise FrameError("message type for this command is unavailable")
        message = self.message(entry["message_type"])
        try:
            message.ParseFromString(body)
        except DecodeError as exc:
            raise FrameError("application body does not match the recovered schema") from exc
        return message

    def summary(self, envelope: Envelope) -> dict:
        command = envelope.header_fields.get(2)
        entry = self.commands.get(command)
        if entry is None:
            return {"command": command, "command_name": None, "schema_available": False}
        result = {"command": command, "command_name": entry["name"],
                  "message_type": entry["message_type"],
                  "schema_available": entry["message_type"] is not None}
        if entry["message_type"] is not None:
            message = self.decode(command, envelope.body)
            result["present_fields"] = [field.name for field, _ in message.ListFields()]
            if entry["name"].startswith("SC_"):
                for name in ("result", "ret"):
                    if name in message.DESCRIPTOR.fields_by_name:
                        value = getattr(message, name)
                        result[name + "_code"] = value
                        result[name + "_name"] = self.result_name(value)
                result["repeated_counts"] = {field.name: len(value) for field, value in message.ListFields() if field.is_repeated}
                result["message_fields"] = {field.name: [child.name for child, _ in value.ListFields()]
                    for field, value in message.ListFields() if field.message_type is not None and not field.is_repeated}
        return result

    def result_name(self, result: int) -> str | None:
        enum = self.pool.FindEnumTypeByName("msg.EnmTextCode")
        value = enum.values_by_number.get(result)
        return value.name if value else None
