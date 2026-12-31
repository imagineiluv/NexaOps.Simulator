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
    }
}
