using System.IO;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;

namespace NexaTestBench.Wpf.Tests;

public sealed class RunTests
{
    [Fact]
    public void Refusing_real_equipment_confirmation_never_starts_or_records_a_run() => PreviewTests.OnSta(() =>
    {
        string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            int sends=0;
            var model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>new ConnectedFake(()=>sends++),action=>action());
            model.Profile=model.Profiles.First(p=>p.Profile.Id=="my-cim");
            model.Scenario=model.Scenarios.First(s=>s.Id=="T1");
            Assert.True(model.Plan!.NeedsCaution);
            Assert.False(model.CanStart);
            model.ConnectAll();
            Assert.True(model.CanStart);
            int confirms=0;
            model.Confirm=(_,text)=>{confirms++; Assert.Contains("STAT",text); Assert.Contains("192.0.2.20:7000",text);return false;};
            model.StartAsync().GetAwaiter().GetResult();
            Assert.Equal(1,confirms);
            Assert.Equal(0,sends);
            Assert.Null(model.Record);
            Assert.False(model.IsRunning);
            model.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        finally { Directory.Delete(folder,true); }
    });

    private sealed class ConnectedFake(Action sent) : IMessageLink
    {
        public event Action<LinkStatus>? StatusChanged;
        public event Action<string>? Noted {add{} remove{}}
        public event Action<LinkMessage>? Received {add{} remove{}}
        public void Start()=>StatusChanged?.Invoke(new(ConnectionState.Connected));
        public Task SendAsync(LinkMessage message,CancellationToken cancellationToken){sent();return Task.CompletedTask;}
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}
