use super::economy::check;
use super::*;
use rusqlite::params;
impl Game {
    pub(super) fn feature_bytes(&self, key: &str) -> Result<Vec<u8>> {
        query(
            self.db()?,
            "SELECT value FROM local_feature_setting WHERE name=?1",
            [key],
        )?
        .first()
        .map_or(Ok(vec![]), |r| blob(&r["value"]))
    }
    pub(super) fn set_feature_bytes(&self, key: &str, bytes: &[u8]) -> Result<()> {
        ensure!(
            key.len() <= 256 && bytes.len() <= 65536,
            "Feature setting exceeds bound"
        );
        self.db()?.execute("INSERT INTO local_feature_setting VALUES(?1,?2) ON CONFLICT(name) DO UPDATE SET value=excluded.value",params![key,bytes])?;
        Ok(())
    }
    fn clock_state(&self) -> Result<Value> {
        let key = format!("world_clock_{}", self.role()?);
        let b = self.feature_bytes(&key)?;
        let now = i64::try_from(crate::now() * 1000)?;
        let mut s = if b.is_empty() {
            json!({"minutes":self.content.initial["world_time"]["minutes"],"weather":self.content.initial["world_time"]["weather"],"anchor":now,"observed":now,"locked":false})
        } else {
            serde_json::from_slice::<Value>(&b)?
        };
        ensure!(
            s.as_object().is_some_and(|r| r.len() == 5
                && ["minutes", "weather", "anchor", "observed"]
                    .iter()
                    .all(|n| s[*n].is_i64()))
                && s["locked"].is_boolean()
                && (0..1440).contains(&i(&s, "minutes"))
                && self.weather_valid(i(&s, "weather"))
                && (0..=253402300799999i64).contains(&i(&s, "anchor"))
                && (i(&s, "anchor")..=253402300799999i64).contains(&i(&s, "observed")),
            "Stored world clock is invalid"
        );
        if now > i(&s, "observed") {
            s["observed"] = json!(now);
        }
        self.set_feature_bytes(&key, &serde_json::to_vec(&s)?)?;
        Ok(s)
    }
    fn weather_valid(&self, id: i64) -> bool {
        self.content.domain("world_mechanics")["weather_types"]
            .as_object()
            .is_some_and(|v| v.values().any(|n| n.as_i64() == Some(id)))
    }
    fn clock_minutes(&self, s: &Value) -> Result<i64> {
        if s["locked"] == true {
            return Ok(i(s, "minutes"));
        }
        let rate = self.content.domain("world_mechanics")["game_time_rate"]
            .as_f64()
            .context("Game time rate missing")?;
        ensure!(
            rate.is_finite() && rate > 0.0 && rate <= 1000.0,
            "Game time rate outside bound"
        );
        let elapsed = (crate::now() * 1000).max(i(s, "observed") as u64) - i(s, "anchor") as u64;
        Ok((i(s, "minutes") + (elapsed as f64 / 60000.0 * rate).floor() as i64) % 1440)
    }
    pub(super) fn clock_info(&self) -> Result<Value> {
        let state = self.clock_state()?;
        Ok(
            json!({"current_gametime":self.clock_minutes(&state)?,"current_weather":i(&state,"weather")}),
        )
    }
    pub(super) fn quest_clock(
        &self,
        minutes: Option<i64>,
        weather: Option<i64>,
    ) -> Result<Vec<Envelope>> {
        check(
            (minutes.is_some() || weather.is_some())
                && minutes.is_none_or(|n| (0..1440).contains(&n))
                && weather.is_none_or(|w| self.weather_valid(w)),
            "Invalid authored clock parameters",
        )?;
        let s = self.clock_state()?;
        let target = minutes.unwrap_or(self.clock_minutes(&s)?);
        let w = weather.unwrap_or(i(&s, "weather"));
        let now = (crate::now() * 1000).max(i(&s, "observed") as u64);
        self.set_feature_bytes(&format!("world_clock_{}",self.role()?),&serde_json::to_vec(&json!({"minutes":target,"weather":w,"anchor":now,"observed":now,"locked":s["locked"]}))?)?;
        Ok(vec![self.r(
            "SC_GAMETIME_SLIP_NTF",
            json!({"slip_to_time":target,"cur_weather":w}),
        )?])
    }
    pub(super) fn clock_request(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        if name == "CS_GAMETIME_ALIGN_REQ" {
            let v = self.clock_info()?;
            return Ok(Some(vec![self.r(
                "SC_GAMETIME_ALIGN_RSP",
                json!({"cur_time":v["current_gametime"],"cur_weather":v["current_weather"]}),
            )?]));
        }
        if name != "CS_GAMETIME_SETUP_REQ" {
            return Ok(None);
        }
        let reason = i64::from(self.content.enum_value(
            "EnmGameTimeLockReason",
            "ENM_GAME_TIME_LOCK_REASON_TRACKED_TASK",
        )?);
        let lock = r.get("lock").is_some();
        let unlock = r.get("unlock").is_some();
        let target = i(r, "slip_to_time");
        let mut weather = i(r, "weather");
        let mut v = json!({"result":self.invalid()?});
        if self.phase != Phase::Entered
            || !(0..2880).contains(&target)
            || weather != 0 && !self.weather_valid(weather)
            || lock && unlock
            || lock && i(r, "lock") != reason
            || unlock && i(r, "unlock") != reason
        {
            return Ok(Some(vec![self.r("SC_GAMETIME_SETUP_RES", v)?]));
        }
        let world = i(
            self.content
                .maps
                .get(&self.map)
                .context("Current map unavailable")?,
            "WorldID",
        );
        let tracked=!query(self.db()?,"SELECT 1 AS present FROM offline_quest_track t JOIN offline_quest q ON q.role=t.role AND q.type=t.type AND q.task=t.task WHERE t.role=?1 AND t.map IN (?2,?3) AND q.activated=1 AND q.finished=0 LIMIT 1",params![self.role()?,self.map,world])?.is_empty();
        let s = self.clock_state()?;
        let code = if lock && !tracked {
            self.catalog().code("ENM_TEXT_TASK_TRACK_NOT_TRACKED")?
        } else if unlock && s["locked"] != true {
            self.catalog().code("ENM_TEXT_TASK_TRACK_TOD_NOT_LOCKED")?
        } else if !lock && !unlock && s["locked"] == true {
            self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?
        } else {
            0
        };
        if code == 0 {
            if weather == 0 {
                weather = i(&s, "weather");
            }
            let now = (crate::now() * 1000).max(i(&s, "observed") as u64);
            self.set_feature_bytes(&format!("world_clock_{}",self.role()?),&serde_json::to_vec(&json!({"minutes":target%1440,"weather":weather,"anchor":now,"observed":now,"locked":lock||!unlock&&s["locked"]==true}))?)?;
            v = json!({"result":0,"slip_to_time":target,"weather":weather});
            if lock {
                v["lock"] = json!(reason);
            }
            if unlock {
                v["unlock"] = json!(reason);
            }
        } else {
            v["result"] = json!(code);
        }
        Ok(Some(vec![self.r("SC_GAMETIME_SETUP_RES", v)?]))
    }
}
