use crate::protocol::MAX_BYTES;
use aes_gcm::{
    Aes256Gcm, KeyInit, Nonce,
    aead::{Aead, Payload},
};
use anyhow::{Result, ensure};
use blake2::{
    Blake2bMac, Blake2bVar,
    digest::{Mac, Update, VariableOutput, consts::U32},
};
use subtle::ConstantTimeEq;
use zeroize::Zeroizing;

#[derive(Debug, PartialEq, Eq)]
pub struct Keys {
    pub client_rx_tcp: [u8; 32],
    pub client_tx_tcp: [u8; 32],
    pub client_rx_udp: [u8; 32],
    pub client_tx_udp: [u8; 32],
}
fn blake(input: &[u8], n: usize) -> Vec<u8> {
    let mut h = Blake2bVar::new(n).expect("fixed digest size");
    h.update(input);
    let mut out = vec![0; n];
    h.finalize_variable(&mut out).expect("matching digest size");
    out
}
fn channel(key: &[u8], label: &[u8], transcript: &[u8]) -> [u8; 32] {
    let mut h = <Blake2bMac<U32> as Mac>::new_from_slice(key).expect("fixed key size");
    Mac::update(&mut h, label);
    Mac::update(&mut h, transcript);
    h.finalize().into_bytes().into()
}
pub fn derive(ch: &[u8], sh: &[u8], shared: &[u8]) -> Result<Keys> {
    ensure!(
        ch.len() == 34 && sh.len() == 48 && shared.len() == 32,
        "Invalid KDF input"
    );
    let transcript = blake(&[ch, sh].concat(), 32);
    let master = Zeroizing::new(blake(&[shared, &ch[2..], &sh[16..]].concat(), 64));
    Ok(Keys {
        client_rx_tcp: channel(&master[..32], b"silver-gate-v1/tcp", &transcript),
        client_tx_tcp: channel(&master[32..], b"silver-gate-v1/tcp", &transcript),
        client_rx_udp: channel(&master[..32], b"silver-gate-v1/udp", &transcript),
        client_tx_udp: channel(&master[32..], b"silver-gate-v1/udp", &transcript),
    })
}
pub fn frame(kind: u8, body: &[u8]) -> Result<Vec<u8>> {
    ensure!(body.len() <= MAX_BYTES, "Frame exceeds bound");
    let mut out = Vec::with_capacity(body.len() + 5);
    out.push(kind);
    out.extend_from_slice(&(body.len() as u32).to_be_bytes());
    out.extend_from_slice(body);
    Ok(out)
}
pub struct Cipher {
    aes: Aes256Gcm,
    sequence: u64,
    exhausted: bool,
}
impl Cipher {
    pub fn new(key: &[u8; 32]) -> Self {
        Self {
            aes: Aes256Gcm::new(key.into()),
            sequence: 0,
            exhausted: false,
        }
    }
    fn nonce(&self) -> Result<[u8; 12]> {
        ensure!(!self.exhausted, "Cipher sequence exhausted");
        let mut n = [0; 12];
        n[..8].copy_from_slice(&self.sequence.to_le_bytes());
        Ok(n)
    }
    fn advance(&mut self) {
        if self.sequence == u64::MAX {
            self.exhausted = true
        } else {
            self.sequence += 1
        }
    }
    pub fn seal(&mut self, kind: u8, plain: &[u8]) -> Result<Vec<u8>> {
        ensure!(plain.len() <= MAX_BYTES - 28, "Plaintext exceeds bound");
        let nonce = self.nonce()?;
        let mut header = [0; 5];
        header[0] = kind;
        header[1..].copy_from_slice(&((plain.len() + 28) as u32).to_be_bytes());
        let cipher = self
            .aes
            .encrypt(
                Nonce::from_slice(&nonce),
                Payload {
                    msg: plain,
                    aad: &header,
                },
            )
            .map_err(|_| anyhow::anyhow!("Encryption failed"))?;
        self.advance();
        Ok([header.as_slice(), &nonce, &cipher].concat())
    }
    pub fn open(&mut self, kind: u8, body: &[u8]) -> Result<Vec<u8>> {
        ensure!(
            (28..=MAX_BYTES).contains(&body.len()),
            "Ciphertext bounds differ"
        );
        let nonce = self.nonce()?;
        ensure!(
            bool::from(nonce.ct_eq(&body[..12])),
            "Frame sequence differs"
        );
        let mut header = [0; 5];
        header[0] = kind;
        header[1..].copy_from_slice(&(body.len() as u32).to_be_bytes());
        let plain = self
            .aes
            .decrypt(
                Nonce::from_slice(&nonce),
                Payload {
                    msg: &body[12..],
                    aad: &header,
                },
            )
            .map_err(|_| anyhow::anyhow!("Frame authentication failed"))?;
        self.advance();
        Ok(plain)
    }
}
pub fn server_hello(ch: &[u8], id: u64, port: u16) -> Result<([u8; 48], Keys)> {
    ensure!(
        ch.len() == 34 && ch[..2] == [0, 1] && id != 0 && port != 0,
        "ClientHello differs from build 1.0.1.1"
    );
    let mut random = Zeroizing::new([0u8; 32]);
    getrandom::fill(random.as_mut()).map_err(|e| anyhow::anyhow!("Random source failed: {e}"))?;
    let secret = x25519_dalek::StaticSecret::from(*random);
    let pk = x25519_dalek::PublicKey::from(&secret);
    let peer = x25519_dalek::PublicKey::from(<[u8; 32]>::try_from(&ch[2..])?);
    let shared = secret.diffie_hellman(&peer);
    ensure!(shared.was_contributory(), "Invalid X25519 agreement");
    let mut sh = [0; 48];
    sh[1] = 1;
    sh[6..14].copy_from_slice(&id.to_be_bytes());
    sh[14..16].copy_from_slice(&port.to_be_bytes());
    sh[16..].copy_from_slice(pk.as_bytes());
    let keys = derive(ch, &sh, shared.as_bytes())?;
    Ok((sh, keys))
}
pub fn heartbeat() -> [u8; 12] {
    let mut body = [0; 12];
    let ms = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .expect("clock")
        .as_millis() as u64;
    body[..8].copy_from_slice(&ms.to_be_bytes());
    body
}
