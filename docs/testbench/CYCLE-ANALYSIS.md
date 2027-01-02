# 공정 시간 분석 (nexa-cycle/1)

TestBench의 tb_label_case에서 line-normal, line-reconnect, line-misread를 모의 실행하면 결과의 cycle 객체에 두 제품의 측정값이 들어간다. 해당 객체만 프로젝트 폴더에 JSON 파일로 저장하고 읽기 전용 tb_cycle_analysis에 상대 경로를 전달한다. 이 도구는 장비에 연결하지 않는다.

예시 입력 파일

```json
{
  "schema":"nexa-cycle/1", "verdict":"Pass", "simulatedUs":null,
  "segments":[
    {"id":"A","device":"PLC","kind":"Processing","startUs":0,"endUs":2000000,"after":[]},
    {"id":"B","device":"PC","kind":"Communication","startUs":0,"endUs":3000000,"after":[]},
    {"id":"C","device":"Robot","kind":"Processing","startUs":3000000,"endUs":4000000,"after":["A","B"]}
  ]
}
```

- 모든 시각은 같은 단조 시계의 시험 시작 기준 마이크로초다. simulatedUs는 별도의 모의 시간이다. ID는 호출별로 달라야 한다. 선행 작업을 먼저 기재하고 after에 직접 선행 작업을 최대 32개 적는다. 기록은 최대 128구간이다.
- elapsedUs는 마지막 완료 시각이다. 예시에서 B → C가 완료를 결정한 경로이고 총 4초다. 동률이면 대표 경로 하나만 반환한다. readyDelayUs는 마지막 선행 작업 종료부터 시작까지의 공백이다. joinWaitUs는 최초와 최종 선행 작업의 종료 시각 차이다. 이를 경과 시간에 더하지 않는다.
- Processing, Communication, Retry, Synchronization, Pause, Warmup을 구분한다. Pass 중 Pause와 Warmup이 없는 경우에만 eligible이 참이다. Fail, Timeout, Cancelled, Incomplete는 비교에서 제외한다. 조건 일치와 반복 수는 별도 확인이 필요하다.
- 라벨 측정은 리스너 시작 직후부터 마지막 판정까지다. 이송 지연은 모의 시간 대기를 포함한 실제 경과다. printer는 인쇄 완료 확인까지, reader는 판독 응답 확인까지 측정한다. 리더 재연결은 별도 Retry 구간이다. 개별 장비의 내부 처리 시간은 추정하지 않는다. 마지막 판정 후 화면 갱신은 제외한다. 실행 중 예외로 결과가 반환되지 않으면 cycle도 생성되지 않는다.

## 버전별 반복 시험 비교

NexaCoder에서 Compare cycles를 열고 연결한 프로젝트 안의 기준 파일과 후보 파일을 차례로 선택한다. 읽기 전용 MCP 도구 tb_cycle_compare의 baseline, candidate는 프로젝트 상대 경로다. 각 파일의 구조는 다음과 같다.

```json
{"schema":"nexa-cycle-batch/1","version":"v1","conditions":{"scenario":"line-normal","inputId":"fixture1","seed":1,"load":2,"repetitions":3,"method":"median"},"functionalPass":true,"runs":[]}
```

runs에 매회 반환된 cycle 객체를 순서대로 넣는다. 예시의 빈 배열은 자료 부족으로 처리된다. 입력 ID는 같은 입력 데이터에만 재사용한다. 기능 회귀 시험의 결과를 functionalPass에 기록한다. 입력 ID와 판정은 기록 작성자가 제공한 값으로 실제 입력 파일이나 시험 실행 여부까지 검증하지 않는다.

두 파일의 조건이 일치하고 각 버전에 3회 이상의 유효 기록이 선언한 횟수만큼 있으며 양쪽 기능 시험이 통과해야 변화율을 표시한다. 조건별 중앙값은 마이크로초 단위이며 변화율은 (후보 − 기준) / 기준 × 100이다. 음수는 측정 시간 단축을 뜻한다. 통계적 유의성은 평가하지 않는다.

## 공정 모니터에서 자동 수집

모의 라벨 공정을 선택하고 반복 시험을 3회, 5회 또는 10회로 설정한 뒤 시작한다. 연결한 TestBench 프로젝트 안에 새 JSON 파일명을 정한다. 각 회차는 두 제품을 처리한다. 1회는 기존 단일 실행으로 비교 파일을 만들지 않는다. 반복 시험 중 화면의 처리 수와 OK/NG는 현재 회차 기준이다. 모든 회차가 끝나면 불일치 회차 수와 저장 경로가 표시된다. 중지 또는 예외 시 비교 파일을 발행하지 않는다.

자동 수집 파일의 functionalPass는 선택한 라벨 공정의 전 회차 일치 여부다. 별도의 전체 제품 회귀 시험 통과를 의미하지 않는다. 결정적 입력에 seed 0, 제품 수에 load 2를 기록한다. 입력 ID는 프로필 ID, ZPL, 두 번째 제품 입력, 판독 명령 및 이송 모드로 계산한다. 프로필 버전이 없거나 형식에 맞지 않으면 애플리케이션 어셈블리 버전을 사용한다. 비교 파일에는 바코드 원문이 없지만 기존 로컬 통신 로그에는 원문이 포함될 수 있다.
