using System;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Desktop;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class ProcessMonitorTests
    {
        [Theory]
        [InlineData("line-normal", "normal", 2, 0)]
        [InlineData("line-misread", "sensor-retry", 1, 1)]
        [InlineData("line-reconnect", "sensor-retry", 2, 0)]
        public async Task CountOnlyConfirmedReceipts(string id,string feed,int ok,int ng)
        {
            var projection=new RealityLineState();
            var profile=ProfileFile.Read(LabelProject.Sample(LabelTemplate.Combined)).Profile;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await new LabelSuite(Assert.IsType<Profile>(profile)).RunLineAsync(id,timeout.Token,e=>{
                Assert.True(projection.Observe(e));
                Assert.False(projection.Observe(e));
            },"LOT-204","||>SCAN",feed);
            Assert.Equal(ok,projection.Good);
            Assert.Equal(ng,projection.Rejected);
            Assert.Equal("LOT-204",projection.Devices["reader"].Product);
            Assert.Contains(projection.Events,e=>e.Device=="printer" && e.Code128!=null);
            projection.Reset();
            Assert.Empty(projection.Events);
            Assert.Equal(0,projection.Good+projection.Rejected);
        }
    }
}
