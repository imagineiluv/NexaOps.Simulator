using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.WinForms;

/// <summary>연결을 바꾸지 못하게 막는 까닭.</summary>
internal enum LinkHold
{
    None,

    /// <summary>시험이 연결을 쓰고 있다.</summary>
    Run,

    /// <summary>이 연결로 켜 둔 신호가 남았다. 끊기거나 주소가 바뀌면 끌 수 없다. 끊긴 연결을 다시 열 수는 있다.</summary>
    Signals,
}

/// <summary>고른 연결의 상태, 설정, 시험 대상과 맞출 값을 보인다.</summary>
internal sealed class LinkPanel : DetailPanel
{
    private const int FieldGap = 12;

    private readonly StatusTextWidget _kind = Quiet(MainWindow.CaptionFont);
    private readonly StatusTextWidget _name = Heading();
    private readonly StatusTextWidget _role = Quiet(MainWindow.TextFont);
    private readonly PropertyListWidget _status = new() { AccessibleName = "연결 상태" };
    private readonly StatusTextWidget _settingsTitle = Heading("설정");
    private readonly TableLayoutPanel _fields = new() { AutoSize = true, ColumnCount = 2 };
    private readonly Dictionary<string, InputField> _inputs = [];
    private readonly FlowLayoutPanel _actions = new() { AutoSize = true, WrapContents = false };
    private readonly ButtonWidget _connect, _reset;
    private readonly StatusTextWidget _locked = Quiet(MainWindow.TextFont);
    private readonly StatusTextWidget _matchTitle = Heading();
    private readonly PropertyListWidget _match = new() { AccessibleName = "시험 대상과 맞출 값" };
    private readonly StatusTextWidget _plainLogin = new() { Tone = VisualTone.Warning, Font = MainWindow.TextFont };
    private SelectWidget? _listenAt;
    private CheckWidget? _tls;
    private LinkDesk? _desk;
    private LinkItem? _item;
    private LinkHold _hold;
    private bool _filling;
    private SizeF _scale = new(1, 1);

    public LinkPanel()
    {
        _connect = MainWindow.Command("연결", ToggleConnection, longest: "연결 끊기");
        _reset = MainWindow.Command("처음 값으로", ResetSettings, weight: ButtonWeight.Soft);
        _actions.Controls.AddRange([_connect, _reset]);
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

        Add(_kind, 0);
        Add(_name, 8);
        Add(_role, 12);
        Add(_status, 20);
        Add(_settingsTitle, 8);
        Add(_fields, 4);
        Add(_plainLogin, 12);
        Add(_actions, 8);
        Add(_locked, 8);
        Add(_matchTitle, 8);
        Add(_match, 0);
        _matchTitle.Margin = new Padding(0, 12, 0, 8);
        EndStack();
    }

    /// <summary>설정을 이 PC에 저장하지 못했다.</summary>
    public event Action<string>? SaveFailed;

    /// <summary>연결을 보인다. 이미 보이는 연결이면 입력하던 칸은 그대로 두고 상태만 다시 그린다.</summary>
    public void Show(LinkDesk desk, LinkItem? item, LinkHold hold = LinkHold.None)
    {
        _hold = hold;
        SuspendLayout();
        if (item != _item || desk != _desk)
        {
            (_desk, _item) = (desk, item);
            foreach (Control control in Controls) control.Visible = item is not null;
            if (item is not null) Fill(item.Setup);
        }

        if (item is not null) Refresh(item);
        ResumeLayout(performLayout: true);
    }

    /// <summary>접속하기 전에 물을 것이 있으면 묻는다. 연결하지 않기로 했으면 false.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<LinkItem, bool> MayConnect { get; set; } = _ => true;

    internal InputField Input(string field) => _inputs[field];

    private void Fill(LinkSetup setup)
    {
        bool used = setup.Role != LinkRole.None;
        _kind.Text = setup.KindName;
        _kind.Visible = setup.KindName.Length > 0;
        Wrap(_name, setup.Link.Name);
        Wrap(_role, LinkText.RoleOf(setup));
        _status.Visible = _settingsTitle.Visible = _fields.Visible = _actions.Visible = _locked.Visible = used;

        _filling = true;
        foreach (Control old in _fields.Controls.Cast<Control>().ToArray()) old.Dispose();
        _inputs.Clear();
        _listenAt = null;
        _tls = null;
        _plainLogin.Visible = false;
        _fields.RowStyles.Clear();
        _fields.RowCount = 0;
        if (used)
        {
            if (setup.Role == LinkRole.Listen) PlaceListenAt(setup);
            else Place(LinkSetup.HostField, setup.Role == LinkRole.Join ? "중계 서버의 주소" : "접속할 주소", setup, column: 0, span: 2);
            Place(LinkSetup.PortField, "포트", setup, column: 0, span: 1);
            int column = 1;
            foreach (LinkOption option in setup.Options)
            {
                Place(option.Name, option.Label, setup, column, span: 1);
                column = 1 - column;
            }

            if (setup.CanLogIn) PlaceLogin(setup);
        }

        _filling = false;
    }

