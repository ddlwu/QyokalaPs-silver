use crate::{
    crypto::{self, Cipher},
    protocol::{Envelope, MAX_BYTES},
};
use aes_gcm::{
    Aes256Gcm, KeyInit, Nonce,
    aead::{Aead, Payload},
};
use anyhow::{Context, Result, ensure};
use sha2::{Digest, Sha256};
use std::{
    collections::HashMap,
    sync::{Arc, Mutex},
    time::{Duration, Instant},
};
use subtle::ConstantTimeEq;
use tokio::{
    io::{AsyncReadExt, AsyncWriteExt},
    net::{TcpListener, TcpStream, UdpSocket},
    sync::{Semaphore, watch},
    task::JoinSet,
    time::timeout,
};

const FRAME_DEADLINE: Duration = Duration::from_secs(45);
pub trait Application: Send + 'static {
    fn process(&mut self, request: Envelope, connection: u64, port: u16) -> Result<Vec<Envelope>>;
    fn location(&mut self, request: Envelope) -> Result<()>;
}
pub struct Handshake {
    pub id: u64,
    pub hello: [u8; 48],
    pub receive: Cipher,
    pub send: Cipher,
    pub udp: UdpChannel,
    finished: bool,
    established: bool,
}
impl Handshake {
    pub fn new(ch: &[u8], id: u64, port: u16) -> Result<Self> {
        let (hello, k) = crypto::server_hello(ch, id, port)?;
        Ok(Self {
            id,
            hello,
            receive: Cipher::new(&k.client_tx_tcp),
            send: Cipher::new(&k.client_rx_tcp),
            udp: UdpChannel::new(id, &k.client_tx_udp, &k.client_rx_udp),
            finished: false,
            established: false,
        })
    }
    pub fn read_finished(&mut self, body: &[u8]) -> Result<(bool, [u8; 16])> {
        ensure!(
            !self.finished && !self.established,
            "Duplicate ClientFinished"
        );
        let plain = self.receive.open(3, body)?;
        ensure!(
            plain.len() == 17 && matches!(plain[0], 1 | 2),
            "Unsupported ClientFinished"
        );
        let token = plain[1..].try_into()?;
        let resume = plain[0] == 2;
        ensure!(
            resume || plain[1..].iter().all(|b| *b == 0),
            "New session contains a resume token"
        );
        self.finished = true;
        Ok((resume, token))
    }
    pub fn complete(&mut self, token: &[u8; 16]) -> Result<Vec<u8>> {
        ensure!(
            self.finished && !self.established && token.iter().any(|b| *b != 0),
            "Invalid ServerFinished state"
        );
        let mut body = [0; 20];
        body[4..].copy_from_slice(token);
        let wire = self.send.seal(4, &body)?;
        self.established = true;
        Ok(wire)
    }
    pub fn open(&mut self, kind: u8, body: &[u8]) -> Result<Vec<u8>> {
        ensure!(
            self.established && matches!(kind, 5 | 6),
            "Unexpected application state"
        );
        let plain = self.receive.open(kind, body)?;
        ensure!(
            kind != 6 || plain.is_empty(),
            "Unexpected heartbeat payload"
        );
        Ok(plain)
    }
}
pub struct UdpResult {
    pub response: Option<Vec<u8>>,
    pub envelope: Option<Envelope>,
    pub duplicate: bool,
    pub out_of_order: bool,
}
pub struct UdpChannel {
    id: u64,
    receive: Aes256Gcm,
    send: Aes256Gcm,
    seen: HashMap<u64, ([u8; 32], Option<Vec<u8>>)>,
    highest: Option<u64>,
    send_sequence: Option<u64>,
}
impl UdpChannel {
    pub fn new(id: u64, receive: &[u8; 32], send: &[u8; 32]) -> Self {
        Self {
            id,
            receive: Aes256Gcm::new(receive.into()),
            send: Aes256Gcm::new(send.into()),
            seen: HashMap::new(),
            highest: None,
            send_sequence: Some(0),
        }
    }
    pub fn process(&mut self, packet: &[u8], acknowledge: bool) -> Result<UdpResult> {
        ensure!(
            (37..=1232).contains(&packet.len())
                && u64::from_be_bytes(packet[..8].try_into()?) == self.id,
            "UDP connection or bounds differ"
        );
        ensure!(packet[16..20] == [0; 4], "UDP nonce tail differs");
        let seq = u64::from_le_bytes(packet[8..16].try_into()?);
        let hash: [u8; 32] = Sha256::digest(packet).into();
        if let Some((old, response)) = self.seen.get(&seq) {
            ensure!(
                bool::from(hash.ct_eq(old)),
                "UDP nonce reused with different ciphertext"
            );
            return Ok(UdpResult {
                response: response.clone(),
                envelope: None,
                duplicate: true,
                out_of_order: false,
            });
        }
        ensure!(
            !self.highest.is_some_and(|h| h >= 64 && seq <= h - 64),
            "UDP replay window exceeded"
        );
        let plain = self
            .receive
            .decrypt(
                Nonce::from_slice(&packet[8..20]),
                Payload {
                    msg: &packet[20..],
                    aad: &packet[..8],
                },
            )
            .map_err(|_| anyhow::anyhow!("UDP authentication failed"))?;
        ensure!(!plain.is_empty(), "Empty UDP plaintext");
        let envelope = if plain[0] == 1 {
            Some(Envelope::decode(&plain[1..])?)
        } else {
            ensure!(
                plain.len() == 17 && plain[0] == 2,
                "Unsupported UDP plaintext"
            );
            None
        };
        let response = if acknowledge && envelope.is_none() {
            let seq = self.send_sequence.context("UDP send sequence exhausted")?;
            let mut header = [0; 20];
            header[..8].copy_from_slice(&packet[..8]);
            header[8..16].copy_from_slice(&seq.to_le_bytes());
            let mut ack = [0; 17];
            ack[0] = 3;
            ack[1..9].copy_from_slice(&plain[1..9]);
            ack[9..].copy_from_slice(&crypto::heartbeat()[..8]);
            let body = self
                .send
                .encrypt(
                    Nonce::from_slice(&header[8..]),
                    Payload {
                        msg: &ack,
                        aad: &header[..8],
                    },
                )
                .map_err(|_| anyhow::anyhow!("UDP encryption failed"))?;
            self.send_sequence = seq.checked_add(1);
            Some([header.as_slice(), &body].concat())
        } else {
            None
        };
        let out_of_order = self.highest.is_some_and(|h| seq < h);
        let highest = self.highest.map_or(seq, |h| h.max(seq));
        self.highest = Some(highest);
        self.seen.insert(seq, (hash, response.clone()));
        if highest >= 64 {
            self.seen.retain(|&n, _| n > highest - 64);
        }
        Ok(UdpResult {
            response,
            envelope,
            duplicate: false,
            out_of_order,
        })
    }
}
struct Slot<A> {
    application: A,
    generation: u64,
    connection: u64,
    cancel: Option<watch::Sender<bool>>,
    expires: Option<Instant>,
}
pub struct Lease<A> {
    slot: Arc<Mutex<Slot<A>>>,
    generation: u64,
    pub token: [u8; 16],
    pub resumed: bool,
    pub previous: u64,
    cancelled: watch::Receiver<bool>,
    grace: Duration,
}
impl<A> Drop for Lease<A> {
    fn drop(&mut self) {
        if let Ok(mut s) = self.slot.lock()
            && s.generation == self.generation
            && s.expires.is_none()
        {
            if let Some(cancel) = s.cancel.take() {
                let _ = cancel.send(true);
            }
            s.expires = Some(Instant::now() + self.grace);
        }
        use zeroize::Zeroize;
        self.token.zeroize();
    }
}
type SessionRegistry<A> = Mutex<HashMap<[u8; 32], Arc<Mutex<Slot<A>>>>>;
pub struct Sessions<A> {
    slots: SessionRegistry<A>,
    grace: Duration,
    maximum: usize,
}
impl<A: Application> Default for Sessions<A> {
    fn default() -> Self {
        Self::new(Duration::from_secs(120), 128)
    }
}
impl<A: Application> Sessions<A> {
    pub fn new(grace: Duration, maximum: usize) -> Self {
        Self {
            slots: Mutex::new(HashMap::new()),
            grace,
            maximum,
        }
    }
    pub fn open(
        &self,
        resuming: bool,
        mut token: [u8; 16],
        connection: u64,
        make: impl FnOnce() -> A,
    ) -> Result<Lease<A>> {
        ensure!(
            connection != 0
                && (1..=4096).contains(&self.maximum)
                && !self.grace.is_zero()
                && self.grace <= Duration::from_secs(3600),
            "Invalid session configuration"
        );
        let mut slots = self
            .slots
            .lock()
            .map_err(|_| anyhow::anyhow!("Session registry poisoned"))?;
        let now = Instant::now();
        slots.retain(|_, slot| slot.lock().is_ok_and(|s| s.expires.is_none_or(|e| e > now)));
        let slot = if resuming {
            ensure!(token.iter().any(|b| *b != 0), "Empty resume token");
            let key: [u8; 32] = Sha256::digest(token).into();
            slots
                .get(&key)
                .context("Resume token is unknown or expired")?
                .clone()
        } else {
            ensure!(token == [0; 16], "New session contains a token");
            ensure!(
                slots.len() < self.maximum,
                "Session retention capacity reached"
            );
            getrandom::fill(&mut token)
                .map_err(|e| anyhow::anyhow!("Random source failed: {e}"))?;
            ensure!(token != [0; 16], "Empty random token");
            let key: [u8; 32] = Sha256::digest(token).into();
            ensure!(!slots.contains_key(&key), "Resume token collision");
            let slot = Arc::new(Mutex::new(Slot {
                application: make(),
                generation: 0,
                connection: 0,
                cancel: None,
                expires: None,
            }));
            slots.insert(key, slot.clone());
            slot
        };
        let (generation, previous, cancelled) = {
            let mut s = slot
                .lock()
                .map_err(|_| anyhow::anyhow!("Session slot poisoned"))?;
            let generation = s
                .generation
                .checked_add(1)
                .context("Session generation exhausted")?;
            if let Some(old) = s.cancel.take() {
                let _ = old.send(true);
            }
            let (cancel, cancelled) = watch::channel(false);
            let previous = s.connection;
            s.connection = connection;
            s.generation = generation;
            s.expires = None;
            s.cancel = Some(cancel);
            (generation, previous, cancelled)
        };
        Ok(Lease {
            slot,
            generation,
            token,
            resumed: resuming,
            previous,
            cancelled,
            grace: self.grace,
        })
    }
    pub fn detach(&self, lease: &Lease<A>) {
        if let Ok(mut s) = lease.slot.lock()
            && s.generation == lease.generation
        {
            s.cancel = None;
            s.expires = Some(Instant::now() + self.grace);
        }
    }
}
impl<A: Application> Lease<A> {
    fn current(s: &Slot<A>, generation: u64) -> bool {
        s.generation == generation && s.expires.is_none() && s.cancel.is_some()
    }
    pub fn process(&self, request: Envelope, port: u16) -> Result<Vec<Envelope>> {
        let mut s = self
            .slot
            .lock()
            .map_err(|_| anyhow::anyhow!("Session slot poisoned"))?;
        ensure!(
            Self::current(&s, self.generation),
            "Transport was superseded"
        );
        let connection = s.connection;
        s.application.process(request, connection, port)
    }
    fn location(&self, request: Envelope) -> Result<()> {
        let mut s = self
            .slot
            .lock()
            .map_err(|_| anyhow::anyhow!("Session slot poisoned"))?;
        ensure!(
            Self::current(&s, self.generation),
            "Transport was superseded"
        );
        s.application.location(request)
    }
}
pub async fn read_frame(stream: &mut TcpStream) -> Result<(u8, Vec<u8>)> {
    timeout(FRAME_DEADLINE, async {
        let mut header = [0; 5];
        stream.read_exact(&mut header).await?;
        let size = u32::from_be_bytes(header[1..].try_into()?) as usize;
        ensure!(size <= MAX_BYTES, "Frame exceeds size bound");
        let mut body = vec![0; size];
        stream.read_exact(&mut body).await?;
        Ok((header[0], body))
    })
    .await
    .context("Frame deadline exceeded")?
}
pub async fn write_frame(stream: &mut TcpStream, wire: &[u8]) -> Result<()> {
    timeout(FRAME_DEADLINE, stream.write_all(wire))
        .await
        .context("Write deadline exceeded")??;
    Ok(())
}
type UdpClients<A> = Arc<Mutex<HashMap<u64, (UdpChannel, Arc<Lease<A>>)>>>;
struct Cleanup<A: Application> {
    id: u64,
    lease: Option<Arc<Lease<A>>>,
    sessions: Arc<Sessions<A>>,
    clients: UdpClients<A>,
}
impl<A: Application> Drop for Cleanup<A> {
    fn drop(&mut self) {
        if let Ok(mut all) = self.clients.lock() {
            all.remove(&self.id);
        }
        if let Some(lease) = &self.lease {
            self.sessions.detach(lease);
        }
    }
}
pub struct Gate<A> {
    listener: TcpListener,
    udp: Arc<UdpSocket>,
    sessions: Arc<Sessions<A>>,
    capacity: Arc<Semaphore>,
    factory: Arc<dyn Fn() -> A + Send + Sync>,
    map_ready: Option<(u32, u32)>,
}
impl<A: Application> Gate<A> {
    pub async fn bind(
        port: u16,
        sessions: Arc<Sessions<A>>,
        capacity: Arc<Semaphore>,
        factory: Arc<dyn Fn() -> A + Send + Sync>,
        map_ready: Option<(u32, u32)>,
    ) -> Result<Self> {
        let listener = TcpListener::bind((std::net::Ipv4Addr::LOCALHOST, port)).await?;
        let udp = Arc::new(UdpSocket::bind(listener.local_addr()?).await?);
        Ok(Self {
            listener,
            udp,
            sessions,
            capacity,
            factory,
            map_ready,
        })
    }
    pub fn port(&self) -> Result<u16> {
        Ok(self.listener.local_addr()?.port())
    }
    pub async fn run(self, mut stop: watch::Receiver<bool>) -> Result<()> {
        let clients: UdpClients<A> = Arc::new(Mutex::new(HashMap::new()));
        let mut jobs = JoinSet::new();
        let port = self.port()?;
        let mut rejected_udp = 0u64;
        let packets = Arc::new(Semaphore::new(32));
        let mut buffer = [0; 1233];
        tracing::info!(event = "GATE_READY", port, backend = "rust");
        loop {
            tokio::select! {
                biased;
                _=stop.changed()=>break,
                Some(result)=jobs.join_next(),if !jobs.is_empty()=>{if let Err(e)=result{tracing::error!(event="GATE_TASK_FAILED",error=%e);}},
                accepted=self.listener.accept()=>{
                    let (stream,peer)=accepted?;if !peer.ip().is_loopback(){continue;}
                    let Ok(permit)=self.capacity.clone().try_acquire_owned()else{continue};stream.set_nodelay(true)?;
                    let sessions=self.sessions.clone();let factory=self.factory.clone();let clients=clients.clone();let stopping=stop.clone();let map_ready=self.map_ready;
                    jobs.spawn(async move{let _permit=permit;if let Err(e)=connection(stream,port,sessions,factory,clients,stopping,map_ready).await{tracing::debug!(event="TCP_CLOSED",error=%e);}});
                }
                packet=self.udp.recv_from(&mut buffer)=>{
                    let (n,peer)=packet?;if !peer.ip().is_loopback()||!(37..=1232).contains(&n){continue;}
                    let id=u64::from_be_bytes(buffer[..8].try_into()?);
                    // Datagram crypto is bounded to 1232 bytes. DB work is dispatched
                    // below, outside the Tokio reactor and the connection-map lock.
                    let result={let mut all=clients.lock().map_err(|_|anyhow::anyhow!("UDP registry poisoned"))?;
                        all.get_mut(&id).map(|(channel,lease)|channel.process(&buffer[..n],true).map(|result|(result,lease.clone()))) };
                    if let Some(Ok((result,lease)))=result{
                        if let Some(response)=result.response{self.udp.send_to(&response,peer).await?;}
                        if let Some(envelope)=result.envelope && !result.out_of_order && !result.duplicate {
                            let Ok(permit)=packets.clone().try_acquire_owned()else{continue};
                            jobs.spawn(async move{let _permit=permit;match tokio::task::spawn_blocking(move||lease.location(envelope)).await{Ok(Ok(()))=>{},other=>tracing::debug!(event="UDP_LOCATION_REJECTED",connection=id,error=?other)}});
                        }
                    }else if let Some(Err(e))=result{rejected_udp=rejected_udp.saturating_add(1);if rejected_udp<=3||rejected_udp.is_multiple_of(128){tracing::warn!(event="UDP_REJECTED",connection=id,count=rejected_udp,error=%e);}}
                }
            }
        }
        drop(self.listener);
        drop(self.udp);
        if timeout(Duration::from_secs(6), async {
            while jobs.join_next().await.is_some() {}
        })
        .await
        .is_err()
        {
            jobs.abort_all();
            while jobs.join_next().await.is_some() {}
        }
        Ok(())
    }
}
async fn connection<A: Application>(
    mut stream: TcpStream,
    port: u16,
    sessions: Arc<Sessions<A>>,
    factory: Arc<dyn Fn() -> A + Send + Sync>,
    clients: UdpClients<A>,
    mut stop: watch::Receiver<bool>,
    map_ready: Option<(u32, u32)>,
) -> Result<()> {
    let mut cleanup = Cleanup {
        id: 0,
        lease: None,
        sessions: sessions.clone(),
        clients: clients.clone(),
    };
    let mut connection_id = 0;
    let work = async {
        let (kind, ch) = read_frame(&mut stream).await?;
        ensure!(kind == 1, "Expected ClientHello");
        for _ in 0..16 {
            let mut random = [0; 8];
            getrandom::fill(&mut random)
                .map_err(|e| anyhow::anyhow!("Random source failed: {e}"))?;
            connection_id = u64::from_le_bytes(random);
            if connection_id != 0
                && !clients
                    .lock()
                    .map_err(|_| anyhow::anyhow!("UDP registry poisoned"))?
                    .contains_key(&connection_id)
            {
                break;
            }
        }
        ensure!(connection_id != 0, "Connection ID allocation failed");
        cleanup.id = connection_id;
        let mut handshake = Handshake::new(&ch, connection_id, port)?;
        write_frame(&mut stream, &crypto::frame(2, &handshake.hello)?).await?;
        let (kind, finished) = read_frame(&mut stream).await?;
        ensure!(kind == 3, "Expected ClientFinished");
        let (resume, token) = handshake.read_finished(&finished)?;
        let registry = sessions.clone();
        let create = factory.clone();
        let opened = Arc::new(
            tokio::task::spawn_blocking(move || {
                registry.open(resume, token, connection_id, || create())
            })
            .await??,
        );
        let mut superseded = opened.cancelled.clone();
        cleanup.lease = Some(opened.clone());
        write_frame(&mut stream, &handshake.complete(&opened.token)?).await?;
        tracing::info!(
            event = if resume {
                "TRANSPORT_RESUMED"
            } else {
                "TRANSPORT_ESTABLISHED"
            },
            connection_id,
            previous = opened.previous
        );
        let Handshake {
            mut receive,
            mut send,
            udp,
            ..
        } = handshake;
        {
            let mut all = clients
                .lock()
                .map_err(|_| anyhow::anyhow!("UDP registry poisoned"))?;
            ensure!(!all.contains_key(&connection_id), "Connection ID collision");
            all.insert(connection_id, (udp, opened.clone()));
        }
        loop {
            let (kind, body) = tokio::select! {biased;_=superseded.changed()=>break,result=read_frame(&mut stream)=>result?};
            ensure!(matches!(kind, 5 | 6), "Unexpected application kind");
            let plain = receive.open(kind, &body)?;
            if kind == 6 {
                ensure!(plain.is_empty(), "Unexpected heartbeat payload");
                write_frame(&mut stream, &send.seal(6, &crypto::heartbeat())?).await?;
                continue;
            }
            let envelope = Envelope::decode(&plain)?;
            let application = opened.clone();
            let replies =
                tokio::task::spawn_blocking(move || application.process(envelope, port)).await??;
            let mut previous = None;
            for reply in replies {
                let command = reply.command()?;
                if map_ready
                    .is_some_and(|(accepted, ready)| previous == Some(accepted) && command == ready)
                {
                    tokio::time::sleep(Duration::from_millis(50)).await;
                }
                write_frame(&mut stream, &send.seal(5, &reply.encode()?)?).await?;
                previous = Some(command);
            }
        }
        Ok(())
    };
    let result: Result<()> = tokio::select! {result=work=>result,_=stop.changed()=>Ok(())};
    result
}
