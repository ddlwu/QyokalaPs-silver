//! Build 1.0.1.1 protocol. Provenance: legacy BattleDataBuild.cs and battle_format.json.
use aes::{
    Aes128,
    cipher::{BlockDecrypt, BlockEncrypt, KeyInit, generic_array::GenericArray},
};
use anyhow::{Context, Result, ensure};
use serde_json::{Value, json};
use zeroize::Zeroize;
pub const FIELDS: [(u32, &str); 39] = [
    (2, "AttributeID"),
    (3, "AttributeGrowthID"),
    (4, "MAXHP"),
    (5, "ATK"),
    (6, "Def"),
    (7, "DEF_ElementDamage_Res"),
    (8, "DEF_Tenacity"),
    (9, "MaxStun"),
    (10, "ATK_Slash_Spec"),
    (11, "ATK_Strike_Spec"),
    (12, "ATK_Pierce_Spec"),
    (13, "ATK_Fire_Spec"),
    (14, "ATK_Ice_Spec"),
    (15, "ATK_Thunder_Spec"),
    (16, "ATK_Gravity_Spec"),
    (17, "ATK_Radiation_Spec"),
    (18, "ATK_Burst_Spec"),
    (20, "DEF_BloodElement_Silver"),
    (21, "DEF_BloodElement_BlackIron"),
    (22, "DEF_BloodElement_Fire"),
    (23, "DEF_BloodElement_Ice"),
    (24, "DEF_BloodElement_Thunder"),
    (25, "DEF_BloodElement_Gravity"),
    (26, "DEF_BloodElement_Radiation"),
    (27, "Stagger_Max"),
    (28, "Stagger_RecoveryDelay"),
    (29, "Stagger_RecoveryRate"),
    (30, "Stagger_ProtectionTime"),
    (31, "Counterattack_Max"),
    (32, "Counterattack_RecoveryDelay"),
    (33, "Counterattack_RecoveryRate"),
    (34, "Counterattack_ProtectionTime"),
    (35, "Counterattack_Multiplier"),
    (36, "DEF_AbnElem_Threshold"),
    (37, "ATK_PursueScale_Damage"),
    (38, "DEF_PursueScale_Damage_Sub"),
    (39, "ATK_Pursue_Damage"),
    (40, "DEF_Pursue_Damage_Sub"),
    (41, "Stagger_TriggerCount"),
];
fn mix(v: u64) -> u64 {
    let v = (v ^ (v >> 33)).wrapping_mul(0xff51afd7ed558ccd);
    let v = (v ^ (v >> 33)).wrapping_mul(0xc4ceb9fe1a85ec53);
    v ^ (v >> 33)
}
pub fn context(role: u64, world: u32, attribute: u32) -> Result<[u8; 17]> {
    ensure!(
        role > 0 && world > 0 && attribute > 0,
        "Invalid battle context"
    );
    let v = mix(role.wrapping_add(0x9e3779b97f4a7c15));
    let v = mix(v ^ u64::from(world).wrapping_sub(0x40a7b892e31b1a47));
    let v = mix(v ^ u64::from(attribute).wrapping_add(0x94d049bb133111eb));
    let mut out = [0; 17];
    out[0] = (mix(v ^ 0x3c79ac492ba7b653) % 3) as u8;
    out[1..9].copy_from_slice(&mix(v ^ 0x0a24baed4963ee407).to_le_bytes());
    out[9..].copy_from_slice(&mix(v ^ 0x9fb21c651e98df25).to_le_bytes());
    Ok(out)
}
fn validate(row: &Value) -> Result<()> {
    let object = row.as_object().context("Battle row is not an object")?;
    ensure!(
        object.len() == FIELDS.len()
            && FIELDS
                .iter()
                .all(|(n, key)| row[*key].as_i64().is_some_and(|v| if *n == 40 {
                    (i64::from(i32::MIN)..=i64::from(i32::MAX)).contains(&v)
                } else {
                    (0..=i64::from(u32::MAX)).contains(&v)
                })),
        "Battle row differs from build field set"
    );
    ensure!(
        row["AttributeID"].as_i64().unwrap() > 0 && row["MAXHP"].as_i64().unwrap() > 0,
        "Battle row has invalid identity or health"
    );
    Ok(())
}
fn put(mut value: u64, out: &mut Vec<u8>) {
    while value >= 128 {
        out.push(value as u8 | 128);
        value >>= 7;
    }
    out.push(value as u8);
}
pub fn encode_row(row: &Value) -> Result<Vec<u8>> {
    validate(row)?;
    let mut out = Vec::new();
    for (field, key) in FIELDS {
        let v = row[key].as_i64().unwrap();
        if v != 0 {
            put(u64::from(field) << 3, &mut out);
            put(v as u64, &mut out);
        }
    }
    Ok(out)
}
pub fn decode_row(payload: &[u8]) -> Result<Value> {
    ensure!(
        !payload.is_empty() && payload.len() <= 65536,
        "Battle row exceeds bound"
    );
    let mut out = json!({});
    for (_, key) in FIELDS {
        out[key] = json!(0);
    }
    for f in crate::protocol::fields(payload)? {
        if let Some((_, key)) = FIELDS.iter().find(|(n, _)| *n == f.number) {
            ensure!(f.wire == 0, "Battle row wire differs");
            let n = f.integer;
            out[*key] = json!(if f.number == 40 {
                i64::from(n as i32)
            } else {
                i64::from(n as u32)
            });
        }
    }
    validate(&out)?;
    Ok(out)
}
fn transform(data: &[u8], c: &[u8; 17], decrypt: bool) -> Result<Vec<u8>> {
    let key = &c[1..];
    match c[0] {
        0 => {
            ensure!(
                !data.is_empty() && data.len().is_multiple_of(16),
                "Battle AES extent differs"
            );
            let aes =
                Aes128::new_from_slice(key).map_err(|_| anyhow::anyhow!("Invalid AES key"))?;
            let mut out = data.to_vec();
            for block in out.chunks_exact_mut(16) {
                if decrypt {
                    aes.decrypt_block(GenericArray::from_mut_slice(block));
                } else {
                    aes.encrypt_block(GenericArray::from_mut_slice(block));
                }
            }
            Ok(out)
        }
        1 => {
            ensure!(
                data.len() >= 8 && data.len().is_multiple_of(4),
                "Battle XXTEA extent differs"
            );
            let mut v: Vec<_> = data
                .chunks_exact(4)
                .map(|b| u32::from_le_bytes(b.try_into().unwrap()))
                .collect();
            let mut k: [u32; 4] = std::array::from_fn(|i| {
                u32::from_le_bytes(key[i * 4..i * 4 + 4].try_into().unwrap())
            });
            let n = v.len();
            let rounds = 6 + 52 / n;
            let delta = 0x9e3779b9u32;
            let mx = |z: u32, y: u32, sum: u32, p: usize, e: usize| {
                ((z >> 5) ^ (y << 2)).wrapping_add((y >> 3) ^ (z << 4))
                    ^ ((sum ^ y).wrapping_add(k[(p & 3) ^ e] ^ z))
            };
            if decrypt {
                let mut sum = (rounds as u32).wrapping_mul(delta);
                let mut y = v[0];
                while sum != 0 {
                    let e = ((sum >> 2) & 3) as usize;
                    for p in (1..n).rev() {
                        v[p] = v[p].wrapping_sub(mx(v[p - 1], y, sum, p, e));
                        y = v[p];
                    }
                    v[0] = v[0].wrapping_sub(mx(v[n - 1], y, sum, 0, e));
                    y = v[0];
                    sum = sum.wrapping_sub(delta);
                }
            } else {
                let mut sum = 0u32;
                let mut z = v[n - 1];
                for _ in 0..rounds {
                    sum = sum.wrapping_add(delta);
                    let e = ((sum >> 2) & 3) as usize;
                    for p in 0..n - 1 {
                        v[p] = v[p].wrapping_add(mx(z, v[p + 1], sum, p, e));
                        z = v[p];
                    }
                    v[n - 1] = v[n - 1].wrapping_add(mx(z, v[0], sum, n - 1, e));
                    z = v[n - 1];
                }
            }
            let out = v.iter().flat_map(|x| x.to_le_bytes()).collect();
            v.zeroize();
            k.zeroize();
            Ok(out)
        }
        2 => {
            let mut s: [u8; 256] = std::array::from_fn(|n| n as u8);
            let mut j = 0usize;
            for n in 0..256 {
                j = (j + usize::from(s[n]) + usize::from(key[n & 15])) & 255;
                s.swap(n, j);
            }
            let mut i = 0usize;
            j = 0;
            let out = data
                .iter()
                .map(|b| {
                    i = (i + 1) & 255;
                    j = (j + usize::from(s[i])) & 255;
                    s.swap(i, j);
                    b ^ s[(usize::from(s[i]) + usize::from(s[j])) & 255]
                })
                .collect();
            s.zeroize();
            Ok(out)
        }
        _ => anyhow::bail!("Unknown battle mode"),
    }
}
pub fn encrypt(role: u64, world: u32, attribute: u32, payload: &[u8]) -> Result<Vec<u8>> {
    ensure!(
        !payload.is_empty() && payload.len() <= 65536,
        "Battle plaintext exceeds bound"
    );
    let mut c = context(role, world, attribute)?;
    let raw = payload.len() + 4;
    let size = match c[0] {
        0 => raw.div_ceil(16) * 16,
        1 => (raw.div_ceil(4) * 4).max(8),
        _ => raw,
    };
    let mut plain = vec![0; size];
    plain[..4].copy_from_slice(&(payload.len() as u32).to_le_bytes());
    plain[4..4 + payload.len()].copy_from_slice(payload);
    let result = transform(&plain, &c, false);
    plain.zeroize();
    c.zeroize();
    result
}
pub fn decrypt(role: u64, world: u32, attribute: u32, ciphertext: &[u8]) -> Result<Vec<u8>> {
    ensure!(
        (4..=65552).contains(&ciphertext.len()),
        "Battle ciphertext exceeds bound"
    );
    let mut c = context(role, world, attribute)?;
    let result = transform(ciphertext, &c, true);
    c.zeroize();
    let mut plain = result?;
    let n = u32::from_le_bytes(plain[..4].try_into().unwrap()) as usize;
    let valid = (1..=65536).contains(&n) && n <= plain.len() - 4;
    let out = if valid {
        plain[4..4 + n].to_vec()
    } else {
        vec![]
    };
    plain.zeroize();
    ensure!(valid, "Battle length prefix is invalid");
    Ok(out)
}
