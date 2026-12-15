use super::*;
use rusqlite::params;
impl Game {
    fn vehicle(&self, uid: i64) -> Result<Value> {
        let rows = query(
            self.db()?,
            "SELECT template FROM qy_vehicle WHERE role=?1 AND uid=?2",
            params![self.role()?, uid],
        )?;
        let id = i(rows.first().context("Vehicle not owned")?, "template");
        ensure!(
            self.content
                .row("world_mechanics", "p_vehicletable", id)
                .is_some(),
            "Vehicle template unavailable"
        );
        let skins = self
            .unlocks("vehicle_skin")?
            .into_iter()
            .filter(|skin| {
                self.content
                    .row("world_mechanics", "p_vehicleskintable", *skin)
                    .is_some_and(|r| i(r, "VehicleType") == id)
            })
            .collect::<Vec<_>>();
        Ok(json!({"uid":uid,"id":id,"skin_ids":skins}))
    }
    fn vehicle_equipped(&self) -> Result<Value> {
        let b = self.feature_bytes(&format!("vehicle_equipped_{}", self.role()?))?;
        if b.is_empty() {
            return Ok(json!({}));
        }
        let v: Value = serde_json::from_slice(&b)?;
        ensure!(
            v.as_object().is_some_and(|v| v.len() == 3
                && ["uid", "id", "skin_id"]
                    .iter()
                    .all(|k| v.get(*k).is_some_and(Value::is_i64))),
            "Stored vehicle shape invalid"
        );
        let owned = self.vehicle(i(&v, "uid"))?;
        ensure!(
            i(&v, "id") == i(&owned, "id")
                && super::economy::numbers(&owned, "skin_ids").contains(&i(&v, "skin_id")),
            "Stored vehicle skin not owned"
        );
        Ok(v)
    }
    pub(super) fn vehicles(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        let out = match name {
            "CS_VEHICLE_DATA_REQ" => {
                let owned = query(
                    self.db()?,
                    "SELECT uid FROM qy_vehicle WHERE role=?1 ORDER BY uid",
                    [self.role()?],
                )?
                .iter()
                .map(|r| self.vehicle(i(r, "uid")))
                .collect::<Result<Vec<_>>>()?;
                let mut unowned = self
                    .content
                    .table("world_mechanics", "p_vehicletable")
                    .iter()
                    .filter(|r| !owned.iter().any(|v| i(v, "id") == i(r, "ID")))
                    .map(|r| json!({"uid":0,"id":i(r,"ID"),"skin_ids":[]}))
                    .collect::<Vec<_>>();
                unowned.sort_by_key(|r| i(r, "id"));
                vec![self.r("SC_VEHICLE_DATA_RSP",json!({"result":0,"equipped":self.vehicle_equipped()?,"vehicle_data":{"owned":owned,"unowned":unowned}}))?]
            }
            "CS_VEHICLE_HORSE_PARAM_REQ" => vec![self.r(
                "SC_VEHICLE_HORSE_PARAM_RSP",
                json!({"result":0,"butler":{"riding_cost_reduce_ratio":0}}),
            )?],
            "CS_VEHICLE_CHANGE_REQ" => {
                let uid = i(r, "uid");
                let skin = i(r, "skin_id");
                let key = format!("vehicle_equipped_{}", self.role()?);
                let mut valid = uid == 0 && skin == 0;
                if valid {
                    self.db()?
                        .execute("DELETE FROM local_feature_setting WHERE name=?1", [key])?;
                } else {
                    let row = query(
                        self.db()?,
                        "SELECT template FROM qy_vehicle WHERE role=?1 AND uid=?2",
                        params![self.role()?, uid],
                    )?;
                    if let Some(vehicle) = row.first() {
                        valid = self.has_unlock("vehicle_skin", skin)?
                            && self
                                .content
                                .row("world_mechanics", "p_vehicleskintable", skin)
                                .is_some_and(|r| i(r, "VehicleType") == i(vehicle, "template"));
                        if valid {
                            self.set_feature_bytes(
                                &key,
                                &serde_json::to_vec(
                                    &json!({"uid":uid,"id":i(vehicle,"template"),"skin_id":skin}),
                                )?,
                            )?;
                        }
                    }
                }
                vec![self.r(
                    "SC_VEHICLE_CHANGE_RSP",
                    json!({"result":if valid{0}else{self.invalid()?},"uid":uid,"skin_id":skin}),
                )?]
            }
            _ => return Ok(None),
        };
        Ok(Some(out))
    }
}
