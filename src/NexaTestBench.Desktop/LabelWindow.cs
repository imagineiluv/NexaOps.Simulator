using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NexaTestBench.Links;

namespace NexaTestBench.Desktop {

public partial class MainWindow
{
    private async void StartLabelTrial(object sender, RoutedEventArgs args)
    {
        if (Model.Scenario is not { Id: "label-test" } scenario || !Model.CanChangeSelection) return;
        var setups = Model.Links.Select(row => row.Item.Setup).ToArray();
        var print = setups.Any(s => s.Link.Id == "zpl");
        var read = setups.Any(s => s.Link.Id == "dmcc");
        string Command(string to) => scenario.Steps.FirstOrDefault(s => s.To == to)?.Text ?? "";
        var trigger = Command("dmcc");
        var fixedCode = print ? null : Command("client");
        if (read && (trigger.Length == 0 || fixedCode == "" || (trigger + fixedCode).Any(c => c < ' ' || c > '~')))
        {
            MessageBox.Show(this,"트리거와 응답 단계에 ASCII 문자열을 지정하세요.");
            return;
        }
        await using var trial = new LabelTrial(setups,trigger,fixedCode);
        using var cancellation = new CancellationTokenSource();
        var panel = new DockPanel { Margin = new Thickness(20) };
        var window = new Window { Title = "TCP 라벨 시험 • " + scenario.Name, Content = panel, Owner = this,
            Width = 840, Height = 680, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        BenchTheme.Apply(window,_dark);
        var top = new StackPanel();
        DockPanel.SetDock(top,Dock.Top);
        panel.Children.Add(top);
        void Add(UIElement element) => top.Children.Add(element);
        Add(new TextBlock { Text = "시뮬레이터 통신 시험    " + string.Join("    ",setups.Select(s => s.Link.Name + "   " + s.Address)) });
        var command = new TextBox { Text = Command("zpl"), Margin = new Thickness(0,10,0,8), FontFamily = new FontFamily("Consolas") };
        if (print) Add(command);
        var tools = new WrapPanel();
        Add(tools);
        var mode = new ComboBox { ItemsSource = new[] { "정상", "미판독", "무응답", "오독" }, SelectedIndex = 0, Width = 110 };
        var wrong = new TextBox { Text = "001ABD", Width = 130, ToolTip = "오독 시 반환할 값" };
        if (read) { tools.Children.Add(mode); tools.Children.Add(wrong); }
        var run = new Button { Content = print ? (read ? "인쇄 후 판독" : "인쇄") : "판독", Padding = new Thickness(14,6,14,6) };
        var retry = new Button { Content = "대기 라벨 판독", Padding = run.Padding };
        tools.Children.Add(run);
        if (print && read) tools.Children.Add(retry);
        var live = new Button { Content = "실시간 보기", Padding = run.Padding };
        tools.Children.Add(live);
        var result = new TextBlock { Text = "시험 준비", FontSize = 21, Margin = new Thickness(0,12,0,6), TextWrapping = TextWrapping.Wrap };
        Add(result);
        var image = new Image { Height = 110, Stretch = Stretch.None };
        RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.NearestNeighbor);
        if (print)
        {
            Add(new ScrollViewer { Content = image, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 175 });
            var scale = new Slider { Minimum = 1, Maximum = 3, TickFrequency = 1, IsSnapToTickEnabled = true, Value = 1 };
            scale.ValueChanged += (_,_) => image.LayoutTransform = new ScaleTransform(scale.Value,scale.Value);
            Add(scale);
        }
        var detail = new TextBlock { Margin = new Thickness(0,8,0,10), TextWrapping = TextWrapping.Wrap };
        Add(detail);
        var history = new ListBox();
        panel.Children.Add(history);
        LabelResult? last = null;
        void Display(LabelResult item)
        {
            result.Text = $"{item.State}    인쇄값 {item.Label?.Code ?? "—"}    수신값 {item.Raw.TrimEnd('\r','\n')}    대기 {item.Remaining}장";
            result.SetResourceReference(TextBlock.ForegroundProperty,item.State switch
            {
                "일치" => "Nx.Success", "불일치" or "미판독" or "시간 초과" => "Nx.Danger", _ => "Nx.Accent"
            });
            detail.Text = $"작업 {item.Label?.Job}   {item.Label?.Copy}/{item.Label?.Quantity}장   판독 시도 {item.Attempt}   원시 응답 " +
                item.Raw.Replace("\r","\\r").Replace("\n","\\n");
            image.Source = null;
            if (item.Label != null)
            {
                try
                {
                    var pixels = LabelTrial.Barcode(item.Label.Code);
                    image.Source = BitmapSource.Create(pixels.Width,pixels.Height,96,96,PixelFormats.Bgra32,null,pixels.Pixels,pixels.Width*4);
                }
                catch (Exception error) { detail.Text += "  이미지 생성 실패 " + error.Message; }
            }
        }
        history.SelectionChanged += (_,_) => { if (history.SelectedItem is ListBoxItem { Tag: LabelResult item }) Display(item); };
        live.Click += (_,_) => { history.SelectedIndex = -1; if (last != null) Display(last); };
        trial.Updated += item => Dispatcher.InvokeAsync(() =>
        {
            last = item;
            history.Items.Insert(0,new ListBoxItem { Tag = item, Content = $"{DateTime.Now:HH:mm:ss.fff}   작업 {item.Label?.Job} / {item.Label?.Copy}   {item.Label?.Code}    {item.State}    {item.Raw.TrimEnd()}" });
            if (history.SelectedIndex == -1) Display(item);
        });
        bool started = false;
        Task active = Task.CompletedTask;
        async Task Execute(bool next)
        {
            tools.IsEnabled = false;
            history.SelectedIndex = -1;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                if (!started) { await trial.StartAsync(limit.Token); started = true; }
                trial.Mode = mode.SelectedIndex == 3 ? ReadMode.Normal : (ReadMode)mode.SelectedIndex;
                trial.Misread = mode.SelectedIndex == 3 ? wrong.Text : null;
                await trial.RunAsync(command.Text,next,limit.Token);
                tools.IsEnabled = true;
            }
            catch (Exception e)
            {
                result.Text = e.Message + "  창을 닫고 연결 설정을 확인하세요.";
                tools.IsEnabled = started && e is System.IO.InvalidDataException;
            }
        }
        run.Click += (_,_) => active = Execute(false);
        retry.Click += (_,_) => active = Execute(true);
        window.Closed += (_,_) => cancellation.Cancel();
        window.ShowDialog();
        await active;
    }
}
}
