using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Desktop
{
    public sealed partial class BenchViewModel
    {
        private string? _replayProfileId,_replayScenarioId;
        public string? ReplayStatePath {get;private set;}
        public bool HasReplayState=>ReplayStatePath is not null;
        public bool CanReplay=>CanEditProfile && Mode is {Caution:null};

        internal bool OpenReplay(string path,string scenarioId,string? statePath)
        {
            if(!CanReplay || Mode is not { } previous)return false;
            if(!Open(path))return false;
            var mode=Modes.FirstOrDefault(candidate=>candidate.Id==previous.Id&&candidate.Caution is null);
            if(mode is null){Notice="안전한 재생 시험 방식을 찾을 수 없습니다.";return false;}
            Mode=mode;
            var scenario=Scenarios.FirstOrDefault(candidate=>candidate.Id==scenarioId&&candidate.Replay);
            if(scenario is null){Notice="저장한 재생 시나리오를 찾을 수 없습니다.";return false;}
            Scenario=scenario;
            _replayProfileId=Profile!.Profile.Id;_replayScenarioId=scenario.Id;ReplayStatePath=statePath;
            NotifyMany(nameof(ReplayStatePath),nameof(HasReplayState));
            Notice=$"재생용 새 프로필을 열었습니다. 원래 프로필은 변경하지 않았습니다.\n{(statePath is null?"로그 시작 시점과 같은 상태로 시험 대상을 준비하세요.":$"재생 상태 파일: {statePath}\n반복 재생 전 새 상태 파일을 생성하세요.")}";
            return true;
        }
    }
}
