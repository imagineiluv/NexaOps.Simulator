using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using NexaFramework.Design;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;

namespace NexaTestBench.Desktop
{
    public sealed record SignalValue(string Name, string Address, string Value, bool Unsafe=false)
    {
        /// <summary>연결 전이거나 끊긴 뒤에는 값을 모른다. OFF와 헷갈리지 않도록 다른 말로 적는다.</summary>
        public string Text => Unsafe ? "비정상 OFF" : Value=="?" ? "읽지 않음" : Value;
        /// <summary>ON이라야 안전한 신호가 OFF일 때만 보이는 설명.</summary>
        public string? Tip => Unsafe ? "정상은 ON. 설비 확인 필요" : null;
    }

    public sealed class LinkRow : INotifyPropertyChanged
    {
        private readonly BenchViewModel _owner;

        public LinkRow(BenchViewModel owner, LinkItem item)
        {
            _owner = owner;
            Item = item;
        }

        public LinkItem Item { get; }
        public string Name => Item.Setup.Link.Name;
        public string Kind => Item.Setup.KindName;
        public string Direction => $"{Item.Setup.Profile.NameOf(Item.Setup.Link.Client)} → {Item.Setup.Profile.NameOf(Item.Setup.Link.Server)}";
        /// <summary>테스터가 양쪽을 모두 대신하는 연결에는 주소가 없다.</summary>
        public string Address => Item.Setup.Role == LinkRole.None ? "없음" : Item.Setup.Address;
        public string Role => LinkText.RoleOf(Item.Setup)+(Item.Setup.Link.Kind=="hsms"&&Item.Setup.Role!=LinkRole.None?$" ({Item.Setup.ValueOf(LinkOptionNames.SecsRole)}, {(Item.Setup.Role==LinkRole.Listen?"Passive":"Active")})":"");
        public string State => Item.Setup.Role == LinkRole.None ? "필요 없음" : Item.Status.State switch
        {
            ConnectionState.Connected => "연결됨",
            ConnectionState.Waiting => Item.Setup.Role == LinkRole.Listen ? "기다리는 중" : "접속 중",
            ConnectionState.Lost => "끊김",
            ConnectionState.Failed => "접속 실패",
            _ => "연결 안 됨",
        };
        public StateMark Mark => new(State,Item.Setup.Role == LinkRole.None ? VisualTone.Neutral : Item.Status.State switch
        {
            ConnectionState.Connected => VisualTone.Success,
            ConnectionState.Waiting => VisualTone.Info,
            ConnectionState.Lost or ConnectionState.Failed => VisualTone.Danger,
            _ => VisualTone.Neutral,
        },Reason);
        public string? Reason => Item.Status.Reason;
        public bool CanEdit => _owner.CanEdit(this);
        public bool CanConnect => Item.Setup.Role != LinkRole.None && !Item.Status.IsOpen && _owner.CanConnectLink(this);
        public bool CanDisconnect => Item.Status.IsOpen && _owner.CanChangeSelection;
        internal void Refresh() => PropertyChanged?.Invoke(this,new(null));
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed partial class BenchViewModel
    {
        private LinkDesk _desk = null!;
        private RunBook _book = null!;
        private bool _disposing;
        private ScenarioRun? _run = null;
        /// <summary>설비에 켜 둔 채 남은 신호. 시험이 연결에 적어 둔 것을 그대로 본다.</summary>
        private IReadOnlyList<string> _left => _desk.LeftOn?.LeftOn ?? Array.Empty<string>();
        private string _dataFolder = "";
        private LinkRow? _selectedLink;
        private IReadOnlyList<LinkRow> _links = Array.Empty<LinkRow>();
        private string _logFilter = "";
        private bool _logDirty;
        private long _lastFlush;
        private LinkLogFile _logFile = null!;

        public Func<string,string,bool> Confirm { get; set; } = (_,_) => false;
        /// <summary>시험을 시작하기 전에 묻는 창. 정하지 않으면 같은 내용을 글로 만들어 <see cref="Confirm"/>에 묻는다.</summary>
        internal Func<StartQuestion,bool>? ConfirmStart { get; set; }
        private bool AskStart(StartQuestion question)=>ConfirmStart?.Invoke(question)??Confirm(question.Title,question.Text);
        public IReadOnlyList<LinkRow> Links => _links;
        public string ConnectionSummary=>$"연결 {Links.Count(row=>row.State=="연결됨")}/{Links.Count(row=>row.State!="필요 없음")}";
        public LinkRow? SelectedLink { get => _selectedLink; set { _selectedLink=value; Notify(); } }
        public IReadOnlyList<SignalValue> Signals => Profile is null ? Array.Empty<SignalValue>() : Profile.Profile.Signals.Select(pair =>
        {
            var found=Links.Select(row=>row.Item).Where(item=>item.Setup.Link.Signals && item.Status.State==ConnectionState.Connected)
                .Select(item=>item.Signals is { } levels&&levels.TryGetValue(pair.Key,out bool level) ? (bool?)level : null).FirstOrDefault(value=>value.HasValue);
            return new SignalValue(pair.Key,pair.Value,found is bool value ? value ? "ON":"OFF" : "?",found==false && Profile.Profile.SafetyOn.Contains(pair.Key));
        }).ToArray();
        /// <summary>프로필의 safetyOn에 적은 신호 가운데 OFF로 읽힌 것. 읽지 못한 것은 OFF라고 하지 않는다.</summary>
        public StateMark? SafetyAlarm
        {
            get
            {
                var off=Signals.Where(signal=>signal.Unsafe).ToArray();
                return off.Length==0 ? null : new($"안전 신호 OFF: {string.Join(", ",off.Select(signal=>signal.Name))}",VisualTone.Danger,
                    $"{string.Join(", ",off.Select(signal=>$"{signal.Name} {signal.Address}"))}\n정상은 ON. 설비 확인 필요");
            }
        }
        public string LogFilter { get=>_logFilter; set { _logFilter=value; NotifyMany(nameof(LogFilter),nameof(Log)); } }
        public IReadOnlyList<LinkLogEntry> Log => Profile is null ? Array.Empty<LinkLogEntry>() : _desk.LogOf(Profile.Profile).Where(entry =>
            string.IsNullOrWhiteSpace(LogFilter) || entry.Who.Contains(LogFilter,StringComparison.OrdinalIgnoreCase) ||
            entry.Text.Contains(LogFilter,StringComparison.OrdinalIgnoreCase)).ToArray();

        private void InitializeLinks(string folder, Func<LinkSetup,ILinkConnection>? open, Action<Action>? post, TimeProvider? time)
        {
            _dataFolder=folder;
            var dispatch=Dispatcher.CurrentDispatcher;
            var changes=new LinkChanges(Path.Combine(folder,"links.json"),new WindowsSecrets());
            if (changes.Load() is string problem) Notice=problem;
            _desk=new LinkDesk(changes,post ?? (action=>dispatch.BeginInvoke(action)),open,time,
                profile=>Profile is { } source&&ReferenceEquals(source.Profile,profile)&&ProfileFile.IsSourceCurrent(profile,source.Path));
            _book=new RunBook(Path.Combine(folder,"records"),time);
            _logFile=new LinkLogFile(Path.Combine(folder,"logs"));
            _logFile.DropOld(_desk.Time.GetLocalNow().Date);
            _desk.Changed+=RefreshStates;
            _desk.Logged+=Logged;
        }

        private void Logged(LinkLogEntry entry)
        {
            _logFile.Add(entry,Profiles.FirstOrDefault(p=>p.Profile.Id==entry.ProfileId)?.Name ?? entry.ProfileId);
            _logDirty=true;
        }

        internal void Pulse()
        {
            if(_logDirty){_logDirty=false;Notify(nameof(Log));}
            long now=_desk.Time.GetTimestamp();
            if(_desk.Time.GetElapsedTime(_lastFlush,now)>=TimeSpan.FromSeconds(1))
            {
                _lastFlush=now;
                if(_logFile.Flush() is string problem)Notice=problem;
            }
        }

        private void RefreshLinks()
        {
            var current=Profile is null || Mode is null ? Array.Empty<LinkItem>() : _desk.ItemsOf(Profile.Profile,Mode);
            if (!_links.Select(row=>row.Item).SequenceEqual(current))
            {
                var key=SelectedLink?.Item.Setup.Key;
                _links=current.Select(item=>new LinkRow(this,item)).ToArray();
                var selected=_links.FirstOrDefault(row=>row.Item.Setup.Key==key) ?? _links.FirstOrDefault();
                Notify(nameof(Links));
                SelectedLink=selected;
            }
            RefreshStates();
        }

        private void RefreshStates()
        {
            foreach (LinkRow row in Links) row.Refresh();
            NotifyMany(nameof(ConnectionSummary),nameof(Signals),nameof(SafetyAlarm),nameof(Log),nameof(CanChangeSelection),nameof(CanEditProfile),nameof(CanReplay),nameof(ChangeLock),nameof(EditLock));
            NotifyRunState();
        }

        internal bool CanConnectLink(LinkRow row) => PendingRepair is null && !_disposing && _run is null && !_turningOff && !_series && (_left.Count==0 ? !ProfileReloadPending : row.Item.Setup.Link.Signals);
        public bool CanEdit(LinkRow row) => CanChangeSelection && Links.Contains(row) && row.Item.Setup.Role!=LinkRole.None && !row.Item.Status.IsOpen;

        public bool ApplySettings(LinkRow row, IReadOnlyDictionary<string,string> values)
            => EditSettings(row,()=>{foreach(var pair in values)row.Item.Setup.Set(pair.Key,pair.Value);});

        public bool ResetSettings(LinkRow row)=>EditSettings(row,row.Item.Setup.Reset);

        private bool EditSettings(LinkRow row,Action change)
        {
            if(!CanEdit(row))return false;
            var prior=row.Item.Setup.Changes.ToArray();
            change();
            var invalid=_desk.ProblemsOf(row.Item);
            string? failure=invalid.Count>0?string.Join("\n",invalid.Select(p=>p.Text)):_desk.Edited(row.Item);
            if(failure is not null)
            {
                row.Item.Setup.Reset();foreach(var item in prior)row.Item.Setup.Set(item.Key,item.Value);
                Notice=failure; RefreshStates();return false;
            }
            RefreshStates();return true;
        }

        internal NativeDefinitionWorkspace NativeDefinitions(LinkRow row)=>new(DataFolder,row.Item.Setup,Profile?.Path);
        private bool PrepareNativeDefinitions(IEnumerable<LinkRow> rows)
        {
            try
            {
                foreach(var row in rows.Where(r=>r.Item.Setup.Link.Kind is "mc3e" or "hsms"))
                    if(row.Item.Setup.Link.Kind!="mc3e"||row.Item.Setup.Profile.NativeMapBindings is null)NativeDefinitions(row).Ensure();
                return true;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or System.Xml.XmlException or NexaSimulator.Secs.SmdException or OverflowException)
            {
                Notice="MAP/SMD: "+(error is InvalidDataException?error.Message:"Invalid native definition ("+error.GetType().Name+").");
                return false;
            }
        }
        public void Connect(LinkRow row)
        {
            if (!Links.Contains(row) || !row.CanConnect || Profile is null || Mode is null) return;
            if (_left.Count==0 && !CheckFreshProfile()) return;
            var problems=_desk.ProblemsOf(row.Item);
            if (problems.Count>0) { Notice=string.Join("\n",problems.Select(problem=>problem.Text)); return; }
            var away=ReplayGuard.AwayToConnect(Profile.Profile,Mode,new[] { row.Item.Setup }).ToArray();
            if (away.Length>0 && !Confirm("다른 PC 연결 확인",$"로그 재생 프로필의 대상: {string.Join(", ",away.Select(link=>link.Address))}\n실제 설비가 아닌 시험용 대상인지 확인하세요.")) return;
            if (!row.CanConnect || (_left.Count==0 && !CheckFreshProfile())) return;
            if(_left.Count==0&&!PrepareNativeDefinitions(new[]{row}))return;
            if(Profile?.Profile.NativeMapBindings is not null&&!CheckFreshProfile())return;
            _desk.Connect(row.Item);
        }

        public void Disconnect(LinkRow row)
        {
            if (!Links.Contains(row) || !row.CanDisconnect) return;
            _desk.Disconnect(row.Item);
        }

        public void ConnectAll()
        {
            if(Profile is null||Mode is null||(_left.Count==0&&!CheckFreshProfile()))return;
            var source=Profile;var mode=Mode;
            var candidates=Links.Where(row=>row.CanConnect).ToArray();
            bool Check()
            {
                var problems=candidates.SelectMany(row=>_desk.ProblemsOf(row.Item).Select(problem=>row.Name+": "+problem.Text)).ToArray();
                if(problems.Length==0)return true;
                Notice=string.Join("\n",problems);return false;
            }
            if(!Check())return;
            var away=ReplayGuard.AwayToConnect(source.Profile,mode,candidates.Select(row=>row.Item.Setup)).ToArray();
            if(away.Length>0&&!Confirm("다른 PC 연결 확인","로그 재생 프로필의 대상: "+string.Join(", ",away.Select(row=>row.Address))+"\n실제 설비가 아닌 시험용 대상인지 확인하세요."))return;
            if(Profile!=source||Mode!=mode||candidates.Any(row=>!Links.Contains(row)||!row.CanConnect)||!Check()||(_left.Count==0&&!CheckFreshProfile()))return;
            if(_left.Count==0&&!PrepareNativeDefinitions(candidates))return;
            if(Profile?.Profile.NativeMapBindings is not null&&!CheckFreshProfile())return;
            foreach(var row in candidates)_desk.Connect(row.Item);
        }

        public void DisconnectAll()
        {
            foreach (LinkRow row in Links) Disconnect(row);
        }

        public ValueTask DisposeAsync() => CloseAsync(false);

        internal async ValueTask CloseAsync(bool allowResidual)
        {
            if (_disposing) return;
            if (_run is not null || _series || _turningOff || (!allowResidual && _left.Count>0)) throw new InvalidOperationException("시험 또는 남은 신호가 있습니다.");
            _disposing=true;
            await _desk.DisposeAsync();
            _desk.Logged-=Logged;
            _desk.Changed-=RefreshStates;
            if (_logFile.Flush() is string problem) Notice=problem;
        }
    }
}
