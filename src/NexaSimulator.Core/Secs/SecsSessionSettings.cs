using NexaGEM.Abstractions;

namespace NexaSimulator.Secs
{
    /// <summary>연결 설정.</summary>
    public sealed class SecsSessionSettings
    {
        /// <summary>시뮬레이터가 맡을 역할.</summary>
        public EquipmentRole Role { get; set; } = EquipmentRole.Equipment;

        public const int MaxTimerSeconds = 3600;
        public const int MaxDeviceId = 0x7FFF;

        /// <summary>접속하는 쪽(Active)인지 기다리는 쪽(Passive)인지.</summary>
        public ConnectionMode Mode { get; set; } = ConnectionMode.Passive;

        /// <summary>주소. Passive면 받을 주소.</summary>
        public string Address { get; set; } = "127.0.0.1";

        /// <summary>포트.</summary>
        public int Port { get; set; } = 5000;

        /// <summary>Device ID(Session ID).</summary>
        public ushort DeviceId { get; set; }

        /// <summary>응답 제한(초).</summary>
        public int T3 { get; set; } = 45;

        /// <summary>다시 접속하는 간격(초).</summary>
        public int T5 { get; set; } = 10;

        /// <summary>제어 응답 제한(초).</summary>
        public int T6 { get; set; } = 5;

        /// <summary>Select 제한(초).</summary>
        public int T7 { get; set; } = 10;

        /// <summary>글자 사이 제한(초).</summary>
        public int T8 { get; set; } = 5;

        /// <summary>링크 테스트 간격(초). 0이면 보내지 않는다.</summary>
        public int LinkTest { get; set; } = 30;

        /// <summary>연결되면 S1F13을 먼저 보낸다.</summary>
        public bool SendS1F13 { get; set; }

        /// <summary>같은 값의 사본.</summary>
        public SecsSessionSettings Copy() => (SecsSessionSettings)MemberwiseClone();

        /// <summary>쓸 수 없는 값이 있으면 무엇이 틀렸는지 적는다. 없으면 null.</summary>
        public string? Problem()
        {
            if (string.IsNullOrWhiteSpace(Address)) return "주소 입력 필요.";
            if (Port < 1 || Port > 65535) return "포트는 1~65535 사이의 수 필요.";
            if (DeviceId > MaxDeviceId) return "Device ID는 0~32767 사이의 수 필요.";
            foreach (var timer in new[] { ("T3", T3), ("T5", T5), ("T6", T6), ("T7", T7), ("T8", T8) })
            {
                if (timer.Item2 < 1 || timer.Item2 > MaxTimerSeconds) return timer.Item1 + "은 1~3600초 사이의 수 필요.";
            }

            return LinkTest < 0 || LinkTest > MaxTimerSeconds ? "링크 테스트 간격은 0~3600초 사이의 수 필요." : null;
        }
    }
}
