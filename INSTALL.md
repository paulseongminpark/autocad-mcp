# Installing autocad-mcp

autocad-mcp lets an AI agent or a script read and change AutoCAD drawings. It is one program, `prebuilt\autocad-mcp.exe`, that starts AutoCAD without a window, does the work and answers in JSON.

## What you need

- Windows and **AutoCAD 2025, 2026 or 2027**.
- git, with access to this repository.

Drawings need nothing else: no Python, no Visual Studio, no ObjectARX.

## Install

```powershell
git clone https://github.com/paulseongminpark/autocad-mcp.git
cd autocad-mcp
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

`install.ps1` checks that AutoCAD and the engine for it are there, and prints the block that registers the server. It installs nothing.

Then read one of your drawings. The first call starts AutoCAD, so it takes longer than the ones after it.

```powershell
.\prebuilt\autocad-mcp.exe run --op inspect.layers --dwg D:\work\a.dwg
```

`autocad-mcp --help` lists the commands. These documents write `autocad-mcp` for `prebuilt\autocad-mcp.exe`.

## Register the server

Claude Code (`.mcp.json` in a project, or your user settings), and any other agent that uses `mcpServers`:

```json
{
  "mcpServers": {
    "autocad-mcp": { "command": "python", "args": ["C:\\path\\to\\autocad-mcp\\tools\\cadagent_mcp.py", "--serve"] }
  }
}
```

Codex (`~/.codex/config.toml`):

```toml
[mcp_servers.autocad-mcp]
command = "python"
args = ['C:\path\to\autocad-mcp\tools\cadagent_mcp.py', "--serve"]
```

Start a new session afterwards: agents load servers only when they start.

Without Python, register the program itself: the command is `C:\path\to\autocad-mcp\prebuilt\autocad-mcp.exe` and its argument `serve`. It then runs from the repository, and Windows does not let git replace a program that runs: end the agent sessions before every update.

For an agent that should only read, leave out `cad.run_operation`, `cad.patch_apply_staged`, `cad.anchor_set`, `cad.anchor_clear` and `cad.run_command_template`. None of them changes an original drawing, but they make new ones.

## Update

```powershell
git pull
```

Then start new agent sessions. A server that is running goes on with the version it started with, from a copy in `%LOCALAPPDATA%\autocad-mcp\program`. A copy that nobody has used for a month is deleted when a newer one is made.

If a pull stops with `unable to unlink old 'prebuilt/autocad-mcp.exe'`, a server or a command is running from the repository. End it, then run `git stash -u` and pull again. The stash holds what the stopped pull had written, and your own changes if there were any.

## DXF, IFC, STEP and other files

The router also reads files that are not drawings. That needs Python 3.10 or newer and these packages:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Full
```

`autocad-mcp router -Action status` then shows which kinds are ready.

## Settings

All are environment variables, and none is needed for a normal installation.

| Variable | Meaning | Without it |
|---|---|---|
| `AUTOCAD_MCP_AUTOCAD` | the AutoCAD to use when there are several: its folder, or the `accoreconsole.exe` in it | the newest installed AutoCAD that has an engine |
| `AUTOCAD_MCP_RUNS` | where result folders go | `runs` in the repository |
| `AUTOCAD_MCP_LOCAL` | where the program and the engine are copied to and the consoles keep their files. A full path with a drive letter | `%LOCALAPPDATA%\autocad-mcp` |
| `AUTOCAD_MCP_HOME` | the repository, when the exe was copied out of it | found from where the exe is |
| `AUTOCAD_MCP_CONSOLES` | how many AutoCAD consoles may run at once | a quarter of the processor cores, 1 to 4 |
| `AUTOCAD_MCP_IDLE` | seconds an unused console stays ready, at most 24 days | 600 |
| `AUTOCAD_MCP_PYTHON` | the `python.exe` for files that are not drawings | the `python` on `PATH`, then an installed one |
| `AUTOCAD_MCP_LIBREDWG` | folder of `dwgread.exe` | `PATH` and a few known folders |
| `AUTOCAD_MCP_PUMP_PIPE` | name of the pipe to an AutoCAD window. Set it for both programs | `autocad_mcp_cad_pump` |
| `AUTOCAD_MCP_PUMP_TIMEOUT` | seconds the window waits for a request; read by AutoCAD | 30 |
| `AUTOCAD_MCP_EXE` | the exe that the Python files in `tools/` start | `prebuilt\autocad-mcp.exe`, and for the server a copy of it |

