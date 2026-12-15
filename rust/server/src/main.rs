use anyhow::{Context, Result, bail};
use qyokala_server::{
    accounts::Accounts,
    http::{App, serve},
    protocol::Catalog,
};
use std::{path::PathBuf, sync::Arc};

#[tokio::main]
async fn main() -> Result<()> {
    tracing_subscriber::fmt()
        .json()
        .with_env_filter(
            tracing_subscriber::EnvFilter::try_from_default_env().unwrap_or_else(|_| "info".into()),
        )
        .with_target(false)
        .init();
    let mut data = PathBuf::from("server");
    let mut state = PathBuf::from("server/state/rust");
    let mut port = 31280u16;
    let mut args = std::env::args().skip(1);
    let mut inspect = None;
    let mut gate_port = None;
    let mut audit = false;
    while let Some(arg) = args.next() {
        match arg.as_str() {
            "--audit-content" => audit = true,
            "--data" => data = PathBuf::from(args.next().context("Missing --data value")?),
            "--state" => state = PathBuf::from(args.next().context("Missing --state value")?),
            "--http-port" => port = args.next().context("Missing port")?.parse()?,
            "--inspect-message" => inspect = Some(args.next().context("Missing message name")?),
            "--experimental-gate-port" => {
                gate_port = Some(
                    args.next()
                        .context("Missing gateway port")?
                        .parse::<u16>()?,
                )
            }
            "--help" => {
                println!(
                    "Qyokala Rust migration runtime (Hyper HTTP/1.1)\n--data server --state server/state/rust --http-port 31280\n--inspect-message msg.TypeName\n--audit-content (read-only content and quest support report)\n--experimental-gate-port 31214 (live-client parity unverified)"
                );
                return Ok(());
            }
            _ => bail!("Unknown argument: {arg}"),
        }
    }
    if let Some(name) = inspect {
        let catalog = Catalog::load(&data.join("protocol"))?;
        println!(
            "{:#?}",
            catalog.messages.get(&name).context("Message not found")?
        );
        return Ok(());
    }
    if audit {
        let seeds = Arc::new(qyokala_server::profiles::ProfileSeeds::load(&data)?);
        let content = qyokala_server::game::content::Content::load(&data, seeds)?;
        println!("{}", serde_json::to_string_pretty(&content.audit())?);
        return Ok(());
    }
    let accounts = Arc::new(Accounts::open(state, data.join("schema.sql"))?);
    let command_count = accounts.seeds.catalog.commands.len();
    anyhow::ensure!(
        gate_port.is_none_or(|g| g != 0 && g != port),
        "Gateway port must be nonzero and differ from HTTP"
    );
    let auth_capacity = Arc::new(tokio::sync::Semaphore::new(4));
    let mut services = tokio::task::JoinSet::new();
    let (stop, stopping) = tokio::sync::watch::channel(false);
    let gate = if let Some(gate_port) = gate_port {
        use qyokala_server::{
            game::{Game, content::Content},
            transport::{Gate, Sessions},
        };
        let content = Arc::new(Content::load(&data, accounts.seeds.clone())?);
        let map_ready = Some((
            accounts.seeds.catalog.ids["SC_ENTER_MAP"],
            accounts.seeds.catalog.ids["SC_MAP_READY_NTF"],
        ));
        let a = accounts.clone();
        let c = content.clone();
        let capacity = auth_capacity.clone();
        Some(
            Gate::bind(
                gate_port,
                Arc::new(Sessions::default()),
                Arc::new(tokio::sync::Semaphore::new(16)),
                Arc::new(move || Game::new(a.clone(), c.clone(), capacity.clone())),
                map_ready,
            )
            .await?,
        )
    } else {
        None
    };
    let app = App {
        accounts,
        http_port: port,
        hash_capacity: auth_capacity,
        experimental_gate: gate_port,
    };
    let listener = tokio::net::TcpListener::bind((std::net::Ipv4Addr::LOCALHOST, port)).await?;
    tracing::info!(event="RUST_HTTP_READY",address=%listener.local_addr()?,commands=command_count,gameplay_ready=false);
    services.spawn(serve(listener, app, stopping.clone()));
    if let Some(gate) = gate {
        services.spawn(gate.run(stopping));
    }
    let result = tokio::select! {result=services.join_next()=>{result.context("Server tasks disappeared")?.context("Server task panicked")?},_=tokio::signal::ctrl_c()=>Ok(())};
    let _ = stop.send(true);
    while let Some(result) = services.join_next().await {
        result??;
    }
    result?;
    tracing::info!(event = "RUST_STOPPED");
    Ok(())
}
