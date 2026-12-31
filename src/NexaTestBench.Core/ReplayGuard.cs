using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>로그 재생을 시작하기 전에 볼 것. 로그의 메시지에는 제품을 움직이는 명령이 들어 있을 수 있다.</summary>
    /// <remarks>실제 설비에 보내는 시험 방식은 재생 시나리오를 만들 때 막는다. 여기서는 제품이 이 PC가 아닌 곳에 있는지 본다.</remarks>
    public static class ReplayGuard
    {
        /// <summary>테스터가 먼저 접속하는, 이 PC가 아닌 곳. 재생 시나리오가 아니면 비어 있다.</summary>
        /// <remarks>테스터가 기다리는 연결은 누가 접속할지 미리 알 수 없어 넣지 않는다.</remarks>
        public static IEnumerable<LinkSetup> Away(ScenarioPlan plan, IEnumerable<LinkSetup> links) =>
            !plan.Scenario.Replay ? Array.Empty<LinkSetup>() : links.Where(link => plan.Links.Contains(link.Link) && IsAway(link));

        /// <summary>연결하기 전에 물을, 이 PC가 아닌 곳. 이 시험 방식에 재생 시나리오가 하나도 없으면 비어 있다.</summary>
        /// <remarks>연결은 시나리오를 고르기 전에 하므로 지금 고른 시나리오가 아니라 시험 방식을 본다.</remarks>
        public static IEnumerable<LinkSetup> AwayToConnect(Profile profile, TestMode mode, IEnumerable<LinkSetup> links) =>
            profile.ScenariosOf(mode).Any(scenario => scenario.Replay) ? links.Where(IsAway) : Array.Empty<LinkSetup>();

        /// <summary>테스터가 보낼 메시지와 바꿀 신호의 수.</summary>
        public static int SentCount(ScenarioPlan plan) => plan.Visible.Count(index => ScenarioPlan.Sends(plan.Scenario.Steps[index], plan.Mode));

        private static bool IsAway(LinkSetup link) => link.Role is LinkRole.Dial or LinkRole.Join && !IsHere(link.Host);

        /// <summary>주소가 이 PC를 가리키는지. 모르는 이름은 다른 PC로 본다.</summary>
        public static bool IsHere(string host) => host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host, out IPAddress? address) && IPAddress.IsLoopback(address));
    }
}
