# `status`가 말하는 것

`status`는 프로그램이 일할 준비가 됐는지 알려 줍니다. AutoCAD는 켜지 않습니다.

```
autocad-mcp status
```

연산 목록, AutoCAD, 엔진이 모두 있으면 `ok`이고, 하나라도 없으면 `partial`과 함께 `reason`에 무엇이 없는지 나옵니다. `ok`는 필요한 파일이 제자리에 있다는 뜻이지, 도면이 열린다는 뜻은 아닙니다. 그것까지 보려면 도면 하나를 `inspect`로 읽어 봅니다.

## 커밋을 확인하는 상태

설치된 저장소가 내가 아는 커밋인지 확인하려면 두 번째 형식을 씁니다.

```
autocad-mcp status --schema-version 2 --expected-revision <커밋 SHA 40자>
```

이 형식의 맨 위 `status: "PASS"`는 답을 만들었다는 뜻뿐입니다. 실제 판정은 항목마다 따로 있습니다.

| 항목 | 말하는 것 |
|---|---|
| `anchor` | 저장소의 커밋이 `--expected-revision`과 같은지 |
| `capability` | 연산 목록과 MCP 도구가 읽히는지 |
| `proof` | 쓰는 엔진 파일이 무엇인지 |
| `autocad` | AutoCAD를 찾았는지, 몇 년도 것인지. 그 버전에 맞는 엔진이 없으면 `reason`에 있는 버전이 나옵니다 |
| `runtime_observation` | 늘 `BLOCKED`입니다. `status`는 AutoCAD를 켜 보지 않습니다 |

`anchor`의 `status`는 커밋만 봅니다. 저장소의 파일을 고치고 커밋하지 않은 것이 있으면 `uncommitted_changes`가 `true`입니다. git이 없어서 볼 수 없으면 `UNKNOWN`입니다.
