use anyhow::{Context, Result, ensure};
use qyokala_client_tools::{BuildIdentity, ContentPreparer, TEMPLATE, read_template};
use std::{collections::HashMap, path::PathBuf};
fn run() -> Result<()> {
    let mut args = std::env::args().skip(1);
    let Some(command) = args.next() else {
        help();
        return Ok(());
    };
    if ["--help", "-h"].contains(&command.as_str()) {
        help();
        return Ok(());
    }
    ensure!(
        ["installed", "resources"].contains(&command.as_str()),
        "Unknown preparation command"
    );
    let mut options = HashMap::new();
    let mut check = false;
    while let Some(option) = args.next() {
        if option == "--check-only" {
            ensure!(
                command == "installed" && !check,
                "Invalid/duplicate check-only option"
            );
            check = true;
            continue;
        }
        ensure!(
            ["--install", "--output", "--manifest", "--keyring"].contains(&option.as_str()),
            "Unknown preparation option"
        );
        ensure!(
            !(command == "installed" && option == "--keyring"
                || command == "resources" && option == "--manifest"),
            "Option does not apply to this command"
        );
        let value = args.next().context("Missing option value")?;
        ensure!(
            options.insert(option, PathBuf::from(value)).is_none(),
            "Duplicate option"
        );
    }
    let install = options.get("--install").context("--install is required")?;
    let preparer = ContentPreparer(BuildIdentity::bundled()?);
    if command == "installed" {
        let template = if let Some(path) = options.get("--manifest") {
            read_template(path)?
        } else {
            TEMPLATE.into()
        };
        let output = options
            .get("--output")
            .cloned()
            .unwrap_or_else(|| "client_bridge/package/Qyokala.InstalledContent.tsv".into());
        let count = preparer.installed(install, &template, &output, check)?;
        println!(
            "{}",
            serde_json::json!({"archives_verified":count,"copied_resource_bytes":0,"check_only":check,"output":if check{None}else{Some(std::path::absolute(output)?)}})
        );
    } else {
        let keyring = options
            .get("--keyring")
            .context("resources requires --keyring with an operator-provided private catalog")?;
        let output = options
            .get("--output")
            .cloned()
            .unwrap_or_else(|| "client_bridge/package".into());
        println!(
            "{}",
            serde_json::to_string(&preparer.resources(install, keyring, &output)?)?
        );
    }
    Ok(())
}
fn help() {
    println!(
        "Qyokala Rust client preparation tools\ninstalled --install <directory> [--manifest <template>] [--output <manifest>] [--check-only]\nresources --install <directory> --keyring <private JSON> [--output <package directory>]"
    );
}
fn main() {
    if let Err(e) = run() {
        eprintln!("Preparation failed: {e}");
        std::process::exit(1);
    }
}
