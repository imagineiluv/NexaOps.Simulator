using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Wpf.Tests
{
    public sealed class SimulatorWorkspaceTests
    {
        [Fact]
        public void Raw_yaml_saves_atomically_with_backup_and_refuses_external_changes()
        {
            using var fixture=new WorkspaceFixture(SimulatorKind.Plc);
            var model=fixture.Model;
            Assert.Null(model.Load());
            string original=File.ReadAllText(fixture.Paths.YamlPath);
            model.Text=original+"# keep comments and advanced fields\n";
            Assert.Null(model.Save());
            Assert.Equal(model.Text,File.ReadAllText(fixture.Paths.YamlPath));
            Assert.Equal(original,File.ReadAllText(model.LastBackup!));
            model.Text+="changed: true\n";
            File.WriteAllText(fixture.Paths.YamlPath,"external: change\n");
            Assert.NotNull(model.Save());
            Assert.Equal("external: change\n",File.ReadAllText(fixture.Paths.YamlPath));
        }

        [Theory]
        [InlineData(SimulatorKind.Plc)]
        [InlineData(SimulatorKind.Secs)]
        public async Task Only_explicit_checks_and_editor_actions_use_recognized_local_arguments(SimulatorKind kind)
        {
            using var fixture=new WorkspaceFixture(kind);
            var model=fixture.Model;
            Assert.Empty(fixture.Runner.Calls);
            Assert.Null(model.Load());
            Assert.Empty(fixture.Runner.Calls);
            var result=await model.CheckAsync(CancellationToken.None);
            Assert.True(result.Success);
            var check=Assert.Single(fixture.Runner.Calls);
            Assert.Equal(fixture.Paths.CliPath,check.FileName);
            Assert.Equal(new[]{fixture.Paths.YamlPath,"--check","--strict"},check.Arguments);
            var editor=model.OpenEditor();
            Assert.Equal(1234,editor.Pid);
            Assert.Equal(fixture.Paths.EditorPath,fixture.Runner.Calls[1].FileName);
            Assert.Equal(kind==SimulatorKind.Plc?new[]{"--edit-only",fixture.Paths.YamlPath}:new[]{"--edit-only",fixture.Paths.YamlPath,"--link","EQP A"},fixture.Runner.Calls[1].Arguments);
            Assert.DoesNotContain("--connect",fixture.Runner.Calls.SelectMany(call=>call.Arguments));
            model.Text+="unsaved: true\n";
            Assert.False((await model.CheckAsync(CancellationToken.None)).Success);
            Assert.Null(model.OpenEditor().Pid);
            Assert.Equal(2,fixture.Runner.Calls.Count);
        }

        [Fact]
        public async Task Wrong_executable_relative_path_and_missing_secs_link_are_rejected()
        {
            using var fixture=new WorkspaceFixture(SimulatorKind.Secs);
            var model=fixture.Model;
            model.Configure(fixture.Paths with {CliPath=fixture.Paths.EditorPath,LinkName=""});
            Assert.Null(model.Load());
            Assert.False((await model.CheckAsync(CancellationToken.None)).Success);
            Assert.Null(model.OpenEditor().Pid);
            Assert.Empty(fixture.Runner.Calls);
            Assert.NotNull(SimulatorWorkspace.LocalFile("relative.yaml",null));
            Assert.NotNull(SimulatorWorkspace.LocalFile(@"\\server\share\file.yaml",null));
        }

        [Fact]
        public async Task Diagnostics_are_bounded_and_do_not_echo_configured_token()
        {
            using var fixture=new WorkspaceFixture(SimulatorKind.Plc);
            fixture.Runner.Output="secret ABC-private-token\n"+new string('x',50000);
            Assert.Null(fixture.Model.Load());
            var result=await fixture.Model.CheckAsync(CancellationToken.None);
            Assert.True(result.Success);
            Assert.DoesNotContain("ABC-private-token",result.Diagnostic);
            Assert.True(result.Diagnostic.Length<=SimulatorWorkspace.DiagnosticLimit+100);
        }

        [Fact]
        public void Workspace_preferences_hold_only_paths_and_safe_coder_snippet_and_native_page_constructs_on_sta()
            => PreviewTests.OnSta(() =>
        {
            using var fixture=new WorkspaceFixture(SimulatorKind.Plc);
            var path=Path.Combine(fixture.Folder,"mem.json");
            var prefs=new SimulatorWorkspacePreferences{Plc=fixture.Paths};
            Assert.Null(prefs.Save(path));
            var read=SimulatorWorkspacePreferences.Load(path);
            Assert.Equal(fixture.Paths,read.Plc);
            Assert.Contains("plcSettings:",read.CoderYaml());
            Assert.DoesNotContain("ABC-private-token",File.ReadAllText(path));
            var page=new ConnectionPage(fixture.Folder,fixture.Runner);
            Assert.NotNull(page.Content);
            Assert.Empty(fixture.Runner.Calls);
        });

        [Fact]
        public async Task Nonsecret_diagnostics_are_bounded_and_timeout_is_not_a_success()
        {
            using var fixture=new WorkspaceFixture(SimulatorKind.Plc);
            File.WriteAllText(fixture.Paths.YamlPath,"devices: []\n");
            fixture.Runner.Output=new string('x',50000);
            Assert.Null(fixture.Model.Load());
            var result=await fixture.Model.CheckAsync(CancellationToken.None);
            Assert.True(result.Success);
            Assert.True(result.Diagnostic.Length<=SimulatorWorkspace.DiagnosticLimit+100);
            Assert.Contains("[출력 제한]",result.Diagnostic);
            fixture.Runner.TimedOut=true;
            Assert.False((await fixture.Model.CheckAsync(CancellationToken.None)).Success);
        }

        [Fact]
        public async Task External_changes_block_both_native_editor_and_validator()
        {
            using var fixture=new WorkspaceFixture(SimulatorKind.Secs);
            Assert.Null(fixture.Model.Load());
            File.WriteAllText(fixture.Paths.YamlPath,"secs: []");
            Assert.False((await fixture.Model.CheckAsync(CancellationToken.None)).Success);
            Assert.Null(fixture.Model.OpenEditor().Pid);
            Assert.Empty(fixture.Runner.Calls);
        }
        private sealed class WorkspaceFixture : IDisposable
        {
            public string Folder {get;}=Directory.CreateTempSubdirectory("sim-workspace-").FullName;
            public WorkspacePaths Paths {get;}
            public FakeRunner Runner {get;}=new();
            public SimulatorWorkspace Model {get;}
            public WorkspaceFixture(SimulatorKind kind)
            {
                string yaml=Path.Combine(Folder,"settings.yaml");
                File.WriteAllText(yaml,"# settings\nremote:\n  token: ABC-private-token\n");
                string prefix=kind==SimulatorKind.Plc?"NexaEmulator":"NexaSimulator";
                string cli=Path.Combine(Folder,prefix+".Console.exe"),editor=Path.Combine(Folder,prefix+".exe");
                File.WriteAllBytes(cli,Array.Empty<byte>());File.WriteAllBytes(editor,Array.Empty<byte>());
                Paths=new(Folder,yaml,cli,editor,"EQP A");
                Model=new(kind,Runner);
                Model.Configure(Paths);
            }
            public void Dispose()=>Directory.Delete(Folder,true);
        }

        private sealed class FakeRunner : ISimulatorProcessRunner
        {
            public List<SimulatorProcessSpec> Calls {get;}=new();
            public string Output {get;set;}="OK";
            public bool TimedOut {get;set;}
            public Task<SimulatorProcessResult> CheckAsync(SimulatorProcessSpec spec,TimeSpan timeout,CancellationToken token)
            {
                Calls.Add(spec);
                return Task.FromResult(new SimulatorProcessResult(TimedOut?null:0,TimedOut,Output,""));
            }
            public int Launch(SimulatorProcessSpec spec){Calls.Add(spec);return 1234;}
        }
    }
}
