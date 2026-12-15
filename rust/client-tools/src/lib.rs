use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    cmp::Ordering,
    collections::{BTreeSet, HashMap, HashSet},
    fs::{self, File},
    io::{Read, Seek, SeekFrom, Write},
    path::{Component, Path, PathBuf},
};
use zeroize::{Zeroize, Zeroizing};

const MAX_PAK: u64 = 2 * 1024 * 1024 * 1024;
const PROFILE: &str = include_str!("../../../client_bridge/include/bridge/BuildProfile.h");
pub const TEMPLATE: &str = include_str!("../../../client_bridge/manifests/prologue-1.0.1.1.tsv");

pub fn read_template(path: &Path) -> Result<String> {
    let path = read_file(path)?;
    ensure!(
        fs::metadata(&path)?.len() <= 65536,
        "Template exceeds bound"
    );
    Ok(fs::read_to_string(path)?)
}

#[derive(Clone)]
pub struct BuildIdentity {
    pub executable: String,
    pub executable_sha256: String,
    pub base_library: String,
    pub base_library_sha256: String,
}
impl BuildIdentity {
    pub fn bundled() -> Result<Self> {
        Self::from_header(PROFILE)
    }
    pub fn from_header(source: &str) -> Result<Self> {
        ensure!(source.len() <= 65536, "Build profile exceeds bound");
        let field = |name: &str| -> Result<String> {
            let marker = format!(" {name}[]");
            let matches = source
                .lines()
                .filter(|line| line.contains(&marker))
                .collect::<Vec<_>>();
            ensure!(
                matches.len() == 1,
                "Build identity field missing or ambiguous: {name}"
            );
            let (_, value) = matches[0]
                .split_once('=')
                .context("Build identity assignment missing")?;
            let value = value.trim().strip_prefix('L').unwrap_or(value.trim());
            let value = value
                .strip_prefix('"')
                .context("Build identity string missing")?;
            let (value, tail) = value
                .split_once('"')
                .context("Build identity terminator missing")?;
            ensure!(
                tail.trim() == ";" && !value.contains(['\\', '\r', '\n']),
                "Build identity literal invalid"
            );
            Ok(value.to_owned())
        };
        let result = Self {
            executable: field("executable")?,
            executable_sha256: field("executable_sha256")?,
            base_library: field("base_library")?,
            base_library_sha256: field("base_library_sha256")?,
        };
        for (name, hash) in [
            (&result.executable, &result.executable_sha256),
            (&result.base_library, &result.base_library_sha256),
        ] {
            ensure!(
                !name.is_empty() && !name.contains(['/', '\\', ':']) && is_hex(hash, 64),
                "Build identity invalid"
            );
        }
        Ok(result)
    }
    fn validate(&self, install: &Path) -> Result<()> {
        for (name, expected) in [
            (&self.executable, &self.executable_sha256),
            (&self.base_library, &self.base_library_sha256),
        ] {
            let path = read_file(&install.join("SilverPalace/Binaries/Win64").join(name))?;
            ensure!(
                hash(&path)?.eq_ignore_ascii_case(expected),
                "Unsupported installed build: {name}"
            );
        }
        Ok(())
    }
}
pub fn is_hex(s: &str, n: usize) -> bool {
    s.len() == n && s.bytes().all(|b| b.is_ascii_hexdigit())
}
pub fn hash(path: &Path) -> Result<String> {
    let mut file = File::open(path)?;
    let mut hash = Sha256::new();
    let mut buffer = vec![0; 1024 * 1024];
    loop {
        let n = file.read(&mut buffer)?;
        if n == 0 {
            break;
        }
        hash.update(&buffer[..n]);
    }
    Ok(hex::encode(hash.finalize()))
}
fn no_links(path: &Path) -> Result<PathBuf> {
    let path = std::path::absolute(path)?;
    let mut current = PathBuf::new();
    for part in path.components() {
        match part {
            Component::ParentDir => {
                current.pop();
            }
            Component::CurDir => {}
            _ => current.push(part.as_os_str()),
        }
        match fs::symlink_metadata(&current) {
            Ok(metadata) => {
                let mut link = metadata.file_type().is_symlink();
                #[cfg(windows)]
                {
                    use std::os::windows::fs::MetadataExt;
                    link |= metadata.file_attributes() & 0x400 != 0;
                }
                ensure!(!link, "Reparse-point paths are not accepted");
            }
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => {}
            Err(e) => return Err(e.into()),
        }
    }
    Ok(current)
}
fn read_file(path: &Path) -> Result<PathBuf> {
    let path = no_links(path)?;
    ensure!(path.is_file(), "Required input file is missing");
    Ok(path)
}
fn within(path: &Path, root: &Path) -> bool {
    let path = path.components().collect::<Vec<_>>();
    let root = root.components().collect::<Vec<_>>();
    path.len() >= root.len()
        && path.iter().zip(root).all(|(a, b)| {
            if cfg!(windows) {
                a.as_os_str()
                    .to_string_lossy()
                    .eq_ignore_ascii_case(&b.as_os_str().to_string_lossy())
            } else {
                *a == b
            }
        })
}
fn outside(path: &Path, install: &Path) -> Result<PathBuf> {
    let path = no_links(path)?;
    ensure!(
        !within(&path, install),
        "Output must remain outside the official installation"
    );
    Ok(path)
}
fn installation(path: &Path) -> Result<PathBuf> {
    let path = no_links(path)?;
    ensure!(path.is_dir(), "Installation directory is missing");
    Ok(path)
}
fn relative_archive(path: &Path, install: &Path, root: &Path) -> Result<String> {
    let path = read_file(path)?;
    ensure!(
        within(&path, root) && within(&path, install),
        "Archive escapes its resource directory"
    );
    Ok(path
        .strip_prefix(install)?
        .to_str()
        .context("Non-UTF8 archive path")?
        .replace('\\', "/"))
}
fn stamp(path: &Path) -> Result<(u64, u64)> {
    let metadata = fs::metadata(path)?;
    #[cfg(windows)]
    let time = {
        use std::os::windows::fs::MetadataExt;
        metadata.last_write_time()
    };
    #[cfg(not(windows))]
    let time = {
        let d = metadata.modified()?.duration_since(std::time::UNIX_EPOCH)?;
        d.as_secs()
            .checked_add(11_644_473_600)
            .and_then(|n| n.checked_mul(10_000_000))
            .and_then(|n| n.checked_add(u64::from(d.subsec_nanos() / 100)))
            .context("FILETIME overflow")?
    };
    Ok((metadata.len(), time))
}
fn atomic_write(path: &Path, text: &str) -> Result<()> {
    let path = no_links(path)?;
    let parent = path.parent().context("Output parent is missing")?;
    fs::create_dir_all(parent)?;
    no_links(parent)?;
    let mut temporary = tempfile::NamedTempFile::new_in(parent)?;
    temporary.write_all(text.as_bytes())?;
    temporary.as_file().sync_all()?;
    temporary.persist(&path).map_err(|e| e.error)?;
    Ok(())
}
pub fn natural_path(a: &str, b: &str) -> Ordering {
    let (a, b) = (a.as_bytes(), b.as_bytes());
    let (mut x, mut y) = (0, 0);
    while x < a.len() && y < b.len() {
        if a[x].is_ascii_digit() && b[y].is_ascii_digit() {
            let (begin_a, begin_b) = (x, y);
            while x < a.len() && a[x].is_ascii_digit() {
                x += 1;
            }
            while y < b.len() && b[y].is_ascii_digit() {
                y += 1;
            }
            let da = &a[begin_a..x];
            let db = &b[begin_b..y];
            let da = &da[da.iter().position(|n| *n != b'0').unwrap_or(da.len())..];
            let db = &db[db.iter().position(|n| *n != b'0').unwrap_or(db.len())..];
            let order = da.len().cmp(&db.len()).then_with(|| da.cmp(db));
            if order != Ordering::Equal {
                return order;
            }
        } else {
            let order = a[x].to_ascii_uppercase().cmp(&b[y].to_ascii_uppercase());
            if order != Ordering::Equal {
                return order;
            }
            x += 1;
            y += 1;
        }
    }
    (a.len() - x).cmp(&(b.len() - y))
}
fn base64(bytes: &[u8]) -> String {
    const DIGITS: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::new();
    for c in bytes.chunks(3) {
        let n = (u32::from(c[0]) << 16)
            | (u32::from(*c.get(1).unwrap_or(&0)) << 8)
            | u32::from(*c.get(2).unwrap_or(&0));
        out.push(DIGITS[((n >> 18) & 63) as usize] as char);
        out.push(DIGITS[((n >> 12) & 63) as usize] as char);
        out.push(if c.len() > 1 {
            DIGITS[((n >> 6) & 63) as usize] as char
        } else {
            '='
        });
        out.push(if c.len() > 2 {
            DIGITS[(n & 63) as usize] as char
        } else {
            '='
        });
    }
    out
}
#[derive(Serialize)]
pub struct PreparationResult {
    pub archives: usize,
    pub dynamic_keys: usize,
    pub output: PathBuf,
    pub copied_resource_bytes: usize,
}
#[derive(Deserialize)]
struct KeyCatalog {
    resource_aes_dynamic: Vec<KeyEntry>,
}
#[derive(Deserialize)]
struct KeyEntry {
    guid_raw_hex: String,
    aes256_hex: String,
    key_sha256: String,
}
impl Drop for KeyEntry {
    fn drop(&mut self) {
        self.aes256_hex.zeroize();
    }
}
pub struct ContentPreparer(pub BuildIdentity);
impl ContentPreparer {
    pub fn installed(
        &self,
        install: &Path,
        template: &str,
        output: &Path,
        check_only: bool,
    ) -> Result<usize> {
        let install = installation(install)?;
        let output = outside(output, &install)?;
        self.0.validate(&install)?;
        ensure!(template.len() <= 65536, "Template exceeds bound");
        let root = installation(&install.join("SilverPalace/Saved/PersistentDownloadDir/Paks"))?;
        let mut rows = Vec::new();
        let mut seen = HashSet::new();
        for line in template
            .lines()
            .filter(|s| !s.is_empty() && !s.starts_with('#'))
        {
            ensure!(
                line.len() <= 2048 && rows.len() < 128,
                "Template line/count exceeds bound"
            );
            let f = line.split('\t').collect::<Vec<_>>();
            ensure!(f.len() == 3, "Template requires path, size, SHA-256");
            let relative = f[0];
            ensure!(
                !Path::new(relative).is_absolute()
                    && !relative.contains(':')
                    && !relative
                        .split(['/', '\\'])
                        .any(|p| [".", "..", ""].contains(&p))
                    && relative.ends_with(".pak")
                    && seen.insert(relative.replace('\\', "/").to_ascii_lowercase()),
                "Invalid or duplicate archive path"
            );
            let size = f[1].parse::<u64>()?;
            ensure!(
                (1..=MAX_PAK).contains(&size) && is_hex(f[2], 64),
                "Archive size/hash invalid"
            );
            let path = install.join(relative.replace('\\', "/"));
            relative_archive(&path, &install, &root)?;
            let before = stamp(&path)?;
            ensure!(
                before.0 == size && hash(&path)?.eq_ignore_ascii_case(f[2]),
                "Archive differs from verified template: {relative}"
            );
            ensure!(
                stamp(&path)? == before,
                "Archive changed during verification"
            );
            for extension in ["utoc", "ucas"] {
                let companion = path.with_extension(extension);
                if companion.exists() {
                    relative_archive(&companion, &install, &root)?;
                }
            }
            rows.push(line);
        }
        ensure!(!rows.is_empty(), "Empty archive manifest");
        if !check_only {
            atomic_write(
                &output,
                &format!(
                    "# Existing installed prologue archives; no keys or resource copies.\n{}\n",
                    rows.join("\n")
                ),
            )?;
        }
        Ok(rows.len())
    }
    pub fn resources(
        &self,
        install: &Path,
        keyring: &Path,
        output: &Path,
    ) -> Result<PreparationResult> {
        let install = installation(install)?;
        let output = outside(output, &install)?;
        self.0.validate(&install)?;
        let keyring = read_file(keyring)?;
        ensure!(
            fs::metadata(&keyring)?.len() <= 4 * 1024 * 1024,
            "Private catalog exceeds bound"
        );
        let key_bytes = Zeroizing::new(fs::read(&keyring)?);
        let catalog: KeyCatalog = serde_json::from_slice(&key_bytes)
            .map_err(|_| anyhow::anyhow!("Invalid private catalog JSON"))?;
        ensure!(
            (1..=1024).contains(&catalog.resource_aes_dynamic.len()),
            "Invalid private key count"
        );
        let mut keys = HashMap::new();
        for entry in &catalog.resource_aes_dynamic {
            ensure!(
                is_hex(&entry.guid_raw_hex, 32)
                    && entry.guid_raw_hex.bytes().any(|b| b != b'0')
                    && is_hex(&entry.aes256_hex, 64)
                    && is_hex(&entry.key_sha256, 64),
                "Invalid private key entry"
            );
            let mut key = Zeroizing::new([0u8; 32]);
            hex::decode_to_slice(&entry.aes256_hex, key.as_mut())?;
            ensure!(
                hex::encode(Sha256::digest(key.as_slice())).eq_ignore_ascii_case(&entry.key_sha256),
                "Resource key fingerprint mismatch"
            );
            ensure!(
                keys.insert(entry.guid_raw_hex.to_ascii_lowercase(), key)
                    .is_none(),
                "Duplicate private GUID"
            );
        }
        let mut lines = Vec::new();
        let mut files = Vec::new();
        let mut seen = HashSet::new();
        let mut required = BTreeSet::new();
        for relative_root in [
            "SilverPalace/Content/Paks",
            "SilverPalace/Saved/Paks",
            "SilverPalace/Saved/PersistentDownloadDir/Paks",
        ] {
            let root = no_links(&install.join(relative_root))?;
            if !root.is_dir() {
                continue;
            }
            let mut pending = vec![(root.clone(), 0)];
            let mut entries = 0;
            let mut paths = Vec::new();
            while let Some((directory, depth)) = pending.pop() {
                ensure!(depth <= 32, "Resource traversal depth exceeds bound");
                for entry in fs::read_dir(directory)? {
                    entries += 1;
                    ensure!(entries <= 50_000, "Resource traversal count exceeds bound");
                    let path = no_links(&entry?.path())?;
                    if path.is_dir() {
                        pending.push((path, depth + 1));
                    } else if path
                        .extension()
                        .is_some_and(|e| e.eq_ignore_ascii_case("pak"))
                    {
                        paths.push(path);
                    }
                }
            }
            paths.sort_by(|a, b| natural_path(&a.to_string_lossy(), &b.to_string_lossy()));
            for path in paths {
                let relative = relative_archive(&path, &install, &root)?;
                ensure!(
                    seen.insert(path.to_string_lossy().to_ascii_lowercase()) && lines.len() < 2048,
                    "Duplicate archive or archive count exceeds bound"
                );
                let before = stamp(&path)?;
                ensure!(
                    (221..=MAX_PAK).contains(&before.0),
                    "PAK size exceeds bound"
                );
                let mut footer = [0u8; 221];
                let mut input = File::open(&path)?;
                input.seek(SeekFrom::End(-221))?;
                input.read_exact(&mut footer)?;
                ensure!(
                    u32::from_le_bytes(footer[17..21].try_into()?) == 0x5a6f12e1
                        && u32::from_le_bytes(footer[21..25].try_into()?) == 11,
                    "Unsupported installed PAK footer layout"
                );
                let guid = hex::encode(&footer[..16]);
                if footer[..16].iter().any(|b| *b != 0) {
                    ensure!(
                        keys.contains_key(&guid),
                        "Installed PAK needs a GUID absent from the private catalog"
                    );
                    required.insert(guid);
                }
                let sha = hash(&path)?;
                ensure!(stamp(&path)? == before, "Archive changed during hashing");
                lines.push(format!("{relative}\t{}\t{sha}\t{}", before.0, before.1));
                files.push(serde_json::json!({"relative":relative,"size":before.0,"last_write_filetime":before.1,"sha256":sha}));
            }
        }
        ensure!(
            !lines.is_empty() && !required.is_empty(),
            "No dynamic-key installed archive set found"
        );
        let mut key_lines = Zeroizing::new(Vec::new());
        for guid in &required {
            let raw = hex::decode(guid)?;
            let words = raw
                .chunks_exact(4)
                .map(|c| format!("{:08X}", u32::from_le_bytes(c.try_into().unwrap())))
                .collect::<String>();
            key_lines.push(format!("{words}\t{}", base64(keys[guid].as_slice())));
        }
        fs::create_dir_all(&output)?;
        no_links(&output)?;
        let text = Zeroizing::new(format!(
            "# Local dynamic keys; do not publish.\n{}\n",
            key_lines.join("\n")
        ));
        atomic_write(&output.join("Qyokala.ResourceKeys.tsv"), &text)?;
        let report = serde_json::json!({"archives":lines.len(),"dynamic_keys":required.len(),"build_executable_sha256":self.0.executable_sha256,"key_catalog_sha256":hash(&keyring)?,"source_files":files,"scope":"File identities, GUID coverage and fingerprints checked; gameplay remains a separate verification."});
        atomic_write(
            &output.join("Qyokala.ResourcePreparation.json"),
            &(serde_json::to_string_pretty(&report)? + "\n"),
        )?;
        // The manifest is the publication point after every archive and key has been validated.
        atomic_write(
            &output.join("Qyokala.InstalledContent.tsv"),
            &format!(
                "# Existing archives in base/cache/update order; no resource copies.\n{}\n",
                lines.join("\n")
            ),
        )?;
        Ok(PreparationResult {
            archives: lines.len(),
            dynamic_keys: required.len(),
            output,
            copied_resource_bytes: 0,
        })
    }
}
