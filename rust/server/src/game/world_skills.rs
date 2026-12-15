use super::economy::{RuleViolation, numbers};
use super::*;
use rusqlite::params;
impl Game {
    fn world_skill_level(&self, id: i64) -> Result<i64> {
        let level = query(
            self.db()?,
            "SELECT level FROM qy_world_skill_node WHERE role=?1 AND node=?2",
            params![self.role()?, id],
        )?
        .first()
        .map_or(0, |r| i(r, "level"));
        ensure!(
            self.content
                .row("menus", "p_worldskilltreenodetable", id)
                .is_some()
                && (level == 0 || self.world_skill_definition(id, level).is_some()),
            "Stored world skill node/level unavailable"
        );
        Ok(level)
    }
    fn world_skill_definition(&self, id: i64, level: i64) -> Option<&Value> {
        self.content
            .table("menus", "p_worldskilltreenodeleveltable")
            .iter()
            .find(|r| i(r, "NodeID") == id && i(r, "Level") == level)
    }
    fn world_skill_points(&self, tree: i64) -> Result<i64> {
        let points = query(
            self.db()?,
            "SELECT points FROM qy_world_skill_tree WHERE role=?1 AND tree=?2",
            params![self.role()?, tree],
        )?
        .first()
        .map_or(0, |r| i(r, "points"));
        ensure!(
            (0..=1_000_000).contains(&points),
            "Stored world skill points invalid"
        );
        Ok(points)
    }
    fn world_skill_tree(&self, tree: i64) -> Result<Value> {
        let mut nodes = self
            .content
            .table("menus", "p_worldskilltreenodetable")
            .iter()
            .filter(|r| i(r, "TreeType") == tree)
            .map(|r| Ok(json!({"node_id":i(r,"ID"),"level":self.world_skill_level(i(r,"ID"))?})))
            .collect::<Result<Vec<_>>>()?;
        nodes.sort_by_key(|r| i(r, "node_id"));
        Ok(json!({"tree_type":tree,"skill_points":self.world_skill_points(tree)?,"nodes":nodes}))
    }
    fn world_skill_costs(&self, row: &Value) -> Result<Vec<(i64, i64)>> {
        let mut total = std::collections::BTreeMap::new();
        for key in ["CostItems", "CostCoin"] {
            for entry in rows(row, key) {
                for s in entry
                    .as_str()
                    .context("World skill cost malformed")?
                    .split('#')
                {
                    let (id, count) = s
                        .split_once(':')
                        .context("World skill cost pair malformed")?;
                    let mut id = super::quest_actions::positive(id)?;
                    let count = super::quest_actions::positive(count)?;
                    if key == "CostCoin" {
                        id = i(
                            self.content
                                .row("economy", "p_moneytable", id)
                                .context("World skill native currency unavailable")?,
                            "ItemID",
                        );
                    }
                    ensure!(
                        self.content.item(id).is_some() && count <= 1_000_000,
                        "World skill cost unavailable or exceeds bound"
                    );
                    let prior = total.entry(id).or_insert(0i64);
                    *prior = prior
                        .checked_add(count)
                        .context("World skill cost overflow")?;
                }
            }
        }
        ensure!(total.len() <= 128, "World skill costs exceed bound");
        Ok(total.into_iter().collect())
    }
    pub(super) fn world_skills(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        if name == "CS_WORLD_SKILL_TREE_DATA_REQ" {
            let kinds = self.content.domain("menus")["enums"]["WorldSkillTreeType"]
                .as_object()
                .context("World skill tree types unavailable")?
                .values()
                .filter_map(Value::as_i64)
                .collect::<std::collections::BTreeSet<_>>();
            for row in query(
                self.db()?,
                "SELECT tree FROM qy_world_skill_tree WHERE role=?1",
                [self.role()?],
            )? {
                ensure!(
                    kinds.contains(&i(&row, "tree")),
                    "Stored world skill tree unavailable"
                );
            }
            for row in query(
                self.db()?,
                "SELECT node FROM qy_world_skill_node WHERE role=?1",
                [self.role()?],
            )? {
                self.world_skill_level(i(&row, "node"))?;
            }
            return Ok(Some(vec![self.r("SC_WORLD_SKILL_TREE_DATA_RSP",json!({"result":0,"trees":kinds.iter().map(|k|self.world_skill_tree(*k)).collect::<Result<Vec<_>>>()?}))?]));
        }
        if name != "CS_WORLD_SKILL_TREE_UPGRADE_NODE_REQ" {
            return Ok(None);
        }
        let id = i(r, "node_id");
        let tree = i(r, "tree_type");
        let error = std::cell::Cell::new("NO_ITEMS");
        let operation=self.economic_tx(||{
            let node=self.content.row("menus","p_worldskilltreenodetable",id);error.set("NODE_NOT_FOUND");super::economy::check(node.is_some_and(|r|i(r,"TreeType")==tree),"World skill node unavailable")?;let node=node.unwrap();let next=self.world_skill_level(id)?+1;let level=self.world_skill_definition(id,next);error.set("ALREADY_MAX_LEVEL");super::economy::check(level.is_some(),"World skill capped")?;let level=level.unwrap();let prerequisites=numbers(node,"PrerequisiteIDs");let required=numbers(node,"PrerequisiteLevels");ensure!(prerequisites.len()==required.len(),"World skill prerequisite arrays differ");let satisfied=prerequisites.iter().zip(required).map(|(id,minimum)|Ok(self.world_skill_level(*id)?>=minimum)).collect::<Result<Vec<_>>>()?;
            error.set("PREREQUISITE_NOT_MET");super::economy::check(satisfied.is_empty()||if i(node,"PrerequisiteRelation")==1{satisfied.iter().all(|v|*v)}else{satisfied.iter().any(|v|*v)},"World skill prerequisites unmet")?;error.set("UNLOCK_CONDITION_NOT_MET");super::economy::check(i(node,"NodeUnlockCondition")==0||self.has_unlock("condition",i(node,"NodeUnlockCondition"))?,"World skill locked")?;let points=i(level,"CostPoints");let costs=self.world_skill_costs(level)?;error.set("NO_SKILL_POINTS");super::economy::check(self.world_skill_points(tree)?>=points,"Insufficient skill points")?;error.set("NO_ITEMS");for &(id,count) in &costs{super::economy::check(self.owned(id)?>=count,"Insufficient skill materials")?;}
            self.db()?.execute("INSERT OR IGNORE INTO qy_world_skill_tree VALUES(?1,?2,0)",params![self.role()?,tree])?;super::economy::check(self.db()?.execute("UPDATE qy_world_skill_tree SET points=points-?1 WHERE role=?2 AND tree=?3 AND points>=?1",params![points,self.role()?,tree])?==1,"Skill point balance changed")?;let changes=self.exchange(&costs,&[],&format!("world-skill:{id}:{next}"),self.content.enum_value("EnmItemReason","ENM_ITEM_CHANGE_WORLD_SKILL_TREE_UPGRADE")?)?;self.db()?.execute("INSERT INTO qy_world_skill_node VALUES(?1,?2,?3) ON CONFLICT(role,node) DO UPDATE SET level=excluded.level",params![self.role()?,id,next])?;let mut out=vec![self.r("SC_WORLD_SKILL_TREE_UPGRADE_NODE_RSP",json!({"result":0,"tree_info":self.world_skill_tree(tree)?}))?];out.extend(changes);Ok(out)
        });
        Ok(Some(match operation{Ok(v)=>v,Err(e)if e.downcast_ref::<RuleViolation>().is_some()=>vec![self.r("SC_WORLD_SKILL_TREE_UPGRADE_NODE_RSP",json!({"result":self.catalog().code(&format!("ENM_TEXT_WORLD_SKILL_TREE_{}",error.get()))?}))?],Err(e)=>return Err(e)}))
    }
}
