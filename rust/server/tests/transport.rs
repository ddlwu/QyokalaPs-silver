use aes_gcm::{
    Aes256Gcm, KeyInit, Nonce,
    aead::{Aead, Payload},
};
use anyhow::Result;
use qyokala_server::{
    crypto::{self, Cipher},
    protocol::Envelope,
    transport::{Application, Gate, Sessions, UdpChannel, read_frame, write_frame},
};
use std::{collections::BTreeMap, sync::Arc, time::Duration};
use tokio::{
    net::{TcpStream, UdpSocket},
    sync::{Semaphore, watch},
    time::timeout,
};

#[derive(Default)]
struct Counter {
    requests: u8,
}
impl Application for Counter {
    fn process(
        &mut self,
        mut request: Envelope,
        _connection: u64,
        _port: u16,
    ) -> Result<Vec<Envelope>> {
        self.requests += 1;
        request.body = vec![self.requests];
        Ok(vec![request])
    }
    fn location(&mut self, _request: Envelope) -> Result<()> {
        Ok(())
    }
}
struct Client {
    stream: TcpStream,
    receive: Cipher,
    send: Cipher,
    token: [u8; 16],
    id: u64,
    keys: crypto::Keys,
}
impl Client {
    async fn connect(port: u16, resume: Option<[u8; 16]>) -> Result<Self> {
        let mut stream = TcpStream::connect((std::net::Ipv4Addr::LOCALHOST, port)).await?;
        let secret = x25519_dalek::StaticSecret::from([7; 32]);
        let pk = x25519_dalek::PublicKey::from(&secret);
        let ch = [&[0, 1][..], pk.as_bytes()].concat();
        write_frame(&mut stream, &crypto::frame(1, &ch)?).await?;
        let (kind, sh) = read_frame(&mut stream).await?;
        assert_eq!(kind, 2);
        assert_eq!(sh.len(), 48);
        assert_eq!(u16::from_be_bytes(sh[14..16].try_into()?), port);
        let peer = x25519_dalek::PublicKey::from(<[u8; 32]>::try_from(&sh[16..])?);
        let shared = secret.diffie_hellman(&peer);
        let keys = crypto::derive(&ch, &sh, shared.as_bytes())?;
        let mut send = Cipher::new(&keys.client_tx_tcp);
        let mut receive = Cipher::new(&keys.client_rx_tcp);
        let mut finished = [0; 17];
        finished[0] = if resume.is_some() { 2 } else { 1 };
        finished[1..].copy_from_slice(&resume.unwrap_or([0; 16]));
        write_frame(&mut stream, &send.seal(3, &finished)?).await?;
        let (kind, body) = read_frame(&mut stream).await?;
        assert_eq!(kind, 4);
        let done = receive.open(4, &body)?;
        assert_eq!(done.len(), 20);
        assert_eq!(&done[..4], &[0; 4]);
        let token = done[4..].try_into()?;
        Ok(Self {
            stream,
            receive,
            send,
            token,
            id: u64::from_be_bytes(sh[6..14].try_into()?),
            keys,
        })
    }
    async fn count(&mut self) -> Result<u8> {
        let e = Envelope {
            header: BTreeMap::from([(1, 1), (2, 99)]),
            body: Vec::new(),
        };
        write_frame(&mut self.stream, &self.send.seal(5, &e.encode()?)?).await?;
        let (kind, body) = read_frame(&mut self.stream).await?;
        assert_eq!(kind, 5);
        let e = Envelope::decode(&self.receive.open(5, &body)?)?;
        Ok(e.body[0])
    }
    async fn request(
        &mut self,
        catalog: &qyokala_server::protocol::Catalog,
        name: &str,
        fields: serde_json::Value,
        count: usize,
    ) -> Result<Vec<serde_json::Value>> {
        let command = catalog.ids[name];
        let request = Envelope {
            header: BTreeMap::from([(1, 1), (2, u64::from(command))]),
            body: catalog.encode(catalog.command_type(command)?, &fields)?,
        };
        write_frame(&mut self.stream, &self.send.seal(5, &request.encode()?)?).await?;
        let mut replies = Vec::new();
        for _ in 0..count {
            let (kind, body) = read_frame(&mut self.stream).await?;
            assert_eq!(kind, 5);
            let e = Envelope::decode(&self.receive.open(5, &body)?)?;
            replies.push(catalog.decode(catalog.command_type(e.command()?)?, &e.body)?);
        }
        Ok(replies)
    }
}

