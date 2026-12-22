# Installing autocad-mcp

autocad-mcp lets an AI agent or a script read and change AutoCAD drawings. It is one program, `prebuilt\autocad-mcp.exe`, that starts AutoCAD without a window, does the work and answers in JSON.

## What you need

- Windows and **AutoCAD 2027**.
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
    "autocad-mcp": { "command": "C:\\path\\to\\autocad-mcp\\prebuilt\\autocad-mcp.exe", "args": ["serve"] }
  }
}
```

Codex (`~/.codex/config.toml`):

```toml
[mcp_servers.autocad-mcp]
command = 'C:\path\to\autocad-mcp\prebuilt\autocad-mcp.exe'
args = ["serve"]
```

Start a new session afterwards: agents load servers only when they start. A registration that runs `python tools/cadagent_mcp.py --serve` still works.

For an agent that should only read, leave out `cad.run_operation`, `cad.patch_apply_staged`, `cad.anchor_set`, `cad.anchor_clear` and `cad.run_command_template`. None of them changes an original drawing, but they make new ones.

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
| `AUTOCAD_MCP_AUTOCAD` | folder of AutoCAD 2027, when it is installed somewhere else | `AutoCAD 2027` under `Program Files\Autodesk` |
| `AUTOCAD_MCP_RUNS` | where result folders go | `runs` in the repository |
| `AUTOCAD_MCP_LOCAL` | where the engine is unpacked and the consoles keep their files. A full path with a drive letter | `%LOCALAPPDATA%\autocad-mcp` |
| `AUTOCAD_MCP_HOME` | the repository, when the exe was copied out of it | found from where the exe is |
| `AUTOCAD_MCP_CONSOLES` | how many AutoCAD consoles may run at once | a quarter of the processor cores, 1 to 4 |
| `AUTOCAD_MCP_IDLE` | seconds an unused console stays ready | 600 |
| `AUTOCAD_MCP_PYTHON` | the `python.exe` for files that are not drawings | the `python` on `PATH`, then an installed one |
| `AUTOCAD_MCP_LIBREDWG` | folder of `dwgread.exe` | `PATH` and a few known folders |
| `AUTOCAD_MCP_PUMP_PIPE` | name of the pipe to an AutoCAD window. Set it for both programs | `autocad_mcp_cad_pump` |
| `AUTOCAD_MCP_PUMP_TIMEOUT` | seconds the window waits for a request; read by AutoCAD | 30 |
| `AUTOCAD_MCP_EXE` | the exe that the Python files in `tools/` start | `prebuilt\autocad-mcp.exe` |

The consoles have an AutoCAD profile of their own under `AUTOCAD_MCP_LOCAL`, so your AutoCAD settings stay as they are.

## Other AutoCAD versions

An engine works with one AutoCAD version, and only the one for 2027 is here, in `prebuilt\2027`. The program looks for the AutoCAD that belongs to each folder in `prebuilt` and takes the newest it finds.

`build.ps1 -AutoCAD <folder>` builds an engine for another version into `prebuilt\<year>`. Expect to change code first: the engine uses .NET 10 and calls `acdb26.dll` by name, and both belong to AutoCAD 2027. It does not compile against AutoCAD 2025 as it is.

## When it does not work

| You see | Do this |
|---|---|
| The agent has no `cad.` tools | start a new session; check the path in the registration |
| `AUTOCAD_NOT_FOUND` | install AutoCAD 2027, or set `AUTOCAD_MCP_AUTOCAD` |
| `CONSOLE_DID_NOT_START` | `log` in the answer has what the console said. If `AUTOCAD_MCP_LOCAL` is set, check that it has a drive letter |
| `HOST_UNAVAILABLE` for an operation | it needs an AutoCAD window; see [the router](docs/AUTO_CAD_ROUTER_AGENT_CONTRACT.md) |
| a route is `UNAVAILABLE` | run `install.ps1 -Full`; `router -Action status` names the missing package |
