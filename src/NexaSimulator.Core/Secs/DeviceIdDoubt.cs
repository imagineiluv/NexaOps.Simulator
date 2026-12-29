using System.Globalization;

namespace NexaSimulator.Secs
{
    /// <summary>상대와 Device ID가 다르거나, 다를 수 있다는 알림.</summary>
    public sealed class DeviceIdDoubt
    {
        /// <summary>Device ID로 쓸 수 있는 가장 큰 값(15비트).</summary>
        public const ushort Max = 0x7FFF;

        private DeviceIdDoubt(ushort own, ushort? peer, string title, string detail)
        {
            Own = own;
            Peer = peer;
            Title = title;
            Detail = detail;
        }

        /// <summary>이쪽에 설정한 값.</summary>
        public ushort Own { get; }

        /// <summary>상대가 메시지에 적어 보낸 값. 모르면 null.</summary>
        public ushort? Peer { get; }

        /// <summary>한 줄로 알릴 글.</summary>
        public string Title { get; }

        /// <summary>자세한 글.</summary>
        public string Detail { get; }

        /// <summary>이쪽 설정을 상대 값으로 바꿀 수 있는지.</summary>
        public bool CanMatch => Peer <= Max;

        /// <summary>받은 메시지의 Device ID가 설정과 다르다.</summary>
        internal static DeviceIdDoubt Different(ushort own, ushort peer) => new DeviceIdDoubt(own, peer,
            "Device ID 다름: 상대 " + Text(peer) + ", 이쪽 설정 " + Text(own),
            "상대의 응답은 버림. 상대도 이쪽 메시지를 버리거나 연결을 끊을 수 있음.");

        /// <summary>상대가 S9F1로 답했다. 상대의 값은 알 수 없다.</summary>
        internal static DeviceIdDoubt Refused(ushort own) => new DeviceIdDoubt(own, null,
            "상대가 모르는 Device ID: " + Text(own) + " (S9F1 받음)",
            "상대에 설정한 Device ID 확인.");

        /// <summary>메시지를 하나도 받기 전에 연결이 끝났다.</summary>
        internal static DeviceIdDoubt EndedEarly(ushort own) => new DeviceIdDoubt(own, null,
            "연결 직후 끊김: Device ID 확인",
            "메시지를 하나도 받기 전에 연결이 끝남. 상대의 Device ID가 이쪽 설정(" + Text(own) + ")과 같은지, 상대가 이미 다른 프로그램과 연결되어 있지 않은지 확인.");

        private static string Text(ushort value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
