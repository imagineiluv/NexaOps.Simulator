using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using NexaFramework.Design.ViewModels;
using NexaGEM.Abstractions;
using NexaOps.Common.Wpf;
using NexaSimulator.Desktop.ViewModels;
using NexaSimulator.Secs;
using NexaOps.Common;

namespace NexaSimulator.Desktop
{
    /// <summary>메시지 하나를 보낸 결과. 색은 상태 알약의 Tag다.</summary>
    public sealed class SendOutcome
    {
        public SendOutcome(string text, SendState state, string? tip = null, SecsMessage? reply = null)
        {
            Text = text;
            State = state;
            Tip = tip;
            Reply = reply;
        }

        public static SendOutcome FromReply(SecsMessage reply, string took)
        {
            var sf = "S" + reply.Stream + "F" + reply.Function;
            var name = AckReceipt.Name(reply.Stream, reply.Function);
            if (name == null) return new SendOutcome(sf + " 받음" + took, SendState.Unjudged, "응답 수신 · 결과 코드 미판정", reply);
            if (!AckReceipt.TryRead(reply, out var code))
                return new SendOutcome(sf + " 확인 필요", SendState.NeedsCheck, name + " 형식 확인 필요.", reply);
            if (code == 4 && sf == "S2F42") return new SendOutcome("HCACK 4 · 접수", SendState.Pending, "접수됨 · 완료 여부는 별도 확인", reply);
            if (code != 0) return new SendOutcome(name + " " + code, SendState.NeedsCheck, sf + " 처리 결과 확인 필요", reply);
            return new SendOutcome(sf + " 받음" + took, SendState.Ok, name + " 0", reply);
        }

        public string Text { get; }

        public SendState State { get; }

        public string Tone => State switch
        {
            SendState.Ok => "success",
            SendState.Unjudged => "muted",
            SendState.Pending => "accent",
            SendState.NeedsCheck => "warning",
            _ => "danger",
        };

        public string? Tip { get; }
        public SecsMessage? Reply { get; }
    }

    /// <summary>로그로 보내기 창이 메인 창에 묻고 시키는 일.</summary>
    internal interface ISendLogHost
    {
        SmdFile Smd { get; }

        /// <summary>이쪽 역할.</summary>
        EquipmentRole Role { get; }

        bool IsStarted { get; }

        bool IsConnected { get; }

        int ConnectionVersion { get; }
        string? DraftFolder { get; }
        void AddFormat(LogFormat format);
        bool MakeScenario(IReadOnlyList<LogEntry> requests, IReadOnlyList<LogEntry> all, bool verify = false);
        string Endpoint { get; }
        bool Confirm(DialogQuestion question);
        bool Review(SendLogWindow owner, string summary, IReadOnlyList<TransmissionRecord> rows);
        bool StartSession();

        /// <summary>보내고, 답을 바란 요청이면 답까지 기다린다. 통신에서 생긴 일은 예외가 아니라 결과로 돌려준다.</summary>
        bool ReplayActive { get; }
        string? ReplayNotice { get; }
        bool EnsureReplayReady();
        IReadOnlyList<ReplayReceipt> ReadReplayHistory();
        Task<SendOutcome> SendAsync(Guid operationId, LogEntry entry, string? name);
    }

    /// <summary>보낼 메시지 한 줄(로그 한 건).</summary>
    public sealed class SendLogRow : INotifyPropertyChanged
    {
        private bool _isPicked;
        private bool _touched;
        private bool _wanted;

        /// <summary>방향이 없는 메시지인데 상대가 보낸 것으로 보여 골라 두지 않은 까닭. 직접 체크하면 보낸다.</summary>
        internal const string PeerGuess = "상대 쪽 추정";

        /// <summary>로그의 본문은 온전하지만 SMD 정의와 모양이 달라 골라 두지 않은 까닭. 직접 체크하면 로그의 본문 그대로 보낸다.</summary>
        internal const string Mismatch = "형식 다름";

        /// <summary>로그에 적힌 개수가 본문과 다르거나, 보내면 글자가 바뀌는 본문. 보낼 수 없다.</summary>
        internal const string BrokenBody = "본문 오류";

        /// <summary>형식이 다른 것을 본 뒤에 사람이 체크했는지. 값을 고쳐 형식이 달라진 요청은 다시 체크해야 나간다.</summary>
        private bool _accepted;
        private EquipmentRole _role;
        private EquipmentRole _side;
        private string _basis = string.Empty;

        /// <summary>보내려던 요청인데 지금은 나가지 않는지. 말없이 빠지지 않게 고치거나 다시 정할 때까지 창 전체의 보내기를 막는다.</summary>
        public bool Blocked => (_touched ? _wanted : Changes > 0) && (LeftOut == BrokenBody || (LeftOut == Mismatch && !_accepted));
        private SecsLogRow _log;
        private string? _lost;
        private LogDraft? _draft;
        public LogEntry Original { get; }
        public IReadOnlyList<LogField> Fields => (_draft ??= new LogDraft(Original, _log.Definition?.Body, Edit)).Fields;
        internal LogEntry Resolve(int pass, LogField? replace = null, string? value = null)
        {
            if (_draft == null || (replace == null && !_draft.Fields.Any(f => f.Dynamic))) return Entry;
            try { return _draft.Snapshot(replace, value, pass); }
            catch (Exception ex) when (ex is OverflowException || ex is ArgumentException || ex is FormatException)
            { throw new FormatException(SxFy + " " + pass + "회차 · 입력값의 형식이나 범위 확인 필요."); }
        }
        public int Changes => _draft?.Fields.Count(f => f.Modified) ?? 0;
        public string? Error => _draft?.Fields.FirstOrDefault(f => f.Error != null)?.Error;
        internal event Action<SendLogRow>? Edited;
        private void Edit()
        {
            Entry = _draft!.Snapshot();
            _lost = LostText(Entry.Body);
            Show(null);
            Edited?.Invoke(this);
        }

