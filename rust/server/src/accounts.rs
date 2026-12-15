use anyhow::{Context, Result, bail, ensure};
use argon2::{Argon2, PasswordHash, PasswordHasher, PasswordVerifier, password_hash::SaltString};
use rusqlite::{Connection, OptionalExtension, params};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    fs,
    path::{Path, PathBuf},
    sync::Arc,
    time::Duration,
};
use zeroize::Zeroizing;

#[derive(Clone, Copy, Debug, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "snake_case")]
pub enum TutorialMode {
    Play,
    Skip,
}
impl TutorialMode {
    fn text(self) -> &'static str {
        match self {
            Self::Play => "play",
            Self::Skip => "skip",
        }
    }
}

#[derive(Debug, Clone, Serialize, PartialEq, Eq)]
pub struct Account {
    pub id: i64,
    pub username: String,
    pub tutorial: TutorialMode,
    pub role_id: i64,
}
#[derive(Serialize)]
pub struct Login {
    pub account: Account,
    pub created: bool,
    pub ticket: String,
    pub expires_at: u64,
}

// A short-lived SQLite connection is owned only by the blocking worker executing
// this operation. An HTTP async task never holds a synchronous DB lock.
#[derive(Clone)]
pub struct Accounts {
    root: PathBuf,
    schema: String,
    pub seeds: Arc<crate::profiles::ProfileSeeds>,
}
impl Accounts {
    pub fn open(root: impl AsRef<Path>, schema: impl AsRef<Path>) -> Result<Self> {
        fs::create_dir_all(root.as_ref().join("profiles"))?;
        let data = schema
            .as_ref()
            .parent()
            .context("Schema has no data directory")?;
        let store = Self {
            root: fs::canonicalize(root)?,
            schema: fs::read_to_string(schema.as_ref())?,
            seeds: Arc::new(crate::profiles::ProfileSeeds::load(data)?),
        };
        let db = store.connect()?;
        db.execute_batch(
            "CREATE TABLE IF NOT EXISTS accounts(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          canonical TEXT NOT NULL UNIQUE,
          username TEXT NOT NULL,
          password_hash TEXT NOT NULL,
          tutorial TEXT NOT NULL CHECK(tutorial IN ('play','skip')),
          created INTEGER NOT NULL);
          CREATE TABLE IF NOT EXISTS tickets(
          hash BLOB PRIMARY KEY, account_id INTEGER NOT NULL REFERENCES accounts(id),
          expires INTEGER NOT NULL);
          CREATE INDEX IF NOT EXISTS tickets_expiry ON tickets(expires);",
        )?;
        Ok(store)
    }
    fn connect(&self) -> Result<Connection> {
        let db = Connection::open(self.root.join("accounts.sqlite3"))?;
        db.busy_timeout(Duration::from_secs(5))?;
        db.pragma_update(None, "foreign_keys", true)?;
        db.pragma_update(None, "journal_mode", "WAL")?;
        db.pragma_update(None, "synchronous", "FULL")?;
        Ok(db)
    }
    pub fn normalize(name: &str) -> Result<(String, String)> {
        let display = name.trim();
        ensure!(
            !display.is_empty()
                && display.len() <= 32
                && display
                    .bytes()
                    .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'_' | b'-' | b'.')),
            "Use 1-32 ASCII letters, numbers, dots, underscores or hyphens for the username"
        );
        Ok((display.to_owned(), display.to_ascii_lowercase()))
    }
    pub fn parse_native_username(userid: &str) -> Result<(String, TutorialMode)> {
        if let Some(rest) = userid.strip_prefix("QY1|") {
            let (mode, username) = rest
                .split_once('|')
                .context("Invalid local login extension")?;
            let mode = parse_mode(mode)?;
            let (display, _) = Self::normalize(username)?;
            Ok((display, mode))
        } else {
            let (display, _) = Self::normalize(userid)?;
            Ok((display, TutorialMode::Play))
        }
    }
    pub fn profile_path(&self, account: &Account) -> PathBuf {
        // User input is never used in a filesystem path.
        self.root
            .join("profiles")
            .join(format!("{}.sqlite3", account.id))
    }
    pub fn login(&self, username: &str, password: &str, tutorial: TutorialMode) -> Result<Login> {
        let (display, canonical) = Self::normalize(username)?;
        ensure!(
            !password.is_empty() && password.len() <= 128,
            "Password must contain 1-128 bytes"
        );
        let mut db = self.connect()?;
        let stored: Option<(i64, String, String, String)> = db
            .query_row(
                "SELECT id,username,password_hash,tutorial FROM accounts WHERE canonical=?1",
                [&canonical],
                |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?)),
            )
            .optional()?;
        let (account, created) = if let Some((id, name, hash, mode)) = stored {
            let parsed = PasswordHash::new(&hash)
                .map_err(|_| anyhow::anyhow!("Stored password hash is invalid"))?;
            ensure!(
                Argon2::default()
                    .verify_password(password.as_bytes(), &parsed)
                    .is_ok(),
                "Username or password is incorrect"
            );
            (
                Account {
                    id,
                    username: name,
                    tutorial: parse_mode(&mode)?,
                    role_id: role_id(id)?,
                },
                false,
            )
        } else {
            let mut salt = [0u8; 16];
            getrandom::fill(&mut salt).map_err(|e| anyhow::anyhow!("Random source failed: {e}"))?;
            let salt = SaltString::encode_b64(&salt)
                .map_err(|e| anyhow::anyhow!("Salt encoding failed: {e}"))?;
            let hash = Argon2::default()
                .hash_password(password.as_bytes(), &salt)
                .map_err(|e| anyhow::anyhow!("Password hashing failed: {e}"))?
                .to_string();
            let tx = db.transaction_with_behavior(rusqlite::TransactionBehavior::Immediate)?;
            // Competing registrations cannot replace the winning account or its password.
            let exists: bool = tx.query_row(
                "SELECT EXISTS(SELECT 1 FROM accounts WHERE canonical=?1)",
                [&canonical],
                |r| r.get(0),
            )?;
            if exists {
                drop(tx);
                return self.login(username, password, tutorial);
            }
            tx.execute("INSERT INTO accounts(canonical,username,password_hash,tutorial,created) VALUES(?1,?2,?3,?4,?5)", params![canonical, display, hash, tutorial.text(), crate::now()])?;
            let id = tx.last_insert_rowid();
            let account = Account {
                id,
                username: display,
                tutorial,
                role_id: role_id(id)?,
            };
            // Commit ownership before creating the separate profile file. A crash
            // cannot leave an orphan profile whose ID is reused by another user.
            // Failed profile preparation is retried only after password verification.
            tx.commit()?;
            (account, true)
        };
        self.initialize_profile(&account)?;
        let mut raw = Zeroizing::new([0u8; 32]);
        getrandom::fill(raw.as_mut()).map_err(|e| anyhow::anyhow!("Random source failed: {e}"))?;
        let ticket = hex::encode(raw.as_ref());
        let digest = Sha256::digest(ticket.as_bytes());
        let expires_at = crate::now() + 600;
        let tx = db.transaction()?;
        tx.execute("DELETE FROM tickets WHERE expires<=?1", [crate::now()])?;
        tx.execute(
            "INSERT INTO tickets VALUES(?1,?2,?3)",
            params![digest.as_slice(), account.id, expires_at],
        )?;
        tx.commit()?;
        Ok(Login {
            account,
            created,
            ticket,
            expires_at,
        })
    }
    pub fn authenticate(&self, ticket: &str) -> Result<Account> {
        ensure!(
            ticket.len() == 64 && ticket.bytes().all(|v| v.is_ascii_hexdigit()),
            "Invalid login ticket"
        );
        let digest = Sha256::digest(ticket.as_bytes());
        let row: Option<(i64, String, String)> = self.connect()?.query_row(
            "SELECT a.id,a.username,a.tutorial FROM accounts a JOIN tickets t ON t.account_id=a.id WHERE t.hash=?1 AND t.expires>?2",
            params![digest.as_slice(), crate::now()], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?))).optional()?;
        let (id, username, mode) = row.context("Login ticket is expired or unknown")?;
        Ok(Account {
            id,
            username,
            tutorial: parse_mode(&mode)?,
            role_id: role_id(id)?,
        })
    }
    pub fn revoke(&self, ticket: &str) -> Result<()> {
        let digest = Sha256::digest(ticket.as_bytes());
        self.connect()?
            .execute("DELETE FROM tickets WHERE hash=?1", [digest.as_slice()])?;
        Ok(())
    }
    pub fn inspect(&self, account: &Account) -> Result<serde_json::Value> {
        let db = self.profile(account)?;
        let map: i64 = db.query_row(
            "SELECT map FROM qy_player WHERE id=?1",
            [account.role_id],
            |r| r.get(0),
        )?;
        Ok(
            serde_json::json!({"account":account,"map_id":map,"migration_stage":"accounts_and_protocol","gameplay_ready":false}),
        )
    }
    pub fn profile(&self, account: &Account) -> Result<Connection> {
        let db = Connection::open(self.profile_path(account))?;
        db.busy_timeout(Duration::from_secs(5))?;
        db.pragma_update(None, "foreign_keys", true)?;
        Ok(db)
    }
    fn initialize_profile(&self, account: &Account) -> Result<()> {
        let mut db = self.profile(account)?;
        db.pragma_update(None, "journal_mode", "WAL")?;
        db.pragma_update(None, "synchronous", "FULL")?;
        let version: i64 = db.pragma_query_value(None, "user_version", |r| r.get(0))?;
        ensure!(version <= 12, "Profile schema is newer than this runtime");
        if version == 12 {
            let existing: Option<(i64, String)> = db
                .query_row("SELECT account,tutorial FROM qy_account_seed", [], |r| {
                    Ok((r.get(0)?, r.get(1)?))
                })
                .optional()?;
            if let Some((id, mode)) = existing {
                ensure!(
                    id == account.id && mode == account.tutorial.text(),
                    "Profile ownership or tutorial mode does not match"
                );
                let present: bool = db.query_row(
                    "SELECT EXISTS(SELECT 1 FROM qy_player WHERE id=?1)",
                    [account.role_id],
                    |r| r.get(0),
                )?;
                ensure!(present, "Profile player row is missing");
                return Ok(());
            }
        }
        let tx = db.transaction()?;
        tx.execute_batch(&self.schema)?;
        tx.execute_batch("CREATE TABLE IF NOT EXISTS qy_account_seed(account INTEGER PRIMARY KEY, tutorial TEXT NOT NULL);")?;
        let existing: Option<(i64, String)> = tx
            .query_row("SELECT account,tutorial FROM qy_account_seed", [], |r| {
                Ok((r.get(0)?, r.get(1)?))
            })
            .optional()?;
        if let Some((id, mode)) = existing {
            ensure!(
                id == account.id && mode == account.tutorial.text(),
                "Profile ownership or tutorial mode does not match"
            );
        } else {
            let count: i64 = tx.query_row("SELECT COUNT(*) FROM qy_player", [], |r| r.get(0))?;
            ensure!(
                count == 0,
                "Refusing to adopt a pre-existing unowned profile"
            );
            let map = self.seeds.map(account.tutorial)?;
            tx.execute(
                "INSERT INTO qy_player VALUES(?1,?2,?3,?4)",
                params![
                    account.role_id,
                    account.username.as_bytes(),
                    b"Qyokala".as_slice(),
                    map
                ],
            )?;
            self.seeds.seed(&tx, account)?;
            tx.execute(
                "INSERT INTO qy_account_seed VALUES(?1,?2)",
                params![account.id, account.tutorial.text()],
            )?;
        }
        tx.pragma_update(None, "user_version", 12)?;
        tx.commit()?;
        Ok(())
    }
}
fn role_id(id: i64) -> Result<i64> {
    id.checked_add(10000)
        .context("Account ID exceeds role range")
}
fn parse_mode(mode: &str) -> Result<TutorialMode> {
    match mode {
        "play" => Ok(TutorialMode::Play),
        "skip" => Ok(TutorialMode::Skip),
        _ => bail!("Stored tutorial mode is invalid"),
    }
}
