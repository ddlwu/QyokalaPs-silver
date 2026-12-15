use super::economy::{RuleViolation, check, numbers};
use super::*;
use rusqlite::params;
impl Game {
    pub(super) fn talent_level(&self, instance: i64, node: i64) -> Result<i64> {
        Ok(query(
            self.db()?,
            "SELECT level FROM qy_talent WHERE instance=?1 AND node=?2",
            params![instance, node],
        )?
        .first()
        .map_or(0, |r| i(r, "level")))
    }
    fn constellation_points(&self, instance: i64) -> Result<Vec<i64>> {
        Ok(query(
            self.db()?,
            "SELECT point FROM qy_constellation WHERE instance=?1 ORDER BY point",
            [instance],
        )?
        .iter()
        .map(|r| i(r, "point"))
        .collect())
    }
    pub(super) fn constellation_data(&self, c: &Value) -> Result<Value> {
        let maximum = rows(&self.content.systems["tables"], "p_constellationtable")
            .iter()
            .filter(|r| i(r, "CharacterID") == i(c, "character_id"))
            .map(|r| i(r, "Point"))
            .max()
            .unwrap_or(0);
        ensure!(maximum <= 32, "Constellation point count exceeds bound");
        let active = self.constellation_points(i(c, "inst_id"))?;
        Ok(
            json!({"unique_id":i(c,"inst_id"),"points":(1..=maximum).map(|n|i64::from(active.contains(&n))).collect::<Vec<_>>()}),
        )
    }
    pub(super) fn trait_attributes(&self, c: &Value) -> Result<Vec<Value>> {
        let instance = i(c, "inst_id");
        let character = i(c, "character_id");
        let talents = query(
            self.db()?,
            "SELECT node FROM qy_talent WHERE instance=?1",
            [instance],
        )?
        .iter()
        .map(|r| i(r, "node"))
        .collect::<HashSet<_>>();
        let points = self.constellation_points(instance)?;
        let mut attributes = std::collections::BTreeMap::<i64, [i64; 3]>::new();
        let mut add = |name: &str, value: i64| -> Result<()> {
            let (root, field) = if let Some(r) = name.strip_suffix("_Multi") {
                (r, 2)
            } else if let Some(r) = name.strip_suffix("_Add") {
                (r, 1)
            } else {
                (name, 0)
            };
            let kind = i(&self.content.systems["enums"]["Attr_Enum"], root);
            ensure!(
                kind > 0 && i32::try_from(value).is_ok(),
                "Trait attribute lacks matching build enum or range"
            );
            let row = attributes.entry(kind).or_default();
            row[field] = row[field]
                .checked_add(value)
                .context("Trait attribute overflow")?;
            Ok(())
        };
        for r in rows(
            &self.content.systems["tables"],
            "p_talentattributecontenttable",
        )
        .iter()
        .filter(|r| i(r, "CharacterID") == character && talents.contains(&i(r, "NodeID")))
        {
            add(
                r["AttributeType"]
                    .as_str()
                    .context("Talent attribute name missing")?,
                i(r, "AttributeValue"),
            )?;
        }
        for r in rows(&self.content.systems["tables"], "p_constellationtable")
            .iter()
            .filter(|r| i(r, "CharacterID") == character && points.contains(&i(r, "Point")))
        {
            let names = rows(r, "AttributeType");
            let values = numbers(r, "AttributeValue");
            ensure!(
                names.len() == values.len(),
                "Constellation attribute arrays differ"
            );
            for (name, value) in names.iter().zip(values) {
                add(
                    name.as_str()
                        .context("Constellation attribute name missing")?,
                    value,
                )?;
            }
        }
        Ok(attributes.into_iter().map(|(kind,row)|json!({"attrib_type":kind,"total_base":row[0],"total_add":row[1],"total_multi":row[2]})).collect())
    }
    pub(super) fn traits(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        if name == "CS_TALENT_QUERY" {
            let infos=self.characters()?.iter().map(|c|Ok(json!({"inst_id":i(c,"inst_id"),"nodes":query(self.db()?,"SELECT node AS node_id,level FROM qy_talent WHERE instance=?1 ORDER BY node",[i(c,"inst_id")])?}))).collect::<Result<Vec<_>>>()?;
            return Ok(Some(vec![
                self.r("SC_TALENT_QUERY", json!({"result":0,"infos":infos}))?,
            ]));
        }
        if name == "CS_CONSTELLATION_QUERY_REQ" {
            return Ok(Some(vec![self.r("SC_CONSTELLATION_QUERY_RSP",json!({"result":0,"constellation_elems":self.characters()?.iter().map(|c|self.constellation_data(c)).collect::<Result<Vec<_>>>()?}))?]));
        }
        if !matches!(name, "CS_CONSTELLATION_ACTIVE_REQ" | "CS_TALENT_LEVEL_UP") {
            return Ok(None);
        }
        let constellation = name == "CS_CONSTELLATION_ACTIVE_REQ";
        let instance = i(
            r,
            if constellation {
                "unique_id"
            } else {
                "inst_id"
            },
        );
        let point = i(r, "point");
        let node = i(r, "node_id");
        let response = if constellation {
            "SC_CONSTELLATION_ACTIVE_RSP"
        } else {
            "SC_TALENT_LEVEL_UP"
        };
        let result=self.economic_tx(||{let chars=self.characters()?;let c=chars.iter().find(|c|i(c,"inst_id")==instance).ok_or_else(||RuleViolation("Trait character not owned".into()))?;let character=i(c,"character_id");let mut changes=Vec::new();let fields=if constellation{
                check(rows(&self.content.systems["tables"],"p_constellationtable").iter().any(|r|i(r,"CharacterID")==character&&i(r,"Point")==point),"Constellation point unavailable")?;let active=self.constellation_points(instance)?;if !active.contains(&point){check(point==active.iter().copied().max().unwrap_or(0)+1,"Constellation points must be activated in order")?;let d=self.content.row("catalog","p_charactertable",character).context("Character definition missing")?;let item=i(d,"Awaken_Item_Id");check(item>0&&self.content.item(item).is_some(),"Awakening item unavailable")?;self.spend(item,1,&format!("constellation:{instance}:{point}"),self.content.enum_value("EnmItemReason","ENM_ITEM_CHANGE_ACTIVE_CONSTELLATION_POINT")?,&mut changes)?;self.db()?.execute("INSERT INTO qy_constellation VALUES(?1,?2)",params![instance,point])?;changes.extend(self.character_changes(&[instance])?);}json!({"result":0,"constellation_elem":self.constellation_data(c)?})
            }else{
                let next=self.talent_level(instance,node)?+1;let template=rows(&self.content.systems["tables"],"p_talenttemplatetable").iter().find(|r|i(r,"CharacterID")==character).map_or(0,|r|i(r,"TemplateID"));let config=rows(&self.content.systems["tables"],"p_talentnodetable").iter().find(|r|i(r,"TemplateID")==template&&i(r,"NodeID")==node).ok_or_else(||RuleViolation("Talent node unavailable".into()))?;check(i(c,"level")>=i(config,"UnlockLevel"),"Talent level locked")?;for parent in numbers(config,"ParentIDList"){check(self.talent_level(instance,parent)?>0,"Talent prerequisite locked")?;}
                let cost=rows(&self.content.systems["tables"],"p_talentskillcontenttable").iter().find(|r|i(r,"CharacterID")==character&&i(r,"NodeID")==node&&i(r,"Level")==next).or_else(||if next==1{rows(&self.content.systems["tables"],"p_talentattributecontenttable").iter().find(|r|i(r,"CharacterID")==character&&i(r,"NodeID")==node)}else{None}).ok_or_else(||RuleViolation("Talent level cost unavailable".into()))?;check(i(c,"break_level")>=i(cost,"BreakLevel"),"Talent breakthrough locked")?;let ids=numbers(cost,"ItemIDList");let counts=numbers(cost,"ItemCountList");check(ids.len()==counts.len()&&ids.len()<=64&&counts.iter().all(|n|*n>0)&&i(cost,"MoneyCount")>=0,"Talent costs invalid")?;let reason=self.content.enum_value("EnmItemReason","ENM_ITEM_CHANGE_TALENT")?;let source=format!("talent:{instance}:{node}:{next}");for (item,count) in ids.into_iter().zip(counts){self.spend(item,count,&source,reason,&mut changes)?;}if i(cost,"MoneyCount")>0{let money=self.content.row("economy","p_moneytable",1).context("Talent coins missing")?;self.spend(i(money,"ItemID"),i(cost,"MoneyCount"),&source,reason,&mut changes)?;}self.db()?.execute("INSERT INTO qy_talent VALUES(?1,?2,?3) ON CONFLICT(instance,node) DO UPDATE SET level=excluded.level",params![instance,node,next])?;changes.push(self.r("SC_TALENT_LEVEL_CHANGED_NTF",json!({"inst_id":instance,"node_info":{"node_id":node,"level":next}}))?);changes.extend(self.character_changes(&[instance])?);json!({"result":0,"inst_id":instance,"node_info":{"node_id":node,"level":next}})
            };let mut out=vec![self.r(response,fields)?];out.extend(self.batch(changes)?);Ok(out)
        });
        let mut fields = json!({"inst_id":instance,"node_info":{"node_id":node,"level":self.talent_level(instance,node)?}});
        if constellation {
            fields = json!({"constellation_elem":self.characters()?.iter().find(|c|i(c,"inst_id")==instance).map(|c|self.constellation_data(c)).transpose()?.unwrap_or_else(||json!({}))});
        }
        Ok(Some(self.economic_result(result, response, fields)?))
    }
}
