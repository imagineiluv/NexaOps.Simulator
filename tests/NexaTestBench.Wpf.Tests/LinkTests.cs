using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;

namespace NexaTestBench.Wpf.Tests
{
    public sealed class LinkTests
    {
        [Fact]
        public void Signal_is_unknown_until_observed_and_after_disconnect() => PreviewTests.OnSta(() =>
        {
            string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var fake = new SignalFake();
                var model = new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"), folder, _=>fake, action=>action());
                model.Confirm = (_,_)=>true;
                model.Profile = model.Profiles.First(p=>p.Profile.Signals.Count>0);
                model.Mode = model.Modes.First(mode=>LinkSetup.For(model.Profile.Profile,mode).Any(setup=>setup.Link.Signals && setup.Role!=LinkRole.None));
                var link = model.Links.First(row=>row.Item.Setup.Link.Signals && row.Item.Setup.Role!=LinkRole.None);
                Assert.All(model.Signals, signal=>Assert.Equal("?", signal.Value));
                model.Connect(link);
                Assert.All(model.Signals, signal=>Assert.Equal("?", signal.Value));
                string name=model.Profile.Profile.Signals.Keys.First();
                fake.Report(name,true);
                Assert.Equal("ON",model.Signals.First(signal=>signal.Name==name).Value);
                model.Disconnect(link);
                Assert.All(model.Signals, signal=>Assert.Equal("?", signal.Value));
                model.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            finally { Directory.Delete(folder,true); }
        });

        internal sealed class SignalFake : ISignalLink
        {
            public event Action<LinkStatus>? StatusChanged;
            public event Action<string>? Noted { add { } remove { } }
            public event Action<IReadOnlyDictionary<string,bool>>? SignalsChanged;
            public event Action<IReadOnlyList<string>>? SignalsRead { add { } remove { } }
            public void Start()=>StatusChanged?.Invoke(new(ConnectionState.Connected));
            public void Report(string signal,bool value)=>SignalsChanged?.Invoke(new Dictionary<string,bool>{{signal,value}});
            public Task SetAsync(string signal,bool on,CancellationToken token)=>Task.CompletedTask;
            public Task<bool> ReadAsync(string signal,CancellationToken token)=>Task.FromResult(false);
            public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
        }
    }
}
