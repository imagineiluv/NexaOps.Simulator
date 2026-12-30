using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using NexaGEM.Abstractions;

namespace NexaSimulator.Secs
{
    /// <summary>
    /// 지금 연결된 상대가 어디인지. 보내기 전에 물을지를 정한다: 이 PC 안이면 묻지 않는다.
    /// 기다리는 쪽(Passive)의 설정에는 상대 주소가 없어서 Windows의 TCP 연결 목록에서 찾는다.
    /// </summary>
    public sealed class SecsPeer
    {
        private SecsPeer(string address, bool isThisPc)
        {
            Address = address;
            IsThisPc = isThisPc;
        }

        /// <summary>상대 주소. 찾지 못했으면 "주소 확인 안 됨".</summary>
        public string Address { get; }

        /// <summary>상대가 이 PC 안의 프로그램인지. 확실하지 않으면 거짓이다.</summary>
        public bool IsThisPc { get; }

        /// <summary>연결 목록을 읽어 상대를 찾는다. 읽지 못하면 이 PC가 아닌 것으로 본다.</summary>
        public static SecsPeer Find(SecsSessionSettings settings)
        {
            var open = new List<(IPEndPoint Local, IPEndPoint Remote)>();
            try
            {
                open.AddRange(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
                    .Where(c => c.State == TcpState.Established).Select(c => (c.LocalEndPoint, c.RemoteEndPoint)));
            }
            catch (NetworkInformationException)
            {
            }

            return From(settings, open);
        }

        internal static SecsPeer From(SecsSessionSettings settings, IEnumerable<(IPEndPoint Local, IPEndPoint Remote)> open)
        {
            var active = settings.Mode == ConnectionMode.Active;
            var wanted = active && IPAddress.TryParse(settings.Address, out var parsed) ? Plain(parsed) : null;
            var found = open
                .Where(c => active ? c.Remote.Port == settings.Port && (wanted is null || Plain(c.Remote.Address).Equals(wanted)) : c.Local.Port == settings.Port)
                .Select(c => (Local: Plain(c.Local.Address), Remote: Plain(c.Remote.Address))).ToList();
            var isThisPc = found.Count > 0 && found.All(c => IPAddress.IsLoopback(c.Remote) || c.Remote.Equals(c.Local));
            var address = active ? settings.Address + ":" + settings.Port.ToString(CultureInfo.InvariantCulture)
                : found.Count == 0 ? "주소 확인 안 됨"
                : string.Join(", ", found.Select(c => c.Remote.ToString()).Distinct());
            return new SecsPeer(address, isThisPc);
        }

        private static IPAddress Plain(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }
}
