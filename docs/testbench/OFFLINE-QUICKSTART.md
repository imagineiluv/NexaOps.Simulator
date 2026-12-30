# NexaTestBench 오프라인 시작 가이드

이 패키지는 승인된 Windows x64 개발 환경에서 사용합니다. .NET 10 SDK를 별도로 설치하지 않고 실행할 수 있는 self-contained 배포본입니다. 라이선스가 적용된 바이너리는 허가된 환경에만 배포합니다.

1. 승인된 별도 채널에서 받은 SHA256과 ZIP 및 매니페스트 해시를 대조합니다. [운영·검증 가이드](OPERATIONS.md)를 참고하세요.
2. 압축을 빈 로컬 폴더에 풉니다. 기존 버전 배포물에 덮어쓰지 않습니다.
3. NexaTestBench.Wpf.exe를 열고 `profiles/client-plc-tc-demo.json` 또는 `profiles/client-plc-tc-extended-demo.json`을 선택합니다. [H01–H06](profiles/client-plc-tc-demo.md), [H07–H15](profiles/client-plc-tc-extended-demo.md)는 가상의 클라이언트 사양입니다.
4. 워크플로우 편집기에서 원본 가져오기, 편집 및 오프라인 리허설을 사용합니다. 새 초안은 원본과 별도 저장합니다.
5. PLC / SECS 설정의 호환성 확인은 읽기 전용입니다. 실제 설정 적용·장치 시작·연결을 자동 수행하지 않습니다.
6. MCP는 `NexaTestBench.Cli.exe mcp --root <로컬 시험 폴더>`로 연결합니다. 로컬 실행은 별도 사용자 허용과 실행 확인이 필요한 독립 시험 환경만 대상으로 합니다.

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
