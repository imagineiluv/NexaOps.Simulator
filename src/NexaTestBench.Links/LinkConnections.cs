using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Links
{
    /// <summary>통신 종류와 역할에 맞는 연결을 만든다.</summary>
    public static class LinkConnections
    {
        /// <summary>아직 접속하지 않은 연결을 만든다. 설정은 만들 때의 값으로 고정된다.</summary>
        public static ILinkConnection Open(LinkSetup setup) => setup.Profile.IsHistoricalNativeMapSnapshot ? throw new InvalidOperationException("Historical MAP evidence is not executable.") : (setup.Link.Kind, setup.Role) switch
        {
            (_, LinkRole.None) => throw new ArgumentException("연결하지 않는 사이입니다.", nameof(setup)),
            ("tcp", _) => new TcpLink(setup),
            ("mc3e", LinkRole.Listen) => new PlcServerLink(setup),
            ("mc3e", _) => new PlcClientLink(setup),
            ("hsms", _) => new HsmsLink(setup),
            ("mqtt", _) => new MqttLink(setup),
            _ => new MissingLink(setup),
        };

        /// <summary>아직 만들지 않은 통신. 연결하면 그렇다고 알린다.</summary>
        private sealed class MissingLink : LinkConnection
        {
            public MissingLink(LinkSetup setup)
                : base(setup)
            {
            }

            protected override Task RunAsync(CancellationToken stop)
            {
                Report(ConnectionState.Failed, $"이 버전의 테스터는 아직 {Korean.Josa(Kind, "으로", "로")} 연결하지 못합니다.");
                return Task.CompletedTask;
            }
        }
    }
}
