using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Links
{
    public enum ConnectionState
    {
        /// <summary>연결하지 않았다.</summary>
        Off,

        /// <summary>접속을 기다리거나 접속하는 중이다.</summary>
        Waiting,

        Connected,

        /// <summary>접속하지 못했거나 끊겼다. 사람이 다시 연결해야 한다.</summary>
        Failed,

        /// <summary>연결됐다가 끊겼다. 사람이 다시 연결해야 한다.</summary>
        Lost,
    }

    /// <summary>연결의 상태와, 연결되지 않은 까닭과 확인할 것.</summary>
    public sealed record LinkStatus(ConnectionState State, string? Reason = null)
    {
        public bool IsOpen => State is ConnectionState.Waiting or ConnectionState.Connected;
    }

    /// <summary>연결 하나. 만든 뒤 <see cref="Start"/>를 부르면 접속하거나 기다린다.</summary>
    /// <remarks>이벤트는 통신 스레드에서 나온다. 연결만으로는 명령이나 신호를 보내지 않는다.</remarks>
    public interface ILinkConnection : IAsyncDisposable
    {
        event Action<LinkStatus>? StatusChanged;

        /// <summary>연결 기록에 남길 일.</summary>
        event Action<string>? Noted;

        void Start();
    }

    /// <summary>메시지를 주고받는 연결.</summary>
    public interface IMessageLink : ILinkConnection
    {
        /// <summary>상대가 보낸 것. 보낸 메시지에 대한 답도 여기로 온다.</summary>
        event Action<LinkMessage>? Received;

        /// <summary>메시지를 보낸다. HSMS에서 답이 필요한 메시지면 답이 올 때까지 기다리고, T3 안에 오지 않으면 예외를 던진다.</summary>
        Task SendAsync(LinkMessage message, CancellationToken cancellationToken);
    }

    /// <summary>신호를 주고받는 연결.</summary>
    public interface ISignalLink : ILinkConnection
    {
        /// <summary>신호를 처음 읽었거나 하나라도 바뀌었을 때 모든 신호의 값을 알린다.</summary>
        event Action<IReadOnlyDictionary<string, bool>>? SignalsChanged;

        /// <summary>테스터가 PLC를 대신할 때 상대가 읽어 간 신호의 이름을 알린다. 실제 PLC에 접속한 때는 나오지 않는다.</summary>
        event Action<IReadOnlyList<string>>? SignalsRead;

        /// <summary>신호 하나를 켜거나 끈다. 상대가 받지 않으면 예외를 던진다.</summary>
        Task SetAsync(string signal, bool on, CancellationToken cancellationToken);

        /// <summary>신호 하나를 지금 다시 읽는다.</summary>
        Task<bool> ReadAsync(string signal, CancellationToken cancellationToken);
    }
    /// <summary>Explicit typed fields, never coerced to legacy bool signals.</summary>
    public interface ITypedPlcLink : ILinkConnection
    {
        event Action<string, string>? FieldObserved;
        Task<string> ReadFieldAsync(string name, CancellationToken token);
        Task<string> WriteFieldAsync(string name, string value, CancellationToken token);
    }
}
