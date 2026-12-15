use super::economy::{RuleViolation, check, numbers};
use super::*;
use rusqlite::params;
use serde::Deserialize;

#[derive(Clone, Debug, Deserialize)]
pub struct ItemAmount {
    pub item: i64,
    pub count: i64,
}
#[derive(Clone, Debug, Deserialize)]
pub struct Reward {
    pub item: i64,
    pub weight: u32,
    pub tier: String,
    pub featured: bool,
    pub duplicate: Vec<ItemAmount>,
}
#[derive(Clone, Debug, Deserialize)]
pub struct Rebate {
    pub draws: i64,
    pub rewards: Vec<ItemAmount>,
}
#[derive(Clone, Debug, Deserialize)]
pub struct Pool {
    pub id: i64,
    pub activity: i64,
    pub currencies: Vec<i64>,
    pub single_cost: i64,
    pub ten_cost: i64,
    pub ssr_pity: i64,
    pub sr_pity: i64,
    pub featured_pity: i64,
    pub start: i64,
    pub end: i64,
    pub daily_limit: i64,
    pub reset_offset_minutes: i64,
    pub maximum_draws: i64,
    pub rewards: Vec<Reward>,
    pub rebates: Vec<Rebate>,
    pub self_select_draws: i64,
    pub self_select_items: Vec<i64>,
    pub evidence: String,
}
#[derive(Default)]
pub struct Rules {
    pub pools: HashMap<i64, Pool>,
    pub sha256: String,
}
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Counters {
    pub total: i64,
    pub ssr: i64,
    pub sr: i64,
    pub featured: i64,
}
impl Rules {
    pub fn load(content: &Content, path: &std::path::Path) -> Result<Self> {
        use sha2::{Digest, Sha256};
        let b = std::fs::read(path)?;
        ensure!(
            !b.is_empty() && b.len() <= 1024 * 1024,
            "Gacha rule file exceeds bound"
        );
        let document: Value = serde_json::from_slice(&b)?;
        ensure!(
            document["client_sha256"] == crate::CLIENT_SHA256
                && document["scope"] == "operator-configured",
            "Gacha build or scope differs"
        );
        let pools: Vec<Pool> = serde_json::from_value(document["pools"].clone())?;
        ensure!(pools.len() <= 64, "Too many gacha pools");
        let mut output = Self {
            pools: HashMap::new(),
            sha256: hex::encode(Sha256::digest(&b)),
        };
        for p in pools {
            let ui = rows(&content.systems["tables"], "c_gachatable")
                .iter()
                .find(|r| i(r, "ID") == p.id)
                .context("Unknown gacha banner")?;
            ensure!(
                !p.evidence.is_empty()
                    && p.evidence.len() <= 1024
                    && (1..=8).contains(&p.currencies.len())
                    && p.currencies.iter().collect::<HashSet<_>>().len() == p.currencies.len()
                    && p.currencies.iter().all(|id| content.item(*id).is_some()),
                "Invalid gacha identity/currency"
            );
            ensure!(
                (1..=1_000_000).contains(&p.single_cost)
                    && (1..=1_000_000).contains(&p.ten_cost)
                    && (0..=10000).contains(&p.ssr_pity)
                    && (0..=10000).contains(&p.sr_pity)
                    && (0..=100).contains(&p.featured_pity)
                    && p.start >= 0
                    && p.end >= 0
                    && (p.end == 0 || p.end > p.start)
                    && (0..=1_000_000).contains(&p.daily_limit)
                    && (-840..=840).contains(&p.reset_offset_minutes)
                    && (0..=i64::from(u32::MAX)).contains(&p.maximum_draws),
                "Invalid gacha cost/schedule/guarantee"
            );
            ensure!(
                (1..=1000).contains(&p.rewards.len())
                    && p.rewards
                        .iter()
                        .map(|r| r.item)
                        .collect::<HashSet<_>>()
                        .len()
                        == p.rewards.len(),
                "Invalid gacha reward count"
            );
            let validate_items = |items: &[ItemAmount]| -> Result<()> {
                ensure!(
                    items.len() <= 128
                        && items.iter().all(|r| (1..=1_000_000).contains(&r.count)
                            && content.item(r.item).is_some()),
                    "Unsupported conversion/rebate item"
                );
                Ok(())
            };
            for r in &p.rewards {
                ensure!(
                    r.weight > 0
                        && matches!(r.tier.as_str(), "r" | "sr" | "ssr")
                        && (!r.featured || r.tier == "ssr")
                        && r.duplicate.len() <= 64,
                    "Invalid reward weighting"
                );
                let tier = match r.tier.as_str() {
                    "ssr" => "DetailSSRItems",
                    "sr" => "DetailSRItems",
                    _ => "DetailRItems",
                };
                ensure!(
                    numbers(ui, tier).contains(&r.item),
                    "Reward is not declared in the native banner tier"
                );
                validate_items(&r.duplicate)?;
                if i(
                    content.item(r.item).context("Reward item missing")?,
                    "UseType",
                ) == content.effect("AddCharacter")
                {
                    ensure!(
                        !r.duplicate.is_empty(),
                        "Character reward needs duplicate conversion"
                    );
                }
            }
            ensure!(
                p.rewards.iter().map(|r| u64::from(r.weight)).sum::<u64>() <= i32::MAX as u64
                    && (p.ssr_pity == 0 || p.rewards.iter().any(|r| r.tier == "ssr"))
                    && (p.sr_pity == 0
                        || p.rewards.iter().any(|r| r.tier == "sr" || r.tier == "ssr"))
                    && (p.featured_pity == 0
                        || p.ssr_pity > 0
                            && p.rewards.iter().any(|r| r.tier == "ssr" && r.featured)),
                "Invalid guarantee candidates"
            );
            ensure!(
                p.rebates.len() <= 128
                    && p.rebates
                        .iter()
                        .map(|r| r.draws)
                        .collect::<HashSet<_>>()
                        .len()
                        == p.rebates.len()
                    && p.rebates.iter().all(|r| r.draws > 0)
                    && p.self_select_draws >= 0
                    && p.self_select_items.len() <= 128
                    && p.self_select_items.iter().collect::<HashSet<_>>().len()
                        == p.self_select_items.len()
                    && p.self_select_items
                        .iter()
                        .all(|id| p.rewards.iter().any(|r| r.item == *id))
                    && (p.self_select_items.is_empty() || p.self_select_draws > 0),
                "Invalid gacha claim rules"
            );
            for r in &p.rebates {
                validate_items(&r.rewards)?;
            }
            ensure!(
                output.pools.insert(p.id, p).is_none(),
                "Duplicate gacha pool"
            );
        }
        Ok(output)
    }
}
pub fn roll<'a>(
    p: &'a Pool,
    c: Counters,
    mut sample: impl FnMut(u32) -> Result<u32>,
) -> Result<(&'a Reward, Counters)> {
    ensure!(
        (0..i64::from(u32::MAX)).contains(&c.total)
            && [c.ssr, c.sr, c.featured]
                .iter()
                .all(|n| *n >= 0 && *n < i64::from(i32::MAX)),
        "Invalid gacha counters"
    );
    let candidates: Vec<_> = p
        .rewards
        .iter()
        .filter(|r| {
            if p.ssr_pity > 0 && c.ssr >= p.ssr_pity - 1 {
                r.tier == "ssr"
            } else if p.sr_pity > 0 && c.sr >= p.sr_pity - 1 {
                r.tier == "sr" || r.tier == "ssr"
            } else {
                true
            }
        })
        .collect();
    let mut pick = |choices: &[&'a Reward]| -> Result<&'a Reward> {
        let total = choices
            .iter()
            .try_fold(0u32, |sum, r| sum.checked_add(r.weight))
            .context("Weight sum overflow")?;
        ensure!(total > 0, "No eligible rewards");
        let mut n = sample(total)?;
        ensure!(n < total, "Gacha sample outside bound");
        for r in choices {
            if n < r.weight {
                return Ok(r);
            }
            n -= r.weight;
        }
        anyhow::bail!("Uncovered weighted sample")
    };
    let mut reward = pick(&candidates)?;
    if reward.tier == "ssr" && p.featured_pity > 0 && c.featured >= p.featured_pity {
        reward = pick(
            &p.rewards
                .iter()
                .filter(|r| r.tier == "ssr" && r.featured)
                .collect::<Vec<_>>(),
        )?;
    }
    let next = Counters {
        total: c.total + 1,
        ssr: if reward.tier == "ssr" { 0 } else { c.ssr + 1 },
        sr: if reward.tier == "ssr" || reward.tier == "sr" {
            0
        } else {
            c.sr + 1
        },
        featured: if reward.tier == "ssr" {
            if reward.featured { 0 } else { c.featured + 1 }
        } else {
            c.featured
        },
    };
    Ok((reward, next))
}
fn random(bound: u32) -> Result<u32> {
    ensure!(bound > 0, "Zero random bound");
    let threshold = bound.wrapping_neg() % bound;
    loop {
        let mut bytes = [0; 4];
        getrandom::fill(&mut bytes).map_err(|e| anyhow::anyhow!("Random source failed: {e}"))?;
        let n = u32::from_le_bytes(bytes);
        if n >= threshold {
            return Ok(n % bound);
        }
    }
}
pub fn day(seconds: i64, offset: i64) -> String {
    let z = (seconds + offset * 60).div_euclid(86400) + 719468;
    let era = z.div_euclid(146097);
    let doe = z - era * 146097;
    let yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
    let mut year = yoe + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = doy - (153 * mp + 2) / 5 + 1;
    let month = mp + if mp < 10 { 3 } else { -9 };
    if month <= 2 {
        year += 1
    }
    format!("{year:04}{month:02}{d:02}")
}
impl Game {
    fn gacha_state(&self, pool: i64) -> Result<Value> {
        Ok(query(
            self.db()?,
            "SELECT * FROM qy_gacha_state WHERE role=?1 AND pool=?2",
            params![self.role()?, pool],
        )?
        .into_iter()
        .next()
        .unwrap_or(json!({})))
    }
    fn pool_info(&self, id: i64) -> Result<Value> {
        let Some(p) = self.content.gacha.pools.get(&id) else {
            return Ok(
                json!({"ret":self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?,"pool_id":id}),
            );
        };
        let s = self.gacha_state(id)?;
        let now = crate::now() as i64;
        let open = now >= p.start && (p.end == 0 || now < p.end);
        Ok(
            json!({"ret":if open{0}else{self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?},"pool_id":id,"activity_id":p.activity,"currency_id":p.currencies,"single_cost":p.single_cost,"mult_cost":p.ten_cost,"start_time":p.start,"end_time":p.end,"daily_draw_limit":p.daily_limit,"max_draw_count":p.maximum_draws,"ssr_trigger_left_draw":if p.ssr_pity==0{0}else{(p.ssr_pity-i(&s,"ssr")).max(0)},"ssrup_trigger_left_draw":if p.featured_pity==0{0}else{((p.featured_pity-i(&s,"featured")+1)*p.ssr_pity-i(&s,"ssr")).max(0)},"accumulate_draw_count":i(&s,"total"),"take_rebate_max_draws":i(&s,"rebate"),"take_self_select_draws":p.self_select_draws,"is_take_self_select_reward":i(&s,"self_claimed")!=0,"self_select_item_list":p.self_select_items}),
        )
    }
    fn gacha_award(
        &self,
        r: &Reward,
        source: &str,
        reason: i32,
        changes: &mut Vec<Envelope>,
    ) -> Result<Value> {
        let d = self
            .content
            .item(r.item)
            .context("Reward definition missing")?;
        let first = self.owned(r.item)? == 0;
        let u = i(d, "UseType");
        let unique = [
            "AddCharacter",
            "AddCharacterSkin",
            "AddHeadIcon",
            "AddHeadFrame",
            "AddTitle",
            "AddProfileDecoration",
        ]
        .iter()
        .any(|name| self.effect(name) == u);
        let converted = if !first && unique {
            check(!r.duplicate.is_empty(), "Duplicate conversion unavailable")?;
            r.duplicate.clone()
        } else {
            Vec::new()
        };
        if converted.is_empty() {
            changes.extend(self.grant_assets(&[(r.item, 1)], source, reason)?);
        } else {
            changes.extend(
                self.duplicate_assets(
                    &converted
                        .iter()
                        .map(|r| (r.item, r.count))
                        .collect::<Vec<_>>(),
                    source,
                    reason,
                )?,
            );
        }
        let extras = if first && u == self.effect("AddCharacter") {
            numbers(
                self.content
                    .row("catalog", "p_charactertable", numbers(d, "Param")[0])
                    .context("Character missing")?,
                "UnlockGainItems",
            )
        } else {
            Vec::new()
        };
        Ok(
            json!({"item_id":r.item,"is_new":first,"repeat_convert":converted.iter().map(|r|json!({"item_id":r.item,"count":r.count})).collect::<Vec<_>>(),"extra_items":extras.iter().map(|id|json!({"item_id":id,"count":1})).collect::<Vec<_>>()}),
        )
    }
    pub(super) fn gacha(&mut self, name: &str, request: &Value) -> Result<Option<Vec<Envelope>>> {
        if name == "CS_Get_Pool_Info_Req" {
            let mut ids = numbers(request, "pool_id");
            let declared = rows(&self.content.systems["tables"], "c_gachatable");
            if ids.len() > 64
                || ids.iter().collect::<HashSet<_>>().len() != ids.len()
                || ids
                    .iter()
                    .any(|id| !declared.iter().any(|r| i(r, "ID") == *id))
            {
                return Ok(Some(vec![
                    self.r("SC_Get_Pool_Info_Ack", json!({"result":self.invalid()?}))?,
                ]));
            }
            if ids.is_empty() {
                ids = declared.iter().map(|r| i(r, "ID")).collect();
                ids.sort_unstable();
            }
            let s=query(self.db()?,"SELECT COALESCE(SUM(total),0) AS total,COALESCE(SUM(mults),0) AS mults FROM qy_gacha_state WHERE role=?1",[self.role()?])?.remove(0);
            return Ok(Some(vec![self.r("SC_Get_Pool_Info_Ack",json!({"result":0,"pool_info":ids.iter().map(|id|self.pool_info(*id)).collect::<Result<Vec<_>>>()?,"is_first_gacha":i(&s,"total")==0,"is_first_mult":i(&s,"mults")==0}))?]));
        }
        if !matches!(
            name,
            "CS_Do_Gacha_Req" | "CS_GACHA_REBATE_CLAIM_REQ" | "CS_GACHA_SELF_SELECT_CLAIM_REQ"
        ) {
            return Ok(None);
        }
        let id = i(request, "pool_id");
        let response = match name {
            "CS_Do_Gacha_Req" => "SC_Gacha_Result",
            "CS_GACHA_REBATE_CLAIM_REQ" => "SC_GACHA_REBATE_CLAIM_RSP",
            _ => "SC_GACHA_SELF_SELECT_CLAIM_RSP",
        };
        let Some(pool) = self.content.gacha.pools.get(&id) else {
            return Ok(Some(vec![self.r(
                response,
                json!({"result":self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?}),
            )?]));
        };
        let now = crate::now() as i64;
        let today = day(now, pool.reset_offset_minutes);
        let failed = std::cell::Cell::new(self.invalid()?);
        let attempt=self.economic_tx(||{
            self.db()?.execute("INSERT OR IGNORE INTO qy_gacha_state(role,pool,total,ssr,sr,featured,day,daily) VALUES(?1,?2,0,0,0,0,?3,0)",params![self.role()?,id,today])?;let s=self.gacha_state(id)?;let mut changes=Vec::new();
            if name=="CS_Do_Gacha_Req"{
                failed.set(self.catalog().code("ENM_TEXT_GACHA_TIME_ERR")?);
                check(now>=pool.start&&(pool.end==0||now<pool.end),"Gacha schedule closed")?;let count=if request["is_mult"]==true{10}else{1};let daily=if s["day"]==today{i(&s,"daily")}else{0};
                failed.set(self.catalog().code("ENM_TEXT_GACHA_DAILY_LIMIT")?);
                check((pool.daily_limit==0||count<=pool.daily_limit-daily)&&(pool.maximum_draws==0||count<=pool.maximum_draws-i(&s,"total"))&&count<=i64::from(u32::MAX)-i(&s,"total"),"Gacha draw limit reached")?;
                let mut remaining=if count==10{pool.ten_cost}else{pool.single_cost};let mut units=HashSet::new();let mut paid=Vec::new();
                for &item in &pool.currencies{let unit=self.content.currency(item).map_or((false,item),|money|(true,money));if !units.insert(unit){continue}let amount=remaining.min(self.owned(item)?);if amount>0{paid.push((item,amount));remaining-=amount;}
if remaining==0{break}}
                failed.set(self.catalog().code("ENM_TEXT_GACHA_COST_ERR")?);
                check(remaining==0,"Insufficient gacha currency")?;let reason=self.content.enum_value("EnmItemReason","ENM_ITEM_CHANGE_GACHA_COST")?;for &(item,amount) in &paid{self.spend(item,amount,&format!("gacha:{id}"),reason,&mut changes)?;}
                failed.set(self.catalog().code("ENM_TEXT_GACHA_DROP_ERR")?);
                let mut counters=Counters{total:i(&s,"total"),ssr:i(&s,"ssr"),sr:i(&s,"sr"),featured:i(&s,"featured")};let mut awards=Vec::new();
                for _ in 0..count{let (reward,next)=roll(pool,counters,random)?;counters=next;let award=self.gacha_award(reward,&format!("gacha:{id}"),self.content.enum_value("EnmItemReason","ENM_ITEM_CHANGE_GACHA_REWARD")?,&mut changes)?;
                    self.db()?.execute("INSERT INTO qy_gacha_draw(role,pool,item,tier,is_new,created) VALUES(?1,?2,?3,?4,?5,?6)",params![self.role()?,id,reward.item,reward.tier,i64::from(award["is_new"]==true),now])?;awards.push(award);
                }
                self.db()?.execute("UPDATE qy_gacha_state SET total=?1,ssr=?2,sr=?3,featured=?4,day=?5,daily=?6,mults=mults+?7 WHERE role=?8 AND pool=?9",params![counters.total,counters.ssr,counters.sr,counters.featured,today,daily+count,i64::from(count==10),self.role()?,id])?;
                changes=self.batch(changes)?;changes.push(self.r("SC_PRECIOUS_AWARD_SHOW_NTF",json!({"source":self.content.enum_value("EnmItemReason","ENM_ITEM_CHANGE_GACHA_REWARD")?,"items":awards}))?);
                changes.push(self.r("SC_Gacha_Result",json!({"result":0,"cost":paid.iter().map(|(id,count)|json!({"item_id":id,"count":count})).collect::<Vec<_>>(),"pool_info":[self.pool_info(id)?]}))?);
            }else{
                if name=="CS_GACHA_SELF_SELECT_CLAIM_REQ"{let item=i(request,"selected_item_id");check(pool.self_select_draws>0&&i(&s,"total")>=pool.self_select_draws&&pool.self_select_items.contains(&item),"Self-selection unavailable")?;
                    if i(&s,"self_claimed")==0{let reward=pool.rewards.iter().find(|r|r.item==item).context("Selected reward disappeared")?;self.gacha_award(reward,&format!("gacha:self-select:{id}"),self.content.enum_value("EnmItemReason","ENM_ITEM_CHANGE_GACHA_SELF_SELECT_REWARD")?,&mut changes)?;self.db()?.execute("UPDATE qy_gacha_state SET self_claimed=1 WHERE role=?1 AND pool=?2",params![self.role()?,id])?;}
                }else{let maximum=i(request,"count_trigger");check(pool.rebates.iter().any(|r|r.draws==maximum)&&maximum<=i(&s,"total"),"Rebate threshold unavailable")?;
                    let mut rebates:Vec<_>=pool.rebates.iter().filter(|r|r.draws>i(&s,"rebate")&&r.draws<=maximum).collect();rebates.sort_by_key(|r|r.draws);
                    for rebate in rebates{changes.extend(self.grant_assets(&rebate.rewards.iter().map(|r|(r.item,r.count)).collect::<Vec<_>>(),&format!("gacha:rebate:{id}:{}",rebate.draws),self.content.enum_value("EnmItemReason","ENM_ITEM_CHANGE_GACHA_REBATE_REWARD")?)?);}
                    self.db()?.execute("UPDATE qy_gacha_state SET rebate=MAX(rebate,?1) WHERE role=?2 AND pool=?3",params![maximum,self.role()?,id])?;
                }
                let mut reply=vec![self.r(response,json!({"result":0}))?];reply.extend(self.batch(changes)?);changes=reply;
            }Ok(changes)
        });
        let replies = match attempt {
            Ok(changes) => changes,
            Err(e) if e.downcast_ref::<RuleViolation>().is_some() => {
                tracing::warn!(event="GACHA_DRAW_REJECTED",pool=id,reason=%e);
                vec![self.r(response, json!({"result":failed.get()}))?]
            }
            Err(e) => return Err(e),
        };
        Ok(Some(replies))
    }
}
