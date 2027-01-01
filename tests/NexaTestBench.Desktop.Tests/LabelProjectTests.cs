using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using NexaTestBench.Links;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests {

public class LabelProjectTests
{
    [Fact]
    public void Signal_picker_binds_profile_address_and_releases_it_when_changed() => PreviewTests.OnSta(() =>
    {
        var profile = ProfileFile.Read(LabelProject.Sample(LabelTemplate.Combined)).Profile!;
        profile.Signals.Add("LineReady","M1");
        var dialog = new ProcessLibraryDialog(profile);
        try
        {
            dialog.Add(LabelTemplate.Cognex);
            var panel = (System.Windows.Controls.DockPanel)dialog.Content;
            var scroll = panel.Children.OfType<System.Windows.Controls.ScrollViewer>().Single();
            var rows = (System.Windows.Controls.StackPanel)scroll.Content;
            T Field<T>(int i,int col) where T : System.Windows.Controls.Control
            {
                var row = (System.Windows.Controls.StackPanel)rows.Children[i];
                return (T)((System.Windows.Controls.StackPanel)row.Children[col]).Children[1];
            }
            var first = Field<System.Windows.Controls.ComboBox>(0,1);
            var second = Field<System.Windows.Controls.ComboBox>(1,1);
            Assert.False(first.IsEditable);
            Assert.DoesNotContain("\"M1\"",dialog.Request);
            first.SelectedIndex=first.Items.Count-1;
            Assert.Contains("LineReady",dialog.Request);
            Assert.Contains("\"M1\"",dialog.Request);
            Assert.False(Field<System.Windows.Controls.Button>(0,2).IsEnabled);
            Assert.DoesNotContain(second.Items.Cast<object>(),s => s.ToString()!.Contains("LineReady"));
            first.SelectedIndex=0;
            Assert.True(Field<System.Windows.Controls.Button>(0,2).IsEnabled);
            Assert.Contains(second.Items.Cast<object>(),s => s.ToString()!.Contains("LineReady"));
            Assert.Equal(2, ProcessLibrary.Prepare(dialog.Request).Count);
        }
        finally { dialog.Close(); }
    });
    [Fact]
    public void Printed_pixels_decode_with_leading_zeroes()
    {
        var pixels = LabelTrial.Barcode("001ABC");
        var reader = new ZXing.BarcodeReaderGeneric();
        var decoded = reader.Decode(pixels.Pixels, pixels.Width, pixels.Height, ZXing.RGBLuminanceSource.BitmapFormat.BGRA32);
        Assert.Equal(ZXing.BarcodeFormat.CODE_128,decoded.BarcodeFormat);
        Assert.Equal("001ABC",decoded.Text);
    }

    [Fact]
    public async Task Trial_compares_actual_tcp_bytes_and_keeps_job_and_copy_on_retry()
    {
        var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")));
        try
        {
            var project = BenchProject.Create(temp.FullName,"test",Array.Empty<string>(),template: LabelTemplate.Combined);
            var profile = ProfileFile.Open(ProfileFile.BundledPaths(project.Profiles).Single()).Profile!;
            var setups = LinkSetup.For(profile,profile.Modes.Single()).ToArray();
            var ports = new HashSet<int>();
            foreach (var setup in setups)
            {
                int port;
                do
                {
                    var socket = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
                    socket.Start();
                    port = ((System.Net.IPEndPoint)socket.LocalEndpoint).Port; socket.Stop();
                } while (!ports.Add(port));
                setup.Set(LinkSetup.PortField,port.ToString());
            }
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token = limit.Token;
            await using var trial = new LabelTrial(setups,"||>TRIGGER ON",null);
            var events = new List<LabelResult>();
            trial.Updated += events.Add;
            await trial.StartAsync(token);
            trial.Misread = "001ABD";
            await trial.RunAsync("^XA^BC^FD001ABC^FS^PQ2^XZ",false,token);
            Assert.Equal("불일치",events.Last().State);
            Assert.Equal("001ABD\r\n",events.Last().Raw);
            Assert.Equal("001ABC",events.Last().Label!.Code);
            Assert.Equal(1,trial.Remaining);
            trial.Misread = null;
            trial.Mode = Links.ReadMode.Silent;
            await trial.RunAsync("",true,token);
            Assert.Equal("시간 초과",events.Last().State);
            var copy = events.Last().Label;
            Assert.Equal(2,copy!.Copy);
            trial.Mode = Links.ReadMode.NoRead;
            await trial.RunAsync("",true,token);
            Assert.Equal("미판독",events.Last().State);
            Assert.Equal(copy,events.Last().Label);
            trial.Mode = Links.ReadMode.Normal;
            await trial.RunAsync("",true,token);
            Assert.Equal("일치",events.Last().State);
            Assert.Equal(copy,events.Last().Label);
            Assert.Equal(0,trial.Remaining);
            Assert.Equal(4,events.Last().Attempt);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void Start_button_is_available_on_first_open_without_connecting() => PreviewTests.OnSta(() =>
    {
        var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")));
        try
        {
            var dialog = new ProjectDialog(temp.FullName, temp.FullName);
            var quick = Assert.IsType<System.Windows.Controls.WrapPanel>(dialog.FindName("Quick"));
            foreach (var template in (LabelTemplate[])Enum.GetValues(typeof(LabelTemplate)))
                Assert.Contains(quick.Children.OfType<System.Windows.Controls.ContentControl>(), b => Equals(b.Content,LabelProject.Title(template)));
            dialog.Close();
            var project = BenchProject.Create(temp.FullName,"test",Array.Empty<string>(),template: LabelTemplate.Combined);
            var vm = new BenchViewModel(project.Profiles,project.Data,_ => throw new Exception("No connection on open"),a => a());
            var window = new MainWindow(vm);
            var root = (System.Windows.FrameworkElement)window.Content;
            root.Measure(new System.Windows.Size(1280,800));
            root.Arrange(new System.Windows.Rect(0,0,1280,800));
            root.UpdateLayout();
            var start = Assert.IsAssignableFrom<System.Windows.FrameworkElement>(window.FindName("LabelStart"));
            Assert.True(start.ActualHeight > 0 && start.IsEnabled);
            Assert.Equal(2,vm.Links.Count);
            vm.DisposeAsync().AsTask().GetAwaiter().GetResult();
            window.Close();
        }
        finally { temp.Delete(true); }
    });

    [Theory]
    [InlineData(LabelTemplate.Cognex,1,3)]
    [InlineData(LabelTemplate.Printer,1,2)]
    [InlineData(LabelTemplate.Combined,2,5)]
    public void Reopen(LabelTemplate template, int devices, int steps)
    {
        var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")));
        try
        {
            var created = BenchProject.Create(temp.FullName,"test",Array.Empty<string>(),template: template);
            var project = BenchProject.Open(created.Folder);
            var profile = ProfileFile.Open(ProfileFile.BundledPaths(project.Profiles).Single()).Profile!;
            Assert.Equal(steps,profile.Scenarios.Single().Steps.Count);
            var setups = LinkSetup.For(profile,profile.Modes.Single()).ToArray();
            Assert.Equal(devices,setups.Length);
            Assert.All(setups,s => Assert.Equal(LinkRole.Listen,s.Role));
        }
        finally { temp.Delete(true); }
    }
}
}
