using System;
using System.Collections.Generic;
using System.Windows;

namespace NexaTestBench.Desktop
{
    /// <summary>화면 하나의 도움말. 그 화면에서 할 수 있는 일과 단축키만 담는다.</summary>
    internal sealed record HelpTopic(string Title,(string Name,string Text)[] Items,(string Keys,string Work)[] Keys)
    {
        /// <summary>시험을 하거나 볼 수 있는 화면이면 안전 안내를 함께 보인다.</summary>
        internal bool Safety { get; init; }

        private static readonly (string Keys,string Work)[] Everywhere=
        {
            ("Ctrl+1","연결"),("Ctrl+2","워크플로우"),("Ctrl+3","결과"),("Ctrl+4","시뮬레이터 설정"),("Ctrl+O","프로필 열기"),("Shift+F5","시험 중지 (모든 화면)"),("F1","보고 있는 화면의 도움말"),
        };

        internal static readonly HelpTopic Links=new("연결",new[]
        {
            ("모두 연결","프로필의 연결을 한꺼번에 열기. 연결만으로는 명령이나 신호를 보내지 않음"),
            ("주소 변경","연결을 끊은 뒤 설정에서 변경. 이 PC에만 저장"),
            ("연결 실패","시험 대상의 실행, 주소와 포트, 방화벽 확인"),
            ("안전 신호","정상은 ON. OFF면 비정상 OFF로 표시. 시험 전에 설비 확인"),
            ("연결 기록","접속, 주고받은 메시지, 바뀐 신호. 날마다 파일로 저장하고 30일 보관"),
        },Join(new[]{("Ctrl+F","연결 기록 찾기")},Everywhere)){Safety=true};

        internal static readonly HelpTopic Settings=new("시뮬레이터 설정",new[]
        {
            ("순서","작업 폴더와 설정 파일 선택, 읽기, 편집, 저장, 설정 검사"),
            ("저장","원래 파일을 백업한 뒤 저장"),
            ("설정 검사","저장한 설정 파일만 검사. 장치를 시작하거나 연결하지 않음"),
            ("전용 편집기","시뮬레이터의 설정 창 열기. 거기서 저장한 뒤에는 다시 읽기"),
        },Everywhere);

        internal static readonly HelpTopic Workflow=new("워크플로우",new[]
        {
            ("실행","고른 시나리오 시험. 실제 설비에 보낼 때는 보낼 곳과 명령부터 확인"),
            ("반복 시험","고른 시나리오를 여러 번 시험. OK가 아니면 종료"),
            ("이어서 시험","고른 시나리오부터 차례로 시험. OK가 아니면 종료"),
            ("SKIP","시험하지 않고 건너뛰기. SKIP은 통과가 아님"),
            ("미리보기","재생과 단계 이동. 통신 없음"),
            ("중단","연결이나 테스터의 문제로 끝난 시험. 시험 대상의 NG로 세지 않음"),
        },Join(new[]{("F5","시험 시작"),("1  2  3","맞음, 다름, 확인 못 함"),("←  →","앞 단계, 다음 단계"),("Ctrl+F","시나리오 찾기")},Everywhere)){Safety=true};

        internal static readonly HelpTopic Results=new("결과",new[]
        {
            ("저장","시험이 끝날 때마다 자동 저장. 설비 번호와 메모는 저장을 눌러야 남음"),
            ("내보내기","지금 보이는 판정만 CSV나 HTML 보고서로 저장"),
            ("기록 비교","같은 시험 방식의 다른 기록과 판정, 시간 비교"),
            ("로그 비교","정상이던 때의 통신 로그와 시험한 로그 비교"),
            ("NG와 중단","아래 표에서 단계를 고르면 원인과 확인할 것 표시"),
            ("표","열 제목을 눌러 정렬. 오른쪽 버튼으로 정렬 해제와 열 숨기기"),
        },Join(new[]{("Ctrl+F","시험 기록 찾기")},Everywhere)){Safety=true};