        internal SendLogRow(LogEntry entry, SmdFile smd, EquipmentRole writer, EquipmentRole role)
        {
            Original = Entry = entry;
            _lost = LostText(entry.Body);
            _log = null!;
            Check(smd, writer, role);
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler? PropertyChanged;

        public LogEntry Entry { get; private set; }

        public string SxFy => Entry.SxFy;

        /// <summary>SMD의 이름. 없으면 로그에 적힌 이름, 그것도 없으면 표준 메시지의 설명.</summary>
        public string Title => Name ?? Entry.Name ?? SecsKinds.Find(Entry.Stream, Entry.Function)?.NameFor(Side == EquipmentRole.Host ? "H->E" : "H<-E") ?? string.Empty;

        /// <summary>SMD의 이름. 맞는 정의가 없으면 null.</summary>
        public string? Name => _log.Definition?.Name;

        /// <summary>로그에 방향이 없는지. 이때 보낸 쪽은 짐작한 것이라 보내기를 막지 않는다.</summary>
        public bool NoDirection => Entry.Direction == LogDirection.Unknown;

        /// <summary>SMD에 있는 정의와 모양만 다른지. 로그의 본문은 온전하므로 시나리오에는 새 정의로 넣을 수 있다.</summary>
        internal bool DiffersOnlyFromSmd => LeftOut == Mismatch;

        /// <summary>사람이 체크를 껐는지.</summary>
        internal bool TurnedOff => _touched && !_wanted;

        /// <summary>이 응답의 요청. 방향이 없는 응답은 요청을 보낸 쪽의 반대편이 보낸 것으로 본다.</summary>
        internal SendLogRow? Request { get; set; }

        /// <summary>이 메시지를 보낸 쪽. 방향이 없으면 짐작한 쪽이고, 보내려고 고르면 이쪽이다.</summary>
        internal EquipmentRole Side => !NoDirection ? _side
            : Request != null ? (Request.Side == EquipmentRole.Host ? EquipmentRole.Equipment : EquipmentRole.Host)
            : IsPicked ? _role : _side;

        /// <summary>화면에 보일 보낸 쪽. 로그에 방향이 없으면 짐작한 것인지 직접 고른 것인지 함께 적는다.</summary>
        public string Sender => (Side == EquipmentRole.Host ? "호스트" : "장비") +
            (!NoDirection ? string.Empty : Claimed ? " (직접)" : " (추정)");

        public string? SenderTip => !NoDirection ? null
            : Request != null ? "로그에 방향 없음. 요청을 보낸 쪽의 반대편"
            : Claimed ? "로그에 방향 없음. 직접 체크해서 이쪽이 보낼 요청으로 봄"
            : "로그에 방향 없음. " + _basis + (_side != _role && CanSend ? ". 체크하면 전송 대상" : string.Empty);

        /// <summary>상대가 보낸 것으로 짐작했지만 사람이 보내려고 골랐다.</summary>
        private bool Claimed => NoDirection && Request == null && IsPicked && _side != _role;

        /// <summary>보낼 수 있는지. 상대가 보낸 것으로 짐작만 한 메시지와 SMD 정의와 모양만 다른 메시지는 직접 골라 보낼 수 있다.</summary>
        public bool CanSend => LeftOut is null || LeftOut == PeerGuess || LeftOut == Mismatch;

        /// <summary>처음에 골라 두지 않은 까닭. 골라 두었으면 null.</summary>
        public string? LeftOut { get; private set; }

        /// <summary>형식을 확인한 결과.</summary>
        public SecsCheck Format => _lost is null ? _log.Check : SecsCheck.Different;

        public string CheckText => Error != null ? "입력 오류" : Changes > 0 && CanSend ? "수정 " + Changes : _lost is not null ? "다름 " + (Mismatches.Count + 1) : _log.Check == SecsCheck.None ? "SMD 없음" : _log.CheckText;

        public string CheckTone => Error != null ? "danger" : Changes > 0 && CanSend ? "accent" : _lost is not null ? "warning" : _log.Check == SecsCheck.None ? "muted" : _log.CheckTone;

        public string CheckTip
        {
            get
            {
                if (_lost is not null) return string.Join("\n", new[] { _lost }.Concat(Mismatches));
                switch (_log.Check)
                {
                    case SecsCheck.None: return "비교할 SMD 없음. 로그에 적힌 개수와 본문은 맞음";
                    case SecsCheck.Same: return "SMD 정의와 구조가 같음: " + Name;
                    case SecsCheck.Unknown: return "SMD에 이 방향으로 정의된 메시지 없음. 로그에 적힌 개수와 본문은 맞음";
                    default: return _log.CheckTip ?? string.Empty;
                }
            }
        }

        /// <summary>형식이 다른 곳과 본문.</summary>
        public string BodyText => _lost is null ? _log.BodyText : "! " + _lost + "\n" + (Mismatches.Count == 0 ? "\n" : string.Empty) + _log.BodyText;

        /// <summary>SMD나 적힌 개수와 다른 곳.</summary>
        private IReadOnlyList<string> Mismatches => _log.Differences;

        public string ResultText { get; private set; } = string.Empty;

        public string ResultTone { get; private set; } = string.Empty;

        public string? ResultTip { get; private set; }
        public SecsMessage? Reply { get; private set; }
        public LogEntry? Recorded { get; internal set; }

        public bool IsPicked
        {
            get => _isPicked;
            set
            {
                _touched = true;
                _wanted = value;
                _accepted = value && LeftOut == Mismatch;
                Pick(value);
            }
        }

        /// <summary>형식을 다시 확인한다. 사람이 켜고 끈 줄이 아니면 고를지도 다시 정한다.</summary>
        internal void Check(SmdFile smd, EquipmentRole writer, EquipmentRole role)
        {
            _role = role;
            var sender = SecsLogRow.SenderOf(Entry.Direction, writer);
            if (sender is null)
            {
                var (guess, fromSmd) = SmdCheck.GuessSender(smd, Entry.Stream, Entry.Function, Entry.Body?.Item);
                _basis = guess is null ? "시뮬레이터 역할이 보낼 요청으로 봄" : fromSmd ? "SMD 정의의 방향으로 추정" : "표준 메시지로 추정";
                _side = guess ?? role;
            }
            else _side = sender.Value;
            // 방향이 없으면 추정한 쪽의 정의하고만 비교한다. 상대만 보내는 같은 번호의 정의와 비교하면 맞는 본문도 다르다고 나온다.
            _log = new SecsLogRow(!NoDirection ? Entry
                : Entry.WithDirection((Request is null ? _side : Side) == writer ? LogDirection.Sent : LogDirection.Received), smd, writer);
            LeftOut = Entry.Problem != null ? "읽지 못함"
                : Error != null ? "입력 오류"
                : Entry.Stream == 9 ? "S9 오류"
                : sender != null && sender != role ? "상대가 보낸 것"
                : Entry.Function % 2 == 0 ? "응답"
                : Entry.Notes.Count != 0 || _lost != null ? BrokenBody
                : Format == SecsCheck.Different ? Mismatch
                : _side != role ? PeerGuess
                : null;
            _accepted &= LeftOut == Mismatch;
            _isPicked = _touched ? CanSend && _wanted && (LeftOut != Mismatch || _accepted) : LeftOut is null;
            Tell();
        }

        private static string? LostText(NamedItem? item)
        {
            if (item is null) return null;
            if (item.HasLostText) return (item.Name.Length > 0 ? item.Name + ": " : string.Empty) + "A 형식에 없는 글자(한글 등)는 ?로 바뀌어 나감. \"" + item.Item.GetString() + "\"";
            return item.Children.Select(LostText).FirstOrDefault(t => t is not null);
        }

        /// <summary>사람이 고른 것으로 치지 않고 켜고 끈다.</summary>
        internal void Pick(bool value)
        {
            value &= CanSend;
            if (_isPicked == value) return;
            _isPicked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPicked)));
            if (!NoDirection) return;
            TellSender();
            Answer?.TellSender();
        }

        internal void Show(SendOutcome? outcome)
        {
            ResultText = outcome?.Text ?? string.Empty;
            ResultTone = outcome?.Tone ?? string.Empty;
            ResultTip = outcome?.Tip;
            Reply = outcome?.Reply;
            Tell();
        }

        /// <summary>이 요청의 응답 줄. 요청을 보낸 쪽이 바뀌면 함께 다시 보인다.</summary>
        internal SendLogRow? Answer { get; set; }

        private void TellSender()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Sender)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SenderTip)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
        }

        private void Tell() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    /// <summary>로그로 보내기 창: 로그 글이나 파일을 넣으면 메시지마다 형식을 확인해 보이고, 고른 것을 로그 순서대로 보낸다.</summary>
    public partial class SendLogWindow : Window
    {
        private readonly ISendLogHost _host;
        private List<SendLogRow> _rows = new List<SendLogRow>();

        /// <summary>보내는 중이면 있다. 끝내면 남은 것을 보내지 않는다.</summary>
        private TaskCompletionSource<bool>? _stop;

        /// <summary>마지막 보내기의 요약. 새로 읽거나 보내면 지운다.</summary>
        private string? _summary;

        private bool _bulk;
        private bool _stale;
        private EquipmentRole _lastWriter;
        private bool Blocked => _rows.Any(r => r.Error != null || r.Blocked);
        private Task? _pending;
        private readonly List<TransmissionRecord> _history = new List<TransmissionRecord>();
        private readonly Dictionary<SendLogRow, Guid> _lastOperation = new Dictionary<SendLogRow, Guid>();
        public IReadOnlyList<TransmissionRecord> History => _history;

        private void OnHistory(object sender, RoutedEventArgs e)
        {
            try
            {
                var receipts = _host.ReadReplayHistory();
                var rows = _history.ToList();
                var existing = rows.Where(r => r.OperationId != Guid.Empty).ToDictionary(r => r.OperationId);
                foreach (var receipt in receipts)
                {
                    if (existing.TryGetValue(receipt.Id, out var row)) row.UpdateReceipt(receipt);
                    else rows.Add(new TransmissionRecord(receipt, rows.Count + 1));
                }
                new TransmissionWindow(rows.ToArray()) { Owner = this }.ShowDialog();
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException ||
                                       ex is System.Text.Json.JsonException || ex is InvalidOperationException)
            {
                _summary = "영속 이력 조회 실패: " + ErrorText.Of(ex);
                ShowState();
            }
        }

        internal void ApplyDurableReceipt(ReplayReceipt receipt)
        {
            var record = _history.LastOrDefault(r => r.OperationId == receipt.Id);
            if (record != null)
            {
                record.UpdateReceipt(receipt);
                if (receipt.InitialUncertainUtc.HasValue && receipt.PeerReplyObserved && receipt.Resolved)
                {
                    var row = _lastOperation.FirstOrDefault(p => p.Value == receipt.Id).Key;
                    if (row != null)
                        row.Show(new SendOutcome(record.Status, SendState.Pending, "초기 응답 제한시간 결과를 보존한 영속 응답 확인"));
                    if (!IsSending && row != null) _summary = "기존 전송의 지연 응답 확인 · 초기 T3 결과 보존";
                    RefreshDetail();
                }
            }
            ShowState();
        }

        private SendLogRow? Current => RowGrid.SelectedItem as SendLogRow;
        private bool HasChanges => _rows.Any(r => r.Changes != 0);
        private bool Practice => _host is PracticeHost;

        internal SendLogWindow(ISendLogHost host, IReadOnlyList<LogFormat> formats, EquipmentRole writer)
        {
            _host = host;
            InitializeComponent();
            DesignTheme.Follow(this);
            Input.UseExternalWriterSelector();
            Input.Setup(formats, writer);
            InitDrafts();
            Input.Changed += Build;
            Input.Failed += text =>
            {
                _summary = text;
                ShowState();
            };
            SourceInitialized += (s, e) =>
            {
                ThemeManager.ApplyTitleBar(this);
                ScreenFit.Apply(this);
            };
            Loaded += (s, e) => Input.FocusText();
            Activated += (s, e) => Recheck();
            Closed += (s, e) =>
            {
                SaveDraft();
                Input.Stop();
                StopSending();
            };
            Build();
        }

        public IReadOnlyList<SendLogRow> Rows => _rows;

        /// <summary>보내는 중인지.</summary>
        public bool IsSending => _stop is not null;

        /// <summary>글을 읽는다. 형식은 가장 잘 읽히는 것을 고른다.</summary>
        public void LoadText(string text, string? title = null) => Input.LoadText(text, title);

        /// <summary>고른 메시지를 로그 순서대로 보낸다.</summary>
        public Task SendPickedAsync()
        {
            Input.Flush();
            Recheck();
            return SendAsync(_rows.Where(r => r.IsPicked).ToList());
        }

        /// <summary>표에서 줄로 고른 메시지만 보낸다.</summary>
        public Task SendSelectedRowsAsync()
        {
            Input.Flush();
            Recheck();
            return SendAsync(SelectedRows());
        }

        /// <summary>남은 메시지를 보내지 않는다. 이미 나간 요청의 답도 더 기다리지 않는다.</summary>
        public void StopSending() => _stop?.TrySetResult(true);

        /// <summary>SMD나 역할이 바뀌었다. 이 창을 다시 볼 때 형식을 다시 확인한다.</summary>
        public void SmdChanged() => _stale = true;

        /// <summary>바뀐 SMD로 형식을 다시 확인한다. 결과와 사람이 고른 것은 그대로 둔다.</summary>
        public void Recheck()
        {
            if (!_stale || IsSending) return;
            _stale = false;
            _bulk = true;
            foreach (var row in _rows) row.Check(_host.Smd, Input.Writer, _host.Role);
            _bulk = false;
            RefreshDetail();
            ShowPicked();
        }

        /// <summary>연결 상태와 보내기 단추를 다시 보인다. 메인 창이 연결 상태가 바뀔 때 부른다.</summary>
        internal void ShowState()
        {
            var picked = _rows.Count(r => r.IsPicked);
            var connected = _host.IsConnected;
            var welcome = Input.IsEmpty && _rows.Count == 0;
            Workspace.Visibility = welcome ? Visibility.Collapsed : Visibility.Visible;
            Welcome.Visibility = welcome ? Visibility.Visible : Visibility.Collapsed;
            PlaybackBar.Visibility = _rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            PreviewButton.IsEnabled = picked > 0 && !IsSending && !Blocked;
            SaveTemplateButton.IsEnabled = PreviewButton.IsEnabled;
            LocateButton.Visibility = Blocked ? Visibility.Visible : Visibility.Collapsed;
            ScenarioButton.IsEnabled = !Blocked && !IsSending && _rows.Count > 0;
            UndoButton.IsEnabled = !IsSending && _undo.Count > 0;
            RedoButton.IsEnabled = !IsSending && _redo.Count > 0;
            if (Practice)
            {
                FormatWizardButton.Visibility = RecoverButton.Visibility = ScenarioButton.Visibility =
                    HistoryButton.Visibility = SendButton.Visibility = SaveTemplateButton.Visibility = Visibility.Collapsed;
                PreviewButton.Style = (Style)FindResource("Nx.PrimaryButton");
                PreviewButton.Content = "전송값 미리보기";
            }
            HistoryButton.IsEnabled = !Practice;
            SendButtonText.Text = picked == 0 ? "보내기" : "보내기 (" + picked + "건)";
            SendButton.IsEnabled = connected && !IsSending && picked > 0 && _pending is null && !_host.ReplayActive && !Blocked;
            TargetText.Text = _host.Endpoint;
            SenderPicker.Visibility = Practice ? Visibility.Collapsed : Visibility.Visible;
            SenderPicker.IsEnabled = !IsSending && _pending == null && (_rows.Count == 0 || _rows.Any(r => !r.NoDirection));
            HostSender.IsChecked = Input.Writer == EquipmentRole.Host;
            EquipmentSender.IsChecked = Input.Writer == EquipmentRole.Equipment;
            ConnectButton.Visibility = Practice || _host.IsStarted ? Visibility.Collapsed : Visibility.Visible;
            StopButton.Visibility = IsSending ? Visibility.Visible : Visibility.Collapsed;
            StateDot.SetResourceReference(Shape.FillProperty, connected ? "Nx.Success" : _host.IsStarted ? "Nx.Warning" : "Nx.TextSubtle");
            StateText.Text = (connected ? "연결됨" : _host.IsStarted ? "연결 중 · 상대 기다림" : "연결 안 함") + (_summary is null ? string.Empty : " · " + _summary);
            if (Practice) StateText.Text = "연습 모드 · 실제 전송 없음" + (_summary == null ? "" : " · " + _summary);
            else if (_summary == null && !_host.IsStarted && picked > 0) StateText.Text = "연결 전에도 전송값 미리보기 가능";
            if (Blocked) StateText.Text = _rows.Any(r => r.Error != null || (r.Blocked && !r.CanSend))
                ? "입력 오류나 선택한 요청의 본문 오류 수정 또는 원복 필요."
                : "보내려던 요청의 형식이 SMD 정의와 다름. 수정 필요. 그대로 보내려면 체크.";
            if (_pending != null) StateText.Text += " · 전송한 요청의 응답 대기 중";
            if (_host.ReplayNotice is string receiptNotice) StateText.Text += " · " + receiptNotice;
            StateText.ToolTip = StateText.Text;
        }

        private LogPlayback? MakePlan(IReadOnlyList<SendLogRow> rows)
        {
            LogPlayback plan;
            _variables.Clock = DateTime.Now;
            try
            {
                plan = new LogPlayback(rows, RepeatBox.Text, DelayBox.Text, TimingBox.SelectedIndex, IncrementBox.IsChecked == true);
                foreach (var r in plan.Requests.Where(r => !ReferenceEquals(r.Entry, r.Row.Entry)))
                {
                    var checkedRow = new SendLogRow(r.Entry, _host.Smd, Input.Writer, _host.Role);
                    if (!checkedRow.CanSend || (checkedRow.DiffersOnlyFromSmd && !r.Row.DiffersOnlyFromSmd) || checkedRow.Name != r.Name)
                        throw new FormatException(r.Row.SxFy + " 변환값이 원래 메시지 정의와 맞지 않음.");
                }
            }
            catch (FormatException ex) { _summary = ErrorText.Of(ex); ShowState(); return null; }
            _summary = null;
            ShowState();
            return plan;
        }

        /// <summary>전송 확인에 덧붙일 글: SMD 정의와 형식이 다른 채로 나갈 요청의 수.</summary>
        private static string MismatchNote(IReadOnlyList<SendLogRow> rows)
        {
            var count = rows.Count(r => r.DiffersOnlyFromSmd);
            return count == 0 ? string.Empty : "\nSMD 정의와 형식이 다른 요청 " + count + "건 포함";
        }

        private List<TransmissionRecord> ReviewRows(LogPlayback plan, int count) =>
            plan.Requests.Select((r, i) => new TransmissionRecord(_host.Endpoint, i / count + 1,
                i + 1, r.Row, r.Entry)).ToList();

        private async Task SendAsync(IReadOnlyList<SendLogRow> rows)
        {
            if (Blocked || IsSending || rows.Count == 0 || !_host.IsConnected || _pending != null || rows.Any(r => !r.CanSend) || !_host.EnsureReplayReady()) return;
            var version = _host.ConnectionVersion;
            var plan = MakePlan(rows);
            if (plan == null) return;
            int total = plan.Requests.Count;
            var target = _host.Endpoint;
            var preview = ReviewRows(plan, rows.Count);
            if (!_host.Review(this, target + "\n" + plan.Summary + " · 새 System Bytes 사용" + MismatchNote(rows), preview)) return;
            if (!_host.IsConnected || version != _host.ConnectionVersion || _stale) return;
            var stop = _stop = new TaskCompletionSource<bool>();
            Input.IsLocked = true;
            SourceTabs.IsEnabled = false;
            Playback.IsEnabled = EditorPanel.IsEnabled = RowGrid.IsEnabled = AllBox.IsEnabled = false;
            foreach (var row in _rows) row.Show(null);
            int done = 0, trouble = 0;
            try
            {
                var since = new System.Diagnostics.Stopwatch();
                foreach (var request in plan.Requests)
                {
                    var wait = request.Delay - since.ElapsedMilliseconds;
                    if (!stop.Task.IsCompleted && wait > 0)
                    {
                        _summary = total + "건 중 " + done + "건 완료 · 다음 송신 대기 중";
                        ShowState();
                        await Task.WhenAny(Task.Delay((int)wait), stop.Task);
                    }
                    if (stop.Task.IsCompleted || !_host.IsConnected || version != _host.ConnectionVersion) break;
                    var row = request.Row;
                    _summary = total + "건 중 " + (done + 1) + "번째 보내는 중";
                    SendProgress.Maximum = total;
                    SendProgress.Value = done;
                    SendProgress.Visibility = Visibility.Visible;
                    ShowState();
                    row.Show(new SendOutcome(row.Entry.Wait ? "답 기다림" : "보내는 중", SendState.Pending));
                    RowGrid.ScrollIntoView(row);
                    var started = DateTime.Now;
                    since.Restart();
                    var operationId = Guid.NewGuid();
                    _lastOperation[row] = operationId;
                    var send = _host.SendAsync(operationId, request.Entry, request.Name);
                    await Task.WhenAny(send, stop.Task);
                    var outcome = send.IsCompleted ? await send : new SendOutcome("중지", SendState.Unjudged, "답을 기다리다 중지. 요청은 이미 나갔을 수 있음");

                    _history.Add(new TransmissionRecord(target, done / rows.Count + 1, _history.Count + 1,
                        row, request.Entry, outcome, since.ElapsedMilliseconds, started, operationId));
                    if (!send.IsCompleted) TrackPending(send, operationId, target, done / rows.Count + 1, _history.Count, row, request.Entry, started);
                    HistoryButton.Content = "이력 · " + _history.Count + "건";
                    HistoryButton.IsEnabled = true;
                    row.Show(outcome);
                    RefreshDetail();
                    done++;
                    SendProgress.Value = done;
                    if (ReplayRule.StopsAfter(outcome.State, _history.Last().Compared, stop.Task.IsCompleted)) { trouble++; break; }
                }
            }
            finally
            {
                _stop = null;
                SendProgress.Visibility = Visibility.Collapsed;
                Input.IsLocked = HasChanges;
                SourceTabs.IsEnabled = true;
                Playback.IsEnabled = EditorPanel.IsEnabled = RowGrid.IsEnabled = AllBox.IsEnabled = true;
                _summary = (done == total ? done + "건 보내기 끝" : total + "건 중 " + done + "건에서 멈춤") + (trouble > 0 ? ", 확인 필요 " + trouble + "건" : string.Empty);
                if (trouble > 0 && done > 0)
                {
                    var failed = plan.Requests[done - 1].Row;
                    RowGrid.SelectedItem = failed;
                    RowGrid.ScrollIntoView(failed);
                    EditTabs.SelectedIndex = 2;
                }
                ShowState();
                if (IsActive) Recheck();
            }
        }

        private async void TrackPending(Task<SendOutcome> task, Guid id, string target, int pass, int number,
            SendLogRow row, LogEntry sent, DateTime started)
        {
            _pending = task;
            try
            {
                var result = await task;
                var at = _history.FindIndex(r => r.OperationId == id);
                if (at >= 0)
                    _history[at] = new TransmissionRecord(target, pass, number, row, sent, result,
                        (long)(DateTime.Now - started).TotalMilliseconds, started, id);
                row.Show(result);
            }
            finally { _pending = null; ShowState(); }
        }

        private void OnSenderClick(object sender, RoutedEventArgs e)
        {
            if (Practice || IsSending || _pending != null) return;
            var writer = sender == HostSender ? EquipmentRole.Host : EquipmentRole.Equipment;
            if (writer == Input.Writer) return;
            Input.SelectWriter(writer);
            if (HasChanges) QueueDraft();
        }

        private void Build()
        {
            if (_rows.Count > 0 && _lastWriter != Input.Writer && _rows.Count == Input.Entries.Count &&
                _rows.Select(r => r.Original).SequenceEqual(Input.Entries))
            {
                _lastWriter = Input.Writer;
                SmdChanged();
                Recheck();
                return;
            }
            _dirty = false;
            _autoSave.Stop();
            SearchField.Clear();
            OnlyEdited.IsChecked = false;
            DraftStatus.Text = "";
            _undo.Clear();
            _redo.Clear();
            RepeatBox.Text = "1";
            DelayBox.Text = "0";
            TimingBox.SelectedIndex = 0;
            IncrementBox.IsChecked = false;
            _lastWriter = Input.Writer;
            var requireSelection = Input.Reparsed && _rows.Count > 0;
            foreach (var row in _rows)
            {
                row.PropertyChanged -= OnRowChanged;
                row.Edited -= OnEdited;
            }
            _stale = false;
            _summary = null;
            _lastOperation.Clear();
            _rows = Input.Entries.Select(e => new SendLogRow(e, _host.Smd, Input.Writer, _host.Role)).ToList();
            var pairs = SecsPairs.Find(Input.Entries);
            for (int i = 0; i < pairs.Count; i++)
            {
                var kind = pairs[i].Kind;
                if (kind != PairKind.Request && kind != PairKind.ErrorRequest && kind != PairKind.InferredRequest) continue;
                var back = Input.Entries[pairs[i].Partner];
                // 방향이 없어 추정한 짝도 거래 번호가 같으면 기존 응답으로 비교한다.
                if (kind != PairKind.InferredRequest || (back.SystemBytes.HasValue && back.SystemBytes == Input.Entries[i].SystemBytes))
                    _rows[i].Recorded = back;
                if (kind == PairKind.ErrorRequest) continue;
                var answer = _rows[pairs[i].Partner];
                _rows[i].Answer = answer;
                answer.Request = _rows[i];
                if (answer.NoDirection) answer.Check(_host.Smd, Input.Writer, _host.Role);
            }
            foreach (var row in _rows)
            {
                if (requireSelection) row.IsPicked = false;
                row.PropertyChanged += OnRowChanged;
                row.Edited += OnEdited;
            }
            if (requireSelection) _summary = "원문이 바뀜. 보낼 요청 다시 선택 필요.";
            EditTabs.SelectedIndex = 0;
            RowGrid.ItemsSource = _rows;
            RowGrid.SelectedItem = _rows.FirstOrDefault(r => r.IsPicked) ?? _rows.FirstOrDefault();
            ShowEditor();
            EmptyText.Text = Input.IsEmpty ? "로그를 넣으면 형식 확인 결과를 여기에 표시." : "보낼 메시지 없음. S6F11 같은 표기가 있는 줄 필요.\n표기가 다른 로그는 로그 형식 변경.";
            EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowPicked();
        }

        private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!_bulk && e.PropertyName == nameof(SendLogRow.IsPicked)) { ShowPicked(); RefreshDetail(); }
        }

        private void ShowPicked()
        {
            var together = _rows.Where(PickedByAll).ToList();
            var picked = _rows.Count(r => r.IsPicked);
            AllBox.Visibility = together.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            AllBox.IsChecked = together.Count > 0 && together.All(r => r.IsPicked);

            var left = _rows.Where(r => !r.IsPicked).GroupBy(r => r.LeftOut ?? "직접 끔").Select(g => g.Key + " " + g.Count()).ToList();
            var notes = new List<string>();
            if (_rows.Count > 0) notes.Add("로그 " + _rows.Count + "건 중 " + picked + "건 선택" + (left.Count > 0 ? " (제외: " + string.Join(", ", left) + ")" : string.Empty));
            var blind = _rows.Count(r => r.NoDirection);
            if (blind > 0) notes.Add("방향 없는 " + blind + "건은 보낸 쪽 추정" + (_rows.Any(r => r.NoDirection && r.CanSend && !r.IsPicked) ? ", 체크하면 전송 대상" : string.Empty));
            var different = _rows.Count(r => r.DiffersOnlyFromSmd && !r.IsPicked);
            if (different > 0) notes.Add("형식 다른 " + different + "건은 체크하면 그대로 전송");
            if (!Practice && _rows.Count > 0 && _host.Smd.Messages.Count == 0) notes.Add("SMD를 열면 정의와도 비교");
            NotesText.Text = string.Join(". ", notes);
            NotesText.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowState();
        }

        private List<SendLogRow> SelectedRows() => _rows.Where(r => r.CanSend && RowGrid.SelectedItems.Contains(r)).ToList();

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (IsSending && (e.Key == Key.F5 || e.Key == Key.F2)) { e.Handled = true; return; }
            if (FieldGrid.IsKeyboardFocusWithin && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (e.Key == Key.Z || e.Key == Key.Y)
                {
                    e.Handled = true;
                    if (e.Key == Key.Z) OnUndo(this, e); else OnRedo(this, e);
                    return;
                }
                if (e.Key == Key.V)
                {
                    try
                    {
                        var text = Clipboard.GetText();
                        if (text.Contains("\n") || text.Contains("\t")) { e.Handled = true; PasteFields(text); return; }
                    }
                    catch (System.Runtime.InteropServices.ExternalException) { e.Handled = true; return; }
                }
            }
            if (e.Key == Key.F2 && Current?.Fields.Count > 0)
            {
                e.Handled = true;
                EditTabs.SelectedIndex = 0;
                FieldGrid.UpdateLayout();
                var target = FieldGrid.SelectedItem ?? FieldGrid.Items[0];
                FieldGrid.ScrollIntoView(target);
                FieldGrid.UpdateLayout();
                if (FieldGrid.Columns.Last().GetCellContent(target) is FrameworkElement cell)
                    cell.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                return;
            }
            if (FieldGrid.IsKeyboardFocusWithin && e.Key == Key.Enter)
            {
                e.Handled = true;
                (Keyboard.FocusedElement as UIElement)?.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                return;
            }
            if (!HandleKey(e.Key, Keyboard.Modifiers)) return;
            e.Handled = true;
        }

        /// <summary>F5와 Ctrl+Enter는 어느 칸에서나 보내기다. 처리했으면 참.</summary>
        public bool HandleKey(Key key, ModifierKeys modifiers)
        {
            if (!(key == Key.F5 && modifiers == ModifierKeys.None) && !(key == Key.Enter && modifiers == ModifierKeys.Control)) return false;
            OnSend(this, new RoutedEventArgs());
            return true;
        }

        /// <summary>빈칸 키는 고른 줄을 한꺼번에 켜고 끄고, Enter는 고른 줄만 보낸다.</summary>
        private void OnGridKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            if (e.Key == Key.Enter)
            {
                OnSendRows(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Space)
            {
                var selected = SelectedRows();
                if (selected.Count > 0) PickAll(selected, !selected.All(r => r.IsPicked));
                e.Handled = true;
            }
        }

        private void PickAll(IEnumerable<SendLogRow> rows, bool pick)
        {
            _bulk = true;
            foreach (var row in rows) row.IsPicked = pick;
            _bulk = false;
            ShowPicked();
            RefreshDetail();
        }

        /// <summary>"모두 선택"으로 함께 켤 줄. 형식이 다른 것은 한꺼번에 켜지 않고, 끌 때만 함께 끈다.</summary>
        private static bool PickedByAll(SendLogRow row) => row.CanSend && !row.DiffersOnlyFromSmd;

        private void OnAllClicked(object sender, RoutedEventArgs e)
        {
            var pick = AllBox.IsChecked == true;
            PickAll(_rows.Where(r => pick ? PickedByAll(r) : r.CanSend && r.IsPicked).ToList(), pick);
        }

        private void OnEdited(SendLogRow row)
        {
            row.Check(_host.Smd, Input.Writer, _host.Role);
            _summary = null;
            if (_bulk) return;
            QueueDraft();
            Input.IsLocked = Practice || HasChanges;
            RefreshDetail();
            ShowPicked();
        }

        private void ShowEditor()
        {
            if (FieldGrid is null) return;
            if (Current != null) Prepare(Current);
            FilterFields();
            FieldGrid.SelectedIndex = FieldGrid.Items.Count > 0 ? 0 : -1;
            RefreshDetail();
        }

        internal bool CanReplace()
        {
            if (IsSending || _pending != null) return false;
            if (HasChanges && !_host.Confirm(Questions.OpenOtherLog())) return false;
            Input.IsLocked = false;
            return true;
        }

        internal void RefreshDetail()
        {
            if (FieldGrid is null) return;
            var row = Current;
            EditTitle.Text = row == null ? "값 편집" : row.SxFy + "  ·  " + row.Title;
            BodyBox.Text = row?.Error ?? row?.BodyText ?? "";
            NoValues.Text = row == null ? "메시지 선택 필요." : row.Fields.Count == 0 ? "편집할 값 없음." : "조건에 맞는 값 없음.";
            NoValues.Visibility = FieldGrid.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ResetButton.IsEnabled = row?.Changes > 0;
            ApplyButton.IsEnabled = row?.CanSend == true && FieldGrid.SelectedItem is LogField f &&
                f.Modified && f.Key != null && row.Fields.Count(x => x.Key == f.Key) == 1 &&
                _rows.Any(r => r != row && r.IsPicked && r.SxFy == row.SxFy);
            var guessed = row?.LeftOut == SendLogRow.PeerGuess;
            var different = row?.DiffersOnlyFromSmd == true;
            var issue = row?.Error ?? (row?.LeftOut == SendLogRow.BrokenBody || row?.LeftOut == "읽지 못함"
                ? row.CheckTip : guessed || different ? null : row?.LeftOut);
            EditHint.SetResourceReference(ForegroundProperty, issue != null ? "Nx.Danger" : different ? "Nx.Warning" : "Nx.TextSubtle");
            EditHint.Text = issue == null ? different ? (row!.IsPicked ? "형식 다른 채로 전송 · " : "형식 다름 · 체크하면 그대로 전송 · ") + row.CheckTip : guessed && !row!.IsPicked ? "로그에 방향 없음 · 상대 쪽 추정 · 체크하면 전송 대상" : "보낼 값만 수정. 원본과 항목 형식은 그대로 유지."
                : "전송 제외 · " + issue;
            if (Practice && issue == null && row?.CanSend == true)
                EditHint.Text = row.Changes == 0
                    ? "LOTID를 LOT010으로 바꾸고 ‘미리보기’를 눌러 3회차까지 확인."
                    : "‘미리보기’를 눌러 회차별 LOTID 확인.";
            EditHint.ToolTip = EditHint.Text;
            ChangeSummary.Text = row == null ? "" : "현재 요청 변경 " + row.Changes + "개" +
                (HasChanges ? "  ·  원문 보호 중" : "") + (row.IsPicked ? "  ·  전송 선택됨" : "");
            var old = row?.Recorded;
            var actual = row?.Reply;
            var compare = old != null && actual != null
                ? (old.Stream == actual.Stream && old.Function == actual.Function && Equals(old.Body?.Item, actual.Root)
                    ? "응답 본문 일치" : "응답 본문 다름") : "응답 비교";
            ReplyBox.Text = compare + "\n\n기록된 응답\n" + (old?.ToText() ?? "없음") +
                "\n\n이번 응답\n" + (actual == null ? row?.ResultText ?? "" : "S" + actual.Stream + "F" + actual.Function +
                "\n" + (actual.Root == null ? "" : SmlText.Write(actual.Root)));
        }

        private void OnValueFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is TextBox box) FieldGrid.SelectedItem = box.DataContext;
        }

        private void OnFieldSelected(object sender, SelectionChangedEventArgs e) { Suggest(); RefreshDetail(); }

        private void OnResetAll(object sender, RoutedEventArgs e)
        {
            if (IsSending || !HasChanges || !_host.Confirm(Questions.ResetAll())) return;
            MultiEdit(() =>
            {
                foreach (var row in _rows.Where(r => r.Changes > 0))
                    foreach (var field in row.Fields.Where(f => f.Modified)) field.Value = field.Original;
            });
        }

        private void OnReset(object sender, RoutedEventArgs e)
        {
            if (Current == null || IsSending) return;
            MultiEdit(() => { foreach (var field in Current.Fields.Where(f => f.Modified)) field.Value = field.Original; });
        }

        private void OnApply(object sender, RoutedEventArgs e)
        {
            var source = Current;
            if (source == null || !source.CanSend || IsSending || !(FieldGrid.SelectedItem is LogField field) ||
                field.Key == null || source.Fields.Count(f => f.Key == field.Key) != 1) return;
            var targets = new List<LogField>();
            var selected = _rows.Where(r => r != source && r.IsPicked).ToList();
            foreach (var row in selected.Where(r => r.SxFy == source.SxFy))
            {
                Prepare(row);
                var matches = row.Fields.Where(f => f.Key == field.Key).ToList();
                if (matches.Count != 1 || matches[0].Type != field.Type) continue;
                var target = matches[0];
                try { target.Parse(field.Value); }
                catch (Exception ex) when (ex is ArgumentException || ex is FormatException || ex is OverflowException) { continue; }
                if (target.Value != field.Value) targets.Add(target);
            }
            if (targets.Count == 0) { ChangeSummary.Text = "바꿀 수 있는 같은 항목 없음."; return; }
            if (!_host.Confirm(Questions.ApplyToOthers(source.SxFy, field.Name, field.Value, targets.Count, selected.Count - targets.Count))) return;
            MultiEdit(() => { foreach (var target in targets) target.Value = field.Value; });
        }

        private void OnSaveTemplate(object sender, RoutedEventArgs e)
        {
            Input.Flush();
            Recheck();
            if (Blocked) { ShowState(); return; }
            var rows = _rows.Where(r => r.IsPicked && r.CanSend).ToArray();
            if (rows.Length == 0) { ChangeSummary.Text = "저장할 요청 체크 필요."; return; }
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "SECS 로그 (*.log)|*.log", FileName = "requests.log" };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                var text = string.Concat(rows.Select(r => new LogEntry(r.Entry.Time, LogDirection.Sent,
                    r.Entry.Stream, r.Entry.Function, r.Entry.Wait, null, r.Entry.Body).ToText()));
                System.IO.File.WriteAllText(dialog.FileName, text, new System.Text.UTF8Encoding(true));
                ChangeSummary.Text = "요청 " + rows.Length + "건 저장 완료";
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                ChangeSummary.Text = "저장 실패 · " + ErrorText.Of(ex);
            }
        }

        private void OnRowSelected(object sender, SelectionChangedEventArgs e) => ShowEditor();

        private void OnGridRightButtonDown(object sender, MouseButtonEventArgs e) => SecsWindow.SelectRowUnderMouse(sender, e);

        private void OnMenuOpened(object sender, RoutedEventArgs e)
        {
            var count = SelectedRows().Count;
            SendRowsMenuItem.IsEnabled = count > 0 && _host.IsConnected && !IsSending;
            SendRowsMenuItem.Header = count > 1 ? "이 줄만 보내기(" + count + "건)" : "이 줄만 보내기";
        }

        private async void OnSend(object sender, RoutedEventArgs e) => await SendPickedAsync();

        private async void OnSendRows(object sender, RoutedEventArgs e) => await SendSelectedRowsAsync();

        private void OnStop(object sender, RoutedEventArgs e) => StopSending();

        private void OnConnect(object sender, RoutedEventArgs e)
        {
            if (!_host.StartSession()) _summary = "연결 설정 오류. 메인 창에서 확인";
            ShowState();
        }

        private void OnDragOver(object sender, DragEventArgs e) => Input.TakeDragOver(e);

        private void OnDrop(object sender, DragEventArgs e) => Input.TakeDrop(e);

        private void OnClose(object sender, RoutedEventArgs e) => Close();
    }
}
