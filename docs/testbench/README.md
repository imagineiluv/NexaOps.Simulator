# NexaTestBench

NexaOps.Simulator 제품군의 통합 테스트벤치입니다. PLC 에뮬레이터, SECS 시뮬레이터와 같은 솔루션(`NexaOps.Simulator.sln`)에 있고, Visual Studio 2019에서 .NET Framework 4.8로 빌드합니다.

- `NexaTestBench.exe`: 네이티브 WPF 테스트벤치.
- `NexaTestBench.Console.exe`: 시나리오, 결과, 로그 비교·리플레이 및 C# stdio MCP.
- 예전 WinForms 창은 2026-12-31에 뺐습니다. 창은 WPF 하나입니다.

## 프로필 다시 읽기

외부 편집기나 NexaCoder에서 현재 열어 둔 프로필 JSON을 저장하면 TestBench가 변경을 감지합니다. 연결·시험·남은 신호·편집 창·현재 결과가 없는 안전한 상태에서만 안정된 유효 파일을 자동으로 다시 읽습니다. 연결 대상·시험 방식·신호 매핑·안전 설정·프로필 ID가 바뀌면 수동 확인이 필요합니다. 이전과 같은 시험 방식과 시나리오 ID가 남아 있으면 선택을 유지하며, 이전 계획의 SKIP 및 재생 연결은 해제됩니다.

- 상단 새로 고침 아이콘 또는 Ctrl+R: 현재 프로필을 직접 다시 읽습니다.
- 변경 표시가 남아 있으면 연결과 시험을 종료하고 리로드하세요. 진행 중인 시험은 기존 프로필로 끝나며 파일 변경이 신호나 메시지를 자동 송신하지 않습니다. 리로드 전에는 새 연결과 시험을 막습니다.
- 파일이 삭제되거나 JSON 검증에 실패하거나 다른 파일과 ID가 같으면 기존 프로필을 유지하고 사유를 표시합니다. 파일을 고친 뒤 다시 읽으세요. 기존 시험 기록을 삭제하지 않습니다.
- 편집 창에서 입력하고 있는 내용은 자동으로 덮어쓰지 않습니다. 외부 변경 뒤 저장할 때는 기존 덮어쓰기 확인과 백업을 유지합니다. PLC/SECS 연결 설정 YAML은 연결 탭의 각각의 다시 읽기로 관리합니다.
## Build and test

Visual Studio 2019(16.8 이상)에서 `NexaOps.Simulator.sln`을 열어 빌드합니다. .NET SDK나 따로 받을 비공개 입력은 없습니다. 필요한 DLL은 `lib`에 있고(`lib/README.md`), 나머지는 NuGet에서 받습니다.

```powershell
# 솔루션 전체 빌드와 시험
.\build.ps1
# TestBench 창과 명령줄만 빌드
powershell -ExecutionPolicy Bypass -File tools/Build-TestBench.ps1
.\src\NexaTestBench.Desktop\bin\Release\NexaTestBench.exe
```

`tools/Publish-TestBench.ps1`은 기존 Simulator dist와 충돌하지 않는 고유 로컬 ZIP을 생성하며 파일 SHA-256 목록과 MCP 호환성 마커를 검증합니다. WPF와 CLI를 패키징합니다. 라이선스가 적용된 바이너리 재배포에는 별도 권한이 필요합니다.

## Repository layout

- Source: `src/NexaTestBench.*`; tests: `tests/NexaTestBench.*`
- Shared test fixtures: `tests/NexaTestBench.Core.Tests/oracle`
- Sample profiles: `samples/testbench` (portable output preserves `profiles/`)
- .NET Framework 4.8에 없는 기능을 채운 코드: `src/NexaTestBench.Core/Compat`
- Local ZIPs and soak output: ignored `build/testbench/artifacts`
- `build.ps1`이 만드는 `dist`에는 TestBench가 없습니다. 배포본은 `tools/Publish-TestBench.ps1`이 따로 만듭니다.

### 참조 방향