        /// <summary>창의 도움말. 물음 창처럼 도움말이 따로 없는 창이면 null.</summary>
        internal static HelpTopic? Of(Window window)=>window switch
        {
            ProfileEditorWindow=>new("프로필 편집",new[]
            {
                ("고치는 순서","왼쪽에서 묶음, 가운데에서 항목, 오른쪽에서 값"),
                ("저장","고칠 곳이 남으면 저장되지 않음. 검증 결과에서 고칠 곳 확인"),
                ("다른 이름으로 저장","있던 파일은 그대로 두고 새 파일로 저장"),
            },Close),
            WorkflowEditorWindow=>new("워크플로우 편집기",new[]
            {
                ("단계 추가","고른 단계 뒤에 추가"),
                ("오프라인 리허설","설비 연결 없이 단계 순서 확인"),
                ("자동 배치","보이는 위치만 초기화. 순서와 실행에는 영향 없음"),
                ("저장본 열기","마지막으로 저장한 프로필을 TestBench에서 열기"),
            },Join(new[]{("Ctrl+S","저장"),("Ctrl+Z","실행 취소"),("Ctrl+Y","다시 실행"),("Ctrl+↑ ↓","단계 이동")},Close)),
            SessionCompareWindow=>new("기록 비교",new[]
            {
                ("비교할 기록","먼저 만든 기록이 앞. 시나리오마다 마지막 시험끼리 비교"),
                ("변화","고쳐짐, 새로 NG, 계속 NG, 느려짐"),
                ("느려짐","0.5초 넘게, 앞의 1.5배 넘게 걸린 단계가 있음"),
            },Close),
            TraceCompareWindow=>new("통신 로그 비교",new[]
            {
                ("기준 로그","정상이던 때의 통신 로그"),
                ("시험 로그","기준과 비교할 로그"),
                ("시각","시작과 끝을 적어 비교할 구간 좁히기"),
                ("결과","빠진 것, 더 온 것, 값이 다른 것을 로그의 줄 번호와 함께 표시"),
            },Close),
            ReplayWindow=>new("로그 재생",new[]
            {
                ("1. 로그","재생할 통신 로그 선택"),
                ("2. 시점","표에서 시작할 시점 선택. 표가 비면 시작과 끝 시각 입력"),
                ("3. 시나리오 만들기","단계 수와 재생하지 못하는 것 확인. 아직 저장되지 않음"),
                ("4. 저장하고 열기","새 프로필로 저장하고 워크플로우에서 열기"),
            },Close),
            UnifiedEvidenceWindow=>new("PLC / SECS 실행 근거",new[]
            {
                ("단계 계획 / 실제","단계마다 계획한 시각과 실제 시각, 판정, 값 비교"),
                ("통신 기록 읽기","시험하면서 저장한 PLC와 SECS 기록을 시간 순서로 표시"),
                ("타임라인","막대를 고르면 표의 그 줄로 이동"),
            },Close),
            PlanRehearsalWindow=>new("단계 리허설",new[]
            {
                ("용도","계획한 단계를 차례로 보기. 연결, 송신, 판정 없음"),
                ("중단점","그 단계에서 멈춤. 실제 장비에는 영향 없음"),
            },Join(new[]{("F5","계속"),("Shift+F5","일시 정지"),("F10","다음 단계"),("Shift+F10","이전 단계"),("F9","중단점 켜기, 끄기")},Close)),
            BoundedFlowDraftWindow=>new("분기 / 반복 초안",new[]
            {
                ("반복 추가","고른 단계 묶음을 정한 횟수만큼 반복"),
                ("분기 추가","시험 방식에 따라 다른 단계 묶음 선택"),
                ("검증","통과해야 초안 열기 가능. 원본 단계는 바뀌지 않음"),
            },Close),
            NativeSettingsImportWindow=>new("MAP / SMD 가져오기",new[]
            {
                ("읽기","YAML, MAP 또는 SMD에서 가져올 설정과 항목 확인"),
                ("미리보기","연결 대상과 가져올 항목 선택 후 새 프로필 검증"),
                ("새 이름으로 저장","기존 프로필을 덮어쓰거나 설비에 연결하지 않음"),
            },Join(new[]{("Ctrl+F","태그 / 메시지 검색")},Close)),
            NativeWorkflowImportWindow=>new("PLC / SECS 원본 가져오기",new[]
            {
                ("파일","PLC 워크플로우와 MAP, SECS 시나리오와 SMD 선택"),
                ("변환 검사","지원하지 않는 노드와 메시지 확인. 통과해야 초안 열기 가능"),
                ("초안 열기","편집기에서 열기. 저장, 연결, 실행은 하지 않음"),
            },Close),
            _=>null,
        };

        private static (string Keys,string Work)[] Close=>new[]{("F1","이 창의 도움말")};
        private static (string Keys,string Work)[] Join((string Keys,string Work)[] first,(string Keys,string Work)[] rest)
        {
            var all=new List<(string Keys,string Work)>(first);all.AddRange(rest);return all.ToArray();
        }
    }
}
