{
  "version": "2.0",
  "metadata": {
    "id": "reference-functions",
    "name": "참고: 함수와 동작 노드",
    "description": "계산식 {=…}, 비트 반전, 펄스, 서서히 변경, 여러 갈래, 무작위 기다리기를 한 번씩 쓴다.",
    "extensions": { "nexa.plcemu": { "trigger": { "on": "manual" } } }
  },
  "graph": {
    "nodes": [
      { "id": "toggle", "typeId": "plc.toggle", "label": "신호 반전", "properties": { "tag": "EQ_STATUS", "item": "RUN" } },
      { "id": "pulse", "typeId": "plc.pulse", "label": "완료 신호 0.3초", "properties": { "tag": "EQ_SIGNAL", "item": "COMPLETE", "on": "1", "ms": "300", "off": "0" } },
      { "id": "ramp", "typeId": "plc.ramp", "label": "수량 올리기", "properties": { "tag": "PROCESS_DATA", "item": "COUNT", "from": "0", "to": "100", "ms": "1000", "stepMs": "100" } },
      { "id": "lot", "typeId": "var.set", "label": "LOT 번호 만들기", "properties": { "name": "lot", "value": "{='LOT-' & pad(PROCESS_DATA.COUNT / 4, 4)}" } },
      { "id": "wait", "typeId": "delay", "label": "응답 시간 흉내", "properties": { "ms": "100", "maxMs": "400" } },
      { "id": "grade", "typeId": "flow.switch", "label": "등급 나누기", "properties": { "value": "{=random(1, 100)}", "case1": "1~70", "case2": "71~95" } },
      { "id": "good", "typeId": "log", "label": "양품", "properties": { "message": "{now:HH:mm:ss} {$lot} 양품" } },
      { "id": "rework", "typeId": "log", "label": "재작업", "properties": { "message": "{now:HH:mm:ss} {$lot} 재작업" } },
      { "id": "bad", "typeId": "log", "label": "불량", "properties": { "message": "{now:HH:mm:ss} {$lot} 불량" } }
    ],
    "edges": [ "toggle -> pulse -> ramp -> lot -> wait -> grade", "grade.case1 -> good", "grade.case2 -> rework", "grade.else -> bad" ]
  }
}
