"""SQLite state owned by the local server, isolated by offline role ID."""
from __future__ import annotations

import time

from silvernet_frames import FrameError

BOT_ROLE_ID = 1  # Local server identity; not a game-content identifier.
from qyokala_brand import BOT_NAME


class OfflineState:
    def __init__(self, store, content):
        self.db, self.content, self.store = store.connection, content, store
        with self.db:
            self.db.execute("CREATE TABLE IF NOT EXISTS offline_inventory (role INTEGER, item INTEGER, count INTEGER NOT NULL CHECK(count BETWEEN 0 AND 4294967295), PRIMARY KEY(role,item))")
            self.db.execute("CREATE TABLE IF NOT EXISTS offline_chat_conversation (role INTEGER, peer INTEGER, visible INTEGER NOT NULL DEFAULT 1, read_seq INTEGER NOT NULL DEFAULT 0, PRIMARY KEY(role,peer))")
            self.db.execute("CREATE TABLE IF NOT EXISTS offline_chat_message (seq INTEGER PRIMARY KEY AUTOINCREMENT, role INTEGER NOT NULL, sender INTEGER NOT NULL, receiver INTEGER NOT NULL, kind INTEGER NOT NULL, content TEXT NOT NULL, emoji INTEGER NOT NULL, sent INTEGER NOT NULL)")
            self.db.execute("CREATE INDEX IF NOT EXISTS offline_chat_role_seq ON offline_chat_message(role,seq)")
            self.db.execute("CREATE TABLE IF NOT EXISTS offline_quest (role INTEGER, type INTEGER, task INTEGER, step INTEGER NOT NULL, activated INTEGER NOT NULL, finished INTEGER NOT NULL, PRIMARY KEY(role,type,task))")
            self.db.execute("CREATE TABLE IF NOT EXISTS offline_quest_action (role INTEGER, type INTEGER, task INTEGER, action INTEGER, progress INTEGER NOT NULL, PRIMARY KEY(role,type,task,action))")
            self.db.execute("CREATE TABLE IF NOT EXISTS offline_quest_variable (role INTEGER, type INTEGER, task INTEGER, var INTEGER, value INTEGER NOT NULL, PRIMARY KEY(role,type,task,var))")
            self.db.execute("CREATE TABLE IF NOT EXISTS offline_quest_track (role INTEGER, map INTEGER, type INTEGER, task INTEGER, PRIMARY KEY(role,map))")
            self.db.execute("CREATE TABLE IF NOT EXISTS offline_position (role INTEGER, map INTEGER, x INTEGER NOT NULL, y INTEGER NOT NULL, z INTEGER NOT NULL, PRIMARY KEY(role,map))")

    def items(self, role):
        return [{"item_id": item, "item_num": count} for item, count in self.db.execute(
            "SELECT item,count FROM offline_inventory WHERE role=? AND count>0 ORDER BY item", (role,))]

    def give(self, role, item, count):
        definition = self.content.items.get(item)
        if definition is None or not 0 < count <= 1_000_000:
            raise ValueError("Unknown item ID or quantity outside the 1-1000000 range.")
        limit = definition.get("HoldLimit", 0)
        if not 0 < limit <= 0xFFFFFFFF:
            raise ValueError("This item's inventory limit is unknown.")
        row = self.db.execute("SELECT count FROM offline_inventory WHERE role=? AND item=?", (role,item)).fetchone()
        current = row[0] if row else 0
        if current > limit or count > limit - current:
            raise ValueError("Quantity exceeds the item's HoldLimit: " + str(limit))
        with self.db:
            self.db.execute("INSERT INTO offline_inventory VALUES(?,?,?) ON CONFLICT(role,item) DO UPDATE SET count=excluded.count", (role,item,current+count))
        return {"item_id": item, "item_num": current+count, "is_new": not current}

    def give_all(self, role):
        # Offline policy: top up to 999, clamp to the recovered HoldLimit,
        # and keep command grants non-expiring (expire_time=0).
        changes = []
        current = {row["item_id"]: row["item_num"] for row in self.items(role)}
        for item, definition in sorted(self.content.items.items()):
            limit = definition.get("HoldLimit", 0)
            if not 0 < limit <= 0xFFFFFFFF:
                raise FrameError("item HoldLimit is unavailable")
            desired = max(current.get(item, 0), min(999, limit))
            if desired != current.get(item, 0):
                changes.append({"item_id": item, "item_num": desired, "is_new": item not in current})
        with self.db:
            self.db.executemany("INSERT INTO offline_inventory VALUES(?,?,?) ON CONFLICT(role,item) DO UPDATE SET count=excluded.count",
                                [(role,row["item_id"],row["item_num"]) for row in changes])
        return changes

    def seed_bot(self, role):
        with self.db:
            exists = self.db.execute("SELECT 1 FROM offline_chat_conversation WHERE role=? AND peer=?", (role,BOT_ROLE_ID)).fetchone()
            if not exists:
                self.db.execute("INSERT INTO offline_chat_conversation(role,peer) VALUES(?,?)", (role,BOT_ROLE_ID))
                self._message(role,BOT_ROLE_ID,role,"Qyokala Bot is ready. Type /help or /give all.")

    def _message(self, role, sender, receiver, content, kind=1, emoji=0):
        sent = int(time.time())
        cursor = self.db.execute("INSERT INTO offline_chat_message(role,sender,receiver,kind,content,emoji,sent) VALUES(?,?,?,?,?,?,?)",
                                 (role,sender,receiver,kind,content,emoji,sent))
        return {"seq":cursor.lastrowid,"sender_role_id":sender,"receiver_role_id":receiver,
                "msg_type":kind,"content":content,"emoji_id":emoji,"send_time":sent}

    def add_message(self, role, sender, receiver, text, kind=1, emoji=0):
        with self.db:
            return self._message(role,sender,receiver,text,kind,emoji)

    def conversation(self, role):
        row = self.db.execute("SELECT read_seq FROM offline_chat_conversation WHERE role=? AND peer=?", (role,BOT_ROLE_ID)).fetchone()
        last = self.db.execute("SELECT COALESCE(MAX(seq),0),COALESCE(MAX(sent),0) FROM offline_chat_message WHERE role=?", (role,)).fetchone()
        return {"peer_role_id":BOT_ROLE_ID,"last_recv_seq":last[0],"last_read_seq":row[0] if row else 0,"last_msg_time":last[1]}

    def messages(self, role, before, count):
        count = max(1,min(count or 30,100))
        rows = self.db.execute("SELECT seq,sender,receiver,kind,content,emoji,sent FROM offline_chat_message WHERE role=? AND (?=0 OR seq<?) ORDER BY seq DESC LIMIT ?",
                               (role,before,before,count+1)).fetchall()
        names = ("seq","sender_role_id","receiver_role_id","msg_type","content","emoji_id","send_time")
        return [dict(zip(names,row)) for row in reversed(rows[:count])], len(rows)>count

    def set_conversation_visible(self, role, visible):
        with self.db:
            self.db.execute("UPDATE offline_chat_conversation SET visible=? WHERE role=? AND peer=?", (int(visible),role,BOT_ROLE_ID))

    def conversation_visible(self, role):
        row = self.db.execute("SELECT visible FROM offline_chat_conversation WHERE role=? AND peer=?", (role,BOT_ROLE_ID)).fetchone()
        return bool(row and row[0])

    def clear_unread(self, role):
        last = self.conversation(role)["last_recv_seq"]
        with self.db:
            self.db.execute("UPDATE offline_chat_conversation SET read_seq=? WHERE role=? AND peer=?", (last,role,BOT_ROLE_ID))
        return last
