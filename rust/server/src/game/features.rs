use super::*;
impl Game {
    fn friend_setting(&self, kind: i64) -> Result<i64> {
        let defaults = &self.content.contracts["friend_setting_defaults"];
        let default = defaults[kind.to_string()]
            .as_i64()
            .context("Friend setting default missing")?;
        let b = self.feature_bytes(&format!("friend_setting_{kind}"))?;
        if b.is_empty() {
            return Ok(default);
        }
        ensure!(
            b.len() == 1 && i64::from(b[0]) <= if kind == 6 { 2 } else { 1 },
            "Stored friend setting invalid"
        );
        Ok(i64::from(b[0]))
    }
    pub(super) fn feature_requests(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        if let Some(read) = self.content.contracts["reads"].get(name) {
            let pair = read.as_array().context("Read contract invalid")?;
            ensure!(pair.len() == 2, "Read contract arity invalid");
            let response = pair[0].as_str().context("Read response missing")?;
            return Ok(Some(vec![self.r(response, pair[1].clone())?]));
        }
        if name == "CS_LIMIT_GROUP_REQ" {
            return Ok(Some(vec![
                self.r("SC_LIMIT_GROUP_RES", json!({"result":0}))?,
            ]));
        }
        let Some(response) = self.content.contracts["pairs"][name].as_str() else {
            return Ok(None);
        };
        if name == "CS_FOLLOW_REWARD_REQ" {
            return Ok(Some(vec![self.r(
                response,
                json!({"result":self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?}),
            )?]));
        }
        let descriptor = &self.catalog().messages[self
            .catalog()
            .command_type(self.catalog().ids[response])?
            .trim_start_matches('.')];
        let mut v = json!({});
        for key in ["result", "ret"] {
            if descriptor.field.iter().any(|f| f.name() == key) {
                v[key] = json!(0);
            }
        }
        match response {
            "SC_SET_LANGUAGE_RSP" => {
                let language = blob(&r["language"])?;
                super::economy::check(language.len() <= 4096, "Language preference exceeds bound")?;
                self.set_feature_bytes("language", &language)?;
                v["language"] = json!(language);
            }
            "SC_CHARACTER_GUIDE_BOOK_RSP" => {
                v["character_id"] = json!(i(&self.content.initial, "character_id"));
                v["material_switch_state"] = json!(false);
            }
            "SC_BIG_MONTH_CARD_PERIOD_RSP" => v["period"] = json!({}),
            "SC_LOCK_PICKING_DATA_RSP" | "SC_BLINDBOX_ACTIVITY_DATA_RSP" => v["info"] = json!({}),
            "SC_WANTED_GEM_CHAIN_RSP" => v["gem_chain"] = json!({}),
            "SC_FRIEND_SETTING_LIST_RSP" => {
                let mut settings = Vec::new();
                for key in self.content.contracts["friend_setting_defaults"]
                    .as_object()
                    .context("Friend defaults missing")?
                    .keys()
                {
                    let kind = key.parse::<i64>()?;
                    settings.push(json!({"setting_type":kind,"value":self.friend_setting(kind)?}));
                }
                v["setting_list"] = json!(settings);
            }
            "SC_FRIEND_UPDATE_SETTING_RSP" => {
                let kind = i(r, "setting_type");
                let value = i(r, "value");
                if self.content.contracts["friend_setting_defaults"]
                    .get(kind.to_string())
                    .is_none()
                {
                    v["result"] = json!(
                        self.catalog()
                            .code("ENM_TEXT_FRIEND_SETTING_TYPE_INVALID")?
                    );
                } else {
                    if !(0..=if kind == 6 { 2 } else { 1 }).contains(&value) {
                        v["result"] = json!(self.invalid()?);
                    } else {
                        self.set_feature_bytes(&format!("friend_setting_{kind}"), &[value as u8])?;
                    }
                    v["setting_data"] =
                        json!({"setting_type":kind,"value":self.friend_setting(kind)?});
                }
            }
            _ => {}
        }
        Ok(Some(vec![self.r(response, v)?]))
    }
}