    private void PlaceListenAt(LinkSetup setup)
    {
        var places = new List<(string Host, string Text)> { (LinkSetup.ThisComputer, "이 PC 안에서만"), (LinkSetup.AnyComputer, "네트워크의 다른 PC도") };
        if (places.All(place => place.Host != setup.Host)) places.Add((setup.Host, $"{setup.Host}에서만"));
        _listenAt = new SelectWidget { MouseWheelBehavior = MouseWheelBehavior.Never };
        _listenAt.Items.AddRange([.. places.Select(place => place.Text)]);
        _listenAt.SelectedIndex = places.FindIndex(place => place.Host == setup.Host);
        SelectWidget select = _listenAt;
        select.SelectedIndexChanged += (_, _) => Edit(LinkSetup.HostField, places[select.SelectedIndex].Host);
        PlaceControl(new InputField("접속을 받을 곳", select), column: 0, span: 2);
    }

    private void PlaceLogin(LinkSetup setup)
    {
        Place(LinkSetup.UserField, "사용자 이름", setup, column: 0, span: 1);
        Place(LinkSetup.PasswordField, "비밀번호", setup, column: 1, span: 1, hidden: true);
        _tls = new CheckWidget { Text = "TLS로 암호화해 접속", Font = MainWindow.TextFont, AutoSize = true, Checked = setup.UsesTls };
        CheckWidget tls = _tls;
        tls.CheckedChanged += (_, _) => Edit(LinkSetup.TlsField, tls.Checked ? LinkSetup.On : string.Empty);
        PlaceControl(tls, column: 0, span: 2);
    }

    private void Place(string field, string label, LinkSetup setup, int column, int span, bool hidden = false)
    {
        var text = new TextFieldWidget { UseSystemPasswordChar = hidden, Text = setup.ValueOf(field) };
        text.TextChanged += (_, _) => Edit(field, text.Text);
        var input = new InputField(label, text);
        _inputs[field] = input;
        PlaceControl(input, column, span);
    }

    private void PlaceControl(Control control, int column, int span)
    {
        if (column == 0)
        {
            _fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _fields.RowCount++;
        }

        bool alone = span == 2;
        control.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
        control.Margin = new Padding(0, 0, alone || column == 1 ? 0 : FieldGap, FieldGap);
        // 창이 배율에 맞춰 커진 뒤에 만든 칸은 저절로 커지지 않는다.
        if (_scale != new SizeF(1, 1)) control.Scale(_scale);
        _fields.Controls.Add(control, column, _fields.RowCount - 1);
        _fields.SetColumnSpan(control, span);
    }

    protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
    {
        base.ScaleControl(factor, specified);
        _scale = new SizeF(_scale.Width * factor.Width, _scale.Height * factor.Height);
    }

    private void Refresh(LinkItem item)
    {
        LinkSetup setup = item.Setup;
        IReadOnlyList<(string Name, string Value)> matches = setup.Matches();
        _matchTitle.Visible = _match.Visible = matches.Count > 0;
        if (matches.Count > 0)
        {
            Wrap(_matchTitle, $"{setup.Profile.NameOf(setup.Real!)} 설정과 맞출 값");
            _match.Items = [.. matches.Select(match => new PropertyListItem(match.Name, match.Value) { Monospace = true })];
        }

        if (setup.Role == LinkRole.None) return;
        IReadOnlyList<LinkProblem> problems = _desk!.ProblemsOf(item);
        (string text, VisualTone tone, VectorIcon? icon) = LinkChart.StatusOf(item, problems.Count > 0);
        _status.Items = [new PropertyListItem("상태", text) { Tone = tone, Icon = icon, Detail = item.Status.Reason ?? string.Empty }];

        bool open = item.Status.IsOpen, locked = open || _hold != LinkHold.None;
        foreach ((string field, InputField input) in _inputs)
        {
            input.Locked = locked;
            input.Error = problems.FirstOrDefault(problem => problem.Field == field)?.Text ?? string.Empty;
        }

        if (_listenAt is not null) _listenAt.Enabled = !locked;
        if (_tls is not null) _tls.Enabled = !locked;
        _plainLogin.Visible = setup.User.Length > 0 && !setup.UsesTls;
        if (_plainLogin.Visible) Wrap(_plainLogin, "TLS를 켜지 않으면 비밀번호가 암호화되지 않은 채 전송됩니다.");
        _connect.Text = open ? "연결 끊기" : item.Status.State == ConnectionState.Off ? "연결" : "다시 연결";
        _connect.Enabled = _hold switch { LinkHold.Run => false, LinkHold.Signals => !open && problems.Count == 0, _ => open || problems.Count == 0 };
        _reset.Visible = !locked && setup.IsChanged;
        _locked.Visible = locked;
        Wrap(_locked, _hold switch
        {
            LinkHold.Run => "시험 중에는 바꿀 수 없습니다.",
            LinkHold.Signals => "이 주소의 설비에 켜 둔 신호가 남았습니다. 신호를 끈 뒤에 바꿀 수 있습니다.",
            _ => "설정을 바꾸려면 먼저 연결을 끊으세요.",
        });
    }

    private void Edit(string field, string value)
    {
        if (_filling || _item is null || _item.Status.IsOpen || _hold != LinkHold.None) return;
        _item.Setup.Set(field, value);
        Tell(_desk!.Edited(_item));
    }

    private void ResetSettings()
    {
        LinkItem item = _item!;
        item.Setup.Reset();
        Fill(item.Setup);
        Tell(_desk!.Edited(item));
        _connect.Focus();
    }

    private void ToggleConnection()
    {
        LinkItem item = _item!;
        if (item.Status.IsOpen) _desk!.Disconnect(item);
        else if (MayConnect(item)) _desk!.Connect(item);
    }

    private void Tell(string? error)
    {
        if (error is not null) SaveFailed?.Invoke(error);
    }
}
