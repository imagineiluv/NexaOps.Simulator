using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using NexaSimulator.Configuration;

namespace NexaSimulator.Runtime
{
    /// <summary>
    /// 클라이언트 없이 시험할 때 대신 붙을 상대(<c>--partner</c>). 연결마다 맡은 쪽과 접속 방식을 뒤집은 연결을 하나 더 두고,
    /// 둘을 이 PC의 빈 포트에서 붙인다. 상대는 같은 SMD를 써서 받은 요청에 정의대로 답한다. 시나리오는 돌리지 않는다.
    /// 설정의 포트를 쓰지 않으므로 화면이나 실제 클라이언트가 쓰는 연결과 섞이지 않고, 기록 파일도 남기지 않는다.
    /// </summary>
    public static class PartnerLinks
    {
        /// <summary>상대 연결의 이름은 연결 이름 뒤에 이것을 붙인다(예: <c>EQ01-partner</c>).</summary>
        public const string Suffix = "-partner";

        /// <summary>연결마다 상대를 더한 새 설정. <paramref name="settings"/>는 바꾸지 않는다.</summary>
        public static SimulatorSettings Add(SimulatorSettings settings)
        {
            if (settings is null) throw new ArgumentNullException(nameof(settings));
            var enabled = settings.Secs.Where(s => s.Enabled).ToList();
            var ports = new Queue<int>(FreePorts(enabled.Count));
            var names = new HashSet<string>(settings.Secs.Select(s => s.Name.Trim()), StringComparer.OrdinalIgnoreCase);
            var links = settings.Secs.Where(s => !s.Enabled).Select(s => s.Clone()).ToList();
            foreach (var link in enabled)
            {
                var self = link.Clone();
                self.Address = "127.0.0.1";
                self.Port = ports.Dequeue();
                var partner = self.Clone();
                partner.PartnerOf = link.Name.Trim();
                partner.Name = link.Name.Trim() + Suffix;
                for (var i = 2; !names.Add(partner.Name); i++) partner.Name = link.Name.Trim() + Suffix + i;
                partner.Role = link.IsHost ? "equipment" : "host";
                partner.Mode = link.Listens ? "active" : "passive";
                partner.AutoReply = "all";
                partner.ScenarioFolder = null;
                partner.SendS1F13 = false;

                // 포트를 여는 쪽을 먼저 띄운다. 그래도 접속이 먼저면 T5(다시 붙기 전에 쉬는 시간)만큼 늦어지므로 짧게 둔다.
                var active = link.Listens ? partner : self;
                active.T5 = 1;
                links.Add(link.Listens ? self : partner);
                links.Add(active);
            }

            return new SimulatorSettings
            {
                BaseDirectory = settings.BaseDirectory,
                Remote = settings.Remote,
                Logs = new LogSettings { Enabled = false },
                Secs = links,
            };
        }

        /// <summary>지금 비어 있는 포트 <paramref name="count"/>개. 서로 다르게 고르려고 모두 잡은 뒤에 놓는다.</summary>
        private static IReadOnlyList<int> FreePorts(int count)
        {
            var held = new List<TcpListener>();
            try
            {
                for (var i = 0; i < count; i++)
                {
                    var listener = new TcpListener(IPAddress.Loopback, 0);
                    listener.Start();
                    held.Add(listener);
                }

                return held.Select(l => ((IPEndPoint)l.LocalEndpoint).Port).ToList();
            }
            finally
            {
                foreach (var listener in held) listener.Stop();
            }
        }
    }
}
