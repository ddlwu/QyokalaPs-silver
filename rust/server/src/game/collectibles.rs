use super::*;
use rusqlite::params;
const COSMETICS: [(&str, &str, &str); 4] = [
    ("head_icon", "p_headicontable", "unlocked_head_icon_list"),
    ("head_frame", "p_headframetable", "unlocked_head_frame_list"),
    ("title", "p_titletable", "unlocked_title_list"),
    (
        "decoration",
        "p_profiledecorationtable",
        "unlocked_decoration_list",
    ),
];
impl Game {
    fn creatures(&self) -> Result<Vec<Value>> {
        query(
            self.db()?,
            "SELECT uid AS uniq_id,template AS silver_creature_id,level FROM qy_silver_creature WHERE role=?1 ORDER BY uid",
            [self.role()?],
        )
    }
    fn active_creature(&self) -> Result<i64> {
        let b = self.feature_bytes(&format!("silver_creature_active_{}", self.role()?))?;
        if b.is_empty() {
            return Ok(0);
        }
        ensure!(
            b.len() <= 20 && b.iter().all(u8::is_ascii_digit),
            "Stored creature ID malformed"
        );
        let uid = std::str::from_utf8(&b)?.parse::<i64>()?;
        ensure!(
            uid > 0 && self.creatures()?.iter().any(|r| i(r, "uniq_id") == uid),
            "Stored creature selection unavailable"
        );
        Ok(uid)
    }
    pub(super) fn profile_data(&self, full: bool) -> Result<Value> {
        let p = query(
            self.db()?,
            "SELECT name FROM qy_player WHERE id=?1",
            [self.role()?],
        )?
        .remove(0);
        let level = self.level()?;
        let mut v = json!({"uid":self.role()?,"name":p["name"],"gender":self.content.enum_value("EnmGender","ENM_GENDER_MALE")?,"platform_data":{},"level":i(&level,"team_level"),"world_level":i(&level,"world_level_max")});
        for (kind, _, _) in COSMETICS {
            let b = self.feature_bytes(&format!("profile_{}_{kind}", self.role()?))?;
            if b.is_empty() {
                continue;
            }
            ensure!(
                b.len() <= 10 && b.iter().all(u8::is_ascii_digit),
                "Stored profile decoration malformed"
            );
            let id = std::str::from_utf8(&b)?.parse::<i64>()?;
            ensure!(
                (0..=i64::from(i32::MAX)).contains(&id)
                    && (id == 0 || self.has_unlock(kind, id)?),
                "Stored profile decoration not owned"
            );
            v[format!("{kind}_id")] = json!(id);
        }
        let intro = self.feature_bytes(&format!("profile_{}_introduction", self.role()?))?;
        if !intro.is_empty() {
            v["introduction"] = json!(intro);
        }
        if full {
            v["character_unlock_count"] = json!(self.characters()?.len());
            v["motive_unlock_count"] = json!(
                self.instances(false)?
                    .iter()
                    .map(|r| i(r, "motive_id"))
                    .collect::<HashSet<_>>()
                    .len()
            );
        }
        Ok(v)
    }
    pub(super) fn collectibles(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        let role = self.role()?;
        let out=match name{
        "CS_FURNITURE_GET_INVENTORY_REQ"=>vec![self.r("SC_FURNITURE_GET_INVENTORY_RSP",json!({"result":0,"inventory":query(self.db()?,"SELECT id AS furniture_id,count,0 AS used_count FROM qy_furniture WHERE role=?1 AND count>0 ORDER BY id",[role])?}))?],
        "CS_FURNITURE_SAVE_HOUSE_PLACEMENT_REQ"=>vec![self.r("SC_FURNITURE_SAVE_HOUSE_PLACEMENT_RSP",json!({"result":self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?}))?],
        "CS_SILVER_CREATURE_REQ"=>vec![self.r("SC_SILVER_CREATURE_RSP",json!({"result":0,"silver_creature_info_list":self.creatures()?,"in_battle_uniq_id":self.active_creature()?,"institute_info":{}}))?],
        "CS_REQ_SILVER_CREATURE_IN_BATTLE"=>{let uid=i(r,"uniq_id");let valid=uid>0&&self.creatures()?.iter().any(|r|i(r,"uniq_id")==uid);if valid{self.set_feature_bytes(&format!("silver_creature_active_{role}"),uid.to_string().as_bytes())?;}vec![self.r("SC_RES_SILVER_CREATURE_IN_BATTLE_RESULT",json!({"result":if valid{0}else{self.invalid()?},"uniq_id":uid}))?]},
        "CS_REQ_SILVER_CREATURE_LEAVE_BATTLE"=>{let uid=self.active_creature()?;self.db()?.execute("DELETE FROM local_feature_setting WHERE name=?1",[format!("silver_creature_active_{role}")])?;vec![self.r("SC_RES_SILVER_CREATURE_LEAVE_BATTLE_RESULT",json!({"result":0,"uniq_id":uid}))?]},
        "CS_PROFILE_FULL_DATA_REQ"=>{let mut v=json!({"result":0,"profile_data":self.profile_data(true)?});for (kind,_,field) in COSMETICS{v[field]=json!(self.unlocks(kind)?);}vec![self.r("SC_PROFILE_FULL_DATA_RSP",v)?]},
        "CS_PROFILE_CHANGE_HEAD_ICON_REQ"|"CS_PROFILE_CHANGE_HEAD_FRAME_REQ"|"CS_PROFILE_CHANGE_TITLE_REQ"|"CS_PROFILE_CHANGE_DECORATION_REQ"=>{let (kind,table,_)=match name{"CS_PROFILE_CHANGE_HEAD_ICON_REQ"=>COSMETICS[0],"CS_PROFILE_CHANGE_HEAD_FRAME_REQ"=>COSMETICS[1],"CS_PROFILE_CHANGE_TITLE_REQ"=>COSMETICS[2],_=>COSMETICS[3]};let field=format!("{kind}_id");let id=i(r,&field);let valid=id==0||self.content.row("collectibles",table,id).is_some()&&self.has_unlock(kind,id)?;if valid{self.set_feature_bytes(&format!("profile_{role}_{kind}"),id.to_string().as_bytes())?;}vec![self.r(&name.replacen("CS_","SC_",1).replace("_REQ","_RSP"),json!({"result":if valid{0}else{self.invalid()?},field:id}))?]},
        "CS_PROFILE_INTRODUCTION_REQ"=>{let text=blob(&r["introduction"])?;let valid=text.len()<=500;if valid{self.set_feature_bytes(&format!("profile_{role}_introduction"),&text)?;}vec![self.r("SC_PROFILE_INTRODUCTION_RSP",json!({"result":if valid{0}else{self.invalid()?},"introduction":if valid{text}else{vec![]}}))?]},
        "CS_URBAN_MEMORY_READ_BOOK_REQUEST"=>{let book=i(r,"book_item_id");let item=self.content.row("collectibles","c_collectionbookcontenttable",book).map_or(book,|r|i(r,"ItemID"));let valid=self.content.table("collectibles","c_collectionbookcontenttable").iter().any(|r|i(r,"ItemID")==item)&&self.stack(item)?>0;if valid{self.db()?.execute("INSERT OR IGNORE INTO qy_book_read VALUES(?1,?2)",params![role,item])?;}vec![self.r("SC_URBAN_MEMORY_READ_BOOK_RESPONSE",json!({"result":if valid{0}else{self.invalid()?},"book_item_id":book}))?]},
        "CS_CHARACTER_CHANGE_SKIN_REQ"=>{let uid=i(r,"inst_id");let mut selected=i(r,"skin_id");let chars=self.characters()?;let c=chars.iter().find(|c|i(c,"inst_id")==uid);let default=c.is_some_and(|c|selected==0||self.content.row("catalog","p_charactertable",i(c,"character_id")).is_some_and(|d|i(d,"DefaultSkinID")==selected));let unlocked=c.is_some_and(|c|self.content.row("collectibles","p_characterskintable",selected).is_some_and(|r|i(r,"CharacterID")==i(c,"character_id")))&&self.has_unlock("character_skin",selected)?;
            if c.is_some()&&(default||unlocked){if default{selected=0;}self.db()?.execute("INSERT INTO qy_character_skin VALUES(?1,?2) ON CONFLICT(instance) DO UPDATE SET skin=excluded.skin",params![uid,selected])?;let mut out=vec![self.r("SC_CHARACTER_CHANGE_SKIN_RSP",json!({"result":0,"inst_id":uid,"skin_id":selected}))?];out.extend(self.character_changes(&[uid])?);out}else{vec![self.r("SC_CHARACTER_CHANGE_SKIN_RSP",json!({"result":self.invalid()?,"inst_id":uid,"skin_id":selected}))?]}},
        _=>return Ok(None)};
        Ok(Some(out))
    }
}
