"""Initialize schema, inspect row counts, or back up the local SQLite database."""
from __future__ import annotations

import argparse
from contextlib import closing
from datetime import datetime, timezone
import json
from pathlib import Path
import sqlite3
import sys

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "reference/python"))
from offline_application import ProfileStore
from offline_gameplay import OfflineGameplay
from silvernet_protocol import ProtocolCatalog
from world_service import WorldService


def initialize(path):
    store = ProfileStore(path)
    try:
        catalog = ProtocolCatalog()
        OfflineGameplay(catalog, store)
        WorldService(catalog, store, 1, "127.0.0.1", 30014)
    finally:
        store.close()


def status(path):
    with closing(sqlite3.connect(path.resolve().as_uri() + "?mode=ro", uri=True, timeout=5)) as db:
        names = [r[0] for r in db.execute("SELECT name FROM sqlite_master WHERE type='table' ORDER BY name")]
        counts = {name: db.execute('SELECT COUNT(*) FROM "' + name.replace('"', '""') + '"').fetchone()[0] for name in names}
        return {"database": str(path.resolve()), "quick_check": db.execute("PRAGMA quick_check").fetchall(), "row_counts": counts}


def backup(source_path, destination):
    if destination.exists():
        raise ValueError("backup destination already exists; use a new filename")
    destination.parent.mkdir(parents=True, exist_ok=True)
    with closing(sqlite3.connect(source_path.resolve().as_uri() + "?mode=ro", uri=True, timeout=5)) as source:
        with closing(sqlite3.connect(destination)) as target:
            source.backup(target)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("init", "status", "backup"))
    parser.add_argument("--database", type=Path, default=ROOT / "server/state/offline.sqlite3")
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    marker = ROOT / "server/state/managed_stack.json"
    try:
        if args.action == "init":
            if marker.exists():
                raise ValueError("stop the server before explicit schema initialization")
            initialize(args.database)
        elif not args.database.is_file():
            raise ValueError("database missing; run init or start the server first")
        if args.action == "backup":
            output = args.output or ROOT / "logs/backups" / (datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S-%f") + ".sqlite3")
            backup(args.database, output)
            print(json.dumps({"backup": str(output.resolve()), "integrity": status(output)["quick_check"]}))
        else:
            print(json.dumps(status(args.database), indent=2))
    except (OSError, ValueError, sqlite3.Error) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
