using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class WindowPrefsTests
    {
        [Fact]
        public void Only_one_native_instance_can_own_the_shared_testbench_name()
        {
            string name="NexaTestBench-WPF-test-"+Guid.NewGuid().ToString("N");
            using var first=new SingleInstance(name);
            using var second=new SingleInstance(name);
            Assert.True(first.IsFirst);
            Assert.False(second.IsFirst);
        }
        [Fact]
        public void Theme_profile_and_mode_persist_and_corrupt_preferences_are_safe() => PreviewTests.OnSta(() =>
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try
            {
                string path=Path.Combine(folder,"window-wpf.json");
                var memory=new WindowPrefs{Dark=true,Program="my-cim",Modes={{"my-cim","vendor"}},Opened={{"my-cim","c:\\test\\profile.json"}},Place=new double[] { 10,20,1100,700 }};
                Assert.Null(memory.Save(path));
                var read=WindowPrefs.Load(path);
                Assert.True(read.Dark);Assert.Equal("my-cim",read.Program);Assert.Equal("vendor",read.Modes["my-cim"]);Assert.Equal(1100,read.Place![2]);
                File.WriteAllText(path,"{broken");
                Assert.False(WindowPrefs.Load(path).Dark);
                Assert.Empty(WindowPrefs.Load(path).Opened);
            }
            finally{Directory.Delete(folder,true);}
        });
        [Fact]
        public void ProjectScenarioRestoresSelectionOnlyAndFallsBackWhenRemoved() => PreviewTests.OnSta(() =>
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try
            {
                var model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>throw new InvalidOperationException("must never connect"),action=>action());
                var source=model.Profiles.Single(p=>p.Profile.Id=="client-plc-tc-extended-demo");
                model.Profile=source;model.Scenario=model.Scenarios.Last();
                string selected=model.Scenario!.Id;
                var prefs=new WindowPrefs();model.RememberChoices(prefs);prefs.Save(Path.Combine(folder,"choices.json"));
                model.Scenario=model.Scenarios.First();model.RestoreChoices(WindowPrefs.Load(Path.Combine(folder,"choices.json")));
                Assert.Equal(selected,model.Scenario!.Id);
                prefs.Scenarios[source.Profile.Id][model.Mode!.Id]="removed";
                model.Scenario=model.Scenarios.First();var fallback=model.Scenario;
                model.RestoreChoices(prefs);
                Assert.Same(fallback,model.Scenario);
                Assert.False(model.IsRunning);
                model.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            finally { Directory.Delete(folder,true); }
        });
        [Fact]
        public void ExplicitStartupFileFailureDoesNotSilentlyOpenAnotherProfile() => PreviewTests.OnSta(() =>
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try
            {
                string samples=Path.Combine(AppContext.BaseDirectory,"profiles");
                var project=NexaTestBench.Core.BenchProject.Create(folder,"First",new[]{Path.Combine(samples,"sample-minimal.json")});
                var library=new NexaTestBench.Core.ProjectLibrary(folder);
                library.Register(project,opened:true);
                Assert.Throws<InvalidDataException>(()=>MainWindow.PrepareProject(null,folder,samples,Path.Combine(folder,"missing.json")));
                string large=Path.Combine(folder,"large.json");
                using(var output=File.Create(large))output.SetLength(33L*1024*1024);
                var tooLarge=Assert.Throws<InvalidDataException>(()=>MainWindow.PrepareProject(null,folder,samples,large));
                Assert.Contains("32",tooLarge.Message);
                Assert.Equal(project,library.LastOpened());
                Assert.False(File.Exists(Path.Combine(folder,"window-wpf.json")));
            }
            finally { Directory.Delete(folder,true); }
        });
    }
}
