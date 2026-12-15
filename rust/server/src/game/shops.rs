use super::economy::{RuleViolation, check, numbers};
use super::*;
use rusqlite::params;
impl Game {
    fn shop_rows(&self, id: i64) -> Vec<&Value> {
        let Some(shop) = rows(&self.content.systems["tables"], "p_shoptable")
            .iter()
            .find(|r| i(r, "ID") == id)
        else {
            return vec![];
        };
        let groups = numbers(shop, "GoodsGroupArray");
        let mut goods = rows(&self.content.systems["tables"], "p_shopgoodstable")
            .iter()
            .filter(|r| groups.contains(&i(r, "Group")))
            .collect::<Vec<_>>();
        goods.sort_by_key(|r| i(r, "ID"));
        goods
    }
    fn shop_ready(&self, id: i64) -> bool {
        rows(&self.content.systems["tables"], "p_shoptable")
            .iter()
            .any(|r| {
                i(r, "ID") == id
                    && i(r, "UnlockCondition") == 0
                    && !flag(r, "NeedDecSatiety")
                    && i(r, "ElapsedTime") == 0
            })
    }
    fn shop_good_ready(&self, row: &Value) -> Result<bool> {
        if i(row, "LimitType") != 0
            || i(row, "TimeType") != 0
            || row["StartTime"].as_str().is_some_and(|s| !s.is_empty())
            || row["EndTime"].as_str().is_some_and(|s| !s.is_empty())
            || i(row, "ItemNum") <= 0
            || i(row, "CostNum") < 0
            || self.content.item(i(row, "CostID")).is_none()
            || !self.supports_item(i(row, "ItemID"))
        {
            return Ok(false);
        }
        let condition = rows(
            &self.content.systems["tables"],
            "p_shopgoodspreconditiontable",
        )
        .iter()
        .find(|r| i(r, "ID") == i(row, "ID"));
        if let Some(c) = condition {
            for n in 1..=3 {
                let kind = i(c, &format!("PrecondType{n}"));
                if kind == 0 {
                    continue;
                }
                let args = numbers(c, &format!("Params{n}"));
                if kind
                    != i(
                        &self.content.systems["enums"]["ShopPrecondType"],
                        "PlayerLevel",
                    )
                    || args.len() != 1
                    || i(&self.level()?, "team_level") < args[0]
                {
                    return Ok(false);
                }
            }
        }
        Ok(true)
    }
    fn shop_data(&self, id: i64) -> Result<Value> {
        let mut goods = Vec::new();
        for r in self.shop_rows(id) {
            goods.push(json!({"id":i(r,"ID"),"money_id":i(r,"CostID"),"money_num":i(r,"CostNum"),"precond_met":self.shop_ready(id)&&self.shop_good_ready(r)?}));
        }
        Ok(json!({"shop_id":id,"goods":goods,"next_refresh_time":0}))
    }
    pub(super) fn shops(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        if name == "CS_SHOP_GOODS" {
            let id = i(r, "shop_id");
            let mut data = self.shop_data(id)?;
            data["result"] = json!(if rows(&self.content.systems["tables"], "p_shoptable")
                .iter()
                .any(|r| i(r, "ID") == id)
            {
                0
            } else {
                self.invalid()?
            });
            return Ok(Some(vec![self.r("SC_SHOP_GOODS", data)?]));
        }
        if name == "CS_MULTI_SHOP_GOODS" {
            let ids = numbers(r, "shop_ids");
            let valid = ids.len() <= 64
                && ids.iter().collect::<HashSet<_>>().len() == ids.len()
                && ids.iter().all(|id| {
                    rows(&self.content.systems["tables"], "p_shoptable")
                        .iter()
                        .any(|r| i(r, "ID") == *id)
                });
            return Ok(Some(vec![self.r("SC_MULTI_SHOP_GOODS",if valid{json!({"result":0,"shop_infos":ids.iter().map(|id|self.shop_data(*id)).collect::<Result<Vec<_>>>()?})}else{json!({"result":self.invalid()?})})?]));
        }
        if name != "CS_SHOP_BUY" {
            return Ok(None);
        }
        let shop = i(r, "shop_id");
        let goods = rows(r, "goods");
        let result=self.economic_tx(||{check(self.shop_ready(shop)&&(1..=64).contains(&goods.len())&&goods.iter().map(|g|i(g,"id")).collect::<HashSet<_>>().len()==goods.len()&&goods.iter().all(|g|(1..=1000).contains(&i(g,"num"))),"Shop purchase invalid")?;let available=self.shop_rows(shop);let mut changes=Vec::new();for g in goods{let d=available.iter().find(|d|i(d,"ID")==i(g,"id")).ok_or_else(||RuleViolation("Goods unavailable in this shop".into()))?;check(self.shop_good_ready(d)?,"Shop schedule or goods rules unavailable")?;let count=i(g,"num");let cost=i(d,"CostNum").checked_mul(count).context("Shop cost overflow")?;let amount=i(d,"ItemNum").checked_mul(count).context("Shop amount overflow")?;let costs=if cost>0{vec![(i(d,"CostID"),cost)]}else{vec![]};changes.extend(self.exchange(&costs,&[(i(d,"ItemID"),amount)],&format!("shop:{shop}:{}",i(d,"ID")),self.content.enum_value("EnmItemReason","ENM_ITEM_CHANGE_SHOP_BUY")?)?);self.db()?.execute("INSERT INTO qy_shop_purchase VALUES(?1,?2,'permanent',?3) ON CONFLICT(role,goods,period) DO UPDATE SET count=count+excluded.count",params![self.role()?,i(d,"ID"),count])?;}let mut out=vec![self.r("SC_SHOP_BUY",json!({"result":0,"shop_id":shop,"goods":goods}))?];out.extend(self.batch(changes)?);Ok(out)});
        Ok(Some(self.economic_result(
            result,
            "SC_SHOP_BUY",
            json!({"shop_id":shop}),
        )?))
    }
}
