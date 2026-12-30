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

    [Fact]
    public void An_import_tells_which_traffic_file_was_not_copied() => PreviewTests.OnSta(() =>
    {
        string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")), away=Path.Combine(folder,"away");
        Directory.CreateDirectory(folder);
        try
        {
            var model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>throw new InvalidOperationException("import must never connect"),action=>action());
            var other=new RunBook(away);
            RunSession made=other.Start(model.Profile!.Profile,model.Mode!,DateTimeOffset.Now.AddDays(-1));
            var run=new RunRecord(model.Plan!,made.CreatedAt,[]);
            run.Add(new StepRecord(run.Plan.Visible[0],StepResult.Pass,0.1));
            run.Close([],[]);
            other.Add(run);
            Assert.Null(other.Save(made));
            string wire=other.WireOf(run)!;
            Directory.CreateDirectory(Path.GetDirectoryName(wire)!);
            File.WriteAllText(wire,"오간 것");

            using(new FileStream(wire,FileMode.Open,FileAccess.Read,FileShare.None)) model.ImportResult(made.File!);
            // 기록은 가져와 보여 주고, 빠진 통신 기록을 알린다.
            RunRecord copied=Assert.Single(model.SelectedSession!.Runs);
            Assert.Contains(Path.GetFileName(wire),model.Notice);
            Assert.Contains("다른 프로그램이 파일 사용 중",model.Notice);
            string records=Path.Combine(folder,"records");
            Assert.Empty(Directory.GetFiles(records,"*.jsonl",SearchOption.AllDirectories));

            model.ImportResult(made.File!);
            Assert.Same(copied,Assert.Single(model.SelectedSession!.Runs));
            Assert.Equal("오간 것",File.ReadAllText(Assert.Single(Directory.GetFiles(records,"*.jsonl",SearchOption.AllDirectories))));
            Assert.Empty(model.Notice);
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
