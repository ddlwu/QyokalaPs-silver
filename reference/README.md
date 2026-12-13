# Pre-migration reference

`python/` contains the pre-migration implementation and its unit tests, retained for audits and synthetic regression-fixture generation. Production source is in `src/Qyokala.Server`. The main launcher, SQLite administration, transport, HTTP, and gameplay run in C# without invoking Python.

Shared protocol/content data is in `server/`. To optionally regenerate the development fixture:

```powershell
python -m pip install -r reference/python/requirements.txt
python -B scripts/development/build_parity_fixture.py
```

The committed fixture is sufficient to run C# tests without Python. Historical game hashes and captures do not prove compatibility with an unmodified client.
