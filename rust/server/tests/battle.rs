use anyhow::Result;
use qyokala_server::game::battle_codec::*;
use serde_json::{Value, json};
#[test]
fn battle_codec_matches_native_capture_and_contexts() -> Result<()> {
    let data: Value = serde_json::from_slice(&std::fs::read(
        std::path::PathBuf::from(env!("CARGO_MANIFEST_DIR"))
            .join("../../tests/Fixtures/battle_format.json"),
    )?)?;
    for v in data["context_vectors"].as_array().unwrap() {
        assert_eq!(
            hex::encode(context(
                u64::from_str_radix(v["role_hex"].as_str().unwrap(), 16)?,
                v["world"].as_u64().unwrap() as u32,
                v["attribute"].as_u64().unwrap() as u32
            )?),
            v["context_hex"].as_str().unwrap()
        );
    }
    let row = &data["row"];
    let bytes = encode_row(row)?;
    assert_eq!(hex::encode(&bytes), data["protobuf_hex"].as_str().unwrap());
    assert_eq!(&decode_row(&bytes)?, row);
    let v = &data["native_mode_2"];
    let role = u64::from_str_radix(v["role_hex"].as_str().unwrap(), 16)?;
    let attribute = v["attribute"].as_u64().unwrap() as u32;
    let cipher = hex::decode(v["ciphertext_hex"].as_str().unwrap())?;
    let plain = hex::decode(v["plaintext_hex"].as_str().unwrap())?;
    assert_eq!(decrypt(role, 1, attribute, &cipher)?, plain);
    assert_eq!(encrypt(role, 1, attribute, &plain)?, cipher);
    assert_eq!(&decode_row(&plain)?, row);
    let mut modes = std::collections::HashSet::new();
    for role in 1..50 {
        modes.insert(context(role, 1, 15)?[0]);
        assert_eq!(decrypt(role, 1, 15, &encrypt(role, 1, 15, &bytes)?)?, bytes);
    }
    assert_eq!(modes.len(), 3);
    assert!(context(0, 1, 15).is_err());
    assert!(decrypt(1337, 1, 15, &[0; 15]).is_err());
    let mut bad = row.clone();
    bad["MAXHP"] = json!(0);
    assert!(encode_row(&bad).is_err());
    bad = row.clone();
    bad["unknown"] = json!(1);
    assert!(encode_row(&bad).is_err());
    Ok(())
}
