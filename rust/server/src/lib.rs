pub mod accounts;
pub mod crypto;
pub mod game;
pub mod http;
pub mod profiles;
pub mod protocol;
pub mod transport;

pub const CLIENT_SHA256: &str = "a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45";

pub fn now() -> u64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .expect("clock predates epoch")
        .as_secs()
}
