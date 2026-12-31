using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;

namespace NexaTestBench.Wpf.Tests
{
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

        [Fact]
        public void A_signal_left_on_keeps_every_run_away_until_it_is_turned_off() => PreviewTests.OnSta(() =>
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            Dispatcher ui=Dispatcher.CurrentDispatcher;
            try
            {
                var plc=new PlcFake();
                var model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,
                    setup=>setup.Link.Signals ? plc : new ConnectedFake(()=>{}),action=>ui.BeginInvoke(action)) { Confirm=(_,_)=>true };
                model.Profile=model.Profiles.First(p=>p.Profile.Id=="indexer");
                model.Mode=model.Modes.First(mode=>mode.Id=="vendor");
                model.Scenario=model.Scenarios.First(s=>s.Id=="S05-1");
                Assert.True(model.Plan!.NeedsCaution);
                model.ConnectAll();
                Wait(()=>model.CanStart);
                Task run=model.StartAsync();
                // 사람이 확인한 시험이라 엔진이 거절하지 않고 신호를 켠다.
                Wait(()=>plc.Levels["SendAble"]);
                Task stop=model.StopAndWaitAsync();
                Wait(()=>stop.IsCompleted && run.IsCompleted);
                Assert.Equal("SendAble",model.ResidualText);
                Assert.False(model.CanStart);
                Assert.True(model.CanTurnOff);

                Task off=model.TurnOffAsync();
                Wait(()=>off.IsCompleted);
                Assert.False(plc.Levels["SendAble"]);
                Assert.False(model.HasResidual);
                Assert.True(model.CanStart);
                Task closed=model.DisposeAsync().AsTask();
                Wait(()=>closed.IsCompleted);
            }
            finally { Directory.Delete(folder,true); }
        });

        /// <summary>이미 줄 선 화면 일을 모두 한다.</summary>
        internal static void Settle()=>Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);

        internal static void Wait(Func<bool> done)
        {
            var frame=new DispatcherFrame();
            DateTime end=DateTime.UtcNow.AddSeconds(15);
            var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(10) };
            timer.Tick+=(_,_)=>{ if(done() || DateTime.UtcNow>=end) frame.Continue=false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
            Assert.True(done());
        }

        /// <summary>쓴 값을 그대로 돌려주는 PLC. 안전 신호는 켜져 있다.</summary>
        private sealed class PlcFake : ISignalLink
        {
            public Dictionary<string,bool> Levels { get; } = ProfileFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","indexer.json"))).Profile!
                .Signals.Keys.ToDictionary(name=>name,name=>name is "Alive" or "NetReady" or "Emergency" or "TransferPermit");
            public event Action<LinkStatus>? StatusChanged;
            public event Action<string>? Noted {add{} remove{}}
            public event Action<IReadOnlyDictionary<string,bool>>? SignalsChanged;
            public event Action<IReadOnlyList<string>>? SignalsRead {add{} remove{}}
            public void Start(){StatusChanged?.Invoke(new(ConnectionState.Connected));Tell();}
            public Task SetAsync(string signal,bool on,CancellationToken token){Levels[signal]=on;Tell();return Task.CompletedTask;}
            public Task<bool> ReadAsync(string signal,CancellationToken token)=>Task.FromResult(Levels[signal]);
            public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
            private void Tell()=>SignalsChanged?.Invoke(new Dictionary<string,bool>(Levels));
        }

        internal sealed class ConnectedFake : IMessageLink
        {
            private readonly Action _sent;

            public ConnectedFake(Action sent)
            {
                _sent = sent;
            }

            public event Action<LinkStatus>? StatusChanged;
            public event Action<string>? Noted {add{} remove{}}
            public event Action<LinkMessage>? Received {add{} remove{}}
            public void Start()=>StatusChanged?.Invoke(new(ConnectionState.Connected));
            public Task SendAsync(LinkMessage message,CancellationToken cancellationToken){_sent();return Task.CompletedTask;}
            public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
        }
    }
}
