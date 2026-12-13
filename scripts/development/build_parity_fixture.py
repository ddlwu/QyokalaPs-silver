"""Generate sanitized regression exchanges from our pre-migration implementation.

No client, capture, credentials, keys, or real player save is read.
"""
import json
from pathlib import Path
import sys
import tempfile
from unittest.mock import patch

root = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(root / "reference/python"))
from offline_application import ProfileStore
from offline_gameplay import OfflineGameplay
from new_build_features import NewBuildFeatures, PAIRS
from startup_state import READS
from world_service import WorldService
from silvernet_protocol import ProtocolCatalog
from silvernet_proto import Envelope
from silvernet_session import derive_keys, CipherState
from cryptography.hazmat.primitives.asymmetric.x25519 import X25519PrivateKey
from cryptography.hazmat.primitives.serialization import Encoding, PublicFormat

catalog = ProtocolCatalog()
exchanges = []
with tempfile.TemporaryDirectory() as temp, patch("time.time", return_value=1700000000):
    store = ProfileStore(Path(temp) / "fixture.sqlite3")
    gameplay = OfflineGameplay(catalog, store)
    features = NewBuildFeatures(catalog, store)
    world = WorldService(catalog, store, 123456789, "127.0.0.1", 30014, content=gameplay.state.content, quests=gameplay.quests)
    def exchange(name, **fields):
        command = catalog.ids[name]
        req = Envelope({1: 1, 2: command}, catalog.message(catalog.commands[command]["message_type"], **fields).SerializeToString())
        replies = gameplay.handle(req)
        if replies is None:
            reply = features.handle(req)
            replies = [reply] if reply else world.handle(req)
        if replies is None:
            raise RuntimeError("Missing reference handler: " + name)
        output = []
        for reply in replies:
            reply = features.normalize_world_reply(gameplay.normalize_world_reply(reply))
            features.observe(reply)
            gameplay.observe(reply)
            output.append(reply)
            output.extend(gameplay.quests.drain_notifications())
        exchanges.append({"name": name, "request": req.encode().hex(), "replies": [r.encode().hex() for r in output]})
    exchange("CS_ACCOUNT_LOGIN")
    exchange("CS_ROLE_LOGIN", role_id=1337)
    for name in ("CS_ENTER_MAP", "CS_FIN_ENTER_MAP"):
        exchange(name, role_id=1337, map_id=world.map_id)
    for name in ("CS_REQ_CHARACTER_LIST", "CS_CHARACTER_TEAMS", "CS_OUTSIDE_ATTRIB_QUERY"):
        exchange(name)
    for name in (*READS, *PAIRS):
        if name in {"CS_CHAT_GET_CONV_LIST", "CS_TASK_TRACK_DATA_REQ", "CS_FRIEND_UPDATE_SETTING_REQ"}:
            continue
        exchange(name)
    for name in world.EMPTY_READS:
        exchange(name)
    exchange("CS_REQ_SET_SETTING", version=1, changes=[{"module_type": 1,"sub_version": 2,"settings": [{"key": 3,"value": b"test"}]}], custom_settings=[{"key": 5, "value": b"local", "version": 1}])
    exchange("CS_REQ_SETTING")
    exchange("CS_REQ_SET_SETTING", version=2, changes=[{"module_type": 1,"settings": [{"key": 3,"value": b"a"},{"key": 3,"value": b"b"}]}])
    exchange("CS_REQ_SETTING")
    exchange("CS_FRIEND_UPDATE_SETTING_REQ", setting_type=6, value=2)
    exchange("CS_FRIEND_SETTING_LIST_REQ")
    exchange("CS_REQ_TASK_LIST")
    exchange("CS_TASK_GET_REQ", task=[{"task_type": 1,"task_id": 10001}])
    for _ in range(12):
        data, finished = gameplay.quests.data(1337,1,10001)
        if finished: break
        actions = gameplay.state.content.steps[(1, data["current_step"]["step_id"])]["actions"]
        candidates = [gameplay.state.content.actions[(1,a)] for a in actions]
        candidates = [a for a in candidates if not a.get("server_target_type")]
        if not candidates: break
        for action in candidates:
            exchange("CS_TASK_ACTION_UPDATE", task_type=1,action_id=action["ID"],progress=1)
    for name in ("CS_FRIEND_LIST_REQ", "CS_CHAT_GET_CONV_LIST", "CS_ITEM_BAG_GET_LIST", "CS_PAK_KEY_QUERY", "CS_MAIL_GET_LIST"):
        exchange(name)
    exchange("CS_PROFILE_QUERY_REQ", uid_list=[1337,1,99999])
    exchange("CS_FRIEND_RELATION_QUERY_REQ", uid_list=[1337,1,99999])
    exchange("CS_CHAT_GET_MSG_LIST", peer_role_id=1,count=30)
    exchange("CS_CHAT_SEND_MSG", peer_role_id=1,msg_type=1,content="/give all")
    exchange("CS_ITEM_BAG_GET_LIST")
    exchange("CS_CHAT_SEND_MSG", peer_role_id=1,msg_type=1,content="/quest list")
    exchange("CS_CHAT_CLEAR_UNREAD", peer_role_id=1)
    exchange("CS_CHAT_GET_MSG_LIST", peer_role_id=1,count=30)
    exchange("CS_CHARACTER_CUR_TEAM_REQ")
    exchange("CS_SET_TMP_TEAM_REQ")
    exchange("CS_ALL_BATTLE_DATA_REQ")
    exchange("CS_CLEAR_BATTLE_DATA_REQ", battle_keys=[1])
    exchange("CS_GET_BATTLE_DATA_REQ",battle_key=1,play_data={"type":1,"id":1000001,"attr_ids":[15]})
    exchange("CS_LOCATION_SYNC",map_id=world.map_id,location={"x":123,"y":-456,"z":789})
    store.close()

client_private = X25519PrivateKey.from_private_bytes(bytes(range(1,33)))
server_private = X25519PrivateKey.from_private_bytes(bytes(range(33,65)))
ch = b"\0\1" + client_private.public_key().public_bytes(Encoding.Raw,PublicFormat.Raw)
from silvernet_frames import build_server_hello
sh = build_server_hello(123456789,30014,server_private.public_key().public_bytes(Encoding.Raw,PublicFormat.Raw))
shared = client_private.exchange(server_private.public_key())
keys = derive_keys(ch,sh,shared)
crypto = {"client_hello":ch.hex(),"server_hello":sh.hex(),"shared":shared.hex(),**{k:v.hex() for k,v in vars(keys).items()},"sealed":CipherState(keys.client_rx_tcp).seal(5,b"qyokala-test").hex()}
out = root / "tests/Fixtures"
out.mkdir(parents=True, exist_ok=True)
(out / "migration.json").write_text(json.dumps({"connection":123456789,"port":30014,"exchanges":exchanges,"crypto":crypto},indent=2)+"\n",encoding="utf-8",newline="\n")
print(f"Generated {len(exchanges)} synthetic reference exchanges")
