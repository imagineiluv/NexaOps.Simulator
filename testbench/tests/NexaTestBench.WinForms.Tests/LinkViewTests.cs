using System.Net;
using System.Net.Sockets;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;
using static NexaTestBench.WinForms.Tests.WindowTest;

namespace NexaTestBench.WinForms.Tests;

public sealed class LinkViewTests
{
    private readonly Dictionary<string, FakeLink> _made = [];

    [Fact]
    public void Every_connection_of_every_included_profile_can_be_shown() => OnLinks(window =>
    {
        var programs = Find<SelectWidget>(window);
        var modes = Find<SegmentedControlWidget>(window);
        int shown = 0;
        for (int program = 0; program < programs.Items.Count; program++)
        {
            programs.SelectedIndex = program;
            foreach (string mode in modes.Items.Select(item => item.Value).ToArray())
            {
                modes.SelectedValue = mode;
                IReadOnlyList<LinkItem> items = window.Desk.ItemsOf(window.Plan!.Profile, window.Plan.Mode);
                Assert.Equal(items.Count, window.Links.Map.Steps.Count);
                for (int index = 0; index < items.Count; index++, shown++)
                {
                    Choose(window, index);
                    Assert.Contains(All<StatusTextWidget>(window.Links.Detail), label => label.Visible && label.Text == items[index].Setup.Link.Name);
                    Assert.Equal(items[index].Setup.Role != LinkRole.None, All<ButtonWidget>(window.Links.Detail).First().Visible);
                }
            }
        }

        Assert.True(shown >= 10, $"{shown}개");
    });

    [Fact]
    public void Connecting_everything_counts_up_and_then_offers_the_scenarios() => OnLinks(window =>
    {
        // 결과 화면에도 같은 이름의 단추가 있다. 연결 화면의 것은 모두 연결과 같은 줄에 있다.
        ButtonWidget connect = ButtonOf(window, "모두 연결"), next = All<ButtonWidget>(connect.Parent!).Single(button => button.Text == "시나리오 열기");
        Assert.Equal((true, false), (connect.Visible, next.Visible));

        connect.PerformClick();
        Assert.Equal(["eqp", "plc", "tc"], _made.Keys.Order());
        Assert.False(connect.Enabled);
        Assert.Contains("3개 중 0개 연결됨", Texts(window));
        foreach (FakeLink link in _made.Values) link.Report(ConnectionState.Connected);

        Assert.Contains("3개 중 3개 연결됨", Texts(window));
        Assert.Equal((false, true), (connect.Visible, next.Visible));
        next.PerformClick();
        Assert.Equal((false, true), (window.Links.Visible, Find<ScenarioList>(window).Visible));
    });

    [Fact]
    public void A_log_replay_asks_before_it_reaches_another_computer() => OnStaThread(() =>
    {
        string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "profiles", "indexer.json")).Replace("{\"id\":\"S02-1\",", "{\"id\":\"S02-1\",\"replay\":true,", StringComparison.Ordinal);
        using var window = new MainWindow(Path.GetDirectoryName(Temporary(text))!, LinkFile(), open: setup => _made[setup.Link.Id] = new FakeLink());
        Show(window);
        window.ShowTab("link");
        bool says = false;
        var asked = new List<QuestionCard>();
        window.Ask = card =>
        {
            Assert.False(card.IsReady);
            Assert.Contains(card.Facts, fact => fact.Value == "CIM 198.51.100.7:15001");
            asked.Add(card);
            return says;
        };
        Choose(window, 2);
        window.Links.Detail.Input(LinkSetup.HostField).Value = "198.51.100.7";

        // 취소하면 아무 데도 접속하지 않는다.
        ButtonOf(window, "모두 연결").PerformClick();
        ButtonOf(window.Links.Detail, "연결").PerformClick();
        Assert.Equal(2, asked.Count);
        Assert.Empty(_made);

