using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class LinkTests
    {
        [Fact]
        public void Signal_is_unknown_until_observed_and_after_disconnect() => PreviewTests.OnSta(() =>
        {
            string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var fake = new SignalFake();
                var model = new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"), folder, _=>fake, action=>action());
                model.Confirm = (_,_)=>true;
                model.Profile = model.Profiles.First(p=>p.Profile.Signals.Count>0);
                model.Mode = model.Modes.First(mode=>LinkSetup.For(model.Profile.Profile,mode).Any(setup=>setup.Link.Signals && setup.Role!=LinkRole.None));
                var link = model.Links.First(row=>row.Item.Setup.Link.Signals && row.Item.Setup.Role!=LinkRole.None);
                Assert.All(model.Signals, signal=>Assert.Equal("?", signal.Value));
                model.Connect(link);
                Assert.All(model.Signals, signal=>Assert.Equal("?", signal.Value));
                string name=model.Profile.Profile.Signals.Keys.First();
                fake.Report(name,true);
                Assert.Equal("ON",model.Signals.First(signal=>signal.Name==name).Value);
                model.Disconnect(link);
                Assert.All(model.Signals, signal=>Assert.Equal("?", signal.Value));
                model.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            finally { Directory.Delete(folder,true); }
        });

        [Fact]
        public void A_safety_signal_that_is_off_is_told_on_every_tab_by_words_and_colour()=>PreviewTests.OnSta(()=>
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try
            {
                var fake=new SignalFake();var model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>fake,action=>action());
                model.Confirm=(_,_)=>true;model.Profile=model.Profiles.Single(profile=>profile.Profile.Id=="indexer");
                Assert.Contains("Emergency",model.Profile.Profile.SafetyOn);Assert.DoesNotContain("SendAble",model.Profile.Profile.SafetyOn);
                model.Mode=model.Modes.First(mode=>LinkSetup.For(model.Profile.Profile,mode).Any(setup=>setup.Link.Signals&&setup.Role!=LinkRole.None));
                var link=model.Links.First(row=>row.Item.Setup.Link.Signals&&row.Item.Setup.Role!=LinkRole.None);
                var (window,panel)=MainScreenTests.Open(model);var badge=Assert.IsType<StateBadge>(window.FindName("SafetyAlarm"));
                string Text(string name)=>model.Signals.Single(signal=>signal.Name==name).Text;
                model.Connect(link);
                Assert.Equal("읽지 않음",Text("Emergency"));Assert.Null(model.SafetyAlarm);
                fake.Report("Emergency",true);Assert.Equal("ON",Text("Emergency"));Assert.Null(model.SafetyAlarm);
                // 꺼져 있는 것이 보통인 신호는 알리지 않는다.
                fake.Report("SendAble",false);Assert.Equal("OFF",Text("SendAble"));Assert.Null(model.SafetyAlarm);
                MainScreenTests.Layout(panel);Assert.Equal(System.Windows.Visibility.Collapsed,badge.Visibility);
                fake.Report("Emergency",false);Assert.Equal("비정상 OFF",Text("Emergency"));
                Assert.Equal("안전 신호 OFF: Emergency",model.SafetyAlarm?.Text);Assert.Contains("M102",model.SafetyAlarm?.Tip);
                foreach(int tab in new[]{0,1,2})
                {
                    ((System.Windows.Controls.TabControl)window.FindName("Tabs")).SelectedIndex=tab;MainScreenTests.Layout(panel);RunTests.Settle();MainScreenTests.Layout(panel);
                    Assert.Equal(System.Windows.Visibility.Visible,badge.Visibility);Assert.Equal(NexaFramework.Design.VisualTone.Danger,badge.Tone);
                    WorkflowGroupTests.Capture(panel,$"safety-tab{tab}-light");
                }
                BenchTheme.Apply(window,true);((System.Windows.Controls.TabControl)window.FindName("Tabs")).SelectedIndex=0;MainScreenTests.Layout(panel);WorkflowGroupTests.Capture(panel,"safety-tab0-dark");
                // 끊긴 뒤에는 마지막으로 읽은 값을 믿지 않는다.
                model.Disconnect(link);Assert.Equal("읽지 않음",Text("Emergency"));Assert.Null(model.SafetyAlarm);
                window.Close();model.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            finally{Directory.Delete(folder,true);}
        });

        internal sealed class SignalFake : ISignalLink
        {
            public event Action<LinkStatus>? StatusChanged;
            public event Action<string>? Noted { add { } remove { } }
            public event Action<IReadOnlyDictionary<string,bool>>? SignalsChanged;
            public event Action<IReadOnlyList<string>>? SignalsRead { add { } remove { } }
            public void Start()=>StatusChanged?.Invoke(new(ConnectionState.Connected));
            public void Report(string signal,bool value)=>SignalsChanged?.Invoke(new Dictionary<string,bool>{{signal,value}});
            public Task SetAsync(string signal,bool on,CancellationToken token)=>Task.CompletedTask;
            public Task<bool> ReadAsync(string signal,CancellationToken token)=>Task.FromResult(false);
            public ValueTask DisposeAsync()=>default;
        }
    }
}
