using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Wpf.Tests
{
    public sealed class NativeCompatibilityUiTests
    {
        private const string Plc=@"devices:
  - name: PLC1
    listenAddress: 127.0.0.1
    port: 57930
    mapFile: missing.map.xml
    ioConfigFile: missing.config.json
    workflowFolder: workflows
    writeInitValues: true
    snapshotFile: memory.json
remote:
  enabled: true
  token: SECRET-DO-NOT-DISPLAY";
        private const string Secs=@"secs:
  - name: SECS1
    role: host
    mode: active
    address: 127.0.0.1
    port: 57931
    deviceId: 23
    smdFile: missing.smd
    scenarioFolder: scenarios
    autoReply: marked
    linkTest: 15
    sendS1F13: true";

        [Fact]
        public void Actual_sta_preflight_button_requires_loaded_yaml_and_only_displays_read_only_candidate()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();
            var page=new ConnectionPage(fixture.Folder,fixture.Runner);
            var panel=page.View<NativeCompatibilityPanel>("check");
            panel.DeviceName.Text="PLC1";panel.LinkName.Text="SECS1";
            Click(panel.InspectButton);
            Assert.Null(panel.Result);
            Assert.Contains("YAML",panel.Status);
            ReadYaml(page,"plc");ReadYaml(page,"secs");
            var originalPlc=File.ReadAllBytes(fixture.PlcPath);var originalSecs=File.ReadAllBytes(fixture.SecsPath);var prefs=File.ReadAllBytes(fixture.PrefsPath);
            Click(panel.InspectButton);
            Assert.True(panel.Result!.CanMapTransport);
            Assert.True(panel.Result.HasUnrepresentedBehavior);
            Assert.Contains("127.0.0.1:57930",panel.Result.Summary);
            Assert.Contains("127.0.0.1:57931",panel.Result.Summary);
            // 연결 설정만 본 결과라는 말이 빠지면 "호환됨"으로 읽힌다.
            Assert.Contains("전체 동작이 같다는 보증 아님",panel.Result.Summary);
            Assert.Contains("열거나 적용하지 않음",panel.Result.Summary);
            Assert.Equal("연결 설정 사용 가능",Descendants(panel).OfType<NexaFramework.Design.Wpf.StatusBadgeWidget>().First().Text);
            Assert.Contains(panel.Result.Settings,row=>row.Path.EndsWith("mapFile")&&row.Status==NativeSettingStatus.ReferenceOnly);
            Assert.Contains(panel.Result.Settings,row=>row.Path.EndsWith("autoReply")&&row.Status==NativeSettingStatus.Unsupported);
            Assert.DoesNotContain("SECRET-DO-NOT-DISPLAY",panel.Result.ToString()+string.Join(" ",panel.Result.Settings));
            Assert.Equal(originalPlc,File.ReadAllBytes(fixture.PlcPath));Assert.Equal(originalSecs,File.ReadAllBytes(fixture.SecsPath));
            Assert.Equal(prefs,File.ReadAllBytes(fixture.PrefsPath));Assert.Equal(0,fixture.Runner.Calls);
        });

        [Fact]
        public void Dirty_or_external_changed_yaml_invalidates_previous_preflight_without_writing()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();
            var page=new ConnectionPage(fixture.Folder,fixture.Runner);
            ReadYaml(page,"plc");ReadYaml(page,"secs");
            var panel=page.View<NativeCompatibilityPanel>("check");
            panel.DeviceName.Text="PLC1";panel.LinkName.Text="SECS1";Click(panel.InspectButton);Assert.NotNull(panel.Result);
            var yaml=page.View<SimulatorSettingsView>("plc").Yaml;Assert.False(yaml.IsReadOnly);
            string original=yaml.Text;yaml.Text+="\n# unsaved";
            Assert.Null(panel.Result);Click(panel.InspectButton);Assert.Null(panel.Result);
            yaml.Text=original;
            File.AppendAllText(fixture.SecsPath,"\n# changed externally");
            Click(panel.InspectButton);Assert.Null(panel.Result);
            Assert.Equal(0,fixture.Runner.Calls);
            Assert.Equal(original,File.ReadAllText(fixture.PlcPath));
            Assert.EndsWith("# changed externally",File.ReadAllText(fixture.SecsPath));
        });

        [Fact]
        public void Compatibility_projection_never_echoes_unrecognized_keys_or_raw_invalid_values()
        {
            var inspection=NativeSimulatorConfigInspector.Inspect(Plc.Replace("mapFile: missing.map.xml","mapFile: missing.map.xml\n    SECRET-DO-NOT-DISPLAY: SECRET-DO-NOT-DISPLAY"),Secs,"PLC1","SECS1");
            var report=NativeCompatibilityReport.From(inspection);
            Assert.False(report.CanMapTransport);
            string display=report.Summary+string.Join(" ",report.Settings)+string.Join(" ",report.Diagnostics);
            Assert.DoesNotContain("SECRET-DO-NOT-DISPLAY",display);
            Assert.Contains(report.Diagnostics,row=>row.Code=="unknown-native-key");
        }
        [Fact]
        public void Compatibility_texts_are_Korean_words_not_code_names()
        {
            foreach(var (device,secs) in new[]{("PLC1",Secs),("PLC1",Secs.Replace("mode: active","mode: passive").Replace("57931","0")),("nobody",Secs)})
            {
                var report=NativeCompatibilityReport.From(NativeSimulatorConfigInspector.Inspect(Plc,secs,device,"SECS1"));
                string[] texts=new[]{report.Summary,report.Verdict}.Concat(report.Settings.SelectMany(row=>new[]{row.StatusText,row.Detail,row.Origin}).Cast<string>()).Concat(report.Diagnostics.SelectMany(row=>new[]{row.SeverityText,row.Message}).Cast<string>()).ToArray();
                Assert.All(texts.Where(text=>text!="YAML"),text=>Assert.Matches("[가-힣]",text));
                Assert.All(texts,text=>Assert.DoesNotMatch("CanMapTransport|MappedTransport|ReferenceOnly|Unsupported|Blocker|parity|withheld|redacted|[a-z]{3,} [a-z]{3,} [a-z]{3,}",text));
                Assert.All(report.Settings,row=>Assert.DoesNotMatch("withheld|redacted|not set|opened",row.Value));
            }
        }
        private static void ReadYaml(ConnectionPage page,string section)=>Click(page.View<SimulatorSettingsView>(section).ReadButton);
        private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            yield return root;
            foreach(var item in LogicalTreeHelper.GetChildren(root))
                if(item is DependencyObject child)
                    foreach(var descendant in Descendants(child))yield return descendant;
        }
        private sealed class FakeRunner:ISimulatorProcessRunner
        {
            public int Calls {get;private set;}
            public Task<SimulatorProcessResult> CheckAsync(SimulatorProcessSpec spec,TimeSpan timeout,CancellationToken token){Calls++;throw new InvalidOperationException("preflight must not launch");}
            public int Launch(SimulatorProcessSpec spec){Calls++;throw new InvalidOperationException("preflight must not launch");}
        }
        private sealed class Fixture:IDisposable
        {
            public string Folder {get;}=Directory.CreateTempSubdirectory("compatibility-ui-").FullName;
            public string PlcPath=>Path.Combine(Folder,"emulator.yaml");
            public string SecsPath=>Path.Combine(Folder,"simulator.yaml");
            public string PrefsPath=>Path.Combine(Folder,"simulator-workspaces.json");
            public FakeRunner Runner {get;}=new();
            public Fixture()
            {
                File.WriteAllText(PlcPath,Plc);File.WriteAllText(SecsPath,Secs);
                Assert.Null(new SimulatorWorkspacePreferences{Plc=new WorkspacePaths(Folder,PlcPath),Secs=new WorkspacePaths(Folder,SecsPath,LinkName:"SECS1")}.Save(PrefsPath));
            }
            public void Dispose()=>Directory.Delete(Folder,true);
        }
    }
}
