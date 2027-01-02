using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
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
                Assert.Equal("T1",model.SelectedResult!.Id);
                Assert.Same(model.Results,model.Results);
                Assert.Same(model.ResultSteps,model.ResultSteps);
                Assert.NotNull(model.SelectedResultStep);
                var page=new ResultPage { DataContext=model };
                RunTests.Settle();
                var results=(System.Windows.Controls.DataGrid)page.FindName("ResultList");
                var steps=(System.Windows.Controls.DataGrid)page.FindName("StepList");
                var detail=(System.Windows.Controls.TextBlock)page.FindName("StepDetail");
                Assert.Same(model.SelectedResult,results.SelectedItem);
                Assert.Same(model.SelectedResultStep,steps.SelectedItem);
                Assert.False(string.IsNullOrEmpty(detail.Text));
                var selected=model.SelectedResultStep;
                model.SessionFilter="";
                Assert.Equal("T1",model.SelectedResult!.Id);
                Assert.Equal(selected!.Item.Index,model.SelectedResultStep!.Item.Index);
                model.ResultFilter=model.ResultFilters.Single(f=>f.Filter==ResultFilter.Fail);
                Assert.Null(model.SelectedResult);
                Assert.Null(model.SelectedResultStep);
                RunTests.Settle();
                Assert.Contains("결과가 없습니다",detail.Text);
                model.ResultFilter=model.ResultFilters.Single(f=>f.Filter==ResultFilter.All);
                Assert.Equal("T1",model.SelectedResult!.Id);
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
                var run=new RunRecord(model.Plan!,made.CreatedAt,Array.Empty<string>());
                run.Add(new StepRecord(run.Plan.Visible[0],StepResult.Pass,0.1));
                run.Close(Array.Empty<string>(),Array.Empty<string>());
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

        [Fact]
        public void Closing_asks_before_a_result_that_was_not_saved_is_lost() => PreviewTests.OnSta(() =>
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")), records=Path.Combine(folder,"records");
            Directory.CreateDirectory(folder);
            var dispatcher=Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            try
            {
                // 기록 폴더와 같은 이름의 파일이 있어 기록을 저장하지 못한다.
                File.WriteAllText(records,"");
                var model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>new ReplyFake(dispatcher),action=>action());
                var window=new MainWindow(model);
                bool closed=false,agree=true;
                var asked=new List<string>();
                window.Closed+=(_,_)=>closed=true;
                model.Confirm=(title,_)=>{asked.Add(title);return agree;};
                model.ConfirmStart=_=>true;
                model.Profile=model.Profiles.First(p=>p.Profile.Id=="my-cim");
                model.Scenario=model.Scenarios.First(s=>s.Id=="T1");
                model.Connect(model.Links.First(row=>row.Item.Setup.Link.Id=="cmd"));
                Task run=model.StartAsync();
                RunTests.Wait(()=>run.IsCompleted);
                Assert.True(model.Record!.IsOver);
                Assert.StartsWith("시험 기록을 저장하지 못했습니다.",model.Notice);

                agree=false;
                asked.Clear();
                window.Close();
                RunTests.Settle();
                Assert.Equal(new List<string> { "저장하지 않고 닫기" },asked);
                Assert.False(closed);

                // 사유를 해결하고 다시 닫으면 저장한 뒤 묻지 않고 닫는다.
                File.Delete(records);
                asked.Clear();
                window.Close();
                RunTests.Wait(()=>closed);
                Assert.Empty(asked);
                Assert.Single(Directory.GetFiles(records,"*.json"));
            }
            finally { Directory.Delete(folder,true); }
        });

        private sealed class ReplyFake:IMessageLink
        {
            private readonly Dispatcher _dispatcher;

            public ReplyFake(Dispatcher dispatcher)
            {
                _dispatcher = dispatcher;
            }

            public int Sends {get;private set;}
            public event Action<LinkStatus>? StatusChanged;
            public event Action<string>? Noted {add{} remove{}}
            public event Action<LinkMessage>? Received;
            public void Start()=>StatusChanged?.Invoke(new(ConnectionState.Connected));
            public Task SendAsync(LinkMessage message,CancellationToken cancellationToken)
            {
                Sends++;
                if(message is FrameMessage frame)
                    _=_dispatcher.BeginInvoke(new Action(()=>Received?.Invoke(new FrameMessage(frame.Frame with {Direction="REP",Body="CMD-0001|ACK"}))));
                return Task.CompletedTask;
            }
            public ValueTask DisposeAsync()=>default;
        }
        [Fact]
        public void LegacyProjectImportCopiesOnlySelectedValidRecordsAndRollsBackFailure() => PreviewTests.OnSta(() =>
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string profiles=Path.Combine(AppContext.BaseDirectory,"profiles"), legacy=Path.Combine(folder,"legacy");
                var model=new BenchViewModel(profiles,legacy,_=>throw new InvalidOperationException("must never connect"),action=>action());
                var book=new RunBook(Path.Combine(legacy,"records"));
                var session=book.Start(model.Profile!.Profile,model.Mode!,DateTimeOffset.Now.AddDays(-1));
                var run=new RunRecord(model.Plan!,session.CreatedAt,Array.Empty<string>());
                run.Add(new StepRecord(run.Plan.Visible[0],StepResult.Pass,0.1));
                run.Close(Array.Empty<string>(),Array.Empty<string>());book.Add(run);Assert.Null(book.Save(session));
                string original=File.ReadAllText(session.File!);
                string wire=book.WireOf(run)!;Directory.CreateDirectory(Path.GetDirectoryName(wire)!);File.WriteAllText(wire,"must not implicitly copy");
                string selected=model.Profile.Path;
                var p=LegacyProjectImport.Create(folder,"Imported",new[]{selected},null,new[]{session.File!});
                Assert.Equal(original,File.ReadAllText(session.File!));
                Assert.Single(Directory.GetFiles(Path.Combine(p.Data,"records"),"*.json"));
                Assert.Empty(Directory.GetFiles(p.Data,"*.jsonl",SearchOption.AllDirectories));
                var invalid=Path.Combine(legacy,"invalid.json");File.WriteAllText(invalid,"{}");
                Assert.Throws<InvalidDataException>(()=>LegacyProjectImport.Create(folder,"Broken",new[]{selected},null,new[]{session.File!,invalid}));
                Assert.False(Directory.Exists(Path.Combine(folder,"Broken")));
                Assert.Empty(Directory.GetDirectories(folder,".creating-*"));
                Assert.Equal(original,File.ReadAllText(session.File!));
                model.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            finally { Directory.Delete(folder,true); }
        });
    }
}
