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
    public sealed record SignalValue(string Name, string Address, string Value, bool Unsafe=false, bool IsTyped=false, string DataType="BIT · 1", DateTimeOffset? ObservedAt=null, bool IsStale=false)
    {
        /// <summary>연결 전이거나 끊긴 뒤에는 값을 모른다. OFF와 헷갈리지 않도록 다른 말로 적는다.</summary>
        public string Text => IsTyped ? ObservedAt is null ? "미관측" : (IsStale?"(이전) ":"")+(Value.Length==0?"(빈 문자열)":Value) : Unsafe ? "비정상 OFF" : Value=="?" ? "읽지 않음" : Value;
        public string? BadgeValue=>IsTyped?null:Value;
        public string Observation=>IsTyped ? ObservedAt is null?"미관측":IsStale?"이전 관측":"마지막 관측" : Value=="?"?"미확인":"읽은 상태";
        public string? Tip => IsTyped?ObservedAt is null?"상대의 실제 변경 관측 전입니다. 추가 읽기/쓰기를 하지 않습니다.":
            $"{Observation}: {ObservedAt.Value:HH:mm:ss.fff} (실시간 조회가 아닙니다.)":Unsafe ? "정상은 ON. 설비 확인 필요" : null;
    }

    public sealed record SecsTrafficRow(DateTimeOffset At,bool IsAttempt,string Code,string W,string SystemBytes)
    {
        public string Direction=>IsAttempt?"TX 시도":"RX 수신";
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
        private sealed class LinkObservation
        {
            internal readonly Dictionary<string,(string Value,DateTimeOffset At)> Typed=new(StringComparer.Ordinal);
            internal readonly List<SecsTrafficRow> Traffic=new();
        }
        private readonly Dictionary<LinkItem,LinkObservation> _observations=new();
        private bool _detailDirty;
        private const int MaxObservedLinks=32,MaxObservedFields=512,MaxRecentSecs=64;
        private LinkObservation Observations(LinkItem item)
        {
            if(_observations.TryGetValue(item,out var known))return known;
            if(_observations.Count>=MaxObservedLinks)_observations.Remove(_observations.Keys.First());
            return _observations[item]=new LinkObservation();
        }


        public Func<string,string,bool> Confirm { get; set; } = (_,_) => false;
        /// <summary>시험을 시작하기 전에 묻는 창. 정하지 않으면 같은 내용을 글로 만들어 <see cref="Confirm"/>에 묻는다.</summary>
        internal Func<StartQuestion,bool>? ConfirmStart { get; set; }
        private bool AskStart(StartQuestion question)=>ConfirmStart?.Invoke(question)??Confirm(question.Title,question.Text);
        public IReadOnlyList<LinkRow> Links => _links;
        public string ConnectionSummary=>$"연결 {Links.Count(row=>row.State=="연결됨")}/{Links.Count(row=>row.State!="필요 없음")}";
        public LinkRow? SelectedLink
        {
            get=>_selectedLink;
            set {if(ReferenceEquals(_selectedLink,value))return;_selectedLink=value;Notify();NotifyLinkDetails();}
        }
        public string SelectedProtocol=>SelectedLink is { } row?row.Item.Setup.Link.Kind??"other":"none";
        public string SelectedLinkTitle=>SelectedProtocol switch
        {
            "mc3e"=>"PLC 신호 및 데이터", "hsms"=>"SECS / HSMS 통신 상태","none"=>"연결 상세",_=>"연결 상세"
        };
        public string SelectedLinkSummary
        {
            get
            {
                if(SelectedLink is not { } row)return "위 연결 목록에서 확인할 대상을 선택하세요.";
                var setup=row.Item.Setup;
                if(setup.Role==LinkRole.None)return $"{row.Name} · 이 모드에서 사용하지 않는 연결";
                if(SelectedProtocol!="hsms")return $"{row.Name} · {row.Address} · {row.Role} · {row.State}";
                string role=setup.ValueOf(LinkOptionNames.SecsRole) switch{"host"=>"Host","equipment"=>"Equipment",_=>"미설정"};
                string communication=setup.Role==LinkRole.Listen?"Passive":"Active";
                return $"{row.Name} · {row.Address} | SECS 역할: {role} | HSMS: {communication} | {row.State}";
            }
        }
        public string SelectedLinkSettings
        {
            get
            {
                if(SelectedLink is not { } row||row.Item.Setup.Role==LinkRole.None||SelectedProtocol!="hsms")return "";
                var setup=row.Item.Setup;
                string Value(string name,string fallback)=>string.IsNullOrEmpty(setup.ValueOf(name))?fallback+" (기본)":setup.ValueOf(name);
                return $"설정 Session / Device ID: {Value(LinkOptionNames.Session,"0")}  ·  T3: {Value("T3","45")}s  ·  T5: {Value("T5","10")}s  ·  T6: {Value("T6","5")}s  ·  T7: {Value("T7","10")}s  ·  T8: {Value("T8","5")}s"
                    +"\n연결됨은 HSMS Select 및 S1F13/F14 통신 수립 상태입니다. GEM Online/Local/Remote는 여기서 추정하지 않습니다.";
            }
        }
        public IReadOnlyList<SignalValue> SelectedSignals
        {
            get
            {
                if(SelectedLink is not { } row||row.Item.Setup.Link.Kind!="mc3e"||!row.Item.Setup.Link.Signals)return Array.Empty<SignalValue>();
                var item=row.Item;var profile=item.Setup.Profile;
                bool connected=item.Status.State==ConnectionState.Connected&&item.Setup.Role!=LinkRole.None;
                _observations.TryGetValue(item,out var history);
                // Unlike the global safety view, every bool comes from the selected LinkItem only.
                var boolean=profile.Signals.Select(pair=>
                {
                    bool? level=connected&&item.Signals is { } values&&values.TryGetValue(pair.Key,out bool found)?found:null;
                    return new SignalValue(pair.Key,pair.Value,level is bool b?b?"ON":"OFF":"?",level==false&&profile.SafetyOn.Contains(pair.Key));
                });
                var typed=profile.PlcItems.Select(pair=>
                {
                    var definition=pair.Value;
                    bool observed=history is not null&&history.Typed.ContainsKey(pair.Key);
                    var prior=observed?history!.Typed[pair.Key]:default;
                    string width=definition.RepresentationName=="BIT"?$"{definition.Points} bit":$"{definition.WordCount} word";
                    return new SignalValue(pair.Key,definition.Address,observed?prior.Value:"?",false,true,
                        $"{definition.RepresentationName} · {width}{(definition.ReadOnly?" · RO":"")}",observed?prior.At:(DateTimeOffset?)null,observed&&!connected);
                });
                return boolean.Concat(typed).ToArray();
            }
        }
        public string SelectedPlcHint=>SelectedLink?.Item.Setup.Role==LinkRole.None?"이 모드에서는 선택한 PLC 연결을 사용하지 않습니다. 값은 미확인 상태입니다.":SelectedLink is not { } row||!row.Item.Setup.Link.Signals||row.Item.Setup.Profile.Signals.Count+row.Item.Setup.Profile.PlcItems.Count==0?"이 PLC 연결에 지정된 신호/데이터가 없습니다. MAP 또는 프로필 연결 설정을 확인하세요.":
            "Boolean은 읽은 상태, typed 데이터는 상대의 마지막 변경 관측값입니다. 미관측은 OFF가 아니며 추가 읽기/쓰기를 하지 않습니다.";
        public IReadOnlyList<SecsTrafficRow> SelectedSecsTraffic=>SelectedLink is { } row&&SelectedProtocol=="hsms"&&_observations.TryGetValue(row.Item,out var observed)?
            observed.Traffic.ToArray():Array.Empty<SecsTrafficRow>();
        public string SelectedSecsHint=>SelectedLink?.Item.Setup.Role==LinkRole.None?"이 모드에서는 선택한 SECS 연결을 사용하지 않습니다.":SelectedLink is not { } row||!_observations.TryGetValue(row.Item,out var seen)||seen.Traffic.Count==0?"아직 관측된 SECS-II 메시지가 없습니다. 상대와 연결 후 실제 메시지가 들어오면 표시됩니다.":
            (row.Item.Status.State==ConnectionState.Connected?"":"현재는 연결되지 않았습니다. 이전 관측 기록입니다. ")+ "최근 64개 메타데이터 · RX는 관측된 수신, TX는 송신 시도이며 성공/ACK를 뜻하지 않습니다. 새 연결 수립 시 이전 기록은 비웁니다.";
        private void NotifyLinkDetails()=>NotifyMany(nameof(SelectedProtocol),nameof(SelectedLinkTitle),nameof(SelectedLinkSummary),nameof(SelectedLinkSettings),
            nameof(SelectedSignals),nameof(SelectedPlcHint),nameof(SelectedSecsTraffic),nameof(SelectedSecsHint));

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
            _desk.Happened+=DetailHappened;
            _desk.Passed+=DetailPassed;
        }

        private bool IsCurrentLink(LinkItem item)=>Links.Any(row=>ReferenceEquals(row.Item,item));
        private void DetailHappened(LinkHappening happening)
        {
            CaptureCommunication(happening);
            if(happening is not (StatusHappened or PlcFieldCame)||!IsCurrentLink(happening.Item))return;
            if(happening is StatusHappened status&&status.Before.State!=ConnectionState.Connected&&status.Now.State==ConnectionState.Connected)
            {
                _observations.Remove(status.Item);_detailDirty=true;return;
            }
            if(happening is not PlcFieldCame field||field.Item.Setup.Link.Kind!="mc3e"||!field.Item.Setup.Link.Signals||
                field.Item.Status.State!=ConnectionState.Connected||!field.Item.Setup.Profile.PlcItems.ContainsKey(field.Field))return;
            var seen=Observations(field.Item).Typed;
            if(!seen.ContainsKey(field.Field)&&seen.Count>=MaxObservedFields)seen.Remove(seen.Keys.First());
            string safe=field.Value.Length>128?field.Value[..128]+"…":field.Value;
            seen[field.Field]=(safe,_desk.Time.GetLocalNow());_detailDirty=true;
        }
        private void DetailPassed(LinkTraffic traffic)
        {
            CaptureCommunication(traffic);
            if(traffic is not MessagePassed {Message:HsmsMessage hsms} passed||!IsCurrentLink(passed.Item)||passed.Item.Setup.Link.Kind!="hsms")return;
            var message=hsms.Message;
            string number=passed.Sent?message.SystemBytes==0?"미확정":$"요청값 0x{message.SystemBytes:X8}":$"0x{message.SystemBytes:X8}";
            var rows=Observations(passed.Item).Traffic;
            rows.Insert(0,new(_desk.Time.GetLocalNow(),passed.Sent,$"S{message.Stream}F{message.Function}",message.ReplyExpected?"1":"0",number));
            if(rows.Count>MaxRecentSecs)rows.RemoveAt(rows.Count-1);
            _detailDirty=true;
        }

        private void Logged(LinkLogEntry entry)
        {
            _logFile.Add(entry,Profiles.FirstOrDefault(p=>p.Profile.Id==entry.ProfileId)?.Name ?? entry.ProfileId);
            _logDirty=true;
        }

        internal void Pulse()
        {
            PulseCommunication();
            if(_logDirty){_logDirty=false;Notify(nameof(Log));}
            if(_detailDirty){_detailDirty=false;NotifyLinkDetails();}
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
                foreach(var item in _observations.Keys.Where(item=>!current.Contains(item)).ToArray())_observations.Remove(item);
                var selected=_links.FirstOrDefault(row=>row.Item.Setup.Key==key) ?? _links.FirstOrDefault();
                Notify(nameof(Links));
                SelectedLink=selected;
            }
            RefreshCommunicationScope();
            RefreshStates();
        }

        private void RefreshStates()
        {
            foreach (LinkRow row in Links) row.Refresh();
            NotifyMany(nameof(ConnectionSummary),nameof(Signals),nameof(SafetyAlarm),nameof(Log),nameof(CanChangeSelection),nameof(CanEditProfile),nameof(CanCreateProfile),nameof(CanReplay),nameof(ChangeLock),nameof(EditLock));
            NotifyLinkDetails();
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
            _desk.Happened-=DetailHappened;
            _desk.Passed-=DetailPassed;
            _observations.Clear();
            _desk.Changed-=RefreshStates;
            if (_logFile.Flush() is string problem) Notice=problem;
        }
    }
}
