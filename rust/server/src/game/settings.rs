use super::*;
use rusqlite::params;
impl Game {
    fn current_settings(&self) -> Result<Value> {
        let role = self.role()?;
        let version = query(
            self.db()?,
            "SELECT version FROM qy_setting_version WHERE role=?1",
            [role],
        )?
        .first()
        .map_or(0, |r| i(r, "version"));
        let mut modules = Vec::new();
        for m in query(
            self.db()?,
            "SELECT module,version FROM qy_setting_module WHERE role=?1 ORDER BY module",
            [role],
        )? {
            let entries = query(
                self.db()?,
                "SELECT key,value FROM qy_setting_entry WHERE role=?1 AND module=?2 ORDER BY key",
                params![role, i(&m, "module")],
            )?;
            modules.push(json!({"module_type":i(&m,"module"),"sub_version":i(&m,"version"),"settings":entries}));
        }
        Ok(
            json!({"result":0,"version":version,"modules":modules,"custom_settings":query(self.db()?,"SELECT key,value,version FROM qy_custom_setting WHERE role=?1 ORDER BY key",[role])?}),
        )
    }
    pub(super) fn settings(
        &mut self,
        name: &str,
        request: &Value,
    ) -> Result<Option<Vec<Envelope>>> {
        match name {
            "CS_REQ_SETTING" => Ok(Some(vec![
                self.r("SC_RES_SETTING", self.current_settings()?)?,
            ])),
            "CS_REQ_SET_SETTING" => {
                let changes = json!({"modules":request["changes"],"custom_settings":request["custom_settings"]});
                if !valid(&changes) {
                    return Ok(Some(vec![
                        self.r("SC_RES_SET_SETTING", json!({"result":self.invalid()?}))?,
                    ]));
                }
                let role = self.role()?;
                self.db()?.execute_batch("SAVEPOINT setting_update")?;
                self.db()?.execute("INSERT INTO qy_setting_version VALUES(?1,?2) ON CONFLICT(role) DO UPDATE SET version=excluded.version",params![role,i(request,"version")])?;
                for m in rows(request, "changes") {
                    self.db()?.execute("INSERT INTO qy_setting_module VALUES(?1,?2,?3) ON CONFLICT(role,module) DO UPDATE SET version=excluded.version",params![role,i(m,"module_type"),i(m,"sub_version")])?;
                    for e in rows(m, "settings") {
                        self.db()?.execute("INSERT INTO qy_setting_entry VALUES(?1,?2,?3,?4) ON CONFLICT(role,module,key) DO UPDATE SET value=excluded.value",params![role,i(m,"module_type"),i(e,"key"),blob(&e["value"]) ?])?;
                    }
                }
                for e in rows(request, "custom_settings") {
                    self.db()?.execute("INSERT INTO qy_custom_setting VALUES(?1,?2,?3,?4) ON CONFLICT(role,key) DO UPDATE SET value=excluded.value,version=excluded.version",params![role,i(e,"key"),blob(&e["value"])?,i(e,"version")])?;
                }
                let valid = valid(&self.current_settings()?);
                self.db()?.execute_batch(if valid {
                    "RELEASE setting_update"
                } else {
                    "ROLLBACK TO setting_update; RELEASE setting_update"
                })?;
                Ok(Some(vec![self.r(
                    "SC_RES_SET_SETTING",
                    json!({"result":if valid{0}else{self.invalid()?}}),
                )?]))
            }
            _ => Ok(None),
        }
    }
}
fn valid(value: &Value) -> bool {
    let modules = rows(value, "modules");
    let custom = rows(value, "custom_settings");
    if modules.len() > 32
        || custom.len() > 256
        || modules
            .iter()
            .map(|m| i(m, "module_type"))
            .collect::<HashSet<_>>()
            .len()
            != modules.len()
        || custom
            .iter()
            .map(|m| i(m, "key"))
            .collect::<HashSet<_>>()
            .len()
            != custom.len()
    {
        return false;
    }
    let mut total = 0usize;
    for m in modules {
        let entries = rows(m, "settings");
        if entries.len() > 256
            || entries
                .iter()
                .map(|e| i(e, "key"))
                .collect::<HashSet<_>>()
                .len()
                != entries.len()
        {
            return false;
        }
        for e in entries {
            let Ok(b) = blob(&e["value"]) else {
                return false;
            };
            if b.len() > 4096 {
                return false;
            }
            total += b.len();
        }
    }
    for e in custom {
        let Ok(b) = blob(&e["value"]) else {
            return false;
        };
        if b.len() > 4096 {
            return false;
        }
        total += b.len();
    }
    total <= 1024 * 1024
}
