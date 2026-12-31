using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using NexaFramework.Design;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;

namespace NexaTestBench.Desktop
{
    public sealed record ProfileSource(string Path, Profile Profile)
    {
        public string Name => Profile.Name;
        public string DisplayPath => System.IO.Path.GetFileName(Path);
    }

    public sealed record PlanRow(int Index, int Number, Step Step, StepKind Kind, string Description,
        string Direction, string Limit, double Time, string Verdict = "", string Actual = "", StepRecord? ActualStep = null, string ActionText = "", string KindText = "")
    {
        public string Caption => $"{Number}. {Description}";
        public string VerdictText=>ActualStep is { Result:StepResult.Unchecked,Mark:"SKIP" }?"SKIP · 확인 못 함":ActualStep is { } record?ResultTable.ResultTextOf(record.Result,Kind):"";
        public VisualTone Tone=>ActualStep is { } record?StateMark.ToneOf(record.Result):VisualTone.Neutral;
        public StateMark? Mark=>ActualStep is null?null:new(VerdictText,Tone);
        public string Details => $"{Direction} · {KindText}\n{Description}\n{Step.Text}\n{Step.Note}\n기대: {Step.Expect}\n제한 시간: {Limit}\n{ActionText}\n{Actual}";
    }

    public sealed partial class BenchViewModel : INotifyPropertyChanged, IAsyncDisposable
    {
        private ProfileSource? _profile;
        private TestMode? _mode;
        private Scenario? _scenario;
        private PlanRow? _row;
        private string _notice = string.Empty;
        private bool _profileLoadNotice;
        private IReadOnlyList<ProfileSource> _profiles = Array.Empty<ProfileSource>();

        public BenchViewModel(string profileFolder, string? dataFolder = null, Func<LinkSetup, ILinkConnection>? open = null, Action<Action>? post = null, TimeProvider? time = null)
        {
            ProfileFolder = profileFolder;
            InitializeLinks(dataFolder ?? TesterFolder.Current, open, post, time);
            if (Directory.Exists(profileFolder))
                foreach (string file in ProfileFile.BundledPaths(profileFolder))
                    Open(file, choose: false);
            Profile = Profiles.FirstOrDefault();
            var problems=_book.Load(Profiles.Select(source=>source.Profile));
            if(problems.Count>0) Notice=string.Join("\n",problems);
            RefreshResults();
        }

        public string ProfileFolder { get; }
        public IReadOnlyList<ProfileSource> Profiles => _profiles;
        public ProfileSource? Profile
        {
            get => _profile;
            set
            {
                if (_applyingReload || _profile == value || !CanChangeSelection) return;
                if (_profile is not null && value is not null) ClearProfileLoadNotice(value);
                _profile = value;
                ResetReloadObservation();
                _mode = value?.Profile.Modes.FirstOrDefault();
                ResetGroupContext();
                _scenario = Scenarios.FirstOrDefault();
                ChangePlan();
                NotifyMany(nameof(Profile), nameof(Modes), nameof(Mode), nameof(Scenarios), nameof(Scenario), nameof(ProfileReloadPending), nameof(ProfileReloadStatus), nameof(CanReloadProfile));
                NotifyGroupContext();
            }
        }

        public IReadOnlyList<TestMode> Modes => Profile?.Profile.Modes ?? Array.Empty<TestMode>();
        public TestMode? Mode
        {
            get => _mode;
            set
            {
                if (_mode == value || !CanChangeSelection) return;
                // 프로필이 바뀌어 목록이 새로 채워지면 화면이 잠깐 빈 값을 보낸다. 고를 수 있는 방식이 있으면 받지 않는다.
                if (value is null && Modes.Count > 0) return;
                _mode = value;
                ResetGroupContext();
                _scenario = Scenarios.FirstOrDefault();
                ChangePlan();
                NotifyMany(nameof(Mode), nameof(Scenarios), nameof(Scenario));
                NotifyGroupContext();
            }
        }

        public IReadOnlyList<Scenario> Scenarios => Profile is null || Mode is null ? Array.Empty<Scenario>() : Profile.Profile.ScenariosOf(Mode).ToArray();
        public Scenario? Scenario
        {
            get => _scenario;
            set
            {
                if (_scenario == value || !CanChangeSelection) return;
                if(value is null&&VisibleScenarios.Count>0)return;
                if(value is not null&&!Scenarios.Contains(value))return;
                if(value is not null&&!_groupFilter.Includes(value))
                {_groupFilter=ScenarioGroupChoice.All;NotifyMany(nameof(GroupFilter),nameof(VisibleScenarios),nameof(SkipSummary));}
                _scenario = value;_batchContextVersion++;
                ChangePlan();
                Notify();NotifyMany(nameof(CanStartRemaining),nameof(CanRepeatButton));
            }
        }

