use super::economy::{RuleViolation, check, numbers};
use super::*;
use rusqlite::params;
#[derive(Debug)]
struct MotiveError(i32);
impl std::fmt::Display for MotiveError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "Motive native error {}", self.0)
    }
}
impl std::error::Error for MotiveError {}
#[derive(Debug, PartialEq, Eq)]
pub struct LevelPlan {
    pub level: i64,
    pub exp: i64,
    pub money: i64,
    pub excess: i64,
}
impl Content {
    pub fn motive_constant(&self, key: &str) -> Result<i64> {
        let row = self
            .table("motive_progression", "p_motiveconstconfig")
            .iter()
            .find(|r| r["Key"] == key)
            .context("Missing Motive constant")?;
        let s = row["Value"]
            .as_str()
            .context("Motive constant is not a string")?;
        ensure!(
            !s.is_empty() && s.len() <= 10 && s.bytes().all(|b| b.is_ascii_digit()),
            "Motive constant malformed"
        );
        Ok(s.parse()?)
    }
    pub fn motive_cap(&self, tier: i64) -> Result<i64> {
        self.table("motive_progression", "p_motiveleveltemplatetable")
            .iter()
            .filter(|r| i(r, "BreakLevel") == tier)
            .map(|r| i(r, "Level"))
            .max()
            .context("Motive level cap missing")
    }
    fn motive_cost(&self, rare: i64, level: i64) -> Result<&Value> {
        self.table("motive_progression", "p_motivelevelcosttable")
            .iter()
            .find(|r| i(r, "Rare") == rare && i(r, "Level") == level)
            .context("Motive level cost missing")
    }
    pub fn motive_plan(
        &self,
        rare: i64,
        mut level: i64,
        experience: i64,
        tier: i64,
        added: i64,
    ) -> Result<LevelPlan> {
        let cap = self.motive_cap(tier)?;
        check(
            (1..cap).contains(&level)
                && experience >= 0
                && added > 0
                && experience < i(self.motive_cost(rare, level)?, "MaxExp"),
            "Motive experience state invalid or capped",
        )?;
        let mut exp = experience
            .checked_add(added)
            .context("Motive experience overflow")?;
        let mut money = 0i64;
        while level < cap {
            let cost = self.motive_cost(rare, level)?;
            let n = i(cost, "MaxExp");
            ensure!(n > 0, "Motive cost must be positive");
            if exp < n {
                break;
            }
            exp -= n;
            money = money
                .checked_add(i(cost, "Money"))
                .context("Motive money overflow")?;
            level += 1;
        }
        Ok(LevelPlan {
            level,
            exp: if level == cap { 0 } else { exp },
            money,
            excess: if level == cap { exp } else { 0 },
        })
    }
    pub fn motive_profile(&self, id: i64, level: i64, tier: i64, refine: i64) -> Option<&[Value]> {
        let index = *self.motive_profiles.get(&(id, level, tier, refine))?;
        Some(rows(
            &rows(self.domain("motive_progression"), "attribute_profiles")[index],
            "attributes",
        ))
    }
    fn motive_refine_cap(&self, d: &Value) -> Result<i64> {
        self.table("motive_progression", "p_motiverefinetemplatetable")
            .iter()
            .filter(|r| i(r, "TemplateID") == i(d, "RefineTemplateID"))
            .map(|r| i(r, "RefineLevel"))
            .max()
            .context("Motive refine cap missing")
    }
    fn motive_break_cap(&self, d: &Value) -> Result<i64> {
        self.table("motive_progression", "p_motivebreaktemplatetable")
            .iter()
            .filter(|r| i(r, "TemplateID") == i(d, "BreakTemplateID"))
            .map(|r| i(r, "BreakLevel"))
            .max()
            .context("Motive break cap missing")
    }
    pub(super) fn motive_valid(&self, d: &Value, s: &Value) -> Result<bool> {
        let level = i(s, "level");
        let tier = i(s, "break_level");
        let exp = i(s, "exp");
        if tier > self.motive_break_cap(d)?
            || self
                .motive_profile(i(d, "ID"), level, tier, i(s, "refine"))
                .is_none()
            || exp < 0
        {
            return Ok(false);
        }
        Ok(if level == self.motive_cap(tier)? {
            exp == 0
        } else {
            exp < i(self.motive_cost(i(d, "Rare"), level)?, "MaxExp")
        })
    }
    fn motive_exp_items(&self) -> Result<Vec<(i64, i64)>> {
        (1..=4)
            .map(|n| {
                let id = self.motive_constant(&format!("LevelUpItemID{n}"))?;
                let d = self.item(id).context("Motive EXP item missing")?;
                let amounts = numbers(d, "Param");
                ensure!(
                    amounts.len() == 1 && amounts[0] > 0,
                    "Motive EXP value invalid"
                );
                Ok((id, amounts[0]))
            })
            .collect()
    }
    fn recycle_exp(&self, rare: i64, level: i64) -> Result<i64> {
        check((1..=1000).contains(&level), "Motive level outside range")?;
        let rarity = &self.domain("motive_progression")["enums"]["ItemRare"];
        let key = if i(rarity, "Gold") == rare {
            "SSRExp"
        } else if i(rarity, "Purple") == rare {
            "SRExp"
        } else if i(rarity, "Blue") == rare {
            "RExp"
        } else {
            return Err(RuleViolation("Motive recycle rarity unavailable".into()).into());
        };
        let mut exp = 0i64;
        for n in 1..level {
            exp = exp
                .checked_add(i(self.motive_cost(rare, n)?, "MaxExp"))
                .context("Recycle EXP overflow")?;
        }
        self.motive_constant(key)?
            .checked_add(
                exp.checked_mul(self.motive_constant("ExpRecycleRate")?)
                    .context("Recycle scale overflow")?
                    / 10000,
            )
            .context("Recycle total overflow")
    }
    pub fn motive_recycle_items(&self, exp: i64, overflow: bool) -> Result<Vec<(i64, i64)>> {
        check(exp >= 0, "Negative Motive recycle experience")?;
        let scale = if overflow { 10000 } else { 1 };
        let mut exp = if overflow {
            exp.checked_mul(self.motive_constant("ExpRecycleRate")?)
                .context("Motive recycle overflow")?
        } else {
            exp
        };
        let mut items = self.motive_exp_items()?;
        items.sort_by_key(|(_, n)| *n);
        if overflow && exp <= items[0].1 * 10000 {
            return Ok(vec![]);
        }
        let mut out = Vec::new();
        for n in (0..items.len()).rev() {
            let unit = items[n].1 * scale;
            let count = if n == 0 {
                exp.checked_add(unit - 1)
                    .context("Motive rounding overflow")?
                    / unit
            } else {
                exp / unit
            };
            if count > 0 {
                out.push((items[n].0, count));
                exp -= count * unit;
            }
            if exp <= 0 {
                break;
            }
        }
        Ok(out)
    }
}
impl Game {
    pub(super) fn motives(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        if !matches!(
            name,
            "CS_MOTIVE_LEVEUP" | "CS_MOTIVE_REFINEUP" | "CS_MOTIVE_BREAK" | "CS_MOTIVE_DECOMPOSE"
        ) {
            return Ok(None);
        }
        let reply = name.replacen("CS_", "SC_", 1);
        let id = i(r, "motive_uniq_id");
        let result = self.economic_tx(|| {
            let mut changes = Vec::new();
            let mut fields = json!({"result":0,"motive_uniq_id":id});
            if name == "CS_MOTIVE_DECOMPOSE" {
                let ids = numbers(r, "motive_uniq_ids");
                check(
                    (1..=50).contains(&ids.len()),
                    "Motive decomposition count invalid",
                )?;
                self.motive_check(
                    ids.iter().collect::<HashSet<_>>().len() == ids.len(),
                    "REPEAT",
                )?;
                let mut materials = Vec::new();
                let mut exp = 0i64;
                for uid in ids {
                    let row = self.motive_owned(uid, false)?;
                    let s = &row["state"];
                    let d = &row["definition"];
                    self.motive_check(
                        i(d, "MotiveType")
                            != i(
                                &self.content.domain("motive_progression")["enums"]["MotiveType"],
                                "Souvenir",
                            ),
                        "DECOMPOSE_SOUVENIR",
                    )?;
                    self.motive_check(i(&row, "owner") == 0, "EQUIPED")?;
                    self.motive_check(i(s, "lock_state") == 0, "LOCKED")?;
                    self.motive_check(i(d, "Rare") < 5, "DECOMPOSE_SSR")?;
                    self.motive_check(
                        i(s, "level") == 1
                            && i(s, "exp") == 0
                            && i(s, "break_level") == 0
                            && i(s, "refine") == 1,
                        "DECOMPOSE_DEVELOPED",
                    )?;
                    exp = exp
                        .checked_add(self.content.recycle_exp(i(d, "Rare"), 1)?)
                        .context("Motive decomposition overflow")?;
                    materials.push(row);
                }
                let rewards = self.content.motive_recycle_items(exp, false)?;
                let reason = self
                    .content
                    .enum_value("EnmItemReason", "ENM_ITEM_CHANGE_DECOMPOSE_MOTIVES")?;
                self.consume_motives(&materials, "motive-decompose", reason, &mut changes)?;
                changes.extend(self.grant_assets(&rewards, "motive-decompose:recycle", reason)?);
                fields["recycle_items"] = json!(
                    rewards
                        .iter()
                        .map(|(id, count)| json!({"item_id":id,"count":count}))
                        .collect::<Vec<_>>()
                );
            } else {
                let mut target = self.motive_owned(id, false)?;
                let template = i(&target, "template");
                let definition = target["definition"].clone();
                let state = target["state"].clone();
                let source = format!(
                    "motive-{}:{id}",
                    match name {
                        "CS_MOTIVE_LEVEUP" => "level",
                        "CS_MOTIVE_REFINEUP" => "refine",
                        _ => "break",
                    }
                );
                if name == "CS_MOTIVE_REFINEUP" {
                    let ids = numbers(r, "refine_motive_uniq_ids");
                    check((1..=50).contains(&ids.len()), "Motive refine count invalid")?;
                    self.motive_check(
                        ids.iter().collect::<HashSet<_>>().len() == ids.len(),
                        "REPEAT",
                    )?;
                    self.motive_check(!ids.contains(&id), "LEVELUP_USE_SELF")?;
                    let old = i(&state, "refine");
                    let cap = self.content.motive_refine_cap(&definition)?;
                    self.motive_check(old < cap, "REFINE_MAX")?;
                    let materials = ids
                        .iter()
                        .map(|id| self.motive_owned(*id, true))
                        .collect::<Result<Vec<_>>>()?;
                    self.motive_check(
                        materials.iter().all(|r| i(r, "template") == template),
                        "LEVELUP_ITEM_INVALID",
                    )?;
                    let mut consumed = Vec::new();
                    let mut next = old;
                    for m in materials {
                        if next >= cap {
                            break;
                        }
                        next = (next + i(&m["state"], "refine")).min(cap);
                        consumed.push(m);
                    }
                    let reason = self
                        .content
                        .enum_value("EnmItemReason", "ENM_ITEM_CHANGE_MOTIVE_REFINE_UP")?;
                    self.consume_motives(&consumed, &source, reason, &mut changes)?;
                    target["state"]["refine"] = json!(next);
                    self.store_motive(&mut target, reason, &mut changes)?;
                    fields["old_refine"] = json!(old);
                    fields["current_refine"] = json!(next);
                } else if name == "CS_MOTIVE_BREAK" {
                    let old = i(&state, "break_level");
                    self.motive_check(
                        old < self.content.motive_break_cap(&definition)?,
                        "BREAK_REACHED_MAX",
                    )?;
                    self.motive_check(
                        i(&state, "level") == self.content.motive_cap(old)?,
                        "NEED_LEVEL_UP",
                    )?;
                    let world = self
                        .content
                        .table("motive_progression", "p_motivebreaklimittable")
                        .iter()
                        .find(|r| i(r, "BreakLevel") == old);
                    let level = self.level()?;
                    self.motive_check(
                        world.is_some_and(|w| {
                            i(&level, "world_level_max") >= i(w, "NeedWorldLevel")
                        }),
                        "BREAK_NEED_WORLD_LEVEL",
                    )?;
                    let cost = self
                        .content
                        .table("motive_progression", "p_motivebreaktemplatetable")
                        .iter()
                        .find(|r| {
                            i(r, "TemplateID") == i(&definition, "BreakTemplateID")
                                && i(r, "BreakLevel") == old
                        });
                    self.motive_check(
                        cost.is_some()
                            && self
                                .content
                                .motive_profile(
                                    template,
                                    i(&state, "level"),
                                    old + 1,
                                    i(&state, "refine"),
                                )
                                .is_some(),
                        "CONF_INVALID",
                    )?;
                    let cost = cost.unwrap();
                    let ids = numbers(cost, "CostItemID");
                    let counts = numbers(cost, "CostItemCount");
                    ensure!(
                        ids.len() == counts.len(),
                        "Motive break cost lengths differ"
                    );
                    let mut totals = std::collections::BTreeMap::new();
                    for (item, count) in ids.into_iter().zip(counts) {
                        let total = totals.entry(item).or_insert(0i64);
                        *total = total
                            .checked_add(count)
                            .context("Motive break material overflow")?;
                    }
                    for (&item, &count) in &totals {
                        self.motive_check(self.owned(item)? >= count, "BREAK_ITEM_NOT_ENOUGH")?;
                    }
                    let money = self.motive_currency("BreakUpCurrencyID")?;
                    self.motive_check(
                        self.owned(money)? >= i(cost, "CostCurrency"),
                        "BREAK_MONEY_NOT_ENOUGH",
                    )?;
                    let reason = self
                        .content
                        .enum_value("EnmItemReason", "ENM_ITEM_CHANGE_MOTIVE_BREAK")?;
                    for (item, count) in totals {
                        self.spend(item, count, &source, reason, &mut changes)?;
                    }
                    if i(cost, "CostCurrency") > 0 {
                        self.spend(
                            money,
                            i(cost, "CostCurrency"),
                            &source,
                            reason,
                            &mut changes,
                        )?;
                    }
                    target["state"]["break_level"] = json!(old + 1);
                    if old + 1 >= self.content.motive_constant("SkinRewardBreakLevel")?
                        && i(&definition, "BreakSkinID") > 0
                    {
                        let skin = i(&definition, "BreakSkinID");
                        self.motive_check(
                            rows(&self.content.systems["tables"], "p_motiveskintable")
                                .iter()
                                .any(|r| i(r, "ID") == skin && i(r, "MotiveID") == template),
                            "CONF_INVALID",
                        )?;
                        target["state"]["skin_id"] = json!(skin);
                    }
                    self.store_motive(&mut target, reason, &mut changes)?;
                    fields["old_break_level"] = json!(old);
                    fields["new_break_level"] = json!(old + 1);
                } else {
                    let items = rows(r, "items");
                    let ids = numbers(r, "motive_uniq_ids");
                    let exp_items = self.content.motive_exp_items()?;
                    let max = self.content.motive_constant("CostCountMax")? as usize;
                    self.motive_check(
                        items.len() <= exp_items.len()
                            && ids.len() <= max
                            && (1..=max).contains(&(items.len() + ids.len()))
                            && items.iter().all(|r| {
                                exp_items.iter().any(|(id, _)| *id == i(r, "item_id"))
                                    && (1..=1_000_000).contains(&i(r, "count"))
                            }),
                        "LEVELUP_ITEM_INVALID",
                    )?;
                    self.motive_check(
                        items
                            .iter()
                            .map(|r| i(r, "item_id"))
                            .collect::<HashSet<_>>()
                            .len()
                            == items.len()
                            && ids.iter().collect::<HashSet<_>>().len() == ids.len(),
                        "REPEAT",
                    )?;
                    self.motive_check(!ids.contains(&id), "LEVELUP_USE_SELF")?;
                    self.motive_check(
                        i(&state, "level") < self.content.motive_cap(i(&state, "break_level"))?,
                        "LEVEL_REACHED_MAX",
                    )?;
                    let mut exp = 0i64;
                    for r in items {
                        exp = exp
                            .checked_add(
                                exp_items
                                    .iter()
                                    .find(|(id, _)| *id == i(r, "item_id"))
                                    .unwrap()
                                    .1
                                    .checked_mul(i(r, "count"))
                                    .context("Motive EXP quantity overflow")?,
                            )
                            .context("Motive EXP sum overflow")?;
                    }
                    let materials = ids
                        .iter()
                        .map(|id| self.motive_owned(*id, true))
                        .collect::<Result<Vec<_>>>()?;
                    for m in &materials {
                        exp = exp
                            .checked_add(self.content.recycle_exp(
                                i(&m["definition"], "Rare"),
                                i(&m["state"], "level"),
                            )?)
                            .context("Motive feed overflow")?;
                    }
                    let plan = self.content.motive_plan(
                        i(&definition, "Rare"),
                        i(&state, "level"),
                        i(&state, "exp"),
                        i(&state, "break_level"),
                        exp,
                    )?;
                    let rewards = self.content.motive_recycle_items(plan.excess, true)?;
                    let reason = self
                        .content
                        .enum_value("EnmItemReason", "ENM_ITEM_CHANGE_MOTIVE_LEVEL_UP")?;
                    for r in items {
                        self.spend(
                            i(r, "item_id"),
                            i(r, "count"),
                            &source,
                            reason,
                            &mut changes,
                        )?;
                    }
                    if plan.money > 0 {
                        self.spend(
                            self.motive_currency("LevelUpCurrencyID")?,
                            plan.money,
                            &source,
                            reason,
                            &mut changes,
                        )?;
                    }
                    self.consume_motives(&materials, &source, reason, &mut changes)?;
                    target["state"]["level"] = json!(plan.level);
                    target["state"]["exp"] = json!(plan.exp);
                    self.store_motive(&mut target, reason, &mut changes)?;
                    changes.extend(self.grant_assets(
                        &rewards,
                        &format!("{source}:recycle"),
                        self.content.enum_value(
                            "EnmItemReason",
                            "ENM_ITEM_CHANGE_MOTIVE_LEVEL_UP_RECYCLE",
                        )?,
                    )?);
                    fields["old_level"] = state["level"].clone();
                    fields["new_level"] = json!(plan.level);
                    fields["exp"] = json!(plan.exp);
                    fields["recycle_items"] = json!(
                        rewards
                            .iter()
                            .map(|(id, count)| json!({"item_id":id,"count":count}))
                            .collect::<Vec<_>>()
                    );
                }
            }
            let mut out = vec![self.r(&reply, fields)?];
            out.extend(self.batch(changes)?);
            Ok(out)
        });
        let out = match result {
            Ok(v) => v,
            Err(e) if e.downcast_ref::<MotiveError>().is_some() => vec![self.r(
                &reply,
                json!({"result":e.downcast_ref::<MotiveError>().unwrap().0,"motive_uniq_id":id}),
            )?],
            Err(e) if e.downcast_ref::<RuleViolation>().is_some() => vec![self.r(
                &reply,
                json!({"result":self.invalid()?,"motive_uniq_id":id}),
            )?],
            Err(e) => return Err(e),
        };
        Ok(Some(out))
    }
    fn motive_check(&self, condition: bool, suffix: &str) -> Result<()> {
        if condition {
            Ok(())
        } else {
            Err(MotiveError(self.catalog().code(&format!("ENM_TEXT_MOTIVE_{suffix}"))?).into())
        }
    }
    fn motive_owned(&self, id: i64, material: bool) -> Result<Value> {
        let rows = query(
            self.db()?,
            "SELECT uid,template,owner,data FROM qy_motive WHERE role=?1 AND uid=?2",
            params![self.role()?, id],
        )?;
        self.motive_check(!rows.is_empty(), "UID_INVALID")?;
        let mut row = rows[0].clone();
        let state = self
            .catalog()
            .decode("msg.CmdMotiveData", &blob(&row["data"])?)?;
        let definition = self
            .content
            .row("economy", "p_motivetable", i(&row, "template"));
        self.motive_check(definition.is_some(), "CONF_INVALID")?;
        let d = definition.unwrap();
        self.motive_check(self.content.motive_valid(d, &state)?, "CONF_INVALID")?;
        if material {
            self.motive_check(i(&row, "owner") == 0, "EQUIPED")?;
            self.motive_check(i(&state, "lock_state") == 0, "LOCKED")?;
            self.motive_check(
                i(d, "MotiveType")
                    != i(
                        &self.content.domain("motive_progression")["enums"]["MotiveType"],
                        "Souvenir",
                    ),
                "SOUVENIR_CANNOT_COST",
            )?;
        }
        row["state"] = state;
        row["definition"] = d.clone();
        Ok(row)
    }
    fn store_motive(&self, row: &mut Value, reason: i32, out: &mut Vec<Envelope>) -> Result<()> {
        let uid = i(row, "uid");
        let template = i(row, "template");
        row["state"]["motive_uniq_id"] = json!(uid);
        row["state"]["motive_id"] = json!(template);
        ensure!(
            self.db()?.execute(
                "UPDATE qy_motive SET data=?1 WHERE role=?2 AND uid=?3",
                params![
                    self.catalog().encode("msg.CmdMotiveData", &row["state"])?,
                    self.role()?,
                    uid
                ]
            )? == 1,
            "Motive target disappeared"
        );
        out.push(self.r(
            "SC_MOTIVE_ADD_NTF",
            json!({"reason":reason,"motive_elems":[row["state"]]}),
        )?);
        if i(row, "owner") != 0 {
            out.extend(self.character_changes(&[i(row, "owner")])?);
        }
        Ok(())
    }
    fn consume_motives(
        &self,
        materials: &[Value],
        source: &str,
        reason: i32,
        out: &mut Vec<Envelope>,
    ) -> Result<()> {
        for row in materials {
            ensure!(
                self.db()?.execute(
                    "DELETE FROM qy_motive WHERE role=?1 AND uid=?2 AND owner=0",
                    params![self.role()?, i(row, "uid")]
                )? == 1,
                "Motive material changed"
            );
            let count: i64 = self.db()?.query_row(
                "SELECT COUNT(*) FROM qy_motive WHERE role=?1 AND template=?2",
                params![self.role()?, i(row, "template")],
                |r| r.get(0),
            )?;
            self.asset_audit(source, i(row, "template"), -1, count)?;
        }
        if !materials.is_empty() {
            out.push(self.r("SC_MOTIVE_REMOVE_NTF",json!({"reason":reason,"motive_uniq_ids":materials.iter().map(|r|i(r,"uid")).collect::<Vec<_>>()}))?);
        }
        Ok(())
    }
    fn motive_currency(&self, key: &str) -> Result<i64> {
        let kind = self.content.motive_constant(key)?;
        Ok(i(
            self.content
                .row("economy", "p_moneytable", kind)
                .context("Motive currency missing")?,
            "ItemID",
        ))
    }
}
