using NexaFramework.Design.WinForms;
using NexaGEM.Abstractions;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs.Tests;
using Xunit;
using ConnectionState = NexaTestBench.Links.ConnectionState;

namespace NexaTestBench.WinForms.Tests;

/// <summary>시간과 연결을 손으로 움직이며 창에서 시험을 해 보는 도구.</summary>
internal sealed class RunWindow
{
    private readonly StageClock _clock;
    private readonly Dictionary<string, StageLink> _made;

    private RunWindow(MainWindow window, StageClock clock, Dictionary<string, StageLink> made)
    {
        (Window, _clock, _made) = (window, clock, made);
        window.Ask = card =>
        {
            Asked.Add(card.Question);
            OnAsk?.Invoke(card);
            return Says;
        };
    }

    public MainWindow Window { get; }
    public StageLink Eqp => _made["eqp"];
    public StageLink Plc => _made["plc"];
    public StageLink Tc => _made["tc"];

    /// <summary>창이 물은 것과 그때 할 대답.</summary>
    public List<string> Asked { get; } = [];
    public bool Says { get; set; } = true;
    public Action<QuestionCard>? OnAsk { get; set; }

    /// <summary>Indexer 프로필의 시나리오를 고르고, <paramref name="connected"/>면 모두 연결한다.</summary>
    public static void On(int mode, string scenario, Action<RunWindow> test, bool connected = true) => WindowTest.OnStaThread(() =>
    {
        var (clock, made) = (new StageClock(), new Dictionary<string, StageLink>());
        using var window = new MainWindow(Path.Combine(AppContext.BaseDirectory, "profiles"), WindowTest.LinkFile(), open: setup => made[setup.Link.Id] = new StageLink(setup), time: clock);
        WindowTest.Show(window);
        var stage = new RunWindow(window, clock, made);
        WindowTest.Explained(window, () =>
        {
            var modes = WindowTest.Find<SegmentedControlWidget>(window);
            modes.SelectedValue = modes.Items[mode].Value;
            window.ShowScenario(window.Plan!.Profile.Scenarios.Single(item => item.Id == scenario));
            if (connected) stage.Connect();
            test(stage);
        });
        // 시험이나 켜 둔 신호가 남아 있어도 닫는다.
        stage.Says = true;
        window.Run?.Stop();
        stage.Pass(1);
        window.Close();
    });

    public void Connect()
    {
        foreach (LinkItem item in Window.Desk.ItemsOf(Window.Plan!.Profile, Window.Plan.Mode).Where(item => item.Setup.Role != LinkRole.None))
        {
            Window.Desk.Connect(item);
            _made[item.Setup.Link.Id].Report(ConnectionState.Connected);
        }

        Plc.Turn(("Alive", true), ("NetReady", true), ("Emergency", true), ("TransferPermit", true));
        Drain();
    }

    /// <summary>시간을 보내면서 그사이에 할 일을 모두 한다.</summary>
    public void Pass(double seconds)
    {
        long end = _clock.Now + (long)Math.Round(seconds * TimeSpan.TicksPerSecond);
        Drain();
        while (_clock.Next(end)) Drain();
    }

    // 이어서 할 일이 다음 할 일을 부르므로 여러 번 돈다.
    public static void Drain()
    {
        for (int round = 0; round < 8; round++) Application.DoEvents();
    }

    /// <summary>설비가 방금 받은 명령을 수락한다.</summary>
    public void Accept()
    {
        Eqp.Frame("REP", "RGET", $"{Eqp.LastBody[..8]}|ACK", 48);
        Drain();
    }

    public void Completed(string work, string glass, string lot)
    {
        Tc.Secs(new SecsMessage(6, 13, true, 5, Item.L(Item.U1(0), Item.U2(81), Item.L(Item.L(Item.U1(10), Item.L(Item.A(work), Item.A("GlassCompleted"), Item.A(glass), Item.A(lot)))))));
        Drain();
    }

    public void Click(string text)
    {
        ButtonWidget button = Button(text) ?? throw new Xunit.Sdk.XunitException($"단추가 보이지 않습니다: {text}");
        Assert.True(button.Enabled, $"단추를 누를 수 없습니다: {text}");
        button.PerformClick();
        Drain();
    }

    /// <summary>보이는 단추. 없으면 null.</summary>
    public ButtonWidget? Button(string text) => WindowTest.All<ButtonWidget>(Window).FirstOrDefault(button => button.Visible && button.Text == text);

    public bool Shows(string text) => WindowTest.All<StatusTextWidget>(Window).Any(label => label.Visible && label.Text.Contains(text));

    public string Detail(string tab) => WindowTest.Find<TabStripWidget>(Window).Tabs.Single(item => item.Id == tab).Detail ?? string.Empty;

    /// <summary>목록에서 시나리오 옆에 적은 결과.</summary>
    public string ResultOf(string scenario)
    {
        var list = WindowTest.Find<ScenarioList>(Window);
        for (int row = 0; row < list.RowCount; row++)
            if (list.GetRowId(row) == scenario) return list.Columns[2].Visible ? (string)list[2, row].Value! : string.Empty;
        throw new Xunit.Sdk.XunitException($"목록에 없습니다: {scenario}");
    }

    public string[] Banners() => [.. WindowTest.All<OperatorStateBannerWidget>(Window).Where(banner => banner.Visible).Select(banner => banner.AccessibleName!)];
}
