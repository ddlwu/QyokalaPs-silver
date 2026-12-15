use anyhow::{Context, Result, bail, ensure};
use prost::Message;
use prost_types::{
    DescriptorProto, EnumDescriptorProto, FieldDescriptorProto, FileDescriptorSet,
    field_descriptor_proto::{Label, Type},
};
use serde::Deserialize;
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, HashMap},
    fs,
    path::Path,
};

pub const MAX_BYTES: usize = 4 * 1024 * 1024;
const MAX_FIELDS: usize = 4096;
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Envelope {
    pub header: BTreeMap<u32, u64>,
    pub body: Vec<u8>,
}
#[derive(Debug)]
pub struct Field<'a> {
    pub number: u32,
    pub wire: u8,
    pub integer: u64,
    pub data: &'a [u8],
}
pub fn varint(bytes: &[u8], pos: &mut usize) -> Result<u64> {
    let mut value = 0;
    for shift in (0..70).step_by(7) {
        let b = *bytes.get(*pos).context("Truncated varint")?;
        *pos += 1;
        ensure!(shift != 63 || b <= 1, "Varint overflow");
        value |= u64::from(b & 127) << shift;
        if b < 128 {
            return Ok(value);
        }
    }
    bail!("Varint exceeds ten bytes")
}
fn put_varint(out: &mut Vec<u8>, mut value: u64) {
    while value >= 128 {
        out.push((value as u8 & 127) | 128);
        value >>= 7;
    }
    out.push(value as u8);
}
fn tag(out: &mut Vec<u8>, number: u32, wire: u8) {
    put_varint(out, (u64::from(number) << 3) | u64::from(wire));
}
fn bytes(out: &mut Vec<u8>, number: u32, data: &[u8]) {
    tag(out, number, 2);
    put_varint(out, data.len() as u64);
    out.extend_from_slice(data);
}
pub fn fields(data: &[u8]) -> Result<Vec<Field<'_>>> {
    ensure!(data.len() <= MAX_BYTES, "Message exceeds bound");
    let mut result = Vec::new();
    let mut pos = 0;
    while pos < data.len() {
        ensure!(
            result.len() < MAX_FIELDS,
            "Message field count exceeds bound"
        );
        let key = varint(data, &mut pos)?;
        ensure!(key >> 3 > 0 && key >> 3 < 1 << 29, "Invalid field number");
        let wire = (key & 7) as u8;
        let (integer, slice) = match wire {
            0 => (varint(data, &mut pos)?, &[][..]),
            1 | 2 | 5 => {
                let n = match wire {
                    1 => 8,
                    5 => 4,
                    _ => usize::try_from(varint(data, &mut pos)?)?,
                };
                ensure!(n <= data.len() - pos, "Truncated field");
                let slice = &data[pos..pos + n];
                pos += n;
                (0, slice)
            }
            _ => bail!("Unsupported wire type"),
        };
        result.push(Field {
            number: (key >> 3) as u32,
            wire,
            integer,
            data: slice,
        });
    }
    Ok(result)
}
impl Envelope {
    pub fn command(&self) -> Result<u32> {
        Ok(u32::try_from(
            *self.header.get(&2).context("Missing command")?,
        )?)
    }
    pub fn decode(data: &[u8]) -> Result<Self> {
        let rows = fields(data)?;
        ensure!(
            rows.iter()
                .all(|f| matches!(f.number, 1 | 2) && f.wire == 2)
                && rows.iter().filter(|f| f.number == 1).count() == 1
                && rows.iter().filter(|f| f.number == 2).count() <= 1,
            "Invalid envelope layout"
        );
        let mut header = BTreeMap::new();
        for f in fields(rows.iter().find(|f| f.number == 1).unwrap().data)? {
            ensure!(
                f.wire == 0 && header.insert(f.number, f.integer).is_none(),
                "Invalid or duplicate header"
            );
        }
        Ok(Self {
            header,
            body: rows
                .iter()
                .find(|f| f.number == 2)
                .map_or(Vec::new(), |f| f.data.to_vec()),
        })
    }
    pub fn encode(&self) -> Result<Vec<u8>> {
        ensure!(self.header.len() <= MAX_FIELDS, "Header exceeds bound");
        let mut h = Vec::new();
        for (&n, &v) in &self.header {
            ensure!(n > 0 && n < 1 << 29, "Invalid header number");
            tag(&mut h, n, 0);
            put_varint(&mut h, v);
        }
        let mut out = Vec::new();
        bytes(&mut out, 1, &h);
        if !self.body.is_empty() {
            bytes(&mut out, 2, &self.body);
        }
        ensure!(out.len() <= MAX_BYTES, "Envelope exceeds bound");
        Ok(out)
    }
}
#[derive(Clone, Deserialize, Debug)]
pub struct Command {
    pub name: String,
    pub message_type: Option<String>,
}
pub struct Catalog {
    pub commands: HashMap<u32, Command>,
    pub ids: HashMap<String, u32>,
    pub messages: HashMap<String, DescriptorProto>,
    pub enums: HashMap<String, HashMap<String, i32>>,
}
impl Catalog {
    pub fn load(path: &Path) -> Result<Self> {
        let manifest: Value = serde_json::from_slice(&fs::read(path.join("manifest.json"))?)?;
        ensure!(
            manifest["client_sha256"]
                .as_str()
                .is_some_and(|h| h.eq_ignore_ascii_case(crate::CLIENT_SHA256)),
            "Unsupported protocol build"
        );
        let verify = |name: &str, key: &str, max: usize| -> Result<Vec<u8>> {
            let p = path.join(name);
            ensure!(
                fs::metadata(&p)?.len() <= max as u64,
                "Protocol file exceeds bound"
            );
            let b = fs::read(p)?;
            ensure!(
                hex::encode(Sha256::digest(&b))
                    .eq_ignore_ascii_case(manifest[key].as_str().context("Missing content hash")?),
                "Protocol hash mismatch: {name}"
            );
            Ok(b)
        };
        let data = verify("client_protocol.pb", "descriptor_sha256", 16 * 1024 * 1024)?;
        let set = FileDescriptorSet::decode(data.as_slice())?;
        ensure!(set.file.len() == 1, "Descriptor container differs");
        let commands: HashMap<u32, Command> =
            serde_json::from_slice(&verify("commands.json", "commands_sha256", MAX_BYTES)?)?;
        let ids = commands
            .iter()
            .map(|(&id, c)| (c.name.clone(), id))
            .collect();
        let mut result = Self {
            commands,
            ids,
            messages: HashMap::new(),
            enums: HashMap::new(),
        };
        let file = &set.file[0];
        let package = file.package.as_deref().context("Missing package")?;
        for e in &file.enum_type {
            result.add_enum(package, e);
        }
        for m in &file.message_type {
            result.add_message(package, m);
        }
        Ok(result)
    }
    fn add_enum(&mut self, prefix: &str, e: &EnumDescriptorProto) {
        self.enums.insert(
            format!("{prefix}.{}", e.name()),
            e.value
                .iter()
                .map(|v| (v.name().to_owned(), v.number()))
                .collect(),
        );
    }
    fn add_message(&mut self, prefix: &str, m: &DescriptorProto) {
        let name = format!("{prefix}.{}", m.name());
        self.messages.insert(name.clone(), m.clone());
        for e in &m.enum_type {
            self.add_enum(&name, e);
        }
        for n in &m.nested_type {
            self.add_message(&name, n);
        }
    }
    pub fn code(&self, name: &str) -> Result<i32> {
        self.enums
            .get("msg.EnmTextCode")
            .and_then(|e| e.get(name))
            .copied()
            .context("Unknown status code")
    }
    pub fn command_type(&self, id: u32) -> Result<&str> {
        self.commands
            .get(&id)
            .and_then(|c| c.message_type.as_deref())
            .context("Command schema unavailable")
    }
    pub fn reply(&self, name: &str, value: &Value) -> Result<Envelope> {
        let id = *self.ids.get(name).context("Unknown response")?;
        Ok(Envelope {
            header: BTreeMap::from([(1, 1), (2, u64::from(id))]),
            body: self.encode(self.command_type(id)?, value)?,
        })
    }
    pub fn encode(&self, name: &str, value: &Value) -> Result<Vec<u8>> {
        self.encode_inner(name, value, 0)
    }
    fn encode_inner(&self, name: &str, value: &Value, depth: usize) -> Result<Vec<u8>> {
        ensure!(depth <= 24, "Message nesting exceeds bound");
        let descriptor = self
            .messages
            .get(name.trim_start_matches('.'))
            .context("Unknown message")?;
        let object = value.as_object().context("Message must be an object")?;
        ensure!(
            object
                .keys()
                .all(|k| descriptor.field.iter().any(|f| f.name() == k)),
            "Unknown field in {name}"
        );
        let mut out = Vec::new();
        for f in &descriptor.field {
            if let Some(v) = object.get(f.name()) {
                if f.label() == Label::Repeated {
                    let rows = v.as_array().context("Repeated field must be array")?;
                    ensure!(rows.len() <= MAX_FIELDS, "Repeated field exceeds bound");
                    for row in rows {
                        self.encode_scalar(f, row, depth, &mut out)?;
                    }
                } else {
                    self.encode_scalar(f, v, depth, &mut out)?;
                }
            }
        }
        ensure!(out.len() <= MAX_BYTES, "Encoded message exceeds bound");
        Ok(out)
    }
    fn encode_scalar(
        &self,
        f: &FieldDescriptorProto,
        v: &Value,
        depth: usize,
        out: &mut Vec<u8>,
    ) -> Result<()> {
        let number = f.number() as u32;
        let kind = f.r#type();
        match kind {
            Type::Message => bytes(
                out,
                number,
                &self.encode_inner(f.type_name(), v, depth + 1)?,
            ),
            Type::String => bytes(
                out,
                number,
                v.as_str().context("Expected string")?.as_bytes(),
            ),
            Type::Bytes => {
                let b = if let Some(s) = v.as_str() {
                    s.as_bytes().to_vec()
                } else {
                    v.as_array()
                        .context("Expected byte array")?
                        .iter()
                        .map(|n| Ok(u8::try_from(n.as_u64().context("Invalid byte")?)?))
                        .collect::<Result<Vec<_>>>()?
                };
                bytes(out, number, &b);
            }
            Type::Float => {
                let n = v.as_f64().context("Expected float")? as f32;
                ensure!(n.is_finite(), "Nonfinite float");
                tag(out, number, 5);
                out.extend_from_slice(&n.to_le_bytes());
            }
            Type::Double => {
                let n = v.as_f64().context("Expected double")?;
                ensure!(n.is_finite(), "Nonfinite double");
                tag(out, number, 1);
                out.extend_from_slice(&n.to_le_bytes());
            }
            Type::Fixed32 | Type::Sfixed32 => {
                let n = integer(v)?;
                if kind == Type::Fixed32 {
                    u32::try_from(n)?;
                } else {
                    i32::try_from(n as i64)?;
                }
                tag(out, number, 5);
                out.extend_from_slice(&(n as u32).to_le_bytes());
            }
            Type::Fixed64 | Type::Sfixed64 => {
                tag(out, number, 1);
                out.extend_from_slice(&integer(v)?.to_le_bytes());
            }
            _ => {
                let n = if kind == Type::Bool {
                    u64::from(v.as_bool().context("Expected boolean")?)
                } else {
                    integer(v)?
                };
                if kind == Type::Uint32 {
                    u32::try_from(n)?;
                }
                if matches!(kind, Type::Int32 | Type::Sint32 | Type::Enum) {
                    i32::try_from(n as i64)?;
                }
                let encoded = match kind {
                    Type::Sint32 | Type::Sint64 => ((n as i64) << 1 ^ (n as i64) >> 63) as u64,
                    _ => n,
                };
                tag(out, number, 0);
                put_varint(out, encoded);
            }
        }
        Ok(())
    }
    pub fn decode(&self, name: &str, data: &[u8]) -> Result<Value> {
        self.decode_inner(name, data, 0)
    }
    fn decode_inner(&self, name: &str, data: &[u8], depth: usize) -> Result<Value> {
        ensure!(depth <= 24, "Message nesting exceeds bound");
        let descriptor = self
            .messages
            .get(name.trim_start_matches('.'))
            .context("Unknown message")?;
        let mut object = serde_json::Map::new();
        for w in fields(data)? {
            let Some(f) = descriptor
                .field
                .iter()
                .find(|f| f.number() == w.number as i32)
            else {
                continue;
            };
            let repeated = f.label() == Label::Repeated;
            let mut values = Vec::new();
            if repeated
                && w.wire == 2
                && !matches!(f.r#type(), Type::Message | Type::String | Type::Bytes)
            {
                let mut pos = 0;
                let wire = wire_type(f.r#type());
                while pos < w.data.len() {
                    ensure!(
                        values.len() < MAX_FIELDS,
                        "Packed field count exceeds bound"
                    );
                    let (integer, slice) = if wire == 0 {
                        (varint(w.data, &mut pos)?, &[][..])
                    } else {
                        let len = if wire == 1 { 8 } else { 4 };
                        ensure!(len <= w.data.len() - pos, "Truncated packed value");
                        let s = &w.data[pos..pos + len];
                        pos += len;
                        (0, s)
                    };
                    values.push(self.decode_scalar(
                        f,
                        &Field {
                            number: w.number,
                            wire,
                            integer,
                            data: slice,
                        },
                        depth,
                    )?);
                }
            } else {
                ensure!(w.wire == wire_type(f.r#type()), "Field wire type differs");
                values.push(self.decode_scalar(f, &w, depth)?);
            }
            if repeated {
                let entry = object
                    .entry(f.name().to_owned())
                    .or_insert_with(|| json!([]));
                let a = entry.as_array_mut().unwrap();
                ensure!(
                    a.len() + values.len() <= MAX_FIELDS,
                    "Repeated count exceeds bound"
                );
                a.extend(values);
            } else {
                if let Some(index) = f.oneof_index {
                    for other in &descriptor.field {
                        if other.oneof_index == Some(index) {
                            object.remove(other.name());
                        }
                    }
                }
                let value = values.remove(0);
                if let (Some(Value::Object(previous)), Value::Object(next)) =
                    (object.get_mut(f.name()), &value)
                {
                    previous.extend(next.iter().map(|(k, v)| (k.clone(), v.clone())));
                } else {
                    object.insert(f.name().to_owned(), value);
                }
            }
        }
        Ok(Value::Object(object))
    }
    fn decode_scalar(
        &self,
        f: &FieldDescriptorProto,
        w: &Field<'_>,
        depth: usize,
    ) -> Result<Value> {
        Ok(match f.r#type() {
            Type::Message => self.decode_inner(f.type_name(), w.data, depth + 1)?,
            Type::String => json!(std::str::from_utf8(w.data)?),
            Type::Bytes => json!(w.data),
            Type::Bool => {
                ensure!(w.integer <= 1, "Invalid boolean");
                json!(w.integer != 0)
            }
            Type::Int32 | Type::Enum => json!(w.integer as i32),
            Type::Int64 => json!(w.integer as i64),
            Type::Sint32 => json!(((w.integer >> 1) as i32) ^ -((w.integer & 1) as i32)),
            Type::Sint64 => json!(((w.integer >> 1) as i64) ^ -((w.integer & 1) as i64)),
            Type::Float => {
                let n = f32::from_le_bytes(w.data.try_into()?);
                ensure!(n.is_finite(), "Nonfinite float");
                json!(n)
            }
            Type::Double => {
                let n = f64::from_le_bytes(w.data.try_into()?);
                ensure!(n.is_finite(), "Nonfinite double");
                json!(n)
            }
            Type::Fixed32 => json!(u32::from_le_bytes(w.data.try_into()?)),
            Type::Sfixed32 => json!(i32::from_le_bytes(w.data.try_into()?)),
            Type::Fixed64 => json!(u64::from_le_bytes(w.data.try_into()?)),
            Type::Sfixed64 => json!(i64::from_le_bytes(w.data.try_into()?)),
            Type::Uint32 => json!(u32::try_from(w.integer)?),
            _ => json!(w.integer),
        })
    }
}
fn wire_type(kind: Type) -> u8 {
    match kind {
        Type::Double | Type::Fixed64 | Type::Sfixed64 => 1,
        Type::String | Type::Bytes | Type::Message => 2,
        Type::Float | Type::Fixed32 | Type::Sfixed32 => 5,
        _ => 0,
    }
}
fn integer(value: &Value) -> Result<u64> {
    if let Some(n) = value.as_u64() {
        Ok(n)
    } else {
        Ok(value.as_i64().context("Expected integer")? as u64)
    }
}
