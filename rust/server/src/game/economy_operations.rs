use super::economy::{RuleViolation, check, numbers};
use super::*;
use rusqlite::params;

impl Game {
    fn inventory(&self) -> Result<Vec<Value>> {
        Ok(query(self.db()?,"SELECT item AS item_id,count AS item_num FROM offline_inventory WHERE role=?1 AND count>0 ORDER BY item",[self.role()?])?.into_iter().filter(|r|self.content.item(i(r,"item_id")).is_some_and(|d|self.content.currency(i(r,"item_id")).is_none()&&!["AddEquipment","AddMotive","ConvertFurniture","AddSilverCreature"].iter().any(|name|i(d,"UseType")==self.effect(name)))).collect())
    }
    pub(super) fn instances(&self, equipment: bool) -> Result<Vec<Value>> {
        let (table, ty, key) = if equipment {
            ("qy_equipment", "msg.CmdEquipmentData", "uid")
        } else {
            ("qy_motive", "msg.CmdMotiveData", "motive_uniq_id")
        };
        query(
            self.db()?,
            &format!("SELECT * FROM {table} WHERE role=?1 ORDER BY uid"),
            [self.role()?],
        )?
        .iter()
        .map(|r| {
            let mut v = self.catalog().decode(ty, &blob(&r["data"])?)?;
            v[key] = r["uid"].clone();
            v[if equipment { "tid" } else { "motive_id" }] = r["template"].clone();
            if equipment {
                v["owner_uid"] = r["owner"].clone();
                v["is_lock"] = json!(i(r, "locked") != 0);
            }
            Ok(v)
        })
        .collect()
    }
    fn inventory_page(
        &self,
        name: &str,
        field: &str,
        values: Vec<Value>,
        requested: i64,
    ) -> Result<Vec<Envelope>> {
        let page = requested.max(1);
        let maximum = values.len().div_ceil(128).max(1) as i64;
        let mut v = json!({"result":if page>maximum{self.invalid()?}else{0},"page_cur":page,"page_max":maximum});
        if page <= maximum {
            v[field] = json!(
                values
                    .into_iter()
                    .skip(((page - 1) * 128) as usize)
                    .take(128)
                    .collect::<Vec<_>>()
            );
        }
        if name == "SC_MOTIVE_QUERY" {
            v["unlocked_skin_ids"] = json!(self.unlocks("motive_skin")?);
        }
        Ok(vec![self.r(name, v)?])
    }
    fn reserve_eligible(&self, item: i64) -> bool {
        self.content.item(item).is_some_and(|d| {
            i(d, "UseType") == 0
                && !flag(d, "AutoUse")
                && !flag(d, "ExpireTimeType")
                && i(d, "TimeLimitType") == 0
                && self.supports_item(item)
        })
    }
    pub(super) fn overflow(&self) -> Result<Vec<Value>> {
        let v = query(
            self.db()?,
            "SELECT item,count FROM qy_gacha_overflow WHERE role=?1 ORDER BY item LIMIT 4097",
            [self.role()?],
        )?;
        ensure!(
            v.len() <= 4096
                && v.iter().all(|r| self.reserve_eligible(i(r, "item"))
                    && (1..=i64::from(u32::MAX)).contains(&i(r, "count"))),
            "Stored gacha overflow is invalid"
        );
        Ok(v)
    }
    pub(super) fn duplicate_assets(
        &self,
        rewards: &[(i64, i64)],
        source: &str,
        reason: i32,
    ) -> Result<Vec<Envelope>> {
        self.economic_tx(||{let mut changes=Vec::new();check(rewards.len()<=128,"Duplicate reward list exceeds bound")?;
            for &(item,count) in rewards{check((1..=1_000_000).contains(&count),"Duplicate quantity outside bound")?;
                if !self.reserve_eligible(item){changes.extend(self.grant_assets(&[(item,count)],source,reason)?);continue}
                let limit=i(self.content.item(item).context("Missing item")?,"HoldLimit");let held=self.stack(item)?;ensure!((0..=limit).contains(&held),"Stored stack exceeds limit");let immediate=count.min(limit-held);let excess=count-immediate;
                if immediate>0{changes.extend(self.grant_assets(&[(item,immediate)],source,reason)?);}
if excess==0{continue}
                let reserve=self.overflow()?;let prior=reserve.iter().find(|r|i(r,"item")==item).map_or(0,|r|i(r,"count"));check(excess<=i64::from(u32::MAX)-prior&&(prior>0||reserve.len()<4096),"Gacha reserve exceeds bound")?;
                self.db()?.execute("INSERT INTO qy_gacha_overflow VALUES(?1,?2,?3) ON CONFLICT(role,item) DO UPDATE SET count=excluded.count",params![self.role()?,item,prior+excess])?;
                self.asset_audit(&format!("{source}:overflow-reserve"),item,excess,prior+excess)?;
            }self.batch(changes)
        })
    }
    pub(super) fn deliver_overflow(&self) -> Result<Vec<Envelope>> {
        self.economic_tx(|| {
            let mut changes = Vec::new();
            for r in self.overflow()? {
                let item = i(&r, "item");
                let held = self.stack(item)?;
                let limit = i(
                    self.content.item(item).context("Missing reserved item")?,
                    "HoldLimit",
                );
                ensure!(
                    (0..=limit).contains(&held),
                    "Stored overflow destination is invalid"
                );
                let amount = i(&r, "count").min(limit - held).min(1_000_000);
                if amount == 0 {
                    continue;
                }
                changes.extend(
                    self.grant_assets(
                        &[(item, amount)],
                        "gacha-overflow:deliver",
                        self.content
                            .enum_value("EnmItemReason", "ENM_ITEM_CHANGE_GACHA_REWARD")?,
                    )?,
                );
                let rest = i(&r, "count") - amount;
                if rest == 0 {
                    self.db()?.execute(
                        "DELETE FROM qy_gacha_overflow WHERE role=?1 AND item=?2",
                        params![self.role()?, item],
                    )?;
                } else {
                    self.db()?.execute(
                        "UPDATE qy_gacha_overflow SET count=?1 WHERE role=?2 AND item=?3",
                        params![rest, self.role()?, item],
                    )?;
                }
                self.asset_audit("gacha-overflow:withdraw", item, -amount, rest)?;
            }
            self.batch(changes)
        })
    }
    pub(super) fn reward(&self, source: &str, reward: i64) -> Result<(bool, Vec<Envelope>)> {
        if query(
            self.db()?,
            "SELECT state FROM qy_reward_receipt WHERE role=?1 AND source=?2",
            params![self.role()?, source],
        )?
        .first()
        .is_some_and(|r| r["state"] == "granted")
        {
            return Ok((false, vec![]));
        }
        let result=self.economic_tx(||{let changes=self.grant_assets(&self.fixed_drop(reward)?,source,self.content.enum_value("EnmItemReason","ENM_ITEM_CHANGE_TASK")?)?;
            self.db()?.execute("INSERT INTO qy_reward_receipt VALUES(?1,?2,?3,'granted','') ON CONFLICT(role,source) DO UPDATE SET state='granted',detail=''",params![self.role()?,source,reward])?;Ok(changes)});
        match result {
            Ok(v) => Ok((true, v)),
            Err(e) if e.downcast_ref::<RuleViolation>().is_some() => {
                self.db()?.execute("INSERT INTO qy_reward_receipt VALUES(?1,?2,?3,'pending',?4) ON CONFLICT(role,source) DO UPDATE SET detail=excluded.detail",params![self.role()?,source,reward,e.to_string()])?;
                Ok((false, vec![]))
            }
            Err(e) => Err(e),
        }
    }
    fn compose(&self, r: &Value) -> Result<Vec<Envelope>> {
        let id = i(r, "recipe_id");
        let times = i(r, "compose_times");
        let operation=self.economic_tx(||{
            let recipe=self.content.row("economy","p_itemcomposerecipetable",id).ok_or_else(||RuleViolation("Unknown recipe".into()))?;
            check((1..=1000).contains(&times)&&rows(r,"consume_groups").len()<=64,"Compose count exceeds bound")?;
            check(flag(recipe,"IsDefaultUnlock")||self.unlock_recipe(id)?,"Recipe is locked")?;
            let required:HashSet<_>=numbers(recipe,"ComposeCostID").into_iter().collect();let groups=rows(r,"consume_groups");let actual:HashSet<_>=groups.iter().map(|g|i(g,"consume_id")).collect();check(actual.len()==groups.len()&&actual==required,"Material groups differ from recipe")?;
            let reason=self.content.enum_value("EnmItemReason","ENM_ITEM_CHANGE_COMPOSE")?;let source=format!("compose:{id}");let mut changes=Vec::new();
            for g in groups{let cost=self.content.row("economy","p_itemcomposecosttable",i(g,"consume_id")).context("Missing recipe cost")?;let items=rows(g,"items");let allowed=numbers(cost,"CostItemID");
                check(!items.is_empty()&&items.len()<=128&&items.iter().map(|r|i(r,"item_id")).collect::<HashSet<_>>().len()==items.len()&&items.iter().all(|r|i(r,"count")>0&&allowed.contains(&i(r,"item_id"))),"Invalid material selection")?;
                let total=items.iter().try_fold(0i64,|sum,r|sum.checked_add(i(r,"count")).context("Compose quantity overflow"))?;check(total==i(cost,"CostItemCount")*times,"Material quantities differ from recipe")?;
                for row in items{self.spend(i(row,"item_id"),i(row,"count"),&source,reason,&mut changes)?;}
            }
            let coins=i(recipe,"MoneyCostCount").checked_mul(times).context("Compose money overflow")?;if coins>0{let money=self.content.table("economy","p_moneytable").iter().find(|r|i(r,"MoneyType")==1).context("Missing coins definition")?;self.spend(i(money,"ItemID"),coins,&source,reason,&mut changes)?;}
            changes.extend(self.grant_assets(&[(i(recipe,"ResultItemID"),times)],&source,reason)?);let mut out=vec![self.r("SC_COMPOSE_EXECUTE",json!({"result":0,"recipe_id":id,"compose_times":times,"consume_groups":groups,"produced_items":[{"item_id":i(recipe,"ResultItemID"),"count":times}]}))?];out.extend(self.batch(changes)?);Ok(out)
        });
        self.economic_result(
            operation,
            "SC_COMPOSE_EXECUTE",
            json!({"recipe_id":id,"compose_times":times}),
        )
    }
    fn unlock_recipe(&self, id: i64) -> Result<bool> {
        Ok(!query(
            self.db()?,
            "SELECT 1 AS present FROM qy_recipe WHERE role=?1 AND recipe=?2",
            params![self.role()?, id],
        )?
        .is_empty())
    }
    pub(super) fn economic_result(
        &self,
        result: Result<Vec<Envelope>>,
        reply: &str,
        mut fields: Value,
    ) -> Result<Vec<Envelope>> {
        match result {
            Ok(v) => Ok(v),
            Err(e) if e.downcast_ref::<RuleViolation>().is_some() => {
                tracing::warn!(event="ECONOMY_REJECTED",command=reply,reason=%e);
                fields["result"] = json!(self.invalid()?);
                Ok(vec![self.r(reply, fields)?])
            }
            Err(e) => Err(e),
        }
    }
    fn use_item(&self, r: &Value) -> Result<Vec<Envelope>> {
        let item = i(r, "item_id");
        let amount = i(r, "item_num");
        let reply = |result| {
            self.r("SC_ITEM_USE_COUNT",json!({"result":result,"item_id":item,"success":if result==0{amount}else{0},"total":amount}))
        };
        let operation = self.economic_tx(|| {
            let d = self
                .content
                .item(item)
                .ok_or_else(|| RuleViolation("Unknown item".into()))?;
            check(
                (1..=1000).contains(&amount)
                    && i(r, "expire_time") == 0
                    && self.stack(item)? >= amount,
                "Invalid item use",
            )?;
            let effect = i(d, "UseType");
            let args = numbers(d, "Param");
            let selected = numbers(r, "params");
            let reason = self
                .content
                .enum_value("EnmItemReason", "ENM_ITEM_CHANGE_USE")?;
            let source = format!("item-use:{item}");
            let mut changes = Vec::new();
            check(
                [
                    "AddDrop",
                    "UnlockComposeRecipe",
                    "SelectAward",
                    "AddStamina",
                ]
                .iter()
                .any(|n| self.effect(n) == effect),
                "Item effect unavailable",
            )?;
            if effect == self.effect("SelectAward") {
                check(
                    (3..=257).contains(&args.len())
                        && args.len() % 2 == 1
                        && (1..=128).contains(&args[0])
                        && selected.len() == args[0] as usize
                        && selected.iter().collect::<HashSet<_>>().len() == selected.len(),
                    "Invalid selection count",
                )?;
                let mut choices = HashMap::new();
                for pair in args[1..].chunks_exact(2) {
                    check(
                        pair[0] > 0 && pair[1] > 0 && choices.insert(pair[0], pair[1]).is_none(),
                        "Invalid selection definition",
                    )?;
                }
                for id in selected {
                    let count = choices
                        .get(&id)
                        .ok_or_else(|| RuleViolation("Selection is unavailable".into()))?;
                    changes.extend(
                        self.grant_assets(
                            &[(
                                id,
                                count
                                    .checked_mul(amount)
                                    .context("Selection quantity overflow")?,
                            )],
                            &source,
                            reason,
                        )?,
                    );
                }
            } else {
                check(
                    selected.is_empty() && args.len() == 1,
                    "Unexpected item parameters",
                )?;
                if effect == self.effect("AddStamina") {
                    self.add_stamina(
                        args[0]
                            .checked_mul(amount)
                            .context("Stamina use overflow")?,
                        &mut changes,
                    )?;
                } else if effect == self.effect("AddDrop") {
                    for (id, count) in self.fixed_drop(args[0])? {
                        changes.extend(
                            self.grant_assets(
                                &[(
                                    id,
                                    count
                                        .checked_mul(amount)
                                        .context("Drop quantity overflow")?,
                                )],
                                &source,
                                reason,
                            )?,
                        );
                    }
                } else {
                    check(
                        amount == 1
                            && self
                                .content
                                .row("economy", "p_itemcomposerecipetable", args[0])
                                .is_some(),
                        "Unknown recipe",
                    )?;
                    check(
                        self.db()?.execute(
                            "INSERT OR IGNORE INTO qy_recipe VALUES(?1,?2)",
                            params![self.role()?, args[0]],
                        )? == 1,
                        "Recipe already unlocked",
                    )?;
                    changes.push(
                        self.r("SC_COMPOSE_RECIPE_UNLOCK_NTF", json!({"recipe_id":args[0]}))?,
                    );
                }
            }
            self.spend(item, amount, &source, reason, &mut changes)?;
            let mut out = vec![reply(0)?];
            out.extend(self.batch(changes)?);
            out.extend(self.deliver_overflow()?);
            Ok(out)
        });
        match operation {
            Err(e) if e.downcast_ref::<RuleViolation>().is_some() => {
                Ok(vec![reply(self.invalid()?)?])
            }
            other => other,
        }
    }
    pub(super) fn economy(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        let output = match name {
            "CS_ITEM_BAG_GET_LIST" => vec![self.r(
                "SC_ITEM_BAG_GET_LIST",
                json!({"result":0,"items":self.inventory()?}),
            )?],
            "CS_EQUIPMENT_DATA" => self.inventory_page(
                "SC_EQUIPMENT_DATA",
                "data",
                self.instances(true)?,
                i(r, "page"),
            )?,
            "CS_MOTIVE_QUERY" => self.inventory_page(
                "SC_MOTIVE_QUERY",
                "motive_elems",
                self.instances(false)?,
                i(r, "page"),
            )?,
            "CS_EQUIPMENT_LOCK" => {
                let changed = self.db()?.execute(
                    "UPDATE qy_equipment SET locked=?1 WHERE role=?2 AND uid=?3",
                    params![
                        i64::from(r["lock_state"] == true),
                        self.role()?,
                        i(r, "uid")
                    ],
                )?;
                vec![self.r("SC_EQUIPMENT_LOCK",json!({"result":if changed==1{0}else{self.invalid()?},"uid":i(r,"uid"),"lock_state":r["lock_state"]==true}))?]
            }
            "CS_MOTIVE_LOCK" => {
                let uid = i(r, "motive_uniq_id");
                let mut found = false;
                for mut m in self.instances(false)? {
                    if i(&m, "motive_uniq_id") == uid {
                        m["lock_state"] = json!(i64::from(r["lock_state"] == true));
                        self.db()?.execute(
                            "UPDATE qy_motive SET data=?1 WHERE role=?2 AND uid=?3",
                            params![
                                self.catalog().encode("msg.CmdMotiveData", &m)?,
                                self.role()?,
                                uid
                            ],
                        )?;
                        found = true;
                        break;
                    }
                }
                vec![self.r("SC_MOTIVE_LOCK",json!({"result":if found{0}else{self.invalid()?},"motive_uniq_id":uid,"lock_state":r["lock_state"]==true}))?]
            }
            "CS_COMPOSE_GET_RECIPES" => {
                let mut ids = self
                    .content
                    .table("economy", "p_itemcomposerecipetable")
                    .iter()
                    .filter(|r| flag(r, "IsDefaultUnlock"))
                    .map(|r| i(r, "ID"))
                    .chain(
                        query(
                            self.db()?,
                            "SELECT recipe FROM qy_recipe WHERE role=?1",
                            [self.role()?],
                        )?
                        .iter()
                        .map(|r| i(r, "recipe")),
                    )
                    .collect::<Vec<_>>();
                ids.sort_unstable();
                ids.dedup();
                vec![self.r(
                    "SC_COMPOSE_GET_RECIPES",
                    json!({"result":0,"recipe_ids":ids}),
                )?]
            }
            "CS_COMPOSE_EXECUTE" => self.compose(r)?,
            "CS_ITEM_USE_COUNT" => self.use_item(r)?,
            "CS_PLAYER_LEVEL_REWARD_DATA_REQ" => {
                let mut nodes = Vec::new();
                for row in self.content.table("economy", "p_teamleveltable") {
                    let level = i(row, "ID");
                    let claimed = query(
                        self.db()?,
                        "SELECT state FROM qy_reward_receipt WHERE role=?1 AND source=?2",
                        params![self.role()?, format!("level:{level}")],
                    )?
                    .first()
                    .is_some_and(|r| r["state"] == "granted");
                    let state = if claimed {
                        "ENM_PLAYER_LEVEL_REWARD_STATE_CLAIMED"
                    } else if level <= i(&self.level()?, "team_level") {
                        "ENM_PLAYER_LEVEL_REWARD_STATE_CLAIMABLE"
                    } else {
                        "ENM_PLAYER_LEVEL_REWARD_STATE_NOT_REACHED"
                    };
                    nodes.push(json!({"level":level,"is_milestone":self.content.table("economy","p_worldleveltable").iter().any(|r|i(r,"require_team_level")==level),"state":self.content.enum_value("EnmPlayerLevelRewardState",state)?}));
                }
                nodes.sort_by_key(|r| i(r, "level"));
                vec![self.r(
                    "SC_PLAYER_LEVEL_REWARD_DATA_RSP",
                    json!({"result":0,"nodes":nodes}),
                )?]
            }
            "CS_PLAYER_LEVEL_REWARD_CLAIM_REQ" => {
                let mut claimed = Vec::new();
                let mut changes = Vec::new();
                let level = i(&self.level()?, "team_level");
                for r in self
                    .content
                    .table("economy", "p_teamleveltable")
                    .iter()
                    .filter(|r| i(r, "ID") <= level)
                {
                    let (granted, n) =
                        self.reward(&format!("level:{}", i(r, "ID")), i(r, "level_reward_drop"))?;
                    if granted {
                        claimed.push(i(r, "ID"));
                    }
                    changes.extend(n);
                }
                let mut out = vec![self.r(
                    "SC_PLAYER_LEVEL_REWARD_CLAIM_RSP",
                    json!({"result":0,"claimed_levels":claimed}),
                )?];
                out.extend(self.batch(changes)?);
                out
            }
            _ => return Ok(None),
        };
        Ok(Some(output))
    }
}
