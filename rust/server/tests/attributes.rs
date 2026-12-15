use anyhow::Result;
use qyokala_server::game::attributes::OwnedAttributes;
use serde_json::Value;
#[test]
fn combined_attributes_match_independent_native_reference() -> Result<()> {
    let root = std::path::PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../..");
    let attributes = OwnedAttributes::load(&root.join("server"))?;
    let reference: Value = serde_json::from_slice(&std::fs::read(
        root.join("tests/Fixtures/owned_attributes_reference.json"),
    )?)?;
    let cases = reference["cases"].as_array().unwrap();
    assert!(!cases.is_empty());
    for case in cases {
        let equipment: Vec<_> = case["equipment"]
            .as_array()
            .unwrap()
            .iter()
            .map(|v| v.as_i64().unwrap())
            .collect();
        let rows = attributes.build(
            (
                case["character"].as_i64().unwrap(),
                case["level"].as_i64().unwrap(),
                case["break_level"].as_i64().unwrap(),
            ),
            &equipment,
            case["motive"].as_i64().unwrap(),
            &[],
            None,
        )?;
        assert_eq!(serde_json::json!(rows), case["attributes"]);
    }
    assert!(attributes.build((0, 1, 0), &[], 0, &[], None).is_err());
    Ok(())
}
