# 연산 레지스트리

연산은 AutoCAD 안에서 하는 일 하나에 붙인 이름입니다. 예를 들어 `write.layer.create`는 레이어를 만듭니다. 연산 레지스트리는 그 이름을 모두 적은 파일 `config/operations.json`이고, 여기에 없는 이름은 실행되지 않습니다.

```
autocad-mcp registry list --prefix write.layer
autocad-mcp registry explain write.layer.create
autocad-mcp registry coverage
```

`list`는 이름을 찾고, `explain`은 한 연산의 인자와 기본값을 보여 주고, `coverage`는 몇 개가 구현됐는지 셉니다. MCP에서는 `cad.registry_explain`과 `cad.registry_status`가 뒤의 두 일을 합니다.

## 적혀 있는 값의 뜻

- `status`: `implemented`는 실행할 수 있다는 뜻이고, `blocked`는 실행하지 않는다는 뜻입니다. 막은 까닭은 `reason`에 있습니다. `implemented`여도 도면이나 인자가 맞지 않으면 실패할 수 있습니다.
- `write_mode`: 아무 말도 하지 않았을 때의 쓰기 방식입니다. `read`는 저장하지 않고, `write_copy`는 새 도면으로 저장하고, `live_edit`는 열린 창의 도면을 고칩니다. 더 고를 수 있는 방식은 `also`에 있습니다. 원본을 바꾸는 `write_original`은 `explain`이 보여 주지 않으며 라우터에서만 쓸 수 있습니다.
- `needs`: 연산이 필요로 하는 자리입니다.

| `needs` | 필요한 것 | 실행하는 방법 |
|---|---|---|
| `database` | 도면 파일만 있으면 됩니다 | `autocad-mcp run`, `cad.run_operation`, 라우터 |
| `document` | AutoCAD가 문서로 연 도면이 필요합니다. 콘솔이 대신 열어 줍니다 | 위와 같습니다 |
| `window` | 화면이 있는 AutoCAD가 필요합니다 | 라우터에 `-HostMode full_autocad`. 다른 곳에서는 `HOST_UNAVAILABLE` |

- `tool`: 이 이름의 일은 MCP 도구가 합니다. `cad.run_operation`은 어느 도구를 부를지 알려 주고 멈춥니다.
- `script`: 이 이름의 일은 `lab/`의 Python 스크립트가 합니다.

## 파일과 코드를 맞추는 방법

인자, 요약, `needs`는 사람이 적지 않습니다. 엔진 코드의 `[Op]` 선언에서 옵니다. 연산을 더하거나 고친 뒤 다음을 실행합니다.

```
autocad-mcp registry sync
autocad-mcp registry sync --check
```

`sync`는 엔진에게 모든 연산을 물어 파일을 다시 씁니다. 사람이 고르는 `family`, `write_mode`, `also`는 그대로 둡니다. `--check`는 쓰지 않고 비교만 하며, 다르면 종료 코드 1로 끝납니다. `added`와 `changed`는 `sync`로 풀리고, `missing`은 구현됐다고 적힌 연산이 엔진에 없다는 뜻이라 코드를 고쳐야 합니다.

연산 하나를 더하는 방법은 `README.md`에 있습니다.
