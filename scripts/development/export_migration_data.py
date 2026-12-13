"""Extract our declarative contracts once. The C# runtime never invokes Python."""
import ast
import json
from pathlib import Path

root = Path(__file__).resolve().parents[2]
server = root / "server"
schema, contracts = [], {}
for path in sorted((root / "reference/python").glob("*.py")):
    if path.name.startswith("test_"):
        continue
    tree = ast.parse(path.read_text(encoding="utf-8"))
    for node in ast.walk(tree):
        if isinstance(node, ast.Constant) and isinstance(node.value, str) and node.value.startswith(("CREATE TABLE IF NOT EXISTS ", "CREATE INDEX IF NOT EXISTS ")) and node.value not in schema:
            schema.append(node.value)
    if path.name in ("startup_state.py", "new_build_features.py"):
        for node in tree.body:
            if isinstance(node, ast.Assign) and isinstance(node.targets[0], ast.Name) and node.targets[0].id in ("READS", "PAIRS", "FRIEND_SETTING_DEFAULTS"):
                contracts[node.targets[0].id.lower()] = ast.literal_eval(node.value)
(server / "schema.sql").write_text(";\n".join(schema) + ";\n", encoding="utf-8", newline="\n")
(server / "contracts.json").write_text(json.dumps(contracts, indent=2) + "\n", encoding="utf-8", newline="\n")
print(f"Exported {len(schema)} schema statements and {len(contracts)} contract groups")