프로젝트는 아래에 적은 것만 참조합니다. 다른 방향이 필요하면 표와 `ReferenceTests`를 함께 고칩니다.

| 프로젝트 | 참조해도 되는 것 |
|---|---|
| `NexaTestBench.Core` | `NexaSimulator.Core` |
| `NexaTestBench.Links` | `Core`, `NexaSimulator.Core` |
| `NexaTestBench.Runs` | `Core`, `Links` |
| `NexaTestBench.Traces` | `Core`, `NexaOps.Logs.Core`, `NexaOps.Logs.Analysis` |
| `NexaTestBench.Console`, `NexaTestBench.Desktop` | `Core`, `Links`, `Runs`, `Traces`. 둘은 서로 참조하지 않음 |

공용 코드인 `NexaOps.Common`은 어디서나, `NexaOps.Common.Wpf`는 창에서 씁니다.

## Framework workflow

기존 프로필 JSON을 변경하지 않고, 현재 시나리오의 가시 단계별로 실제 NexaFramework.Workflow v2 WorkflowRunner 노드를 구성합니다. SECS/PLC 통신, 타이밍, 수동 판정, 안전 확인 및 RunRecord를 Work 실행 어댑터가 유지합니다. 기존 프로필을 선택한 뒤 Framework workflow 내보내기를 사용하거나 MCP `tb_workflow_export`를 호출하세요. Canonical JSON은 프로필 지문과 단계 식별 정보만 포함하며, 다른 프로필에 재사용하려면 정확한 매칭 검증과 Work 실행 어댑터가 필요합니다. 자동 재전송이나 자동 재개는 사용하지 않습니다.

## NexaCoder MCP

```powershell
.\NexaTestBench.Console.exe mcp --root C:\work\test-project
```

같은 폴더의 `NexaTestBench.Mcp.v1`은 MCP 버전 호환성 마커입니다. NexaCoder의 TestBench MCP 설치 경로로 `NexaTestBench.Console.exe`를 선택하면 stdio 연결이 가능하며 서버 PC, 추가 포트, Node.js가 필요하지 않습니다. 기본 조회 도구는 프로필 목록/검증, 시나리오 계획, Framework export, 결과·로그 비교·리플레이 미리보기입니다. 로컬 초안 작성과 실행은 각각 명시적 사용자 허용이 필요하며, 실행은 `--allow-local-run`을 켜고 독립적인 `127.0.0.1` TCP/HSMS/MC3E 시뮬레이터에 한정합니다. 원격 및 와일드카드 주소, replay/caution 모드 실행은 차단됩니다. 실제 설비에 연결된 로컬 프록시를 사용하지 마세요.

원본 출처: NexaOps.Work main ca60881fdaaf114ea8c64ea74e8e1013b9740674. nexalog 제품과 Core/Analysis 라이브러리는 Work에 유지합니다. TestBench 로그 비교에는 두 라이브러리 가운데 필요한 부분만 .NET Framework 4.8로 빌드한 DLL(`lib/NexaOps.Logs`)을 씁니다.

기존 NexaOps.Work 버전과 이전한 Simulator 버전이 함께 설치되어 있으면 NexaCoder MCP 설정에서 새 `NexaTestBench.Console.exe` 파일을 명시적으로 선택하고 `tb_workflow_export`가 도구 목록에 표시되는지 확인하세요. 자동 탐색이 이전 버전을 선택할 수 있습니다. 실행 파일 이름이 `NexaTestBench.Cli.exe`에서 바뀌었으므로, 옛 이름만 아는 NexaCoder는 새 파일을 찾지 못합니다.

## PLC / SECS 통합 설정

WPF의 `연결` 화면에는 `연결 상태`, `PLC 에뮬레이터`, `SECS 시뮬레이터`, `호환성 점검` 구역이 있습니다. 시뮬레이터 구역(Ctrl+4)에서 기존 에뮬레이터와 시뮬레이터의 작업 폴더, YAML 설정 파일, 콘솔 및 편집기 실행 파일을 지정합니다. 원본 YAML 전체를 편집·저장할 수 있으며 원본 변경 감지와 백업이 적용됩니다. 검사 명령은 `--check --strict`만 실행하고, 설정을 불러오거나 저장하는 과정에서 장치를 시작하지 않습니다.