        public ScenarioPlan? Plan { get; private set; }
        public IReadOnlyList<PlanRow> Rows { get; private set; } = Array.Empty<PlanRow>();
        public PlanRow? SelectedRow
        {
            get => _row;
            set { if (_row != value) { _row = value; NotifyMany(nameof(SelectedRow), nameof(PositionText)); } }
        }

        public string GoalText=>Plan?.Scenario.Goal?.For(Plan.Mode)??"";
        public string PositionText => SelectedRow is null ? "0 / 0" : $"{SelectedRow.Number} / {Rows.Count}";
        public string Notice { get => _notice; private set { _profileLoadNotice = false; _notice = value; Notify(); } }
        // Only notices owned by a failed profile load/reload may be replaced by a later
        // successful load. Connection, run, and other notices have their own lifetime.
        private void SetProfileLoadNotice(string text)
        {
            _notice=text;_profileLoadNotice=true;Notify(nameof(Notice));
        }
        private void ClearProfileLoadNotice(ProfileSource source)
        {
            if(_profileLoadNotice)Notice=$"프로필 열기 완료: {source.DisplayPath} (연결 시작 안 함)";
        }
        public bool CanChangeSelection => PendingRepair is null && _run is null && _left.Count == 0 && !_disposing && !_series && !_turningOff;

        // Keep an invalid file out of Profile/Profiles, ScenarioPlan, LinkDesk and RunBook.
        // A pending repair also locks the previously selected runtime until the modal closes.
        internal ProfileEditWorkspace? PendingRepair { get; private set; }
        internal void EndProfileRepair()
        {
            if(PendingRepair is null)return;
            PendingRepair=null;RefreshStates();
        }
        private void OfferProfileRepair(string path,string original,ProfileReadResult read)
        {
            string details=string.Join("\n",read.Problems);
            string prior=Profile is null?"유효한 프로필이 없습니다.":"기존 프로필 유지: "+Profile.DisplayPath;
            string header=$"프로필 열기 실패: {Path.GetFileName(path)} ({prior})";
            if(!read.CanRepair)
            {SetProfileLoadNotice(header+"\n"+details);return;}
            if(SimulatorWorkspace.LocalFile(path,null) is not null||!Path.GetExtension(path).Equals(".json",StringComparison.OrdinalIgnoreCase))
            {SetProfileLoadNotice(header+"\n로컬 JSON 파일에서 오류 수정을 진행하세요.\n"+details);return;}
            if(Profiles.Any(source=>source.Profile.Modes.SelectMany(mode=>_desk.ItemsOf(source.Profile,mode)).Any(item=>item.Status.IsOpen)))
            {SetProfileLoadNotice(header+"\n프로필을 수정하려면 현재 열린 연결부터 종료하세요.\n"+details);return;}
            PendingRepair=new ProfileEditWorkspace(path,original,ProfileFolder,Path.Combine(_dataFolder,"drafts-wpf"),repair:true);
            SetProfileLoadNotice(header+"\n오류를 수정한 뒤 새 이름으로 저장하세요. 원본은 변경하지 않습니다.\n"+details);
            RefreshStates();
        }
        private static string BoundedProfileText(string path)
        {
            // Strict UTF-8; a user file cannot expand beyond the preflight limit during read.
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            const int maxBytes=16*1024*1024;
            if(stream.Length>maxBytes)throw new InvalidDataException("프로필 크기 제한(16 MiB)을 초과했습니다.");
            var data=new byte[checked((int)stream.Length)];stream.ReadExactly(data);
            if(stream.ReadByte()!=-1)throw new InvalidDataException("프로필을 읽는 중 크기가 변경되었습니다.");
            int start=data.AsSpan().StartsWith(new byte[]{0xef,0xbb,0xbf})?3:0;
            return new System.Text.UTF8Encoding(false,true).GetString(data,start,data.Length-start);
        }
        public bool Open(string path, bool choose = true)
        {
            if (choose && !CanChangeSelection) return false;
            try
            {
                string original=BoundedProfileText(path); ProfileReadResult read = ProfileFile.ReadAtPath(original,path);
                if (read.Profile is null)
                {
                    if(choose)OfferProfileRepair(path,original,read);
                    else SetProfileLoadNotice("프로필 열기 실패: "+Path.GetFileName(path)+" (수정하려면 파일을 직접 여세요.)\n"+string.Join("\n",read.Problems));
                    return false;
                }
                var source = new ProfileSource(Path.GetFullPath(path), read.Profile);
                ProfileSource? previous = Profiles.FirstOrDefault(p => StringComparer.OrdinalIgnoreCase.Equals(p.Path, source.Path) || p.Profile.Id==source.Profile.Id);
                if (previous is not null && previous.Profile.Modes.SelectMany(mode => _desk.ItemsOf(previous.Profile,mode)).Any(item=>item.Status.IsOpen))
                { Notice = "연결을 먼저 끊어 주세요."; return false; }
                if(choose&&previous?.Profile.NativeMapBindings is not null&&
                    previous.Profile.EffectiveBindingRevision!=source.Profile.EffectiveBindingRevision&&
                    !Confirm("Native MAP revision changed","The effective MAP binding changed. Review the new source before adopting it. No connection is started."))
                    return false;
                if(source.Profile.NativeMapBindings is not null&&!ProfileFile.IsNativeMapCurrent(source.Profile,source.Path))
                {SetProfileLoadNotice("Canonical MAP source changed while opening. Reopen and review the profile.");return false;}
                _profiles = Profiles.Where(p => !StringComparer.OrdinalIgnoreCase.Equals(p.Path, source.Path) && p.Profile.Id!=source.Profile.Id).Concat(new[] { source }).ToArray();
                Notify(nameof(Profiles));
                if (choose) { Profile = source; ClearProfileLoadNotice(source); }
                return true;
            }
            catch (System.Text.DecoderFallbackException)
            {
                SetProfileLoadNotice("프로필이 올바른 UTF-8 형식이 아닙니다.");return false;
            }
            catch (InvalidDataException error)
            {
                SetProfileLoadNotice(error.Message);return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SetProfileLoadNotice($"프로필 열기 실패({Path.GetFileName(path)}): {FileTrouble.Of(ex, "다시 열기", reading: true)}");
                return false;
            }
        }

