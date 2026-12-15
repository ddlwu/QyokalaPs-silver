use super::*;
use rusqlite::params;

#[derive(Debug)]
pub struct RuleViolation(pub String);
impl std::fmt::Display for RuleViolation {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(&self.0)
    }
}
impl std::error::Error for RuleViolation {}
pub(super) fn check(condition: bool, message: &str) -> Result<()> {
    if condition {
        Ok(())
    } else {
        Err(RuleViolation(message.to_owned()).into())
    }
}
pub(super) fn numbers(v: &Value, key: &str) -> Vec<i64> {
    rows(v, key).iter().filter_map(Value::as_i64).collect()
}
impl Game {
    pub(super) fn initialize_economy(&self) -> Result<()> {
        self.economic_tx(||{
        self.db()?.execute("INSERT OR IGNORE INTO qy_progression(role) VALUES(?1)",[self.role()?])?;
        for (kind,table) in [("head_icon","p_headicontable"),("head_frame","p_headframetable"),("title","p_titletable"),("decoration","p_profiledecorationtable")]{for r in self.content.table("collectibles",table).iter().filter(|r|flag(r,"DefaultUnlock")){self.unlock(kind,i(r,"ID"))?;}}
        let mut groups:HashMap<i64,Vec<i64>>=HashMap::new();for row in self.content.table("catalog","p_itemtable"){if let Some(kind)=self.content.currency(i(row,"ID")){groups.entry(kind).or_default().push(i(row,"ID"));}}
        for (kind,items) in groups{let money=self.content.table("economy","p_moneytable").iter().find(|r|i(r,"MoneyType")==kind).context("Currency definition missing")?;let limit=i(self.content.item(i(money,"ItemID")).context("Currency item missing")?,"HoldLimit");let mut largest=self.balance(kind)?;for &item in &items{ensure!(i(self.content.item(item).unwrap(),"HoldLimit")==limit,"Currency alias limits differ");largest=largest.max(self.stack(item)?);}ensure!(largest<=limit,"Stored currency exceeds holding limit");self.db()?.execute("INSERT INTO qy_wallet VALUES(?1,?2,?3) ON CONFLICT(role,type) DO UPDATE SET amount=excluded.amount",params![self.role()?,kind,largest])?;for item in items{self.db()?.execute("DELETE FROM offline_inventory WHERE role=?1 AND item=?2",params![self.role()?,item])?;}}
        Ok(())
    })
    }
    pub(super) fn economic_tx<T>(&self, operation: impl FnOnce() -> Result<T>) -> Result<T> {
        self.db()?.execute_batch("SAVEPOINT economic_operation")?;
        match operation() {
            Ok(result) => {
                self.db()?.execute_batch("RELEASE economic_operation")?;
                Ok(result)
            }
            Err(error) => {
                self.db()?
                    .execute_batch("ROLLBACK TO economic_operation; RELEASE economic_operation")?;
                Err(error)
            }
        }
    }
    pub(super) fn effect(&self, name: &str) -> i64 {
        self.content.effect(name)
    }
    pub(super) fn stack(&self, item: i64) -> Result<i64> {
        Ok(query(
            self.db()?,
            "SELECT count FROM offline_inventory WHERE role=?1 AND item=?2",
            params![self.role()?, item],
        )?
        .first()
        .map_or(0, |r| i(r, "count")))
    }
    pub(super) fn balance(&self, kind: i64) -> Result<i64> {
        Ok(query(
            self.db()?,
            "SELECT amount FROM qy_wallet WHERE role=?1 AND type=?2",
            params![self.role()?, kind],
        )?
        .first()
        .map_or(0, |r| i(r, "amount")))
    }
    pub(super) fn unlocks(&self, kind: &str) -> Result<Vec<i64>> {
        Ok(query(
            self.db()?,
            "SELECT id FROM qy_unlock WHERE role=?1 AND kind=?2 ORDER BY id",
            params![self.role()?, kind],
        )?
        .iter()
        .map(|r| i(r, "id"))
        .collect())
    }
    fn cosmetic(&self, use_type: i64) -> Option<(&'static str, &'static str, &'static str)> {
        [
            (
                "AddHeadIcon",
                "head_icon",
                "SC_PROFILE_HEAD_ICON_UNLOCK_NTF",
                "unlocked_head_icon_list",
            ),
            (
                "AddHeadFrame",
                "head_frame",
                "SC_PROFILE_HEAD_FRAME_UNLOCK_NTF",
                "unlocked_head_frame_list",
            ),
            (
                "AddTitle",
                "title",
                "SC_PROFILE_TITLE_UNLOCK_NTF",
                "unlocked_title_list",
            ),
            (
                "AddProfileDecoration",
                "decoration",
                "SC_PROFILE_DECORATION_UNLOCK_NTF",
                "unlocked_decoration_list",
            ),
        ]
        .into_iter()
        .find(|(effect, _, _, _)| self.effect(effect) == use_type)
        .map(|(_, kind, command, field)| (kind, command, field))
    }
    pub(super) fn owned(&self, item: i64) -> Result<i64> {
        let Some(d) = self.content.item(item) else {
            return Ok(0);
        };
        if let Some(kind) = self.content.currency(item) {
            return self.balance(kind);
        }
        let use_type = i(d, "UseType");
        let parameter = numbers(d, "Param").first().copied().unwrap_or(0);
        let table = if use_type == self.effect("AddCharacter") {
            Some(("qy_character", "character"))
        } else if use_type == self.effect("AddEquipment") {
            Some(("qy_equipment", "template"))
        } else if use_type == self.effect("AddMotive") {
            Some(("qy_motive", "template"))
        } else if use_type == self.effect("AddSilverCreature") {
            Some(("qy_silver_creature", "template"))
        } else {
            None
        };
        if let Some((table, column)) = table {
            return Ok(self.db()?.query_row(
                &format!("SELECT COUNT(*) FROM {table} WHERE role=?1 AND {column}=?2"),
                params![self.role()?, parameter],
                |r| r.get(0),
            )?);
        }
        if let Some((kind, _, _)) = self.cosmetic(use_type) {
            return Ok(i64::from(self.unlocks(kind)?.contains(&parameter)));
        }
        for (effect, kind) in [
            ("AddCharacterSkin", "character_skin"),
            ("AddVehicleSkin", "vehicle_skin"),
        ] {
            if use_type == self.effect(effect) {
                return Ok(i64::from(self.unlocks(kind)?.contains(&parameter)));
            }
        }
        if use_type == self.effect("ConvertFurniture") {
            return Ok(query(
                self.db()?,
                "SELECT count FROM qy_furniture WHERE role=?1 AND id=?2",
                params![self.role()?, parameter],
            )?
            .first()
            .map_or(0, |r| i(r, "count")));
        }
        if use_type == self.effect("AddStamina") && flag(d, "AutoUse") {
            self.energy()?;
            return Ok(self.db()?.query_row(
                "SELECT stamina FROM qy_energy WHERE role=?1",
                [self.role()?],
                |r| r.get(0),
            )?);
        }
        self.stack(item)
    }
    pub(super) fn asset_audit(
        &self,
        source: &str,
        item: i64,
        delta: i64,
        resulting: i64,
    ) -> Result<()> {
        self.db()?.execute("INSERT INTO qy_asset_audit(role,source,item,delta,resulting,created) VALUES(?1,?2,?3,?4,?5,?6)",params![self.role()?,source,item,delta,resulting,crate::now()*1000])?;
        Ok(())
    }
    pub(super) fn fixed_drop(&self, id: i64) -> Result<Vec<(i64, i64)>> {
        let row = self
            .content
            .row("economy", "p_droptable_system", id)
            .or_else(|| self.content.row("economy", "p_droptable_mono", id));
        check(row.is_some(), "Fixed reward definition is missing")?;
        let row = row.unwrap();
        check(
            rows(row, "SubDrops").is_empty()
                && !rows(row, "FixedDrop").is_empty()
                && rows(row, "FixedDrop").len() <= 256,
            "Random or nested drop rules are unavailable",
        )?;
        rows(row, "FixedDrop")
            .iter()
            .map(|v| {
                let value = v.as_str().context("Invalid reward encoding")?;
                let (item, count) = value.split_once('=').context("Invalid fixed reward")?;
                check(
                    [item, count].iter().all(|s| {
                        !s.is_empty() && s.len() <= 10 && s.bytes().all(|b| b.is_ascii_digit())
                    }),
                    "Invalid fixed reward numbers",
                )?;
                let pair = (item.parse::<i64>()?, count.parse::<i64>()?);
                check(
                    (1..=i64::from(u32::MAX)).contains(&pair.0)
                        && (1..=i64::from(u32::MAX)).contains(&pair.1),
                    "Reward number out of range",
                )?;
                Ok(pair)
            })
            .collect()
    }
    pub(super) fn supports_item(&self, item: i64) -> bool {
        self.item_support(item, &mut HashSet::new(), 0).is_ok()
    }
    fn item_support(&self, item: i64, chain: &mut HashSet<i64>, depth: usize) -> Result<()> {
        check(depth <= 12, "Reward graph depth exceeds bound")?;
        let d = self
            .content
            .item(item)
            .ok_or_else(|| RuleViolation("Unknown item".to_owned()))?;
        check(
            !flag(d, "ExpireTimeType")
                && i(d, "TimeLimitType") == 0
                && (1..=i64::from(u32::MAX)).contains(&i(d, "HoldLimit")),
            "Expiration or holding-limit rules unavailable",
        )?;
        if self.content.currency(item).is_some() {
            return Ok(());
        }
        let u = i(d, "UseType");
        let args = numbers(d, "Param");
        let id = args.first().copied().unwrap_or(0);
        if u == self.effect("AddStamina") {
            return check(
                args.len() == 1 && (1..=9999).contains(&id),
                "Invalid stamina item",
            );
        }
        for (effect, source, tables) in [
            (
                "AddEquipment",
                "economy",
                vec!["p_mainequipmenttable", "p_subequipmenttable"],
            ),
            ("AddMotive", "economy", vec!["p_motivetable"]),
            (
                "ConvertFurniture",
                "collectibles",
                vec!["p_homedecorationitemtable"],
            ),
            (
                "AddSilverCreature",
                "collectibles",
                vec!["p_silvercreaturegrowthtable"],
            ),
            (
                "AddVehicleSkin",
                "world_mechanics",
                vec!["p_vehicleskintable"],
            ),
        ] {
            if u == self.effect(effect) {
                return check(
                    tables
                        .iter()
                        .any(|t| self.content.row(source, t, id).is_some()),
                    "Item template is unavailable",
                );
            }
        }
        if let Some((kind, _, _)) = self.cosmetic(u) {
            let table = match kind {
                "head_icon" => "p_headicontable",
                "head_frame" => "p_headframetable",
                "title" => "p_titletable",
                _ => "p_profiledecorationtable",
            };
            return check(
                self.content.row("collectibles", table, id).is_some(),
                "Cosmetic template is unavailable",
            );
        }
        if u == self.effect("AddCharacterSkin") {
            let skin = self
                .content
                .row("collectibles", "p_characterskintable", id)
                .ok_or_else(|| RuleViolation("Character skin is unavailable".into()))?;
            check(i(skin, "UnlockItemID") == item, "Skin item mapping differs")?;
            for item in numbers(skin, "UnlockGainItems") {
                self.item_support(item, chain, depth + 1)?;
            }
            return Ok(());
        }
        if u == self.effect("OpenBookUI")
            && self
                .content
                .table("collectibles", "c_collectionbookcontenttable")
                .iter()
                .any(|r| i(r, "ItemID") == item)
        {
            return Ok(());
        }
        if !flag(d, "AutoUse") || u == 0 || u == self.effect("AddTeamExp") {
            return Ok(());
        }
        if u == self.effect("AddCharacter") {
            let character = self
                .content
                .row("catalog", "p_charactertable", id)
                .ok_or_else(|| RuleViolation("Character unavailable".into()))?;
            self.content
                .attributes
                .build((id, 1, 0), &[], 0, &[], None)?;
            for item in numbers(character, "UnlockGainItems") {
                self.item_support(item, chain, depth + 1)?;
            }
            return Ok(());
        }
        if u == self.effect("UnlockComposeRecipe") {
            return check(
                self.content
                    .row("economy", "p_itemcomposerecipetable", id)
                    .is_some(),
                "Recipe unavailable",
            );
        }
        if u == self.effect("AddDrop") {
            check(chain.insert(id), "Cyclic reward graph")?;
            for (item, _) in self.fixed_drop(id)? {
                self.item_support(item, chain, depth + 1)?;
            }
            chain.remove(&id);
            return Ok(());
        }
        Err(RuleViolation(format!("Automatic item effect {u} is unavailable")).into())
    }
    pub fn grant_assets(
        &self,
        items: &[(i64, i64)],
        source: &str,
        reason: i32,
    ) -> Result<Vec<Envelope>> {
        check(
            items.len() <= 128 && !source.is_empty() && source.len() <= 120,
            "Asset operation exceeds bound",
        )?;
        self.economic_tx(|| {
            let mut changes = Vec::new();
            for &(item, count) in items {
                check(
                    (1..=1_000_000).contains(&count),
                    "Asset quantity outside bound",
                )?;
                self.grant_core(
                    item,
                    count,
                    source,
                    reason,
                    &mut changes,
                    &mut HashSet::new(),
                    0,
                )?;
            }
            self.batch(changes)
        })
    }
    #[expect(
        clippy::too_many_arguments,
        reason = "Recursive grant expansion keeps source, audit reason and bounded graph state together"
    )]
    fn grant_core(
        &self,
        item: i64,
        count: i64,
        source: &str,
        reason: i32,
        changes: &mut Vec<Envelope>,
        chain: &mut HashSet<i64>,
        depth: usize,
    ) -> Result<()> {
        check(
            (1..=1_000_000).contains(&count),
            "Expanded reward quantity outside bound",
        )?;
        check(
            depth <= 12 && changes.len() <= 8192,
            "Reward expansion exceeds bound",
        )?;
        self.item_support(item, &mut HashSet::new(), 0)?;
        let d = self
            .content
            .item(item)
            .context("Validated item disappeared")?;
        let u = i(d, "UseType");
        let id = numbers(d, "Param").first().copied().unwrap_or(0);
        let role = self.role()?;
        if let Some(kind) = self.content.currency(item) {
            let held = self.balance(kind)?;
            let limit = i(d, "HoldLimit");
            check(
                held <= limit && count <= limit - held,
                "Currency holding limit exceeded",
            )?;
            self.db()?.execute("INSERT INTO qy_wallet VALUES(?1,?2,?3) ON CONFLICT(role,type) DO UPDATE SET amount=excluded.amount",params![role,kind,held+count])?;
            self.asset_audit(source, item, count, held + count)?;
            changes.push(self.r(
                "SC_MONEY_UPDATE",
                json!({"result":0,"type":kind,"amount":held+count}),
            )?);
            return Ok(());
        }
        if u == self.effect("AddStamina") && flag(d, "AutoUse") {
            let amount = id.checked_mul(count).context("Stamina amount overflow")?;
            self.add_stamina(amount, changes)?;
            self.asset_audit(source, item, count, self.owned(item)?)?;
            return Ok(());
        }
        if u == self.effect("AddEquipment") || u == self.effect("AddMotive") {
            check(count <= 128, "Instance grant exceeds bound")?;
            let equipment = u == self.effect("AddEquipment");
            let table = if equipment {
                "qy_equipment"
            } else {
                "qy_motive"
            };
            let held: i64 = self.db()?.query_row(
                &format!("SELECT COUNT(*) FROM {table} WHERE role=?1"),
                [role],
                |r| r.get(0),
            )?;
            check(held <= 20000 - count, "Instance inventory limit exceeded")?;
            let mut added = Vec::new();
            for _ in 0..count {
                let mut data = if equipment {
                    let main = self
                        .content
                        .row("economy", "p_mainequipmenttable", id)
                        .is_some();
                    let mut data =
                        json!({"tid":id,"refine_level_array":if main{vec![0;5]}else{vec![]}});
                    if main {
                        data["enchant_data"] = json!({"slots":vec![json!({"id":0,"level":0});4]});
                    }
                    data
                } else {
                    json!({"motive_id":id,"level":1,"refine":1,"claim_time":crate::now()*1000})
                };
                let bytes = self.catalog().encode(
                    if equipment {
                        "msg.CmdEquipmentData"
                    } else {
                        "msg.CmdMotiveData"
                    },
                    &data,
                )?;
                self.db()?.execute(
                    &format!("INSERT INTO {table}(role,template,data) VALUES(?1,?2,?3)"),
                    params![role, id, bytes],
                )?;
                data[if equipment { "uid" } else { "motive_uniq_id" }] =
                    json!(self.db()?.last_insert_rowid());
                added.push(data);
            }
            self.db()?.execute(
                "DELETE FROM offline_inventory WHERE role=?1 AND item=?2",
                params![role, item],
            )?;
            self.asset_audit(source, item, count, self.owned(item)?)?;
            changes.push(if equipment {
                self.r("SC_EQUIPMENT_ADD_NTF", json!({"data":added}))?
            } else {
                self.r(
                    "SC_MOTIVE_ADD_NTF",
                    json!({"reason":reason,"motive_elems":added}),
                )?
            });
            return Ok(());
        }
        if u == self.effect("ConvertFurniture") {
            let held = self.owned(item)?;
            check(
                count <= i(d, "HoldLimit") - held,
                "Furniture holding limit exceeded",
            )?;
            self.db()?.execute("INSERT INTO qy_furniture VALUES(?1,?2,?3) ON CONFLICT(role,id) DO UPDATE SET count=excluded.count",params![role,id,held+count])?;
            self.db()?.execute(
                "DELETE FROM offline_inventory WHERE role=?1 AND item=?2",
                params![role, item],
            )?;
            self.asset_audit(source, item, count, held + count)?;
            changes.push(self.r(
                "SC_FURNITURE_INVENTORY_NTF",
                json!({"inventory":[{"furniture_id":id,"count":held+count,"used_count":0}]}),
            )?);
            return Ok(());
        }
        if u == self.effect("AddSilverCreature") {
            let template = self
                .content
                .row("collectibles", "p_silvercreaturegrowthtable", id)
                .context("Creature disappeared")?;
            let limit = self
                .content
                .table("catalog", "p_itemtable")
                .iter()
                .filter(|r| i(r, "UseType") == u && numbers(r, "Param").first() == Some(&id))
                .map(|r| i(r, "HoldLimit"))
                .min()
                .context("Creature limit missing")?;
            check(
                count <= 128 && count <= limit - self.owned(item)?,
                "Creature holding limit exceeded",
            )?;
            let mut added = Vec::new();
            for _ in 0..count {
                self.db()?.execute(
                    "INSERT INTO qy_silver_creature(role,template,level) VALUES(?1,?2,?3)",
                    params![role, id, i(template, "Level")],
                )?;
                added.push(json!({"silver_creature_id":id,"uniq_id":self.db()?.last_insert_rowid(),"level":i(template,"Level")}));
            }
            self.asset_audit(source, item, count, self.owned(item)?)?;
            self.db()?.execute(
                "DELETE FROM offline_inventory WHERE role=?1 AND item=?2",
                params![role, item],
            )?;
            changes.push(self.r("SC_SILVER_CREATURE_ADD_NTF", json!({"add_list":added}))?);
            return Ok(());
        }
        if u == self.effect("AddVehicleSkin") {
            check(count == 1, "Vehicle skin quantity must be one")?;
            let template = i(
                self.content
                    .row("world_mechanics", "p_vehicleskintable", id)
                    .context("Vehicle skin missing")?,
                "VehicleType",
            );
            let fresh = !self.unlocks("vehicle_skin")?.contains(&id);
            self.db()?.execute(
                "DELETE FROM offline_inventory WHERE role=?1 AND item=?2",
                params![role, item],
            )?;
            if fresh {
                let added = self.db()?.execute(
                    "INSERT OR IGNORE INTO qy_vehicle(role,template) VALUES(?1,?2)",
                    params![role, template],
                )?;
                let uid: i64 = self.db()?.query_row(
                    "SELECT uid FROM qy_vehicle WHERE role=?1 AND template=?2",
                    params![role, template],
                    |r| r.get(0),
                )?;
                self.db()?.execute(
                    "INSERT INTO qy_unlock VALUES(?1,'vehicle_skin',?2)",
                    params![role, id],
                )?;
                changes.push(if added==1{self.r("SC_VEHICLE_ADD_NOTIFY",json!({"new_one":{"uid":uid,"id":template,"skin_ids":[id]},"reason":reason}))?}else{self.r("SC_VEHICLE_SKIN_ADD_NOTIFY",json!({"uid":uid,"new_skin_id":id,"reason":reason}))?});
            }
            self.asset_audit(source, item, i64::from(fresh), 1)?;
            return Ok(());
        }
        if self.cosmetic(u).is_some() || u == self.effect("AddCharacterSkin") {
            check(count == 1, "Permanent unlock quantity must be one")?;
            let (kind, command, field) = self.cosmetic(u).unwrap_or((
                "character_skin",
                "SC_CHARACTER_SKIN_UNLOCK_NTF",
                "unlocked_skin_ids",
            ));
            let fresh = self.db()?.execute(
                "INSERT OR IGNORE INTO qy_unlock VALUES(?1,?2,?3)",
                params![role, kind, id],
            )? == 1;
            self.db()?.execute(
                "DELETE FROM offline_inventory WHERE role=?1 AND item=?2",
                params![role, item],
            )?;
            self.asset_audit(source, item, i64::from(fresh), 1)?;
            if fresh {
                let mut fields = json!({});
                fields[field] = json!([id]);
                changes.push(self.r(command, fields)?);
                if kind == "character_skin" {
                    for extra in numbers(
                        self.content
                            .row("collectibles", "p_characterskintable", id)
                            .context("Skin missing")?,
                        "UnlockGainItems",
                    ) {
                        self.grant_core(extra, 1, source, reason, changes, chain, depth + 1)?;
                    }
                }
            }
            return Ok(());
        }
        if flag(d, "AutoUse") && u == self.effect("AddDrop") {
            check(chain.insert(id), "Cyclic reward graph")?;
            for (item, amount) in self.fixed_drop(id)? {
                self.grant_core(
                    item,
                    amount
                        .checked_mul(count)
                        .context("Drop multiplication overflow")?,
                    source,
                    reason,
                    changes,
                    chain,
                    depth + 1,
                )?;
            }
            chain.remove(&id);
            return Ok(());
        }
        if flag(d, "AutoUse") && u == self.effect("AddCharacter") {
            check(
                count == 1 && self.owned(item)? == 0,
                "Character already owned or quantity invalid",
            )?;
            self.db()?.execute(
                "INSERT INTO qy_character(role,character,level) VALUES(?1,?2,1)",
                params![role, id],
            )?;
            let instance = self.db()?.last_insert_rowid();
            changes.push(self.r(
                "SC_NTF_CHARACTER_UPDATE",
                json!({"characters":[{"inst_id":instance,"character_id":id,"level":1}]}),
            )?);
            for extra in numbers(
                self.content
                    .row("catalog", "p_charactertable", id)
                    .context("Character missing")?,
                "UnlockGainItems",
            ) {
                self.grant_core(extra, 1, source, reason, changes, chain, depth + 1)?;
            }
            self.asset_audit(source, item, 1, 1)?;
            return Ok(());
        }
        if flag(d, "AutoUse") && u == self.effect("UnlockComposeRecipe") {
            check(count == 1, "Recipe quantity invalid")?;
            if self.db()?.execute(
                "INSERT OR IGNORE INTO qy_recipe VALUES(?1,?2)",
                params![role, id],
            )? == 1
            {
                changes.push(self.r("SC_COMPOSE_RECIPE_UNLOCK_NTF", json!({"recipe_id":id}))?);
            }
            return Ok(());
        }
        if flag(d, "AutoUse") && u == self.effect("AddTeamExp") {
            self.add_team_experience(count, changes)?;
            self.asset_audit(source, item, count, i(&self.level()?, "team_exp"))?;
            return Ok(());
        }
        if u == self.effect("OpenBookUI") && i(d, "HoldLimit") == 1 && self.stack(item)? == 1 {
            check(count == 1, "Book quantity invalid")?;
            self.asset_audit(source, item, 0, 1)?;
            return Ok(());
        }
        let held = self.stack(item)?;
        check(
            held <= i(d, "HoldLimit") && count <= i(d, "HoldLimit") - held,
            "Item holding limit exceeded",
        )?;
        self.db()?.execute("INSERT INTO offline_inventory VALUES(?1,?2,?3) ON CONFLICT(role,item) DO UPDATE SET count=excluded.count",params![role,item,held+count])?;
        self.asset_audit(source, item, count, held + count)?;
        changes.push(self.r("SC_ITEM_BAG_CHANGE_NTF",json!({"reason":reason,"items":[{"item_id":item,"item_num":held+count,"is_new":held==0}]}))?);
        Ok(())
    }
    fn add_team_experience(&self, amount: i64, changes: &mut Vec<Envelope>) -> Result<()> {
        let before = self.level()?;
        let mut level = i(&before, "team_level");
        let mut exp = i(&before, "team_exp")
            .checked_add(amount)
            .context("Experience overflow")?;
        let cap = i(
            self.content
                .row(
                    "economy",
                    "p_worldleveltable",
                    i(&before, "world_level_max"),
                )
                .context("World level missing")?,
            "max_team_level",
        );
        while level < cap {
            let Some(row) = self.content.row("economy", "p_teamleveltable", level) else {
                break;
            };
            let cost = i(row, "require_team_exp");
            ensure!(cost > 0, "Invalid experience cost");
            if exp < cost {
                break;
            }
            exp -= cost;
            level += 1;
        }
        check(
            exp <= i(
                self.content
                    .row("economy", "p_teamleveltable", level)
                    .context("Team level missing")?,
                "maximum_exp",
            ),
            "Team experience exceeds stored limit",
        )?;
        self.db()?.execute(
            "UPDATE qy_progression SET level=?1,exp=?2 WHERE role=?3",
            params![level, exp, self.role()?],
        )?;
        changes.push(self.r(
            "SC_PLAYER_LEVEL_DATA_NTF",
            json!({"result":0,"before_list":before,"update_list":self.level()?}),
        )?);
        Ok(())
    }
    pub(super) fn add_stamina(&self, amount: i64, changes: &mut Vec<Envelope>) -> Result<()> {
        self.energy()?;
        let role = self.role()?;
        let current: i64 =
            self.db()?
                .query_row("SELECT stamina FROM qy_energy WHERE role=?1", [role], |r| {
                    r.get(0)
                })?;
        check(
            amount > 0 && amount <= self.energy_constant("MaxStamina")? - current,
            "Stamina holding limit exceeded",
        )?;
        self.db()?.execute("UPDATE qy_energy SET stamina=stamina+?1,anchor=CASE WHEN stamina+?1>=?2 THEN ?3 ELSE anchor END WHERE role=?4",params![amount,self.energy_constant("StaminaRegenMax")?,crate::now(),role])?;
        changes.push(self.r(
            "SC_PLAYER_ATTR_UPDATE_NTF",
            json!({"update_attrs":self.energy()?.1}),
        )?);
        Ok(())
    }
    pub(super) fn spend(
        &self,
        item: i64,
        amount: i64,
        source: &str,
        reason: i32,
        changes: &mut Vec<Envelope>,
    ) -> Result<()> {
        check(
            (1..=i64::from(u32::MAX)).contains(&amount),
            "Cost quantity outside bound",
        )?;
        let definition = self
            .content
            .item(item)
            .ok_or_else(|| RuleViolation("Unknown cost item".into()))?;
        if let Some(kind) = self.content.currency(item) {
            let held = self.balance(kind)?;
            check(held >= amount, "Insufficient currency")?;
            self.db()?.execute(
                "UPDATE qy_wallet SET amount=?1 WHERE role=?2 AND type=?3",
                params![held - amount, self.role()?, kind],
            )?;
            self.asset_audit(source, item, -amount, held - amount)?;
            changes.push(self.r(
                "SC_MONEY_UPDATE",
                json!({"result":0,"type":kind,"amount":held-amount}),
            )?);
        } else {
            check(
                ![self.effect("AddEquipment"), self.effect("AddMotive")]
                    .contains(&i(definition, "UseType")),
                "Instance costs require instance identifiers",
            )?;
            let held = self.stack(item)?;
            check(held >= amount, "Insufficient material")?;
            self.db()?.execute(
                "UPDATE offline_inventory SET count=?1 WHERE role=?2 AND item=?3",
                params![held - amount, self.role()?, item],
            )?;
            self.asset_audit(source, item, -amount, held - amount)?;
            changes.push(self.r(
                "SC_ITEM_BAG_CHANGE_NTF",
                json!({"reason":reason,"items":[{"item_id":item,"item_num":held-amount}]}),
            )?);
        }
        Ok(())
    }
    pub(super) fn batch(&self, changes: Vec<Envelope>) -> Result<Vec<Envelope>> {
        let mut groups: Vec<(u32, Vec<Envelope>)> = Vec::new();
        for e in changes {
            let id = e.command()?;
            if let Some((_, v)) = groups.iter_mut().find(|(key, _)| *key == id) {
                v.push(e)
            } else {
                groups.push((id, vec![e]));
            }
        }
        let mut output = Vec::new();
        for (id, messages) in groups {
            let name = &self.catalog().commands[&id].name;
            let field = match name.as_str() {
                "SC_ITEM_BAG_CHANGE_NTF" => Some("items"),
                "SC_EQUIPMENT_ADD_NTF" => Some("data"),
                "SC_MOTIVE_ADD_NTF" => Some("motive_elems"),
                "SC_NTF_CHARACTER_UPDATE" => Some("characters"),
                "SC_FURNITURE_INVENTORY_NTF" => Some("inventory"),
                "SC_SILVER_CREATURE_ADD_NTF" => Some("add_list"),
                _ => None,
            };
            if let Some(field) = field {
                let mut reasons: Vec<(i64, Vec<Value>)> = Vec::new();
                for e in messages {
                    let m = self
                        .catalog()
                        .decode(self.catalog().command_type(id)?, &e.body)?;
                    let reason = i(&m, "reason");
                    if let Some((_, v)) = reasons.iter_mut().find(|(r, _)| *r == reason) {
                        v.extend(rows(&m, field).iter().cloned())
                    } else {
                        reasons.push((reason, rows(&m, field).to_vec()));
                    }
                }
                let has_reason = self.catalog().messages
                    [self.catalog().command_type(id)?.trim_start_matches('.')]
                .field
                .iter()
                .any(|f| f.name() == "reason");
                for (reason, data) in reasons {
                    for chunk in data.chunks(128) {
                        let mut fields = json!({});
                        fields[field] = json!(chunk);
                        if has_reason {
                            fields["reason"] = json!(reason);
                        }
                        output.push(self.r(name, fields)?);
                    }
                }
            } else if name == "SC_MONEY_UPDATE" {
                let mut latest: Vec<(i64, Envelope)> = Vec::new();
                for e in messages {
                    let kind = i(
                        &self
                            .catalog()
                            .decode(self.catalog().command_type(id)?, &e.body)?,
                        "type",
                    );
                    if let Some((_, old)) = latest.iter_mut().find(|(k, _)| *k == kind) {
                        *old = e
                    } else {
                        latest.push((kind, e));
                    }
                }
                output.extend(latest.into_iter().map(|(_, e)| e));
            } else {
                output.extend(messages);
            }
        }
        Ok(output)
    }
}
