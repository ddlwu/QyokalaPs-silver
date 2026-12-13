"""Typed responses with explicit result zeros for this client's Lua decoder."""
from __future__ import annotations

from silvernet_frames import FrameError
from silvernet_proto import Envelope, read_fields, write_varint


def encode_message(message, depth=0, explicit_fields=()):
    if depth > 24:
        raise FrameError("response nesting exceeds bounds")
    descriptor = message.DESCRIPTOR
    output = bytearray()
    fields = read_fields(message.SerializeToString())
    present = set()
    for field in fields:
        present.add(field.number)
        value = field.value
        definition = descriptor.fields_by_number.get(field.number)
        if definition is not None and definition.message_type is not None and field.wire_type == 2:
            from google.protobuf.message_factory import GetMessageClass
            child = GetMessageClass(definition.message_type)()
            child.ParseFromString(value)
            value = encode_message(child, depth+1)
        output += write_varint(field.number << 3 | field.wire_type)
        if field.wire_type == 0:
            output += write_varint(value)
        elif field.wire_type == 2:
            output += write_varint(len(value)) + value
        else:
            output += value
    for name in dict.fromkeys(("result", "ret", *explicit_fields)):
        definition = descriptor.fields_by_name.get(name)
        if (definition is not None and not definition.is_repeated
                and definition.type in (3, 4, 5, 8, 13, 14)
                and definition.number not in present and getattr(message, name) == 0):
            output += write_varint(definition.number << 3) + b"\0"
    return bytes(output)


class Replies:
    def __init__(self, catalog):
        self.catalog = catalog

    def reply(self, name, **fields):
        command = self.catalog.ids[name]
        message = self.catalog.message(self.catalog.commands[command]["message_type"], **fields)
        return Envelope({1:1,2:command}, encode_message(message, explicit_fields=fields))

    def code(self, name):
        return self.catalog.pool.FindEnumTypeByName("msg.EnmTextCode").values_by_name[name].number
