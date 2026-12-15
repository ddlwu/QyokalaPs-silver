use anyhow::Result;
use qyokala_server::{
    accounts::Accounts,
    http::{App, serve},
};
use std::{sync::Arc, time::Duration};
use tokio::{
    io::{AsyncReadExt, AsyncWriteExt},
    net::{TcpListener, TcpStream},
    sync::{Semaphore, watch},
    time::timeout,
};

#[tokio::test]
async fn history_requires_login_and_cannot_read_another_accounts_draws() -> Result<()> {
    use http_body_util::{BodyExt, Full};
    use hyper::{Request, StatusCode, body::Bytes};
    use qyokala_server::accounts::TutorialMode;
    let root = std::path::PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../..");
    let directory = tempfile::tempdir()?;
    let accounts = Arc::new(Accounts::open(
        directory.path(),
        root.join("server/schema.sql"),
    )?);
    let a = accounts.login("history-a", "password", TutorialMode::Skip)?;
    let b = accounts.login("history-b", "password", TutorialMode::Skip)?;
    for (login, item) in [(&a, 12345), (&b, 67890)] {
        accounts.profile(&login.account)?.execute("INSERT INTO qy_gacha_draw(role,pool,item,tier,is_new,created) VALUES(?1,1001,?2,'ssr',1,1700000000)",rusqlite::params![login.account.role_id,item])?;
    }
    let app = App {
        accounts: accounts.clone(),
        http_port: 31280,
        hash_capacity: Arc::new(Semaphore::new(2)),
        experimental_gate: None,
    };
    let request = |path: &str, ticket: Option<&str>| {
        let mut r = Request::builder()
            .uri(path)
            .header("Host", "127.0.0.1:31280");
        if let Some(ticket) = ticket {
            r = r.header("Cookie", format!("qyokala_session={ticket}"));
        }
        r.body(Full::new(Bytes::new())).unwrap()
    };
    assert_eq!(
        app.clone()
            .handle(request("/records.json", None))
            .await
            .unwrap()
            .status(),
        StatusCode::UNAUTHORIZED
    );
    for (login, owned, other) in [(&a, 12345, 67890), (&b, 67890, 12345)] {
        let r = app
            .clone()
            .handle(request(
                "/api/gacha/history?role=10001",
                Some(&login.ticket),
            ))
            .await
            .unwrap();
        assert_eq!(r.status(), StatusCode::OK);
        let value: serde_json::Value =
            serde_json::from_slice(&r.into_body().collect().await?.to_bytes())?;
        assert_eq!(value["records"].as_array().unwrap().len(), 1);
        assert_eq!(value["records"][0]["item"], owned);
        assert!(!value.to_string().contains(&other.to_string()));
    }
    accounts.revoke(&a.ticket)?;
    assert_eq!(
        app.handle(request("/records", Some(&a.ticket)))
            .await
            .unwrap()
            .status(),
        StatusCode::UNAUTHORIZED
    );
    Ok(())
}

#[tokio::test]
async fn hyper_http1_serves_real_socket_and_limits_request_body() -> Result<()> {
    let root = std::path::PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../..");
    let temp = tempfile::tempdir()?;
    let listener = TcpListener::bind((std::net::Ipv4Addr::LOCALHOST, 0)).await?;
    let address = listener.local_addr()?;
    let app = App {
        experimental_gate: None,
        accounts: Arc::new(Accounts::open(temp.path(), root.join("server/schema.sql"))?),
        http_port: address.port(),
        hash_capacity: Arc::new(Semaphore::new(2)),
    };
    let (stop, stopping) = watch::channel(false);
    let task = tokio::spawn(serve(listener, app, stopping));
    for (request, expected) in [
        (
            format!("GET /health HTTP/1.1\r\nHost: {address}\r\nConnection: close\r\n\r\n"),
            "HTTP/1.1 200",
        ),
        (
            format!(
                "POST /api/login HTTP/1.1\r\nHost: {address}\r\nContent-Type: application/json\r\nContent-Length: 5000\r\nConnection: close\r\n\r\n{}",
                "x".repeat(5000)
            ),
            "HTTP/1.1 413",
        ),
        (
            "GET /health HTTP/1.1\r\nHost: attacker.invalid\r\nConnection: close\r\n\r\n"
                .to_owned(),
            "HTTP/1.1 400",
        ),
    ] {
        let mut client = TcpStream::connect(address).await?;
        client.write_all(request.as_bytes()).await?;
        let mut response = Vec::new();
        timeout(Duration::from_secs(3), client.read_to_end(&mut response)).await??;
        let response = std::str::from_utf8(&response)?;
        assert!(response.starts_with(expected), "{response}");
        if expected == "HTTP/1.1 200" {
            assert!(response.contains("\"http\":\"hyper\""));
        }
    }
    stop.send(true)?;
    timeout(Duration::from_secs(8), task).await???;
    Ok(())
}