- PLC: `NexaEmulator.Console.exe <yaml> --check --strict`; `NexaEmulator.exe --edit-only <absolute-emulator.yaml>`. 기존 SettingsWindow의 설정 필드와 연동된 MAP/XML, IOConfig, snapshot, workflow 및 expectation 소스 편집을 지원합니다. 워크플로우 그래프는 오프라인 미리보기이며 노드/구조 변경은 소스 편집을 사용합니다.
- SECS: `NexaSimulator.Console.exe <yaml> --check --strict`; `NexaSimulator.exe --edit-only <absolute-simulator.yaml> --link <name>`. 선택한 링크의 HSMS 설정을 확인하고 SMD와 시나리오를 기존 전용 화면에서 편집합니다. YAML은 통합 탭에서 수정하며 SECS 편집기에서는 읽기 전용으로 불러옵니다. 여러 링크인 경우 이름을 명시해야 합니다.
- NexaCoder 설정 복사 버튼은 `simulators.plcSettings` 및 `simulators.secsSettings` YAML 스니펫만 복사합니다. NexaCoder 설정 또는 원격 서버를 자동 수정하지 않습니다.

전용 편집기는 오프라인 모드를 사용합니다. 실제 통신 시험 실행은 별도 시나리오에서 명시적으로 시작해야 하며, 설정 탭은 실설비 연결·전송을 자동 실행하지 않습니다. 기존 Simulator/Emulator 자체 실행 경로는 유지됩니다.

## Operations and quality

See [offline installation verification, synthetic soak and evidence policy](OPERATIONS.md).

## Commercial hardening guides

- [Visual workflow editor and unified evidence](visual-workflow.md): edit canonical sequential steps and inspect real PLC/SECS run evidence without inventing observations.
- [Native workflow import](native-workflow-import.md): explicit PLC workflow + MAP and SECS scenario + SMD inputs; representable subset only. The editor's import dialog previews diagnostics, then opens a new unsaved draft. Unsupported native branches, repeats, autonomous triggers and dynamic values require separate design; this importer does not flatten them.
- [MCP native import preview](mcp-native-import.md), [diagnosis and explicit retest](mcp-diagnosis-retest.md): read-only authoring/diagnosis and separately approved loopback retest.
- [client initial-connection and PLC/TC extension](../../samples/testbench/client-plc-tc-extended-demo.md): H07–H15 complement H01–H06, all fictional contracts; no customer acceptance implied.
- [Development client acceptance checklist](client-acceptance-checklist.md), [operations and soak](OPERATIONS.md): required evidence, repeat/short soak, offline package verification and 24-hour invocation.
- [Hardening design and scope gates](commercial-hardening-plan.md).

- [설정 호환성 사전 검사](native-config-preflight-wpf.md): 불러온 원본 YAML의 선택 장치/연결을 읽기 전용으로 평가하며 모든 네이티브 동작이 이식됐다는 뜻이 아닙니다.
- [오프라인 리허설](offline-rehearsal.md): 실제 계획의 중단점·단계 이동·계속 진행; 실시간 통신을 중단하거나 T3 등 프로토콜 타이밍을 바꾸지 않습니다.
- [폐쇄망 배포본 시작 가이드](OFFLINE-QUICKSTART.md).

- [워크플로우 그룹 및 시나리오 제외](workflow-groups-wpf.md): 그룹 단위 필터·실행, 선택적 전체 시나리오 제외, 미실행/미확인 분리.
- [안전한 단계 스킵](safe-step-skip.md) · [WPF 단계 스킵](safe-step-skip-wpf.md): 정보성 표시 단계만 허용하고 필수 통신·타이밍·수동 확인은 제외할 수 없습니다.
