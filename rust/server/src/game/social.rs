use super::economy::{RuleViolation, check, numbers};
use super::*;
use rusqlite::params;
const BOT: i64 = 1;
impl Game {
    fn chat_message(&self, sender: i64, receiver: i64, text: &str) -> Result<Value> {
        check(text.len() <= 65536, "Chat message exceeds bound")?;
        let time = crate::now();
        self.db()?.execute("INSERT INTO offline_chat_message(role,sender,receiver,kind,content,emoji,sent) VALUES(?1,?2,?3,1,?4,0,?5)",params![self.role()?,sender,receiver,text,time])?;
        Ok(
            json!({"seq":self.db()?.last_insert_rowid(),"sender_role_id":sender,"receiver_role_id":receiver,"msg_type":1,"content":text,"emoji_id":0,"send_time":time}),
        )
    }
    fn seed_chat(&self) -> Result<()> {
        if self.db()?.execute(
            "INSERT OR IGNORE INTO offline_chat_conversation(role,peer) VALUES(?1,?2)",
            params![self.role()?, BOT],
        )? == 1
        {
            self.chat_message(
                BOT,
                self.role()?,
                "Qyokala Bot is ready. Type /help or /give all.",
            )?;
        }
        Ok(())
    }
    fn chat_visible(&self, visible: bool) -> Result<()> {
        self.db()?.execute(
            "UPDATE offline_chat_conversation SET visible=?1 WHERE role=?2 AND peer=?3",
            params![i64::from(visible), self.role()?, BOT],
        )?;
        Ok(())
    }
    fn conversation(&self) -> Result<Value> {
        let read = query(
            self.db()?,
            "SELECT read_seq FROM offline_chat_conversation WHERE role=?1 AND peer=?2",
            params![self.role()?, BOT],
        )?
        .first()
        .map_or(0, |r| i(r, "read_seq"));
        let last=query(self.db()?,"SELECT COALESCE(MAX(seq),0) AS seq,COALESCE(MAX(sent),0) AS sent FROM offline_chat_message WHERE role=?1",[self.role()?])?.remove(0);
        Ok(
            json!({"peer_role_id":BOT,"last_recv_seq":i(&last,"seq"),"last_read_seq":read,"last_msg_time":i(&last,"sent")}),
        )
    }
    fn social_profile(&self, id: i64) -> Result<Value> {
        if id == BOT {
            Ok(
                json!({"uid":BOT,"name":b"Qyokala Bot","level":1,"world_level":1,"platform_data":{},"introduction":b"Local server command bot. /help"}),
            )
        } else {
            self.profile_data(false)
        }
    }
    pub(super) fn social(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        if !matches!(
            name,
            "CS_PROFILE_QUERY_REQ"
                | "CS_FRIEND_LIST_REQ"
                | "CS_FRIEND_RELATION_QUERY_REQ"
                | "CS_CHAT_GET_CONV_LIST"
                | "CS_CHAT_CREATE_CONV"
                | "CS_CHAT_DEL_CONV"
                | "CS_CHAT_GET_MSG_LIST"
                | "CS_CHAT_SEND_MSG"
                | "CS_CHAT_CLEAR_UNREAD"
        ) {
            return Ok(None);
        }
        self.seed_chat()?;
        let role = self.role()?;
        let ids = numbers(r, "uid_list");
        if name == "CS_PROFILE_QUERY_REQ" {
            let mut results = Vec::new();
            if ids.len() > 64 {
                return Ok(Some(vec![
                    self.r("SC_PROFILE_QUERY_RSP", json!({"result":self.invalid()?}))?,
                ]));
            }
            for id in ids.into_iter().collect::<std::collections::BTreeSet<_>>() {
                let valid = id == role || id == BOT;
                results.push(json!({"result":if valid{0}else{self.invalid()?},"profile_data":if valid{self.social_profile(id)?}else{json!({"uid":id})}}));
            }
            return Ok(Some(vec![self.r(
                "SC_PROFILE_QUERY_RSP",
                json!({"result":0,"query_result_list":results}),
            )?]));
        }
        if name == "CS_FRIEND_LIST_REQ" {
            return Ok(Some(vec![self.r("SC_FRIEND_LIST_RSP",json!({"result":0,"friend_list":[{"profile_data":self.social_profile(BOT)?,"is_online":true}]}))?]));
        }
        if name == "CS_FRIEND_RELATION_QUERY_REQ" {
            return Ok(Some(vec![self.r("SC_FRIEND_RELATION_QUERY_RSP",if ids.len()>64{json!({"result":self.invalid()?})}else{json!({"result":0,"relation_list":ids.into_iter().filter(|id|*id!=0).collect::<std::collections::BTreeSet<_>>().into_iter().map(|id|json!({"uid":id,"relation_flags":if id==role{16}else if id==BOT{1}else{0}})).collect::<Vec<_>>()})})?]));
        }
        if name == "CS_CHAT_GET_CONV_LIST" {
            let visible = query(
                self.db()?,
                "SELECT visible FROM offline_chat_conversation WHERE role=?1 AND peer=?2",
                params![role, BOT],
            )?
            .first()
            .is_some_and(|r| i(r, "visible") == 1);
            return Ok(Some(vec![self.r(
                "SC_CHAT_GET_CONV_LIST",
                json!({"convs":if visible{vec![self.conversation()?]}else{vec![]}}),
            )?]));
        }
        let response = name.replacen("CS_", "SC_", 1);
        let peer = i(r, "peer_role_id");
        if peer != BOT {
            return Ok(Some(vec![self.r(&response,json!({"result":self.catalog().code("ENM_TEXT_CHAT_TARGET_INVALID")?,"peer_role_id":peer}))?]));
        }
        let out = match name {
            "CS_CHAT_CREATE_CONV" => {
                self.chat_visible(true)?;
                vec![self.r(&response, json!({"result":0,"conv":self.conversation()?}))?]
            }
            "CS_CHAT_DEL_CONV" => {
                self.chat_visible(false)?;
                vec![self.r(&response, json!({"result":0,"peer_role_id":peer}))?]
            }
            "CS_CHAT_GET_MSG_LIST" => {
                let count = if i(r, "count") == 0 {
                    30
                } else {
                    i(r, "count").clamp(1, 100)
                };
                let mut list = query(
                    self.db()?,
                    "SELECT seq,sender AS sender_role_id,receiver AS receiver_role_id,kind AS msg_type,content,emoji AS emoji_id,sent AS send_time FROM offline_chat_message WHERE role=?1 AND (?2=0 OR seq<?2) ORDER BY seq DESC LIMIT ?3",
                    params![role, i(r, "from_seq"), count + 1],
                )?;
                let more = list.len() > count as usize;
                list.truncate(count as usize);
                list.reverse();
                vec![self.r(
                    &response,
                    json!({"result":0,"peer_role_id":peer,"msgs":list,"has_more":more}),
                )?]
            }
            "CS_CHAT_CLEAR_UNREAD" => {
                let last = i(&self.conversation()?, "last_recv_seq");
                self.db()?.execute(
                    "UPDATE offline_chat_conversation SET read_seq=?1 WHERE role=?2 AND peer=?3",
                    params![last, role, BOT],
                )?;
                vec![self.r(
                    &response,
                    json!({"result":0,"peer_role_id":peer,"last_read_seq":last}),
                )?]
            }
            _ => {
                let text = r["content"]
                    .as_str()
                    .map(str::to_owned)
                    .or_else(|| {
                        blob(&r["content"])
                            .ok()
                            .and_then(|v| String::from_utf8(v).ok())
                    })
                    .unwrap_or_default();
                if i(r, "msg_type") != 1 || text.trim().is_empty() || text.len() > 1024 {
                    vec![self.r(&response,json!({"result":self.catalog().code("ENM_TEXT_CHAT_CONTENT_INVALID")?,"peer_role_id":peer}))?]
                } else {
                    self.chat_visible(true)?;
                    let msg = self.chat_message(role, BOT, &text)?;
                    let mut out =
                        vec![self.r(&response, json!({"result":0,"peer_role_id":peer,"msg":msg}))?];
                    let command = self.admin_command(text.trim());
                    let (text, n) = match command {
                        Ok(v) => v,
                        Err(e) if e.downcast_ref::<RuleViolation>().is_some() => {
                            (e.to_string(), vec![])
                        }
                        Err(e) => return Err(e),
                    };
                    out.extend(n);
                    let msg = self.chat_message(BOT, role, &text)?;
                    out.push(self.r("SC_CHAT_MSG_NTF", json!({"msg":msg}))?);
                    out
                }
            }
        };
        Ok(Some(out))
    }
    pub(super) fn admin_command(&self, text: &str) -> Result<(String, Vec<Envelope>)> {
        let parts = text.split_whitespace().collect::<Vec<_>>();
        let reason = self
            .content
            .enum_value("EnmItemReason", "ENM_ITEM_CHANGE_GM")?;
        self.economic_tx(|| match parts.as_slice(){
            ["/level" | "/reputation","max"]=>self.maximize("level"),
            ["/character","max"]=>self.maximize("characters"),
            ["/talent","max"]=>self.maximize("talents"),
            ["/constellation","max"]=>self.maximize("constellations"),
            ["/unlock","all"]=>self.unlock_all(),
            ["/quest",args @ ..]=>self.quest_command(args),
            ["/give",item,count] if *item!="all"=>{let id=super::quest_actions::positive(item)?;let count=super::quest_actions::positive(count)?;Ok((format!("Granted item {id}, quantity {count}; saved locally."),self.grant_assets(&[(id,count)],"gm:give",reason)?))},
            ["/give","all",rest @ ..]=>{let category=rest.first().copied().unwrap_or("all");check(["all","characters","weapons","currency","costumes"].contains(&category)&&rest.len()<=if category=="currency"{2}else{1},"Use /give all [characters|weapons|currency [target]|costumes]")?;let target=if rest.len()==2{super::quest_actions::positive(rest[1])?}else{1_000_000};check((1..=1_000_000).contains(&target),"Currency target outside 1..1000000")?;self.bulk_grant(category,target,reason)},
            ["/wallet"]=>Ok((format!("Wallet: {}",query(self.db()?,"SELECT type,amount FROM qy_wallet WHERE role=?1 ORDER BY type",[self.role()?])?.iter().map(|r|format!("type {} = {}",i(r,"type"),i(r,"amount"))).collect::<Vec<_>>().join(", ")),vec![])),
            ["/inventory"]=>Ok((format!("Local inventory: {} stacks, {} equipment instances, {} motives.",self.db()?.query_row("SELECT COUNT(*) FROM offline_inventory WHERE role=?1 AND count>0",[self.role()?],|r|r.get::<_,i64>(0))?,self.instances(true)?.len(),self.instances(false)?.len()),vec![])),
            ["/gacha","claim"]=>Ok(("Retried delivery from the durable local gacha reserve.".into(),self.deliver_overflow()?)),
            ["/gacha","overflow"]=>Ok((format!("Durable local gacha reserve: {}",self.overflow()?.iter().map(|r|format!("{} x{}",i(r,"item"),i(r,"count"))).collect::<Vec<_>>().join(", ")),vec![])),
            ["/gacha","rules"]=>{let mut pools=self.content.gacha.pools.values().collect::<Vec<_>>();pools.sort_by_key(|p|p.id);let mut lines=vec![format!("PRIVATE-SERVER LOCAL RULES, not official probabilities. SHA-256 {}. Edit server/gacha-private-defaults.json.",self.content.gacha.sha256)];for p in pools {let total=p.rewards.iter().map(|r|u64::from(r.weight)).sum::<u64>();let weights=["r","sr","ssr"].map(|tier|p.rewards.iter().filter(|r|r.tier==tier).map(|r|u64::from(r.weight)).sum::<u64>() as f64*100.0/total as f64);lines.push(format!("Pool {}: cost {}/{}; base R/SR/SSR {:.4}/{:.4}/{:.4}%; SR/SSR hard pity {}/{}; featured guarantee {}; daily limit {}; maximum draws {}.",p.id,p.single_cost,p.ten_cost,weights[0],weights[1],weights[2],p.sr_pity,p.ssr_pity,p.featured_pity,p.daily_limit,p.maximum_draws));}Ok((lines.join("\n"),vec![]))},
            ["/worldskill","points",tree,balance]=>{let tree=super::quest_actions::positive(tree)?;let target=super::quest_actions::nonnegative(balance)?;check(target<=1_000_000&&self.content.domain("menus")["enums"]["WorldSkillTreeType"].as_object().is_some_and(|m|m.values().any(|v|v.as_i64()==Some(tree))),"World skill tree or target invalid")?;self.db()?.execute("INSERT INTO qy_world_skill_tree VALUES(?1,?2,?3) ON CONFLICT(role,tree) DO UPDATE SET points=excluded.points",params![self.role()?,tree,target])?;Ok((format!("Local admin: world skill tree {tree} has {target} remaining points. Authored upgrade prerequisites still apply."),self.world_skills("CS_WORLD_SKILL_TREE_DATA_REQ",&json!({}))?.unwrap()))},
            ["/stamina","max"]=>self.economic_tx(||{self.energy()?;let held:i64=self.db()?.query_row("SELECT stamina FROM qy_energy WHERE role=?1",[self.role()?],|r|r.get(0))?;let maximum=self.energy_constant("MaxStamina")?;let mut n=Vec::new();if held<maximum{self.add_stamina(maximum-held,&mut n)?;}Ok((format!("Local admin: stamina {maximum}/{maximum}."),n))}),
            ["/battle"]=>Ok(("[offline-practice:enter] Attack practice mode. Use /battle stop to return.".into(),vec![])),
            ["/battle","stop"]=>Ok(("[offline-practice:leave] Exploration mode.".into(),vec![])),
            _=>Ok(("Qyokala Rust command bot: /give all [characters|weapons|currency [target]|costumes] | /give <item_id> <quantity> | /wallet | /inventory | /stamina max | /level max | /reputation max | /character max | /talent max | /constellation max | /unlock all | /quest list|start|next | /gacha rules|overflow|claim | /worldskill points <tree> <balance> | /battle [stop]. Admin changes affect this local account only.".into(),vec![]))
        })
    }
    fn bulk_grant(
        &self,
        category: &str,
        target: i64,
        reason: i32,
    ) -> Result<(String, Vec<Envelope>)> {
        self.economic_tx(||{
        let mut changes=Vec::new();let mut updated=0usize;let mut gated=0usize;let mut definitions=self.content.table("catalog","p_itemtable").iter().collect::<Vec<_>>();definitions.sort_by_key(|r|i(r,"ID"));
        for d in definitions{let id=i(d,"ID");let effect=i(d,"UseType");let included=match category{"characters"=>effect==self.effect("AddCharacter")&&flag(d,"AutoUse"),"weapons"=>[self.effect("AddEquipment"),self.effect("AddMotive")].contains(&effect),"currency"=>self.content.currency(id).is_some(),"costumes"=>[self.effect("AddCharacterSkin"),self.effect("AddVehicleSkin")].contains(&effect),_=>true};if !included{continue}
if !self.supports_item(id){gated+=1;continue}
            let parameter=numbers(d,"Param").first().copied().unwrap_or(0);let amount=if self.content.currency(id).is_some(){(target.min(i(d,"HoldLimit"))-self.owned(id)?).max(0)}else if ["AddEquipment","AddMotive","AddHeadIcon","AddHeadFrame","AddTitle","AddProfileDecoration","AddCharacterSkin","AddVehicleSkin","ConvertFurniture","AddSilverCreature"].iter().any(|name|self.effect(name)==effect)||effect==self.effect("OpenBookUI")||effect==self.effect("AddCharacter")&&flag(d,"AutoUse"){i64::from(self.owned(id)?==0)}else if effect==self.effect("UnlockComposeRecipe")&&flag(d,"AutoUse"){i64::from(query(self.db()?,"SELECT 1 AS present FROM qy_recipe WHERE role=?1 AND recipe=?2",params![self.role()?,parameter])?.is_empty())}else if flag(d,"AutoUse")&&effect!=0{gated+=1;continue}else{(999.min(i(d,"HoldLimit"))-self.stack(id)?).max(0)};
            if amount>0{changes.extend(self.grant_assets(&[(id,amount)],"gm:give-all",reason)?);updated+=1;}
        }
        if ["all","costumes"].contains(&category){let mut skins=Vec::new();for s in rows(&self.content.systems["tables"],"p_motiveskintable"){if self.content.row("economy","p_motivetable",i(s,"MotiveID")).is_some()&&self.unlock("motive_skin",i(s,"ID"))?{skins.push(i(s,"ID"));}}
if !skins.is_empty(){changes.push(self.r("SC_MOTIVE_SKIN_UNLOCK_NTF",json!({"unlocked_skin_ids":skins}))?);}}
        Ok((format!("Local admin /give all {category}: {updated} item IDs updated; {gated} automatic or unavailable effects gated. Currency target {target} per type; materials target 999, capped by authored holding limits. Quest completion is unchanged."),self.batch(changes)?))
    })
    }
}