Each console starts with a fresh copy of your AutoCAD settings, so your own stay as they are. The copies are kept under `AUTOCAD_MCP_LOCAL` and in the registry, under `HKEY_CURRENT_USER\Software\appdatalow\software\Autodesk\AutoCAD\R26.0\CoreUser\autocad-mcp-<number>` (`R25.0` for AutoCAD 2025). One part of AutoCAD does not follow this: when it loads its AEC objects, they write their default values into your own profile.

The consoles run on a desktop of their own. Nothing they show reaches your screen, not even the error report of an AutoCAD that fails; the answer says what happened instead.

## Remove it

1. Take the registration out of `.mcp.json` or `config.toml` and end the agent sessions that use it.
2. Wait until no `accoreconsole.exe` is left. An unused console ends by itself after 10 minutes.
3. Keep the results you need from `runs` in the repository, then delete the repository and `%LOCALAPPDATA%\autocad-mcp`.
4. Delete the keys `autocad-mcp-<number>` named above from the registry.

## AutoCAD versions

An engine works only with the AutoCAD it was built for. `prebuilt\2027` is for AutoCAD 2027, and `prebuilt\2025` is for 2025 and 2026. The program looks for AutoCAD in the registry, then under `Program Files\Autodesk`, then in `PATH`, and takes the newest that has an engine. `autocad-mcp status` shows its year. An open AutoCAD window gets the engine for its own version.

Both engines have the same operations, but on 2025 and 2026 those that need the custom objects of autocad-mcp, such as `extend.customentity.*` and `extend.customobject.*`, answer `OBJECTS_MODULE_MISSING`. That part is C++ and is built only for 2027.

The engine for 2025 was tried on AutoCAD 2025.1.4. It has not been tried on AutoCAD 2026, nor on a 2025 without that update.

`build.ps1 -AutoCAD <folder> -EngineOnly` builds the engine for the AutoCAD in that folder. It needs the .NET SDK 10 and that AutoCAD, nothing else. AutoCAD 2024 and older cannot run it: they have no .NET 8.

## When it does not work

| You see | Do this |
|---|---|
| The agent has no `cad.` tools | start a new session; check the path in the registration |
| `AUTOCAD_NOT_FOUND` | install AutoCAD 2025, 2026 or 2027, or set `AUTOCAD_MCP_AUTOCAD` |
| `NO_ENGINE_FOR_AUTOCAD` | the message names the AutoCAD that was found and the years there are engines for. Set `AUTOCAD_MCP_AUTOCAD` to one of those |
| `OBJECTS_MODULE_MISSING` | the operation needs AutoCAD 2027 |
| `CONSOLE_DID_NOT_START`, `CONSOLE_DIED`, `DRAWING_NOT_OPENED` | `log` in the answer has what the console said last. Try the drawing in AutoCAD itself: one that ends AutoCAD ends the console too. When AutoCAD itself does not open either, restart the PC: at its start AutoCAD waits for parts of Windows that can get stuck, such as WMI and the fonts. If `AUTOCAD_MCP_LOCAL` is set, check that it has a drive letter |
| `TIMEOUT` | the message says which of two things happened. AutoCAD did not answer in time: its console was closed, and the next call gets a new one. No console was free: run fewer jobs at once, or allow more consoles with `AUTOCAD_MCP_CONSOLES` |
| `HOST_UNAVAILABLE` for an operation | it needs an AutoCAD window; see [the router](docs/AUTO_CAD_ROUTER_AGENT_CONTRACT.md) |
| a route is `UNAVAILABLE` | run `install.ps1 -Full`; `router -Action status` names the missing package |