        says = true;
        ButtonOf(window.Links.Detail, "연결").PerformClick();
        Assert.Equal(["tc"], _made.Keys);
        // 이미 이어진 곳은 다시 묻지 않는다.
        ButtonOf(window, "모두 연결").PerformClick();
        Assert.Equal(3, asked.Count);
        Assert.Equal(["eqp", "plc", "tc"], _made.Keys.Order());
    });

    [Fact]
    public void A_wrong_port_blocks_connecting_until_it_is_fixed() => OnLinks(window =>
    {
        InputField port = window.Links.Detail.Input(LinkSetup.PortField);
        port.Value = "99999";
        Assert.Equal("1에서 65535 사이로 적으세요.", port.Error);
        Assert.Equal((false, false), (ButtonOf(window.Links.Detail, "연결").Enabled, ButtonOf(window, "모두 연결").Enabled));
        Assert.Contains("설정을 확인할 연결이 있습니다.", Texts(window));

        ButtonOf(window.Links.Detail, "처음 값으로").PerformClick();
        Assert.Equal(("17000", ""), (window.Links.Detail.Input(LinkSetup.PortField).Value, window.Links.Detail.Input(LinkSetup.PortField).Error));
        Assert.True(ButtonOf(window, "모두 연결").Enabled);
    });

    [Fact]
    public void Settings_are_locked_while_connected_and_a_failure_tells_why() => OnLinks(window =>
    {
        ButtonOf(window.Links.Detail, "연결").PerformClick();
        Assert.True(window.Links.Detail.Input(LinkSetup.PortField).Locked);

        _made["eqp"].Report(ConnectionState.Failed, "17000 포트를 다른 프로그램이 쓰고 있습니다.");
        Assert.False(window.Links.Detail.Input(LinkSetup.PortField).Locked);
        PropertyListItem state = All<PropertyListWidget>(window.Links.Detail).First().Items.Single();
        Assert.Equal(("접속 실패", "17000 포트를 다른 프로그램이 쓰고 있습니다."), (state.Value, state.Detail));
        Assert.True(ButtonOf(window.Links.Detail, "다시 연결").Enabled);
    });

    [Fact]
    public void The_reason_stays_visible_while_the_tester_keeps_trying() => OnLinks(window =>
    {
        Choose(window, 2);
        ButtonOf(window.Links.Detail, "연결").PerformClick();
        _made["tc"].Report(ConnectionState.Waiting, "10초 뒤에 다시 접속합니다.");
        PropertyListItem state = All<PropertyListWidget>(window.Links.Detail).First().Items.Single();
        Assert.Equal(("접속하는 중", "10초 뒤에 다시 접속합니다."), (state.Value, state.Detail));
        Assert.True(ButtonOf(window.Links.Detail, "연결 끊기").Enabled);
    });

    [Fact]
    public void Signals_are_unknown_until_they_are_read() => OnLinks(window =>
    {
        LampBoardItem Alive() => window.Links.Lamps.LeftItems.Single(lamp => lamp.Name == "Alive");
        Assert.Equal("–", Alive().StateText);
        Choose(window, 1);
        ButtonOf(window.Links.Detail, "연결").PerformClick();
        _made["plc"].Report(ConnectionState.Connected);
        _made["plc"].Signal("Alive", true);
        Assert.Equal("ON", Alive().StateText);
        _made["plc"].Report(ConnectionState.Waiting, "CIM이 연결을 끊었습니다.");
        Assert.Equal("–", Alive().StateText);
    });

    [Fact]
    public void Typing_is_not_interrupted_by_a_change_on_another_connection() => OnLinks(window =>
    {
        Choose(window, 1);
        ButtonOf(window.Links.Detail, "연결").PerformClick();
        Choose(window, 0);
        InputField port = window.Links.Detail.Input(LinkSetup.PortField);
        port.Value = "17";
        _made["plc"].Report(ConnectionState.Connected);
        _made["plc"].Signal("Alive", true);
        Assert.Same(port, window.Links.Detail.Input(LinkSetup.PortField));
        Assert.Equal("17", port.Value);
    });

    [Fact]
    public void A_broker_login_is_hidden_warned_about_and_there_the_next_time()
    {
        const string secret = "s3cret-값";
        string file = LinkFile();
        OnWindow(window =>
        {
            Open(window);
            Assert.True(All<TextFieldWidget>(window.Links.Detail).Single(text => text.AccessibleName == "비밀번호").UseSystemPasswordChar);
            window.Links.Detail.Input(LinkSetup.UserField).Value = "tester";
            Assert.Equal("비밀번호도 적으세요.", window.Links.Detail.Input(LinkSetup.PasswordField).Error);
            window.Links.Detail.Input(LinkSetup.PasswordField).Value = secret;
            Assert.Equal(string.Empty, window.Links.Detail.Input(LinkSetup.PasswordField).Error);
            Assert.True(Warned(window));
            All<CheckWidget>(window.Links.Detail).Single().Checked = true;
            Assert.False(Warned(window));
        }, file);
        Assert.DoesNotContain("s3cret", File.ReadAllText(file), StringComparison.Ordinal);

        OnWindow(window =>
        {
            Open(window);
            Assert.Equal(("tester", secret), (window.Links.Detail.Input(LinkSetup.UserField).Value, window.Links.Detail.Input(LinkSetup.PasswordField).Value));
            Assert.True(All<CheckWidget>(window.Links.Detail).Single().Checked);
        }, file);

        static void Open(MainWindow window)
        {
            Assert.True(window.OpenProfile(Path.Combine(AppContext.BaseDirectory, "profiles", "sample-conveyor.json")));
            window.ShowTab("link");
        }

        static bool Warned(MainWindow window) => Texts(window.Links.Detail).Any(text => text.Contains("암호화되지", StringComparison.Ordinal));
    }

    [Fact]
    public void Changed_addresses_are_there_the_next_time_and_the_profile_stays_the_same()
    {
        string file = LinkFile(), written = string.Empty;
        OnWindow(window =>
        {
            window.ShowTab("link");
            written = window.Plan!.Profile.Written;
            window.Links.Detail.Input(LinkSetup.PortField).Value = "17123";
        }, file);

        OnWindow(window =>
        {
            window.ShowTab("link");
            Assert.Equal("17123", window.Links.Detail.Input(LinkSetup.PortField).Value);
            Assert.Equal(written, window.Plan!.Profile.Written);
        }, file);
    }

    [Fact]
    public void Arrow_keys_and_playing_belong_to_the_scenario_screen() => OnWindow(window =>
    {
        window.TogglePlay();
        window.ShowTab("link");
        Assert.False(window.Playing);
        Press(window, Keys.Right);
        Assert.Equal(0, window.Position);
    });

    [Fact]
    public void Closing_the_window_closes_every_connection()
    {
        OnLinks(window =>
        {
            ButtonOf(window, "모두 연결").PerformClick();
            Application.DoEvents();
            window.Close();
        });
        Assert.Equal(3, _made.Count);
        Assert.All(_made.Values, link => Assert.True(link.Closed));
    }

    [Fact]
    public void The_window_survives_every_size_it_can_have() => OnLinks(window =>
    {
        foreach (Size size in (Size[])[window.MinimumSize, new(1920, 1080), new(1100, 900), new(1440, 900)])
        {
            window.Size = size;
            Application.DoEvents();
            window.ShowTab("scenario");
            window.ShowTab("link");
        }

        foreach (FormWindowState state in (FormWindowState[])[FormWindowState.Minimized, FormWindowState.Normal])
        {
            window.WindowState = state;
            Application.DoEvents();
        }

        Assert.True(window.Links.Width > 1000);
    });

    [Fact]
    public void A_real_program_connects_through_the_window_and_its_message_is_recorded() => OnWindow(window =>
    {
        window.ShowTab("link");
        int port = FreePort();
        window.Links.Detail.Input(LinkSetup.PortField).Value = port.ToString();
        ButtonOf(window.Links.Detail, "연결").PerformClick();
        LinkItem eqp = window.Desk.ItemsOf(window.Plan!.Profile, window.Plan.Mode)[0];
        TcpClient? cim = null;
        WaitFor(() =>
        {
            try { cim ??= new TcpClient("127.0.0.1", port); } catch (SocketException) { }
            return eqp.Status.State == ConnectionState.Connected;
        }, "연결");
        cim!.GetStream().Write(new Frame("REQ", (byte)'0', "CTL", "0000", "RGET", "CMD-1").ToBytes());
        WaitFor(() => window.Desk.LogOf(window.Plan!.Profile).First().Text.StartsWith("받음: RGET", StringComparison.Ordinal), "받은 메시지");
        cim.Dispose();
        WaitFor(() => eqp.Status.State == ConnectionState.Waiting, "다시 기다림");
        Assert.Contains("끊", eqp.Status.Reason);
    }, open: LinkConnections.Open);

    private void OnLinks(Action<MainWindow> test) => OnWindow(
        window => { window.ShowTab("link"); test(window); },
        open: setup => _made[setup.Link.Id] = new FakeLink());

    private static void Choose(MainWindow window, int index)
    {
        SequenceChartWidget map = window.Links.Map;
        PressIn(map, Keys.Home);
        for (int press = 0; press < index; press++) PressIn(map, Keys.Down);
        Assert.Equal(index, map.CurrentIndex);
    }

    private static ButtonWidget ButtonOf(Control root, string text) => All<ButtonWidget>(root).Single(button => button.Text == text);

    private static IEnumerable<string> Texts(Control root) => All<StatusTextWidget>(root).Where(label => label.Visible).Select(label => label.Text);

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
