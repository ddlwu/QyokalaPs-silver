"""SilverNet v2 frame codec.

Wire evidence: captures/a5_tcp_43_164.pcapng (gate 43.164.102.80:30014),
captures/a5_tcp_gate.pcapng (gate 43.164.102.170:30023),
captures/a5_udp_gate.pcapng (gate 43.164.102.170:30034).

TCP frame:  msgType:u8 | bodyLen:u32 BE | body[bodyLen]
Plaintext body types 1/2.  Encrypted body types 3/4/5/6:
            nonce[12] | ciphertext[bodyLen-28] | tag[16]
            nonce[0:8] = seq:u64 LE, nonce[8:12] = 00 00 00 00

UDP datagram: connId:u64 BE | transId:u32 BE | counter:u64 BE | aead[...]
              (seen header 20 bytes, AEAD 33 bytes on the first heartbeat)
"""

from __future__ import annotations

import struct
from dataclasses import dataclass, field
from typing import Optional

MSG_INVALID = 0
MSG_CLIENT_HELLO = 1
MSG_SERVER_HELLO = 2
MSG_CLIENT_FINISHED = 3
MSG_SERVER_FINISHED = 4
MSG_PROTO = 5
MSG_HEARTBEAT = 6

MSG_NAMES = {
    MSG_INVALID: "INVALID",
    MSG_CLIENT_HELLO: "CLIENT_HELLO",
    MSG_SERVER_HELLO: "SERVER_HELLO",
    MSG_CLIENT_FINISHED: "CLIENT_FINISHED",
    MSG_SERVER_FINISHED: "SERVER_FINISHED",
    MSG_PROTO: "PROTO",
    MSG_HEARTBEAT: "HEARTBEAT",
}

HEADER = struct.Struct(">BI")
HEADER_LEN = HEADER.size
NONCE_LEN = 12
TAG_LEN = 16
AEAD_OVERHEAD = NONCE_LEN + TAG_LEN

UDP_HEAD = struct.Struct(">QIQ")
UDP_HEAD_LEN = UDP_HEAD.size
UDP_NONCE_LEN = 12
UDP_TAG_LEN = 16


class FrameError(ValueError):
    pass


@dataclass
class Frame:
    msg_type: int
    body: bytes
    direction: str = "?"
    timestamp: float = 0.0

    @property
    def name(self) -> str:
        return MSG_NAMES.get(self.msg_type, f"UNKNOWN_{self.msg_type}")

    @property
    def encrypted(self) -> bool:
        return self.msg_type in (MSG_CLIENT_FINISHED, MSG_SERVER_FINISHED, MSG_PROTO, MSG_HEARTBEAT)

    @property
    def seq(self) -> Optional[int]:
        if not self.encrypted or len(self.body) < NONCE_LEN:
            return None
        return int.from_bytes(self.body[:8], "little")

    @property
    def nonce(self) -> bytes:
        return self.body[:NONCE_LEN] if self.encrypted else b""

    @property
    def ciphertext(self) -> bytes:
        if not self.encrypted:
            return b""
        return self.body[NONCE_LEN:-TAG_LEN] if len(self.body) >= AEAD_OVERHEAD else b""

    @property
    def tag(self) -> bytes:
        if not self.encrypted:
            return b""
        return self.body[-TAG_LEN:] if len(self.body) >= AEAD_OVERHEAD else b""

    def summary(self) -> dict:
        d = {
            "dir": self.direction,
            "type": self.msg_type,
            "name": self.name,
            "len": len(self.body),
            "seq": self.seq,
            "hex": self.body.hex(),
        }
        if self.msg_type == MSG_CLIENT_HELLO and len(self.body) >= 34:
            ch = parse_client_hello(self.body)
            d.update({"version": ch["version"], "flags": ch["flags"], "client_pub": ch["client_pub"].hex()})
        elif self.msg_type == MSG_SERVER_HELLO and len(self.body) >= 48:
            sh = parse_server_hello(self.body)
            d.update({
                "code": sh["code"],
                "conn_type": sh["conn_type"],
                "conn_id": sh["conn_id"],
                "udp_port": sh["udp_port"],
                "server_pub": sh["server_pub"].hex(),
            })
        return d


def encode_frame(msg_type: int, body: bytes) -> bytes:
    if not 0 <= msg_type <= 0xFF:
        raise FrameError("msg_type out of range")
    if len(body) > 0xFFFFFFFF:
        raise FrameError("body too large")
    return HEADER.pack(msg_type, len(body)) + body


