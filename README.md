# autocad-mcp

autocad-mcp는 AI 에이전트와 스크립트가 AutoCAD 도면을 읽고 고치게 해 주는 Windows 프로그램입니다. 화면 없이 AutoCAD를 켜서 일을 시키고, 결과를 JSON으로 답합니다. 원본 도면은 읽기만 하고, 바꾼 결과는 새 도면으로 저장합니다.

```powershell
.\prebuilt\autocad-mcp.exe run --op inspect.layers --dwg D:\work\a.dwg
```

```json
{ "status": "ok", "result": { "layers": 3, "records": [ { "name": "0", "off": false, "frozen": false, "locked": false, "color": 7 } ] }, "original_unchanged": true }
```

설치와 에이전트 등록은 [INSTALL.md](INSTALL.md)에 있습니다. AutoCAD 2025, 2026, 2027 가운데 하나가 필요합니다.

## 부르는 방법

| 누가 | 어떻게 |
|---|---|
| AI 에이전트 | MCP 서버 `autocad-mcp serve`. 도구 목록은 서버의 `tools/list`에 있습니다 |
| 셸 | `autocad-mcp <명령>`. 목록은 `autocad-mcp --help`에 있습니다 |
| Python | `tools/cadctl.py`의 `Cad`. 안에서 같은 프로그램을 부릅니다 |
| 원본 교체, 열린 창, DXF·IFC·STEP 파일 | [라우터](docs/AUTO_CAD_ROUTER_AGENT_CONTRACT.md) `autocad-mcp router` |

Windows PowerShell 5는 `--args-json '{...}'`에 준 큰따옴표를 지웁니다. 그럴 때는 인자를 모두 JSON 파일에 적고 `autocad-mcp run '@job.json'`처럼 넘깁니다. `router`와 `serve`를 뺀 모든 명령이 이 방법을 받습니다.

보통은 이렇게 이어집니다. `inspect`로 도면을 JSON으로 옮기고, `query`로 필요한 것을 찾고, `patch dry-run`으로 바꿀 계획을 보고, `patch apply-staged`로 새 도면을 만들고, `diff`로 무엇이 바뀌었는지 확인합니다.

원본을 바꾸는 길은 라우터 하나뿐입니다. `-WriteMode write_original`은 백업을 남기고 바꿉니다. `run-native-write-batch`는 묻지 않고 준 파일에 바로 저장하므로 사본을 줍니다.

## 문서

- 도면을 읽을 때: [도면을 옮긴 JSON](docs/DWG_GRAPH_IR_SPEC.md), [그림](docs/VISUAL_VERIFICATION_SPEC.md)
- 도면을 바꿀 때: [패치](docs/PATCH_ENGINE_SPEC.md), [명령 템플릿](docs/GOVERNED_COMMAND_TEMPLATES.md), [메모 붙이기](docs/SEMANTIC_ANCHOR_SPEC.md)
- 결과를 확인할 때: [비교](docs/CAD_DIFF_SPEC.md), [검사](docs/VALIDATION_SPEC.md)
- 프로그램을 붙일 때: [MCP 서버](docs/MCP_TOOL_CONTRACT.md), [연산 목록](docs/OPERATION_REGISTRY_SPEC.md), [상태](docs/CURRENT_STATUS_MODEL.md)

## 코드를 고칠 때

| 폴더 | 하는 일 |
|---|---|
| `src/AutocadMcp.Host` | `autocad-mcp.exe`. 명령, MCP 서버, 라우터가 있고 AutoCAD 콘솔을 켜고 끕니다 |
| `src/AutocadMcp.Engine` | AutoCAD 안에서 도는 부분. 연산은 `Ops/`에 있습니다 |
| `src/AutocadMcp.Engine.Ui` | 화면이 있는 AutoCAD에서만 되는 연산 |
| `src/AutocadMcp.Ir` | 도면 JSON을 만들고 비교하고 그리는 부분. AutoCAD가 없어도 됩니다 |
| `src/AutocadMcp.Objects` | 사용자 정의 객체. C++입니다 |
| `tools/` | 예전 이름의 스크립트. 대부분 exe를 부르기만 합니다 |
| `config/`, `schemas/` | 연산 목록, 명령 템플릿, 라우터 경로, JSON 형식 |
| `lab/` | 제품에 들어가지 않는 실험 도구 |

연산 하나는 `[Op]`를 붙인 static 메서드 하나입니다. 인자의 이름과 형은 메서드에서 그대로 옵니다. 도면을 바꾸는 연산에는 `Writes = true`를 더합니다.

```csharp
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class LineLengths
{
    [Op("inspect.line.length", "Length of one line")]
    static object Length(Job job, string handle)
    {
        var line = job.Open<Line>(handle);
        return new { handle, line.Length };
    }
}
```

```powershell
.\build.ps1
.\prebuilt\autocad-mcp.exe registry sync
Set-Content -Encoding UTF8 job.json '{"op_id":"inspect.line.length","dwg":"D:/work/a.dwg","args":{"handle":"27E"}}'
.\prebuilt\autocad-mcp.exe run '@job.json'
```

빌드에는 .NET SDK 10, Visual Studio의 C++ 도구, AutoCAD 2027이 필요합니다. ObjectARX 2027이 `C:\ObjectARX 2027`에 없으면 C++ 부분은 있던 파일을 그대로 씁니다.

AutoCAD 2025와 2026에서 도는 엔진은 따로 빌드합니다. .NET SDK 10과 AutoCAD 2025만 있으면 됩니다.

```powershell
.\build.ps1 -AutoCAD 'C:\Program Files\Autodesk\AutoCAD 2025' -EngineOnly
```

소스는 하나이고, 버전마다 다른 것은 `src/AutocadMcp.Engine/Years/<연도>`에 있습니다. 엔진을 고치면 두 엔진을 모두 빌드합니다.

```powershell
dotnet run --project tests/AutocadMcp.Tests -- -trait- needs=autocad
python -m pytest tests -q
```

첫 줄은 AutoCAD 없이 되는 검사이고, `--` 뒤를 빼면 AutoCAD를 켜는 검사까지 합니다. 둘째 줄은 `requirements-ci.txt`의 패키지가 필요합니다.

엔진 둘의 답은 `dotnet run --project tests/AutocadMcp.Compare -c Release -- --old <폴더> --new <폴더>`로 비교합니다. `--window`를 붙이면 창이 있어야 되는 사례를 AutoCAD 창에서 비교하고, 그 창은 따로 만든 프로필을 써서 쓰던 설정을 그대로 둡니다.
