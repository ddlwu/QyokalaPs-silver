"""Bounded protobuf wire reader for the observed type-5 envelope.

Only envelope field numbers are known. Application message and field names remain
unknown. This module never interprets bytes as tokens, JSON, strings, or identities.
"""

from __future__ import annotations

from dataclasses import dataclass

from silvernet_frames import FrameError

MAX_MESSAGE_BYTES = 4 * 1024 * 1024
MAX_FIELDS = 4096


def write_varint(value: int) -> bytes:
    if not 0 <= value < 1 << 64:
        raise FrameError("protobuf integer is outside uint64")
    encoded = bytearray()
    while value >= 128:
        encoded.append((value & 127) | 128)
        value >>= 7
    encoded.append(value)
    return bytes(encoded)


@dataclass(frozen=True)
class WireField:
    number: int
    wire_type: int
    value: int | bytes


def read_varint(data: bytes, offset: int) -> tuple[int, int]:
    value = 0
    for shift in range(0, 70, 7):
        if offset >= len(data):
            raise FrameError("truncated protobuf varint")
        byte = data[offset]
        offset += 1
        if shift == 63 and byte > 1:
            raise FrameError("protobuf varint exceeds uint64")
        value |= (byte & 127) << shift
        if byte < 128:
            return value, offset
    raise FrameError("protobuf varint exceeds ten bytes")


def read_fields(data: bytes) -> list[WireField]:
    if len(data) > MAX_MESSAGE_BYTES:
        raise FrameError("protobuf message exceeds size limit")
    fields = []
    offset = 0
    while offset < len(data):
        if len(fields) >= MAX_FIELDS:
            raise FrameError("protobuf field count exceeds limit")
        tag, offset = read_varint(data, offset)
        number, wire_type = tag >> 3, tag & 7
        if not 0 < number < 1 << 29:
            raise FrameError("invalid protobuf field number")
        if wire_type == 0:
            value, offset = read_varint(data, offset)
        elif wire_type in (1, 2, 5):
            if wire_type == 2:
                length, offset = read_varint(data, offset)
            else:
                length = 8 if wire_type == 1 else 4
            end = offset + length
            if end > len(data):
                raise FrameError("truncated protobuf field")
            value = data[offset:end]
            offset = end
        else:
            raise FrameError("unsupported protobuf wire type")
        fields.append(WireField(number, wire_type, value))
    return fields


@dataclass(frozen=True)
class Envelope:
    header_fields: dict[int, int]
    body: bytes

    def encode(self) -> bytes:
        if len(self.header_fields) > MAX_FIELDS:
            raise FrameError("application header exceeds field limit")
        header = bytearray()
        for number, value in self.header_fields.items():
            if not 0 < number < 1 << 29:
                raise FrameError("invalid protobuf field number")
            header += write_varint(number << 3) + write_varint(value)
        wire = b"\x0a" + write_varint(len(header)) + header
        if self.body:
            wire += b"\x12" + write_varint(len(self.body)) + self.body
        if len(wire) > MAX_MESSAGE_BYTES:
            raise FrameError("application envelope exceeds size limit")
        return bytes(wire)

    @classmethod
    def parse(cls, data: bytes) -> "Envelope":
        fields = read_fields(data)
        if any(field.number not in (1, 2) or field.wire_type != 2 for field in fields):
            raise FrameError("unknown application envelope layout")
        if sum(field.number == 1 for field in fields) != 1 or sum(field.number == 2 for field in fields) > 1:
            raise FrameError("missing or duplicate envelope fields")
        header = next(field.value for field in fields if field.number == 1)
        values = {}
        for field in read_fields(header):
            if field.wire_type != 0 or field.number in values:
                raise FrameError("unknown or duplicate application header fields")
            values[field.number] = field.value
        body = next((field.value for field in fields if field.number == 2), b"")
        return cls(values, body)

    def summary(self) -> dict:
        # Structural metadata only. Application payloads can contain account data.
        return {"header_fields": self.header_fields, "body_bytes": len(self.body)}