def encode_plain(msg_type: int, body: bytes, seq: int = 0) -> bytes:
    if msg_type in (MSG_CLIENT_HELLO, MSG_SERVER_HELLO, MSG_INVALID):
        return encode_frame(msg_type, body)
    nonce = seq.to_bytes(8, "little") + b"\x00\x00\x00\x00"
    return encode_frame(msg_type, nonce + body)


def parse_one(buf: bytes, direction: str = "?", timestamp: float = 0.0) -> tuple[Frame, int]:
    if len(buf) < HEADER_LEN:
        raise FrameError("short header")
    msg_type, body_len = HEADER.unpack_from(buf)
    if body_len > 4 * 1024 * 1024:
        raise FrameError(f"body length {body_len} exceeds sane limit")
    end = HEADER_LEN + body_len
    if len(buf) < end:
        raise FrameError(f"short body: need {body_len}, have {len(buf) - HEADER_LEN}")
    return Frame(msg_type, bytes(buf[HEADER_LEN:end]), direction, timestamp), end


def parse_all(data: bytes, direction: str = "?", timestamp: float = 0.0) -> list[Frame]:
    out = []
    off = 0
    while off < len(data):
        rest = data[off:]
        if len(rest) < HEADER_LEN and not any(rest):
            break
        f, n = parse_one(rest, direction, timestamp)
        out.append(f)
        off += n
    return out


def parse_client_hello(body: bytes) -> dict:
    if len(body) < 34:
        raise FrameError("client hello body shorter than 34")
    return {"version": body[0], "flags": body[1], "client_pub": body[2:34], "tail": body[34:]}


def build_client_hello(public_key: bytes, version: int = 0, flags: int = 1) -> bytes:
    if len(public_key) != 32:
        raise FrameError("X25519 public key must be 32 bytes")
    return bytes([version, flags]) + public_key


def parse_server_hello(body: bytes) -> dict:
    if len(body) < 48:
        raise FrameError("server hello body shorter than 48")
    return {
        "code": body[0],
        "conn_type": body[1],
        "flags": int.from_bytes(body[2:6], "big"),
        "conn_id": int.from_bytes(body[6:14], "big"),
        "udp_port": int.from_bytes(body[14:16], "big"),
        "server_pub": body[16:48],
        "tail": body[48:],
    }


def build_server_hello(conn_id: int, udp_port: int, public_key: bytes,
                       code: int = 0, conn_type: int = 1, flags: int = 0) -> bytes:
    if len(public_key) != 32:
        raise FrameError("X25519 public key must be 32 bytes")
    return (bytes([code, conn_type])
            + flags.to_bytes(4, "big")
            + conn_id.to_bytes(8, "big")
            + udp_port.to_bytes(2, "big")
            + public_key)


@dataclass
class UdpPacket:
    conn_id: int
    trans_id: int
    counter: int
    aead: bytes
    direction: str = "?"

    @property
    def seq_candidate(self) -> Optional[int]:
        # only meaningful if the alternate nonce-in-body layout is true
        if len(self.aead) >= 28:
            return int.from_bytes(self.aead[:8], "little")
        return None

    @property
    def nonce(self) -> bytes:
        return self.aead[:12]

    @property
    def ciphertext(self) -> bytes:
        return self.aead[12:-16]

    @property
    def tag(self) -> bytes:
        return self.aead[-16:]

    def summary(self) -> dict:
        return {
            "dir": self.direction,
            "conn_id": self.conn_id,
            "trans_id": self.trans_id,
            "counter": self.counter,
            "aead_len": len(self.aead),
            "seq_candidate": self.seq_candidate,
            "hex": self.aead.hex(),
        }


def parse_udp(datagram: bytes, direction: str = "?") -> UdpPacket:
    if len(datagram) < UDP_HEAD_LEN + UDP_TAG_LEN:
        raise FrameError("short udp datagram")
    conn_id, trans_id, counter = UDP_HEAD.unpack_from(datagram)
    return UdpPacket(conn_id, trans_id, counter, bytes(datagram[UDP_HEAD_LEN:]), direction)


def build_udp(conn_id: int, body: bytes, trans_id: int = 0, counter: int = 0) -> bytes:
    return UDP_HEAD.pack(conn_id, trans_id, counter) + body


class StreamReassembler:
    def __init__(self) -> None:
        self._segments: dict[int, bytes] = {}

    def add(self, seq: int, payload: bytes) -> None:
        old = self._segments.get(seq)
        if old is None or len(payload) > len(old):
            self._segments[seq] = payload

    def data(self) -> bytes:
        if not self._segments:
            return b""
        out = bytearray()
        base = min(self._segments)
        for seq, payload in sorted(self._segments.items()):
            off = seq - base
            if off > len(out):
                out.extend(b"\x00" * (off - len(out)))
            end = off + len(payload)
            if end > len(out):
                out.extend(payload[len(out) - off:])
        return bytes(out)


