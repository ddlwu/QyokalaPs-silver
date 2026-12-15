use anyhow::{Result, ensure};
use rusqlite::{Connection, Params, types::ValueRef};
use serde_json::{Value, json};
pub fn flag(value: &Value, key: &str) -> bool {
    value[key]
        .as_bool()
        .unwrap_or_else(|| value[key].as_i64().is_some_and(|n| n != 0))
}

pub fn query(db: &Connection, sql: &str, args: impl Params) -> Result<Vec<Value>> {
    let mut command = db.prepare_cached(sql)?;
    let names: Vec<_> = command
        .column_names()
        .iter()
        .map(|s| s.to_string())
        .collect();
    let mut rows = command.query(args)?;
    let mut out = Vec::new();
    while let Some(row) = rows.next()? {
        ensure!(out.len() < 100_000, "Database result exceeds bound");
        let mut object = serde_json::Map::new();
        for (i, name) in names.iter().enumerate() {
            let value = match row.get_ref(i)? {
                ValueRef::Null => Value::Null,
                ValueRef::Integer(n) => json!(n),
                ValueRef::Real(n) => {
                    ensure!(n.is_finite(), "Nonfinite stored value");
                    json!(n)
                }
                ValueRef::Text(s) => json!(std::str::from_utf8(s)?),
                ValueRef::Blob(s) => json!(s),
            };
            object.insert(name.clone(), value);
        }
        out.push(Value::Object(object));
    }
    Ok(out)
}
pub fn integer(value: &Value, name: &str) -> i64 {
    value[name].as_i64().unwrap_or(0)
}
pub fn rows<'a>(value: &'a Value, name: &str) -> &'a [Value] {
    value[name].as_array().map(Vec::as_slice).unwrap_or(&[])
}
pub fn blob(value: &Value) -> Result<Vec<u8>> {
    if let Some(s) = value.as_str() {
        return Ok(s.as_bytes().to_vec());
    }
    let Some(a) = value.as_array() else {
        return Ok(Vec::new());
    };
    ensure!(
        a.len() <= crate::protocol::MAX_BYTES,
        "Byte array exceeds bound"
    );
    a.iter()
        .map(|v| {
            Ok(u8::try_from(
                v.as_u64().ok_or_else(|| anyhow::anyhow!("Invalid byte"))?,
            )?)
        })
        .collect()
}
