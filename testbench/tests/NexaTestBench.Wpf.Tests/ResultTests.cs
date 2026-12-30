using System.IO;
using System.Windows.Threading;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;
using Xunit;

namespace NexaTestBench.Wpf.Tests;

public sealed class ResultTests
{
    [Fact]
    public void Accepted_fake_equipment_run_persists_record_and_exports_real_results() => PreviewTests.OnSta(() =>
    {
        string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var dispatcher=Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var fake=new ReplyFake(dispatcher);
            var model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>fake,action=>action());
            model.Profile=model.Profiles.First(p=>p.Profile.Id=="my-cim");
            model.Scenario=model.Scenarios.First(s=>s.Id=="T1");
            model.Connect(model.Links.First(row=>row.Item.Setup.Link.Id=="cmd"));
            model.Confirm=(_,_)=>true;
            var task=model.StartAsync();
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer {Interval=TimeSpan.FromSeconds(12)};
            timer.Tick+=(_,_)=>frame.Continue=false;
            timer.Start();
            _=task.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)));
            Dispatcher.PushFrame(frame);
            timer.Stop();
            Assert.True(task.IsCompleted,"run did not finish");
            task.GetAwaiter().GetResult();
            Assert.Equal(1,fake.Sends);
            Assert.Equal(RunVerdict.Pass,model.Record!.Verdict);
            Assert.Single(model.Sessions);
            model.SelectedSession=model.Sessions[0];
            Assert.Contains("T1",model.ResultCsv());
            Assert.Contains("T1",model.ResultHtml());
            Assert.Single(Directory.GetFiles(Path.Combine(folder,"records"),"*.json"));
            model.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        finally { Directory.Delete(folder,true); }
    });

    private sealed class ReplyFake(Dispatcher dispatcher):IMessageLink
    {
        public int Sends {get;private set;}
        public event Action<LinkStatus>? StatusChanged;
        public event Action<string>? Noted {add{} remove{}}
        public event Action<LinkMessage>? Received;
        public void Start()=>StatusChanged?.Invoke(new(ConnectionState.Connected));
        public Task SendAsync(LinkMessage message,CancellationToken cancellationToken)
        {
            Sends++;
            if(message is FrameMessage frame)
                _=dispatcher.BeginInvoke(new Action(()=>Received?.Invoke(new FrameMessage(frame.Frame with {Direction="REP",Body="CMD-0001|ACK"}))));
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}