CAPTURE_CH_HEX = "000142b70af16240da125bb35ecd4e7a44db9a7501291f4ee621564bd768badcb66d"
CAPTURE_SH_HEX = ("00010000000001ac6b3af40997b4753eec616db8cbb0eafd54e85938086572b2cbee52dffb46"
                  "1fd8350d9482e7b93f46")
CAPTURE_CF_HEX = ("0000000000000000000000002518fc52c0226b4a69cb9b5a406aca5f8f6789bbe91b24c0"
                  "9c2e70056636d6a059")
CAPTURE_SF_HEX = ("000000000000000000000000d012153a598205a244d1b8e2268baa3f4a4ae71a2199f11a"
                  "24e071ba1d3640e5bedb68ae")
CAPTURE_HB_HEX = "010000000000000000000000d34748e4feb8588cc2ae39da1a33f3f7"
CAPTURE_PROTO_HEX = "020000000000000000000000d9185952197a3d0f9ce0540d1aaa73407d247434537d1e70bdbc1a7c"
CAPTURE_UDP_HEX = ("01ac6b3bb426971d000000000000000000000000b3b5ba5f5e344da670398080e7d82762"
                   "d1d3af2b1a74023009981a4246e658cca6")


def selfcheck() -> None:
    ch = Frame(MSG_CLIENT_HELLO, bytes.fromhex(CAPTURE_CH_HEX))
    parsed_ch = parse_client_hello(ch.body)
    assert parsed_ch["version"] == 0 and parsed_ch["flags"] == 1
    assert parsed_ch["client_pub"].hex() == "42b70af16240da125bb35ecd4e7a44db9a7501291f4ee621564bd768badcb66d"
    assert parse_all(encode_frame(MSG_CLIENT_HELLO, ch.body))[0].name == "CLIENT_HELLO"

    sh = Frame(MSG_SERVER_HELLO, bytes.fromhex(CAPTURE_SH_HEX))
    parsed_sh = parse_server_hello(sh.body)
    assert parsed_sh["conn_id"] == 120589190978705332
    assert parsed_sh["udp_port"] == 30014
    assert parsed_sh["conn_type"] == 1
    rebuilt = build_server_hello(parsed_sh["conn_id"], parsed_sh["udp_port"], parsed_sh["server_pub"])
    assert rebuilt == sh.body

    for hx, mt, seq in ((CAPTURE_CF_HEX, MSG_CLIENT_FINISHED, 0),
                        (CAPTURE_SF_HEX, MSG_SERVER_FINISHED, 0),
                        (CAPTURE_HB_HEX, MSG_HEARTBEAT, 1),
                        (CAPTURE_PROTO_HEX, MSG_PROTO, 2)):
        f = Frame(mt, bytes.fromhex(hx))
        assert f.seq == seq, (f.name, f.seq)
        assert len(f.nonce) == 12 and len(f.tag) == 16
        assert parse_one(encode_frame(mt, f.body))[0].body == f.body

    udp = parse_udp(bytes.fromhex(CAPTURE_UDP_HEX))
    assert udp.conn_id == 120589194201831197
    assert udp.trans_id == 0 and udp.counter == 0
    assert len(udp.aead) == 33
    assert build_udp(udp.conn_id, udp.aead) == bytes.fromhex(CAPTURE_UDP_HEX)

    wire_sh = encode_frame(MSG_SERVER_HELLO, bytes.fromhex(CAPTURE_SH_HEX))
    wire_sf = encode_frame(MSG_SERVER_FINISHED, bytes.fromhex(CAPTURE_SF_HEX))
    ra = StreamReassembler()
    ra.add(100, wire_sh[:5])
    ra.add(100, wire_sh)
    ra.add(100 + len(wire_sh), wire_sf)
    frames = parse_all(ra.data())
    assert [f.msg_type for f in frames] == [MSG_SERVER_HELLO, MSG_SERVER_FINISHED]
    assert parse_server_hello(frames[0].body)["udp_port"] == 30014

    print("SELFCHECK OK: CH/SH/CF/SF/HB/PROTO frames, seq nonce, UDP header, stream reassembly")
    print(f"  CH={len(ch.body)}B SH={len(sh.body)}B UDP={len(bytes.fromhex(CAPTURE_UDP_HEX))}B")


if __name__ == "__main__":
    selfcheck()