#[tokio::test]
async fn encrypted_native_account_map_and_reconnect_use_rust_game_handlers() -> Result<()> {
    use qyokala_server::{
        accounts::Accounts,
        game::{Game, content::Content},
    };
    use serde_json::json;
    let directory = tempfile::tempdir()?;
    let data = std::path::PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../../server");
    let accounts = Arc::new(Accounts::open(directory.path(), data.join("schema.sql"))?);
    let content = Arc::new(Content::load(&data, accounts.seeds.clone())?);
    let cat = &content.seeds.catalog;
    let auth = Arc::new(Semaphore::new(4));
    let a = accounts.clone();
    let c = content.clone();
    let gate = Gate::bind(
        0,
        Arc::new(Sessions::default()),
        Arc::new(Semaphore::new(16)),
        Arc::new(move || Game::new(a.clone(), c.clone(), auth.clone())),
        None,
    )
    .await?;
    let port = gate.port()?;
    let (stop, stopping) = watch::channel(false);
    let task = tokio::spawn(gate.run(stopping));
    let mut client = Client::connect(port, None).await?;
    let login = client
        .request(
            cat,
            "CS_ACCOUNT_LOGIN",
            json!({"userid":"QY1|skip|socket-player","passwd":"local-test-password"}),
            1,
        )
        .await?;
    assert_eq!(login[0]["result"], 0);
    let role = login[0]["brief_role"]["role_id"].as_i64().unwrap();
    let login = client
        .request(cat, "CS_ROLE_LOGIN", json!({"role_id":role}), 1)
        .await?;
    assert_eq!(login[0]["map_id"], 100001001001i64);
    let map = json!({"role_id":role,"map_id":100001001001i64});
    client.request(cat, "CS_ENTER_MAP", map.clone(), 2).await?;
    let finished = client.request(cat, "CS_FIN_ENTER_MAP", map, 1).await?;
    assert_eq!(finished[0]["result"], 0);
    assert_eq!(finished[0]["role_info"]["base_info"]["role_id"], role);
    let token = client.token;
    drop(client);
    let mut client = Client::connect(port, Some(token)).await?;
    let guides = client
        .request(cat, "CS_ROOKIE_GUIDE_INFOS_REQ", json!({}), 1)
        .await?;
    assert_eq!(guides[0]["guide_infos"].as_array().unwrap().len(), 343);
    let list = client
        .request(cat, "CS_REQ_CHARACTER_LIST", json!({}), 1)
        .await?;
    assert_eq!(list[0]["list"][0]["character_id"], 1002);
    let pools = client
        .request(cat, "CS_Get_Pool_Info_Req", json!({}), 1)
        .await?;
    assert_eq!(pools[0]["result"], 0);
    assert!(!pools[0]["pool_info"].as_array().unwrap().is_empty());
    let unpaid = client
        .request(cat, "CS_Do_Gacha_Req", json!({"pool_id":1001}), 1)
        .await?;
    assert_eq!(unpaid[0]["result"], cat.code("ENM_TEXT_GACHA_COST_ERR")?);
    stop.send(true)?;
    timeout(Duration::from_secs(8), task).await???;
    Ok(())
}
fn udp_packet(id: u64, seq: u64, key: &[u8; 32], plain: &[u8]) -> Result<Vec<u8>> {
    let mut header = [0; 20];
    header[..8].copy_from_slice(&id.to_be_bytes());
    header[8..16].copy_from_slice(&seq.to_le_bytes());
    let aes = Aes256Gcm::new(key.into());
    let cipher = aes
        .encrypt(
            Nonce::from_slice(&header[8..]),
            Payload {
                msg: plain,
                aad: &header[..8],
            },
        )
        .map_err(|_| anyhow::anyhow!("test encryption failed"))?;
    Ok([header.as_slice(), &cipher].concat())
}
#[tokio::test]
async fn real_tcp_handshake_resume_takeover_udp_and_shutdown() -> Result<()> {
    let sessions = Arc::new(Sessions::<Counter>::default());
    let gate = Gate::bind(
        0,
        sessions,
        Arc::new(Semaphore::new(16)),
        Arc::new(Counter::default),
        None,
    )
    .await?;
    let port = gate.port()?;
    let (stop, stopping) = watch::channel(false);
    let task = tokio::spawn(gate.run(stopping));
    let mut first = Client::connect(port, None).await?;
    assert_eq!(first.count().await?, 1);
    let token = first.token;
    let mut resumed = Client::connect(port, Some(token)).await?;
    assert_eq!(resumed.token, token);
    assert_eq!(resumed.count().await?, 2);
    assert_ne!(first.id, resumed.id);
    assert!(
        timeout(Duration::from_secs(2), read_frame(&mut first.stream))
            .await?
            .is_err()
    );
    write_frame(&mut resumed.stream, &resumed.send.seal(6, &[])?).await?;
    let (kind, body) = read_frame(&mut resumed.stream).await?;
    assert_eq!(kind, 6);
    let heartbeat = resumed.receive.open(kind, &body)?;
    assert_eq!(heartbeat.len(), 12);
    assert!(u64::from_be_bytes(heartbeat[..8].try_into()?) > 1_700_000_000_000);
    let udp = UdpSocket::bind((std::net::Ipv4Addr::LOCALHOST, 0)).await?;
    let mut ping = [0; 17];
    ping[0] = 2;
    ping[1..9].copy_from_slice(&123456789u64.to_be_bytes());
    let packet = udp_packet(resumed.id, 0, &resumed.keys.client_tx_udp, &ping)?;
    udp.send_to(&packet, (std::net::Ipv4Addr::LOCALHOST, port))
        .await?;
    let mut buffer = [0; 128];
    let (n, _) = timeout(Duration::from_secs(2), udp.recv_from(&mut buffer)).await??;
    let response = buffer[..n].to_vec();
    assert_eq!(n, 53);
    let aes = Aes256Gcm::new((&resumed.keys.client_rx_udp).into());
    let plain = aes
        .decrypt(
            Nonce::from_slice(&response[8..20]),
            Payload {
                msg: &response[20..],
                aad: &response[..8],
            },
        )
        .map_err(|_| anyhow::anyhow!("test decrypt failed"))?;
    assert_eq!(plain[0], 3);
    assert_eq!(&plain[1..9], &ping[1..9]);
    udp.send_to(&packet, (std::net::Ipv4Addr::LOCALHOST, port))
        .await?;
    let (n, _) = timeout(Duration::from_secs(2), udp.recv_from(&mut buffer)).await??;
    assert_eq!(buffer[..n], response);
    stop.send(true)?;
    timeout(Duration::from_secs(8), task).await???;
    Ok(())
}
#[test]
fn replay_window_rejects_tampering_and_does_not_reapply_out_of_order_location() -> Result<()> {
    let mut channel = UdpChannel::new(42, &[1; 32], &[2; 32]);
    let mut ping = [0; 17];
    ping[0] = 2;
    let original = udp_packet(42, 2, &[1; 32], &ping)?;
    let a = channel.process(&original, true)?;
    assert!(!a.duplicate && !a.out_of_order);
    assert!(channel.process(&original, true)?.duplicate);
    let mut changed = original.clone();
    *changed.last_mut().unwrap() ^= 1;
    assert!(channel.process(&changed, true).is_err());
    assert!(
        channel
            .process(&udp_packet(42, 1, &[1; 32], &ping)?, true)?
            .out_of_order
    );
    channel.process(&udp_packet(42, 66, &[1; 32], &ping)?, true)?;
    assert!(channel.process(&original, true).is_err());
    let mut wrong_tail = udp_packet(42, 67, &[1; 32], &ping)?;
    wrong_tail[16] = 1;
    assert!(channel.process(&wrong_tail, true).is_err());
    Ok(())
}
#[test]
fn session_capacity_expiry_and_stale_generation_are_enforced() -> Result<()> {
    let sessions = Sessions::new(Duration::from_millis(10), 1);
    let first = sessions.open(false, [0; 16], 1, Counter::default)?;
    assert!(sessions.open(false, [0; 16], 2, Counter::default).is_err());
    assert!(sessions.open(true, [9; 16], 2, Counter::default).is_err());
    let replacement = sessions.open(true, first.token, 2, Counter::default)?;
    let e = Envelope {
        header: BTreeMap::from([(1, 1), (2, 99)]),
        body: Vec::new(),
    };
    assert!(first.process(e.clone(), 30014).is_err());
    sessions.detach(&first);
    assert_eq!(replacement.process(e, 30014)?[0].body, [1]);
    sessions.detach(&replacement);
    std::thread::sleep(Duration::from_millis(15));
    assert!(
        sessions
            .open(true, replacement.token, 3, Counter::default)
            .is_err()
    );
    let abandoned = sessions.open(false, [0; 16], 3, Counter::default)?;
    let abandoned_token = abandoned.token;
    drop(abandoned);
    std::thread::sleep(Duration::from_millis(15));
    assert!(
        sessions
            .open(true, abandoned_token, 4, Counter::default)
            .is_err()
    );
    assert!(sessions.open(false, [0; 16], 4, Counter::default).is_ok());
    Ok(())
}
