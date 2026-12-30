# 폴더 사이의 방향

화살표는 "왼쪽이 오른쪽을 써도 된다"는 뜻이다. 적지 않은 방향은 새로 만들지 않는다.

## 프로젝트

- `NexaOps.Common` → 없음
- `NexaOps.Common.Wpf` → `NexaOps.Common`
- `NexaEmulator.Core`, `NexaSimulator.Core` → `NexaOps.Common`
- `*.Desktop`, `*.Console` → 자기 제품의 Core, `NexaOps.Common`(Desktop은 `NexaOps.Common.Wpf`도)
- 두 제품은 서로 쓰지 않는다.

## NexaSimulator.Core

- `Scenarios` → `Secs`만. 연결은 `Scenarios`의 인터페이스로 받는다. **시험이 지킨다**(`FolderDirectionTests`).
- `Configuration` → `Scenarios`, `Secs`
- `Testing` → `Runtime`, `Scenarios`, `Secs`
- `Runtime`, `Mcp` → 위의 모두

지금 어긋난 곳: `Secs` → `Configuration`, `Runtime`(파일 하나씩), `Runtime` ↔ `Testing`. 더 늘리지 않는다.

## NexaEmulator.Core

- `Tags` → `Configuration`만
- `Workflows` → `Configuration`, `Tags`, `Runtime`
- `Testing`, `Logs`, `Mcp` → 위의 모두

지금 어긋난 곳: `Configuration`, `Runtime`, `Workflows`, `Testing`, `Mcp`는 서로 물려 있다. 시험으로 막지 않는다.