        private void ChangePlan()
        {
            Record = null;
            if(_replayProfileId!=Profile?.Profile.Id || _replayScenarioId!=Scenario?.Id) { ReplayStatePath=null; NotifyMany(nameof(ReplayStatePath),nameof(HasReplayState)); }
            Plan = Profile is not null && Mode is not null && Scenario is not null ? new(Profile.Profile, Mode, Scenario) : null;
            Rows = BuildRows(Plan);
            NotifyMany(nameof(Plan), nameof(Rows),nameof(Record),nameof(GoalText));
            SelectedRow = Rows.FirstOrDefault();
            RefreshLinks();
            RefreshResults();
        }

        internal static IReadOnlyList<PlanRow> BuildRows(ScenarioPlan? plan, RunRecord? record = null)
        {
            if (plan is null) return Array.Empty<PlanRow>();
            return plan.Visible.Select((index, position) =>
            {
                Step step = plan.Scenario.Steps[index];
                StepRecord? actual = record?.Of(index);
                string direction = step.At is string at ? plan.Profile.NameOf(at) :
                    $"{plan.Profile.NameOf(step.From!)} {(step.Both ? "↔" : "→")} {plan.Profile.NameOf(step.To!)}";
                return new PlanRow(index, position + 1, step, plan.KindOf(index), StepText.NameOf(step, plan.Profile)+(step.Skip?" [계획 SKIP]":""), direction,
                    plan.LimitOf(index) is StepLimit limit ? $"{limit.Name} {limit.Seconds:g}초" : "",
                    actual?.Time ?? step.Time, actual?.Result.ToString() ?? "",
                    actual is null ? "" : $"{actual.Why}\n{actual.Note}\n{string.Join("\n", actual.Checks.Select(check => $"{check.Name}: {check.Expected} → {check.Actual} ({check.State})"))}",
                    actual,step.Do?.For(plan.Mode)??"",StepText.KindOf(step,plan.KindOf(index),plan.Mode)+(step.Skip?" · 계획 SKIP":""));
            }).ToArray();
        }

        public void Move(int offset)
        {
            if (Rows.Count == 0 || IsRunning) return;
            int index = (int)Bcl.Clamp((long)(SelectedRow?.Number ?? 1) - 1 + offset, 0, Rows.Count - 1);
            SelectedRow = Rows[index];
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
        private void NotifyMany(params string[] names) { foreach (string name in names) Notify(name); }
    }
}
