using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using Xunit;
using static NexaTestBench.Wpf.Tests.MainScreenTests;
using static NexaTestBench.Wpf.Tests.WorkflowGroupTests;

namespace NexaTestBench.Wpf.Tests
{
    /// <summary>연결 상태와 시뮬레이터 설정을 한곳에 모은 연결 화면.</summary>
    public sealed class ConnectionPageTests
    {
        private const string Plc="devices:\n  - name: PLC1\n    listenAddress: 127.0.0.1\n    port: 57930\n    mapFile: demo.map.xml\n    workflowFolder: workflows\n    writeInitValues: true\n";
        private const string Secs="secs:\n  - name: SECS1\n    role: host\n    mode: active\n    address: 127.0.0.1\n    port: 57931\n    deviceId: 23\n    autoReply: marked\n";
        private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        [Fact]
        public void Chosen_link_leads_to_the_settings_of_its_kind_and_back()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var (window,page,panel)=place.Open();
            Assert.Equal(new[] { "연결 상태","PLC 에뮬레이터","SECS 시뮬레이터","호환성 점검" },page.Sections.Select(section=>section.Name));
            Assert.Equal("status",page.Current);
            var button=(ButtonWidget)page.Links.FindName("SimulatorButton");var table=(DataGrid)page.Links.FindName("LinkTable");
            foreach(var row in place.Model.Links)
            {
                table.SelectedItem=row;Layout(panel);
                string? expected=row.Item.Setup.Link.Kind switch{"mc3e"=>"plc","hsms"=>"secs",_=>null};
                Assert.Equal(expected is not null,button.Visibility==Visibility.Visible);
                if(expected is null)continue;
                Click(button);Assert.Equal(expected,page.Current);
                window.ShowLinks();Assert.Equal("status",page.Current);
                window.ShowSimulatorSettings();Assert.Equal(expected,page.Current);window.ShowLinks();
            }
            Assert.Contains(place.Model.Links,row=>row.Item.Setup.Link.Kind=="mc3e");Assert.Contains(place.Model.Links,row=>row.Item.Setup.Link.Kind is null or "tcp");
            Assert.Equal(0,place.Runner.Calls);
            table.SelectedItem=place.Model.Links.First(row=>row.Item.Setup.Link.Kind=="mc3e");Layout(panel);RunTests.Settle();Layout(panel);Capture(panel,"page-links-light");
            window.Close();
        });

        [Fact]
        public void One_button_stands_out_as_the_next_thing_to_do()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var (window,page,panel)=place.Open();page.Show("plc");Layout(panel);
            var view=page.View<SimulatorSettingsView>("plc");
            ButtonWidget[] all=new ButtonWidget[]{view.FileButton,view.ReadButton,view.SaveButton,view.CheckButton};
            ButtonWidget Next()=>Assert.Single(all,button=>button.Variant==ButtonVariant.Primary);
            Assert.Same(view.ReadButton,Next());Assert.Equal("설정 파일 읽기 필요",view.CheckButton.DisabledReason);
            Click(view.ReadButton);Assert.Equal(Plc,view.Yaml.Text);Assert.Same(view.CheckButton,Next());Assert.Equal("바뀐 내용 없음",view.SaveButton.DisabledReason);
            Layout(panel);Capture(panel,"page-plc-light");
            view.Yaml.Text+="# 메모\n";Assert.Same(view.SaveButton,Next());Assert.False(view.CheckButton.IsEnabled);
            Assert.Contains("장치에는 적용하지 않음",view.Status);Assert.Equal(new[] { "PLC 에뮬레이터" },page.Unsaved);
            Assert.EndsWith("*",(string)((TabItem)((TabControl)page.FindName("SectionTabs")).Items[1]).Header);
            // 저장하기 전에는 파일이 그대로고, 저장하면 원래 내용이 백업으로 남는다.
            Assert.Equal(Plc,File.ReadAllText(place.PlcPath));
            Click(view.SaveButton);Assert.EndsWith("# 메모\n",File.ReadAllText(place.PlcPath));Assert.Contains(Directory.GetFiles(place.Folder),file=>file!=place.PlcPath&&!file.EndsWith(".exe")&&File.ReadAllText(file)==Plc);
            Assert.Empty(page.Unsaved);Assert.Same(view.CheckButton,Next());Assert.Equal(0,place.Runner.Calls);
            Click(view.CheckButton);RunTests.Settle();Assert.Equal(1,place.Runner.Calls);Assert.Contains("통과",view.Status);
            BenchTheme.Apply(window,true);Layout(panel);Capture(panel,"page-plc-dark");
            window.Close();
        });

        [Fact]
        public void Missing_choice_is_shown_where_it_is_made()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place(remembered:false);var (window,page,panel)=place.Open();page.Show("secs");Layout(panel);
            var view=page.View<SimulatorSettingsView>("secs");
            Assert.Equal(ButtonVariant.Primary,view.FileButton.Variant);Assert.False(view.ReadButton.IsEnabled);Assert.True(view.Programs.IsExpanded);
            Assert.All(Visuals(view).OfType<FormFieldWidget>(),field=>Assert.False(field.HasError));
            Assert.DoesNotContain(Visuals(view).OfType<Button>(),button=>button is not ButtonWidget&&button.Content is string);
            Capture(panel,"page-secs-empty-light");window.Close();
        });

        [Fact]
        public void Closing_with_unsaved_settings_asks_first()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var (window,page,_)=place.Open();
            var asked=new List<string>();place.Model.Confirm=(title,text)=>{asked.Add(title+"\n"+text);return false;};
            var view=page.View<SimulatorSettingsView>("plc");Click(view.ReadButton);view.Yaml.Text+="# 메모\n";
            bool closed=false;window.Closed+=(_,_)=>closed=true;window.Close();RunTests.Settle();
            Assert.False(closed);Assert.Contains("PLC 에뮬레이터",Assert.Single(asked));Assert.EndsWith("# 메모\n",view.Yaml.Text);Assert.Equal(Plc,File.ReadAllText(place.PlcPath));
        });

        [Fact]
        public void Compatibility_check_shows_its_verdict_and_what_it_does_not_cover()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var (window,page,panel)=place.Open();page.Show("check");Layout(panel);
            var check=page.View<NativeCompatibilityPanel>("check");
            Click(page.View<SimulatorSettingsView>("plc").ReadButton);Click(page.View<SimulatorSettingsView>("secs").ReadButton);
            check.DeviceName.Text="PLC1";check.LinkName.Text="SECS1";Click(check.InspectButton);Layout(panel);RunTests.Settle();Layout(panel);Capture(panel,"page-check-light");
            Assert.True(check.Result!.CanMapTransport);
            Assert.Contains(check.Result.Settings,row=>row.StatusText=="지원 안 함"&&row.Tone==VisualTone.Warning);
            var badges=Visuals(check).OfType<StatusBadgeWidget>().Where(badge=>badge.DataContext is NativeCompatibilitySetting).ToArray();
            Assert.NotEmpty(badges);
            // 배지의 글이 "사용…"처럼 잘리지 않는다.
            Assert.All(badges,badge=>{var free=new StatusBadgeWidget{Text=badge.Text,Tone=badge.Tone,Style=badge.Style};free.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));Assert.True(badge.ActualWidth+13>=free.DesiredSize.Width,$"{badge.Text} {badge.ActualWidth} {free.DesiredSize.Width}");});
            check.DeviceName.Text="없는 이름";Assert.Null(check.Result);Click(check.InspectButton);BenchTheme.Apply(window,true);Layout(panel);RunTests.Settle();Layout(panel);Capture(panel,"page-check-dark");
            Assert.False(check.Result!.CanMapTransport);Assert.Equal(0,place.Runner.Calls);
            window.Close();
        });

        private sealed class Runner:ISimulatorProcessRunner
        {
            public int Calls {get;private set;}
            public Task<SimulatorProcessResult> CheckAsync(SimulatorProcessSpec spec,TimeSpan timeout,CancellationToken token){Calls++;return Task.FromResult(new SimulatorProcessResult(0,false,"checked 1 file","") );}
            public int Launch(SimulatorProcessSpec spec)=>throw new InvalidOperationException("must not launch");
        }
        private sealed class Place:IDisposable
        {
            public string Folder {get;}=Directory.CreateTempSubdirectory("connection-page-").FullName;
            public string PlcPath=>Path.Combine(Folder,"emulator.yaml");
            public Runner Runner {get;}=new();
            public BenchViewModel Model {get;}
            public Place(bool remembered=true)
            {
                string secs=Path.Combine(Folder,"simulator.yaml"),cli=Path.Combine(Folder,"NexaEmulator.Console.exe"),editor=Path.Combine(Folder,"NexaEmulator.exe");
                File.WriteAllText(PlcPath,Plc);File.WriteAllText(secs,Secs);File.WriteAllText(cli,"");File.WriteAllText(editor,"");
                if(remembered)Assert.Null(new SimulatorWorkspacePreferences{Plc=new(Folder,PlcPath,cli,editor),Secs=new(Folder,secs,LinkName:"SECS1")}.Save(Path.Combine(Folder,"simulator-workspaces.json")));
                Model=new(Path.Combine(AppContext.BaseDirectory,"profiles"),Folder,_=>throw new InvalidOperationException("settings must never connect"),action=>action()){Confirm=(_,_)=>true};
                Assert.True(Model.Open(Path.Combine(AppContext.BaseDirectory,"profiles","indexer.json")));
            }
            public (MainWindow Window,ConnectionPage Page,FrameworkElement Panel) Open()
            {
                MainWindow.SimulatorRunner=Runner;
                try
                {
                    var (window,panel)=MainScreenTests.Open(Model);((TabControl)window.FindName("Tabs")).SelectedIndex=0;Layout(panel);
                    return(window,(ConnectionPage)((ContentControl)window.FindName("ConnectionHost")).Content,panel);
                }
                finally{MainWindow.SimulatorRunner=null;}
            }
            public void Dispose(){Model.DisposeAsync().AsTask().GetAwaiter().GetResult();SynchronizationContext.SetSynchronizationContext(null);Directory.Delete(Folder,true);}
        }
    }
}
