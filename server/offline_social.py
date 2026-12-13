"""Private-server chat and a local command bot. Nothing is sent to third parties."""
from __future__ import annotations

from offline_messages import Replies
from offline_state import BOT_ROLE_ID, BOT_NAME
from silvernet_frames import FrameError

COMMANDS = {
    "CS_PROFILE_QUERY_REQ", "CS_FRIEND_LIST_REQ", "CS_FRIEND_RELATION_QUERY_REQ",
    "CS_CHAT_GET_CONV_LIST", "CS_CHAT_CREATE_CONV", "CS_CHAT_DEL_CONV", "CS_CHAT_GET_MSG_LIST",
    "CS_CHAT_SEND_MSG", "CS_CHAT_CLEAR_UNREAD", "CS_ITEM_BAG_GET_LIST",
}
HELP = "/give all | /give <item_id> <jumlah> | /inventory | /quest list | /battle | /battle stop"


class OfflineSocial(Replies):
    def __init__(self, catalog, state, quests=None):
        super().__init__(catalog)
        self.state, self.quests = state, quests
        self.role = None
        self.profile = {}
        self.commands = {catalog.ids[name]:name for name in COMMANDS}

    def observe(self, envelope):
        command = envelope.header_fields.get(2)
        if command == self.catalog.ids["SC_ACCOUNT_LOGIN"]:
            message = self.catalog.decode(command,envelope.body)
            self.role = message.brief_role.role_id if message.result == 0 else None
            if self.role:
                self.state.seed_bot(self.role)
        elif command == self.catalog.ids["SC_FIN_ENTER_MAP"]:
            base = self.catalog.decode(command,envelope.body).role_info.base_info
            self.profile = {"uid":base.role_id,"name":base.role_name,"level":base.level_data.team_level,
                            "world_level":base.level_data.world_level_max,"gender":base.gender,"platform_data":{}}

    def profile_for(self, uid):
        if uid == BOT_ROLE_ID:
            return {"uid":BOT_ROLE_ID,"name":BOT_NAME,"level":1,"world_level":1,"platform_data":{},
                    "introduction":b"Local server command bot. /help"}
        return {"uid":self.role,"platform_data":{},**self.profile}

    def handle(self, envelope):
        name = self.commands.get(envelope.header_fields.get(2))
        if name is None:
            return None
        if not self.role:
            raise FrameError("offline social request requires account login")
        request = self.catalog.decode(envelope.header_fields[2],envelope.body)
        if name == "CS_ITEM_BAG_GET_LIST":
            return [self.reply("SC_ITEM_BAG_GET_LIST",result=0,items=self.state.items(self.role))]
        if name == "CS_PROFILE_QUERY_REQ":
            if len(request.uid_list)>64:
                return [self.reply("SC_PROFILE_QUERY_RSP",result=self.code("ENM_TEXT_PARAM_NOT_VALID"))]
            entries = [{"result":0 if uid in (self.role,BOT_ROLE_ID) else self.code("ENM_TEXT_PARAM_NOT_VALID"),
                        "profile_data":self.profile_for(uid) if uid in (self.role,BOT_ROLE_ID) else {"uid":uid}}
                       for uid in dict.fromkeys(request.uid_list)]
            return [self.reply("SC_PROFILE_QUERY_RSP",result=0,query_result_list=entries)]
        if name == "CS_FRIEND_LIST_REQ":
            return [self.reply("SC_FRIEND_LIST_RSP",result=0,friend_list=[{"profile_data":self.profile_for(BOT_ROLE_ID),"is_online":True}])]
        if name == "CS_FRIEND_RELATION_QUERY_REQ":
            if len(request.uid_list)>64:
                return [self.reply("SC_FRIEND_RELATION_QUERY_RSP",result=self.code("ENM_TEXT_PARAM_NOT_VALID"))]
            return [self.reply("SC_FRIEND_RELATION_QUERY_RSP",result=0,relation_list=[
                {"uid":uid,"relation_flags":16 if uid==self.role else 1 if uid==BOT_ROLE_ID else 0,"is_online":uid==BOT_ROLE_ID}
                for uid in dict.fromkeys(request.uid_list) if uid])]
        if name == "CS_CHAT_GET_CONV_LIST":
            return [self.reply("SC_CHAT_GET_CONV_LIST",convs=[self.state.conversation(self.role)] if self.state.conversation_visible(self.role) else [])]
        response = name.replace("CS_","SC_",1)
        if request.peer_role_id != BOT_ROLE_ID:
            return [self.reply(response,result=self.code("ENM_TEXT_CHAT_TARGET_INVALID"),peer_role_id=request.peer_role_id)
                    if name != "CS_CHAT_CREATE_CONV" else self.reply(response,result=self.code("ENM_TEXT_CHAT_TARGET_INVALID"))]
        if name == "CS_CHAT_CREATE_CONV":
            self.state.set_conversation_visible(self.role,True)
            return [self.reply(response,result=0,conv=self.state.conversation(self.role))]
        if name == "CS_CHAT_DEL_CONV":
            self.state.set_conversation_visible(self.role,False)
            return [self.reply(response,result=0,peer_role_id=BOT_ROLE_ID)]
        if name == "CS_CHAT_GET_MSG_LIST":
            messages, more = self.state.messages(self.role,request.from_seq,request.count)
            return [self.reply(response,result=0,peer_role_id=BOT_ROLE_ID,msgs=messages,has_more=more)]
        if name == "CS_CHAT_CLEAR_UNREAD":
            return [self.reply(response,result=0,peer_role_id=BOT_ROLE_ID,last_read_seq=self.state.clear_unread(self.role))]
        if request.msg_type != 1 or not request.content.strip() or len(request.content.encode("utf-8"))>1024:
            return [self.reply(response,result=self.code("ENM_TEXT_CHAT_CONTENT_INVALID"),peer_role_id=BOT_ROLE_ID)]
        self.state.set_conversation_visible(self.role,True)
        outgoing = self.state.add_message(self.role,self.role,BOT_ROLE_ID,request.content)
        replies = [self.reply(response,result=0,peer_role_id=BOT_ROLE_ID,msg=outgoing)]
        try:
            text, notifications = self.command(request.content.strip())
        except ValueError as error:
            text, notifications = str(error), []
        replies.extend(notifications)
        incoming = self.state.add_message(self.role,BOT_ROLE_ID,self.role,text)
        replies.append(self.reply("SC_CHAT_MSG_NTF",msg=incoming))
        return replies

    def command(self, text):
        parts = text.split()
        if not parts or parts[0] == "/help":
            return HELP, []
        if parts == ["/give","all"]:
            changes = self.state.give_all(self.role)
            reason = self.catalog.pool.FindEnumTypeByName("msg.EnmItemReason").values_by_name["ENM_ITEM_CHANGE_GM"].number
            notifications = [self.reply("SC_ITEM_BAG_CHANGE_NTF",reason=reason,items=changes[i:i+128]) for i in range(0,len(changes),128)]
            return f"/give all: {len(changes)} item diperbarui. Maksimal 999 per ID, mengikuti HoldLimit; tersimpan lokal.", notifications
        if len(parts)==3 and parts[0]=="/give":
            if not parts[1].isdigit() or not parts[2].isdigit() or len(parts[1])>10 or len(parts[2])>10:
                raise ValueError("Gunakan /give <item_id> <jumlah>.")
            item = self.state.give(self.role,int(parts[1]),int(parts[2]))
            reason = self.catalog.pool.FindEnumTypeByName("msg.EnmItemReason").values_by_name["ENM_ITEM_CHANGE_GM"].number
            return f"Item {item['item_id']}: jumlah sekarang {item['item_num']}.", [self.reply("SC_ITEM_BAG_CHANGE_NTF",reason=reason,items=[item])]
        if parts == ["/inventory"]:
            return f"Inventori lokal: {len(self.state.items(self.role))} ID item.", []
        if parts[0]=="/quest" and self.quests is not None:
            return self.quests.command(self.role,parts[1:])
        if parts==["/battle"]:
            return "[offline-practice:enter] Mode latihan serangan. Gunakan /battle stop untuk kembali.", []
        if parts==["/battle","stop"]:
            return "[offline-practice:leave] Mode eksplorasi.", []
        return "Qyokala Bot: perintah tidak dikenal. " + HELP, []
