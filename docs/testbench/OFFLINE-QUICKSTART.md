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
