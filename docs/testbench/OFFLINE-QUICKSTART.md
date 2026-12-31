# NexaTestBench 오프라인 시작 가이드

이 패키지는 승인된 Windows 개발 환경에서 사용합니다. .NET Framework 4.8 프로그램이라 Windows 10(1903 이상)과 11에서는 따로 설치할 것이 없습니다. 라이선스가 적용된 바이너리는 허가된 환경에만 배포합니다.

1. 승인된 별도 채널에서 받은 SHA256과 ZIP 및 매니페스트 해시를 대조합니다. [운영·검증 가이드](OPERATIONS.md)를 참고하세요.
2. 압축을 빈 로컬 폴더에 풉니다. 기존 버전 배포물에 덮어쓰지 않습니다.
3. NexaTestBench.exe를 열고 `profiles/client-plc-tc-demo.json` 또는 `profiles/client-plc-tc-extended-demo.json`을 선택합니다. [H01–H06](profiles/client-plc-tc-demo.md), [H07–H15](profiles/client-plc-tc-extended-demo.md)는 가상의 클라이언트 사양입니다.
4. 워크플로우 편집기에서 원본 가져오기, 편집 및 오프라인 리허설을 사용합니다. 새 초안은 원본과 별도 저장합니다.
5. 연결 화면의 호환성 점검은 읽기 전용입니다. 실제 설정 적용·장치 시작·연결을 자동 수행하지 않습니다.
6. MCP는 `NexaTestBench.Console.exe mcp --root <로컬 시험 폴더>`로 연결합니다. 로컬 실행은 별도 사용자 허용과 실행 확인이 필요한 독립 시험 환경만 대상으로 합니다.

실제 설비나 상위 운영 시스템에는 연결하지 마세요. 시험 전 승인된 클라이언트 개발 빌드 및 사양으로 예제 신호와 메시지를 검토하세요. 단순한 통신 성공이 고객 검증 또는 물리적 안전 보증을 의미하지 않습니다.

## 사용 설명서
- [통합 워크플로우 편집기](docs/testbench/visual-workflow.md)
- [원본 PLC/SECS 가져오기](docs/testbench/native-workflow-import.md)
- [호환성 확인](docs/testbench/native-config-preflight-wpf.md)
- [오프라인 리허설](docs/testbench/offline-rehearsal.md)
- [MCP 가져오기](docs/testbench/mcp-native-import.md) · [진단과 재시험](docs/testbench/mcp-diagnosis-retest.md)
- [개발 클라이언트 검증 체크리스트](docs/testbench/client-acceptance-checklist.md)

- [워크플로우 그룹과 시나리오 제외](docs/testbench/workflow-groups-wpf.md)
- [단계 스킵과 미확인 판정](docs/testbench/safe-step-skip-wpf.md)

### Quick PLC / SECS connection

Select a profile, choose the link in Connection Status, and check address and port in Settings. The profile sets the Active/Passive transport role; SECS Host/Equipment remains independently selectable. Connect does not require selecting a native MAP/SMD. If neither a profile-relative file nor a local selection exists, the desktop creates a synthetic default template in its own data folder; no actual equipment address or scenario is changed. Advanced Settings allows selecting a local file, reloading it, or explicitly returning to the default. An unreadable or invalid selected definition blocks normal connection; it never silently falls back. Recovery of already-ON residual signals is not held up by optional catalog validation.

The bundled client-plc-tc-demo.json references client-plc-tc-demo.map.xml and client-plc-tc-demo.smd by filename (same folder). Keep these three files together when moving that example. The MAP contains the demo M100-M106 bits; the SMD contains its four SECS message shapes. They are synthetic authoring catalogs, while the runtime executes definitions already in the profile. No connection starts on loading or generating these files. Use only an explicitly approved loopback peer for the demo.

### Repair a profile with invalid PLC addresses / copy alarms

