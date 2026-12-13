# Running the backend

The reference client build is 1.0.1.1. The backend can run without the game; connecting a game requires compatible local bootstrap integration. The server does not modify the official installation.

## Build and start

Use .NET SDK 10.0.302 from the repository root:

```powershell
dotnet restore QyokalaPs-silver.slnx --locked-mode
dotnet build QyokalaPs-silver.slnx -c Release --no-restore
dotnet run --project tests/Qyokala.Server.Tests -c Release --no-restore
.\Start-Private-Server.cmd
```

Do not run the older Python backend or relays on the same ports. If binding fails, the new server cleans up its own listeners without stopping another process.

The launcher uses `publish/win-x64/Qyokala.Server.exe` when available. Republish after source changes so it does not run an outdated executable. For development, use `dotnet run --project src/Qyokala.Server -c Release -- ...`.

## Self-contained Windows publish

```powershell
dotnet publish src/Qyokala.Server -c Release -r win-x64 --self-contained true -o publish/win-x64
.\publish\win-x64\Qyokala.Server.exe --database server/state/offline.sqlite3
```

The entire publish directory is required, including `data`, the native SQLite library, and the bundled .NET runtime. The destination PC needs neither Python nor a separately installed .NET runtime.

## Options

```powershell
dotnet run --project src/Qyokala.Server -c Release -- --ports 30000-30060 --gate-port 30014 --http-port 31080 --database server/state/offline.sqlite3 --capture logs/session-csharp.jsonl
```

| Option | Behavior |
| --- | --- |
| `--database PATH` | One SQLite file for all state; relative paths use the working directory. |
| `--capture PATH` | JSONL output; defaults to a timestamped file in `logs/`. |
| `--ports SPEC` | At most 64 TCP/UDP ports, such as `30014` or `30000-30060`. |
| `--gate-port PORT` | Must be one of the listener ports. |
| `--http-port PORT` | Must differ from the gateway ports. |
| `--data DIR` | Data directory; defaults to `data` beside the assembly. |
| `--stop-after SECONDS` | A 1–3600-second smoke test. |
| `--check` | Checks HTTP on the active process; not gameplay proof. |
| `--no-udp-heartbeat-ack` | Diagnostic option; acknowledgements are enabled by default. |

**Ctrl+C** shuts down services cleanly. A `<database>.lock` file prevents two C# runtimes from using the same save; the OS lock is released when the process closes its handle. The file's presence after exit does not prove a process is still running. This mechanism does not lock an older Python backend that does not implement it.

## Saves and interpreting results

Stop the old server and use the C# backup CLI before testing an existing save. Version-zero Python schemas are accepted without resetting progress. Choose a new database file to start the story again. See [DATABASE.md](DATABASE.md) for commands.

`SERVER_READY` means listeners are active; `TRANSPORT_ESTABLISHED` means the handshake completed. Inspect `result_code` in `APPLICATION_REPLIED`: a nonzero value still means the operation was rejected. `APPLICATION_INCOMPLETE` means a handler is missing. `UDP_LOCATION_PERSISTED` proves a position report was stored, not that movement input worked.

The DLL flow using resources from the original installation has entered the prologue map; see [CLIENT-CLEAN.md](CLIENT-CLEAN.md) for instructions and limitations. Adapter source is in `client_bridge/`. Run `Build-ClientBridge.cmd`, then `Start-Private-Client.cmd` once the backend is ready and the official launcher is open with the game closed. The client script requests the installation directory. The old staging client still has Lua extensions; `/battle` depends on one and does not replace native combat. Separate asset/subtitle/audio errors from protocol errors: successful transport does not supply missing resources.
