# 데스크톱 시작 이미지

배포용으로 승인된 JPG를 외부 폴더에 보관합니다. 빌드 프로세스가 실행될 때 `NexaSplashDirectory`를 해당 폴더의 절대 경로로 설정하면 각 UI 실행 파일에 해당하는 이미지 한 장만 포함됩니다. Nexa-Splash-21.zip을 사용하는 경우 압축을 푼 뒤 `Splash` 폴더를 지정합니다.

| 프로그램 | JPG 파일 |
|---|---|
| NexaEmulator | NexaEmulator.jpg |
| NexaSimulator | NexaOps.Simulator.jpg |
| NexaTestBench WPF 및 WinForms | NexaOps.Simulator.jpg |

```powershell
$env:NexaSplashDirectory = 'C:\Brand\Splash'
.\build.ps1
.\tools\Build-TestBench.ps1
```

이미지 없이 빌드한 경우 실행 파일 옆의 `Splash` 폴더에서 같은 이름의 JPG를 찾습니다. 파일이 없거나 읽을 수 없으면 화면을 생략합니다. 명령줄 도구와 MCP 서버는 시작 이미지를 표시하지 않습니다. UI는 시작 화면이나 메인 창을 준비한 뒤 별도 대기 시간 없이 이미지를 닫습니다.