A readable profile whose semantic checks fail (for example W/D WORD or word-bit addresses in the Boolean PLC signals table) opens in the repair-only profile editor when selected with Ctrl+O or dropped. The original file and all addresses remain unchanged. The editor moves to the first reported field; click 다음 오류로 이동 (next error) for other fields. Save and Save As are disabled until the existing strict validation passes. Do not substitute guessed M/X addresses: confirm the actual address and representation against the approved equipment documentation, or remove an unsupported signal only after confirming that it is not required by a workflow. This does not add WORD/word-bit communication support. The invalid profile is never activated for runtime/CLI/MCP. Closing the editor without saving returns to the previous valid selection. Malformed JSON, duplicate JSON keys, invalid UTF-8, a file over 16 MiB, or a structurally invalid profile do not open as a repair draft.

Alarm/notice windows support Ctrl+C, right-click selected text copy, and 전체 복사 (copy all), including full multiline messages. The connection log table supports Ctrl+C for selected rows and its context menu can copy all currently visible rows with their full timestamps and unchanged content.

## PLC MAP의 WORD / 문자열 데이터 사용

연결 화면에서 MAP 가져오기를 선택하고 기존 Emulator PLC MAP XML을 그대로 열어 필요한 항목을 선택합니다. 일반 단일 비트는 `signals`, WORD/ASCII/수치 및 단일 워드 비트는 `plcItems`에 별도로 저장됩니다. 기존 MAP 파일은 수정하지 않습니다. EQ01과 MAIN 예제에서 검증했습니다.

워크플로우 편집기의 **PLC 데이터** 단계에서 항목, 보내는 쪽·받는 쪽, 실제 값 및 대기 제한 시간을 명시하세요. 예를 들어 `D2001`의 10-word ASCII LOT_ID는 `LOT-001`을 정확히 검사하며, 빈 문자열은 명시적으로 "빈 문자열 설정"을 선택합니다. MAP에서 실제 값을 추측하지 않습니다.

JSON 예:

```json
"plcItems": {
  "LOT_ID": {"address":"D2001","representation":"A","points":10},
  "LINE_RUN": {"address":"W1000.1","representation":"BIT","points":1}
}
```

워크플로우 단계에서는 `plcItem`과 `plcValue`를 사용합니다. 기존 `sig`와 `on`은 비트 전용이며 혼용하지 않습니다. 예제: `{"t":0.2,"from":"hcm","to":"plc","plcItem":"LOT_ID","plcValue":"LOT-001","text":"LOT ID 확인","expect":"LOT-001","limit":"5초"}` (from/to는 실제 프로필 참여자 이름에 맞춰야 함).

TestBench가 PLC 서버로 동작할 때만 워드 내부 비트의 마스크 쓰기가 원자적으로 보장됩니다. PLC 클라이언트 역할에서 워드 비트 읽기는 가능하지만 일반 MC3E 연결에 대해 타 장치와 경쟁하는 읽기-수정-쓰기를 자동으로 실행하지 않습니다. 원격 비트 쓰기, 불명확한 중복 주소/범위, 복수 비트 배열은 별도 지원이 필요하며 실행 가능한 것으로 표시하지 않습니다. 기존 잘못된 비트 주소 프로필은 원본을 유지한 상태에서 수정하거나 원본 MAP을 가져와 다시 생성하세요. 연결 및 실행은 검증 성공 후 명시적으로 시작합니다.

### 기존 프로필에서 D018608 같은 주소가 비트 오류로 표시될 때

프로필 복구 화면의 **MAP 기준 자료형 변환** 버튼으로 기존 Emulator에서 사용하는 원본 MAP XML을 선택하세요. D018608과 D18608은 동일한 18608번 워드 주소로 대조하지만, 자료형은 반드시 실제 MAP 항목에서 가져옵니다. 기존 신호명과 MAP 항목명, 주소, 실제 자료형·길이, 참조 단계를 확인할 수 있습니다. 단순 ON/OFF 단계는 실제 값과 방향을 직접 확인해야 변환됩니다. 예를 들어 입력값을 42로 쓰고 확인할 수 있지만 ON을 자동으로 1로 바꾸지는 않습니다. 복합 참조나 안전 신호는 직접 수정해야 하며, 오류가 남으면 저장·연결·실행되지 않습니다. 원본 프로필은 덮어쓰지 않고 새 이름으로 저장합니다.
