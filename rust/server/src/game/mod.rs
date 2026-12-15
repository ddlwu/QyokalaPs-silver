mod administration;
mod affinity;
pub mod attributes;
mod battle;
pub mod battle_codec;
mod cases;
mod characters;
mod clock;
mod collectibles;
pub mod content;
mod economy;
mod economy_operations;
mod equipment;
mod events;
mod features;
pub mod gacha;
mod graphic_guides;
mod guides;
mod letters;
mod milestones;
pub mod motives;
mod progression;
mod quest_actions;
mod quests;
mod settings;
mod shops;
mod social;
mod storage;
mod store;
mod teams;
mod temporary_teams;
#[cfg(test)]
mod tests;
mod traits;
mod travel;
mod vehicles;
mod world;
mod world_skills;
use crate::{
    accounts::{Account, Accounts},
    protocol::{Catalog, Envelope},
    transport::Application,
};
use anyhow::{Context, Result, ensure};
use content::Content;
use rusqlite::Connection;
use serde_json::{Value, json};
use std::{
    collections::{HashMap, HashSet},
    sync::Arc,
};
use storage::{blob, flag, integer as i, query, rows};
pub fn history_rows(db: &rusqlite::Connection, role: i64) -> Result<Vec<Value>> {
    query(
        db,
        "SELECT sequence,pool,item,tier,is_new,created FROM qy_gacha_draw WHERE role=?1 ORDER BY sequence DESC LIMIT 100",
        [role],
    )
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Phase {
    Connected,
    Account,
    Role,
    MapReady,
    Entered,
}
pub struct Game {
    accounts: Arc<Accounts>,
    pub content: Arc<Content>,
    account: Option<Account>,
    db: Option<Connection>,
    phase: Phase,
    map: i64,
    vars: HashMap<(i64, i64, i64), i64>,
    unsupported: HashSet<String>,
    auth_capacity: Arc<tokio::sync::Semaphore>,
    battles: battle::BattleState,
    temporary: temporary_teams::TemporaryState,
    travel: travel::TravelState,
    menu: milestones::MenuState,
}
impl Game {
    pub fn new(
        accounts: Arc<Accounts>,
        content: Arc<Content>,
        auth_capacity: Arc<tokio::sync::Semaphore>,
    ) -> Self {
        Self {
            battles: Default::default(),
            temporary: Default::default(),
            travel: Default::default(),
            menu: Default::default(),
            accounts,
            content,
            account: None,
            db: None,
            phase: Phase::Connected,
            map: 0,
            vars: HashMap::new(),
            unsupported: HashSet::new(),
            auth_capacity,
        }
    }
    fn catalog(&self) -> &Catalog {
        &self.content.seeds.catalog
    }
    fn role(&self) -> Result<i64> {
        Ok(self
            .account
            .as_ref()
            .context("Account login required")?
            .role_id)
    }
    fn db(&self) -> Result<&Connection> {
        self.db.as_ref().context("Account profile is not open")
    }
    fn r(&self, name: &str, value: Value) -> Result<Envelope> {
        self.catalog().reply(name, &value)
    }
    fn invalid(&self) -> Result<i32> {
        self.catalog().code("ENM_TEXT_PARAM_NOT_VALID")
    }
    fn reject(&mut self, name: &str, request: &Value) -> Result<Vec<Envelope>> {
        let Some(response) = self.content.response_pairs.get(name) else {
            anyhow::bail!("No recovered response contract for {name}")
        };
        let id = self.catalog().ids[response];
        let descriptor =
            &self.catalog().messages[self.catalog().command_type(id)?.trim_start_matches('.')];
        let request_descriptor = &self.catalog().messages[self
            .catalog()
            .command_type(self.catalog().ids[name])?
            .trim_start_matches('.')];
        let mut fields = json!({});
        for f in &descriptor.field {
            if matches!(f.name(), "result" | "ret") {
                fields[f.name()] = json!(self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?);
            } else if (f.name().ends_with("_id") || f.name().ends_with("_uid"))
                && request.get(f.name()).is_some_and(Value::is_number)
                && request_descriptor.field.iter().any(|source| {
                    source.name() == f.name()
                        && source.r#type() == f.r#type()
                        && source.type_name == f.type_name
                        && source.label() != prost_types::field_descriptor_proto::Label::Repeated
                })
                && f.label() != prost_types::field_descriptor_proto::Label::Repeated
                && f.oneof_index.is_none()
            {
                fields[f.name()] = request[f.name()].clone();
            }
        }
        let reply = self.r(response, fields)?;
        if self.unsupported.insert(name.to_owned()) {
            tracing::warn!(
                event = "RUST_HANDLER_PENDING",
                command = name,
                response,
                role = self.role()?
            );
        }
        Ok(vec![reply])
    }
    fn login(&mut self, request: &Value, connection: u64) -> Result<Vec<Envelope>> {
        ensure!(
            self.phase == Phase::Connected,
            "Account is already bound to this transport"
        );
        let attempt = (|| -> Result<Account> {
            let _permit = self
                .auth_capacity
                .clone()
                .try_acquire_owned()
                .context("Account login capacity reached")?;
            ensure!(
                !request["standalone"].as_bool().unwrap_or(false),
                "Disconnected login is unavailable"
            );
            let userid = String::from_utf8(blob(&request["userid"])?)?;
            let password = zeroize::Zeroizing::new(String::from_utf8(blob(&request["passwd"])?)?);
            let (name, mode) = Accounts::parse_native_username(&userid)?;
            let login = self.accounts.login(&name, &password, mode)?;
            self.accounts.revoke(&login.ticket)?;
            Ok(login.account)
        })();
        match attempt {
            Ok(account) => {
                let db = self.accounts.profile(&account)?;
                let map = db.query_row(
                    "SELECT map FROM qy_player WHERE id=?1",
                    [account.role_id],
                    |r| r.get(0),
                )?;
                ensure!(
                    self.content.loadable.contains(&map),
                    "Stored map is unavailable"
                );
                let reply=self.r("SC_ACCOUNT_LOGIN",json!({"result":0,"connect_identify_id":connection,"world_id":1,"timestamp":crate::now(),"userid":account.username,"brief_role":{"role_id":account.role_id}}))?;
                tracing::info!(event="GAME_ACCOUNT_BOUND",account_id=account.id,role=account.role_id,connection,tutorial=?account.tutorial);
                self.db = Some(db);
                self.account = Some(account);
                self.map = map;
                if let Err(e) = self.initialize_economy() {
                    self.account = None;
                    self.db = None;
                    self.map = 0;
                    return Err(e);
                }
                self.phase = Phase::Account;
                Ok(vec![reply])
            }
            Err(e) => {
                tracing::warn!(event="GAME_LOGIN_REJECTED",reason=%e);
                Ok(vec![self.r(
                    "SC_ACCOUNT_LOGIN",
                    json!({"result":self.invalid()?,"errormsg":"Local account login failed"}),
                )?])
            }
        }
    }
    fn dispatch(
        &mut self,
        name: &str,
        request: &Value,
        connection: u64,
        port: u16,
    ) -> Result<Vec<Envelope>> {
        if let Some(replies) = self.travel_request(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.travel_points(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.world_metadata_requests(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.battle(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.clock_request(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.progression(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.milestones(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.events(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.economy(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.wear(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.motive_skin(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.motives(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.character_growth(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.collectibles(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.store(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.shops(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.graphic_guides(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.traits(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.temporary_teams(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.regular_teams(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.vehicles(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.world_skills(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.letters(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.cases(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.social(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.affinity(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.gacha(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.guides(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.settings(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.quests(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.quest_lifecycle(name, request)? {
            return Ok(replies);
        }
        if let Some(replies) = self.world(name, request, connection, port)? {
            return Ok(replies);
        }
        if let Some(replies) = self.feature_requests(name, request)? {
            return Ok(replies);
        }
        self.reject(name, request)
    }
}
impl Application for Game {
    fn process(&mut self, envelope: Envelope, connection: u64, port: u16) -> Result<Vec<Envelope>> {
        ensure!(
            envelope.header.get(&1) == Some(&1),
            "Unsupported application version"
        );
        let command = envelope.command()?;
        let name = self
            .catalog()
            .commands
            .get(&command)
            .context("Unknown command")?
            .name
            .clone();
        let request = self
            .catalog()
            .decode(self.catalog().command_type(command)?, &envelope.body)?;
        if name == "CS_ACCOUNT_LOGIN" {
            return self.login(&request, connection);
        }
        ensure!(self.phase != Phase::Connected, "Account login required");
        let phase = self.phase;
        let map = self.map;
        let vars = self.vars.clone();
        let battles = self.battles.clone();
        let temporary = self.temporary.clone();
        let travel = self.travel.clone();
        let menu = self.menu.clone();
        let revision = self.db()?.total_changes();
        self.db()?.execute_batch("SAVEPOINT application_request")?;
        let outcome = (|| -> Result<Vec<Envelope>> {
            let mut replies = self.dispatch(&name, &request, connection, port)?;
            if self.phase == Phase::Entered {
                if name != "CS_LOCATION_SYNC" {
                    replies.extend(self.deliver_overflow()?);
                }
                replies.extend(self.quest_pump()?);
            }
            let menu_updates = self.menu_updates(revision, &replies)?;
            replies.extend(menu_updates);
            for envelope in &mut replies {
                if envelope.command()? == self.catalog().ids["SC_FIN_ENTER_MAP"] {
                    let mut value = self.catalog().decode(
                        self.catalog().command_type(envelope.command()?)?,
                        &envelope.body,
                    )?;
                    if i(&value, "result") == 0 {
                        value["task_data"] = self.task_data()?;
                        *envelope = self.r("SC_FIN_ENTER_MAP", value)?;
                    }
                }
            }
            ensure!(
                replies.len() <= 8192
                    && replies
                        .iter()
                        .try_fold(0usize, |sum, r| sum.checked_add(r.body.len()))
                        .is_some_and(|bytes| bytes <= 16 * 1024 * 1024),
                "Application response batch exceeds local resource bound"
            );
            tracing::debug!(event="GAME_COMMAND_HANDLED",role=self.role()?,map=self.map,command=%name,replies=replies.len());
            Ok(replies)
        })();
        match outcome {
            Ok(replies) => {
                self.db()?.execute_batch("RELEASE application_request")?;
                Ok(replies)
            }
            Err(e) => {
                self.db()?.execute_batch(
                    "ROLLBACK TO application_request; RELEASE application_request",
                )?;
                self.phase = phase;
                self.map = map;
                self.vars = vars;
                self.battles = battles;
                self.temporary = temporary;
                self.travel = travel;
                self.menu = menu;
                tracing::warn!(event="GAME_COMMAND_ROLLED_BACK",role=self.role()?,command=%name,error=%e);
                Err(e)
            }
        }
    }
    fn location(&mut self, request: Envelope) -> Result<()> {
        ensure!(
            request.header.get(&1) == Some(&1)
                && request.command()? == self.catalog().ids["CS_LOCATION_SYNC"],
            "Unexpected UDP application"
        );
        let decoded = self.catalog().decode(
            self.catalog().command_type(request.command()?)?,
            &request.body,
        )?;
        let travel = self.travel.clone();
        self.db()?.execute_batch("SAVEPOINT udp_position")?;
        match self.record_position(&decoded) {
            Ok(()) => {
                self.db()?.execute_batch("RELEASE udp_position")?;
                Ok(())
            }
            Err(e) => {
                self.db()?
                    .execute_batch("ROLLBACK TO udp_position; RELEASE udp_position")?;
                self.travel = travel;
                Err(e)
            }
        }
    }
}
