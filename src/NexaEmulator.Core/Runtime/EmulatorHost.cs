using NexaOps.Common.Labels;
using NexaOps.Common.Tcp;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using NexaEmulator.Configuration;
using NexaEmulator.Tags;
using NexaEmulator.Workflows;
using NexaOps.Common;

namespace NexaEmulator.Runtime
{
    /// <summary>설정의 장치 하나와, 그 장치를 띄운 결과.</summary>
    public sealed class DeviceRuntime
    {
        internal DeviceRuntime(DeviceSettings settings, PlcDevice? device, WorkflowEngine? engine, string? error, WriteReport? initValues = null, WriteReport? snapshot = null)
        {
            Settings = settings;
            Device = device;
            Engine = engine;
            Error = error;
            InitValues = initValues ?? WriteReport.None;
            Snapshot = snapshot ?? WriteReport.None;
        }

        public DeviceSettings Settings { get; }

        /// <summary>띄우지 못했으면 null(<see cref="Error"/>에 이유).</summary>
        public PlcDevice? Device { get; }

        public WorkflowEngine? Engine { get; }
        public TcpEventHost? Tcp { get; internal set; }
        public LabelStationEngine? Label {get;internal set;}

        public string? Error { get; }
        public string? DisplayError => PortInUse ? $"포트 {Settings.Port} 사용 중 · 설정 편집에서 포트 변경" : Error;
        internal bool PortInUse { get; set; }

        /// <summary>띄울 때 쓴 IOConfig 초기값(<see cref="DeviceSettings.WriteInitValues"/>가 꺼져 있으면 비어 있다).</summary>
        public WriteReport InitValues { get; }

        /// <summary>띄울 때 불러온 메모리 상태 파일(<see cref="DeviceSettings.SnapshotFile"/>가 없으면 비어 있다).</summary>
        public WriteReport Snapshot { get; }

        public string Name => Settings.Name;

        public override string ToString() => Name;
    }

    /// <summary>설정 파일의 모든 장치를 띄우고 워크플로우 엔진을 시작한다. 한 장치가 실패해도 나머지는 띄운다.</summary>
    public sealed class EmulatorHost : IAsyncDisposable
    {
        /// <summary>끝낼 때 돌고 있는 워크플로우 실행이 멈추기를 기다리는 시간(장치마다).</summary>
        public static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(3);

        private int _disposed;

        private EmulatorHost(EmulatorSettings settings, IReadOnlyList<DeviceRuntime> devices)
        {
            Settings = settings;
            Devices = devices;
        }

        public EmulatorSettings Settings { get; }

        public IReadOnlyList<DeviceRuntime> Devices { get; }

        /// <summary>원격 제어 서버(설정의 remote가 켜져 있고 포트를 열었으면). 못 열었으면 null이고 <see cref="RemoteError"/>에 이유.</summary>
        public RemoteControlServer? Remote { get; private set; }

        /// <summary>원격 제어를 켜려 했는데 못 켰을 때 이유.</summary>
        public string? RemoteError { get; private set; }

        /// <summary>
        /// 장치를 차례로 띄운다. 장치 하나의 실패는 그 장치의 <see cref="DeviceRuntime.Error"/>에 담고 나머지를 띄운다.
        /// 그래도 예외가 나가면(설정이 비었거나 하는 등) 이미 띄운 장치를 모두 닫은 뒤 던진다. 포트가 열린 채 남지 않는다.
        /// </summary>
        public static async Task<EmulatorHost> StartAsync(EmulatorSettings settings, Action<WorkflowEngine>? beforeStart = null)
        {
            if (settings is null) throw new ArgumentNullException(nameof(settings));
            var devices = new List<DeviceRuntime>();
            var stations = new Dictionary<string,LabelStationEngine>(StringComparer.Ordinal);
            foreach(var group in settings.Devices.Where(d=>d.Enabled && d.Tcp?.Label!=null).GroupBy(d=>d.Tcp!.Label!.StationId,StringComparer.Ordinal))
            {
                var labels=group.Select(d=>d.Tcp!.Label!).ToArray();
                if(labels.GroupBy(l=>l.Role).Any(g=>g.Count()>1)) throw new InvalidDataException("Duplicate label role for station "+group.Key);
                foreach(var device in group) device.Tcp!.Label!.Validate(device.Tcp);
                var reader=labels.FirstOrDefault(l=>!l.IsPrinter);
                stations.Add(group.Key,new LabelStationEngine { Trigger=reader?.Trigger??"||>TRIGGER ON", NoRead=reader?.NoRead??"NO READ", FixedResponse=reader?.FixedResponse, Delay=TimeSpan.FromMilliseconds(reader?.DelayMs??100) });
            }
            try
            {
                foreach (var deviceSettings in settings.Devices)
                    devices.Add(await StartDeviceAsync(settings, deviceSettings, beforeStart, stations).ConfigureAwait(false));
            }
            catch (Exception)
            {
                try
                {
                    await new EmulatorHost(settings, devices).DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception closeError)
                {
                    AppLog.HandlerFailed("시작 실패 뒤 장치 닫기", closeError);
                }

                throw;
            }

            var host = new EmulatorHost(settings, devices);
            if (settings.Remote is RemoteSettings remote && remote.Enabled)
            {
                try
                {
                    host.Remote = RemoteControlServer.Start(host, remote.Port, remote.Token);
                }
                catch (SocketException ex)
                {
                    // 장치는 그대로 돌린다(원격 제어만 못 쓴다).
                    host.RemoteError = "원격 제어 포트 127.0.0.1:" + KoreanText.Object(remote.Port) + " 열지 못함: " + ErrorText.Of(ex);
                }
            }

            return host;
        }

        /// <summary>
        /// 장치마다 워크플로우 실행을 멈추고(<see cref="StopTimeout"/>까지 기다린다) 장치를 닫는다.
        /// 시간 안에 멈추지 못한 장치는 <see cref="AppLog"/>에 경고로 남기고 닫는다(화면 알림, 콘솔, 기록 파일에 나온다).
        /// 한 장치에서 예외가 나도 나머지는 닫고, 예외는 모아서 끝에 던진다. 두 번 불러도 된다.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            if (System.Threading.Interlocked.Exchange(ref _disposed, 1) != 0) return;

            // 원격 요청이 닫는 장치를 건드리지 않게 먼저 닫는다.
            Remote?.Dispose();

            // 엔진을 먼저 모두 멈춘다. 장치끼리 기다리는 시간이 쌓이지 않게 함께 기다린다.
            var running = Devices.Where(d => d.Engine != null).ToList();
            var errors = new List<Exception>();
            try
            {
                await Task.WhenAll(running.Select(StopEngineAsync)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }

            foreach (var runtime in Devices)
            {
                try
                {
                    runtime.Engine?.Dispose();
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }

                try
                {
                    if (runtime.Tcp != null) { await runtime.Tcp.StopAsync().ConfigureAwait(false); runtime.Tcp.Dispose(); }
                    if (runtime.Device != null) await runtime.Device.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }
            }

            if (errors.Count == 1) throw errors[0];
            if (errors.Count > 1) throw new AggregateException("장치를 닫다가 예외가 " + errors.Count + "개 발생.", errors);
        }

        private static async Task StopEngineAsync(DeviceRuntime runtime)
        {
            var engine = runtime.Engine!;
            if (await engine.StopAsync(StopTimeout).ConfigureAwait(false)) return;
            var left = engine.RunningCount;
            if (left == 0) return;
            AppLog.Warning("장치 " + runtime.Name + " 닫기", "워크플로우 실행 " + left + "개가 " +
                StopTimeout.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture) + "초 안에 멈추지 않음. 실행이 남은 채 장치를 닫음.");
        }

        private static async Task<DeviceRuntime> StartDeviceAsync(EmulatorSettings root, DeviceSettings settings, Action<WorkflowEngine>? beforeStart, Dictionary<string,LabelStationEngine> stations)
        {
            if (!settings.Enabled) return new DeviceRuntime(settings, null, null, "설정에서 꺼져 있음(enabled: false).");

            if (settings.Tcp != null) return await StartTcpAsync(root, settings, beforeStart, settings.Tcp.Label==null?null:stations[settings.Tcp.Label.StationId]).ConfigureAwait(false);
            PlcDevice? device = null;
            WorkflowEngine? engine = null;
            try
            {
                var mapPath = root.Resolve(settings.MapFile)!;
                var catalog = TagCatalog.Load(mapPath, root.Resolve(settings.IoConfigFile), settings.IoDriverName);
                if (!IPAddress.TryParse(settings.ListenAddress, out var address))
                    throw new InvalidDataException("받을 주소 '" + settings.ListenAddress + "'가 IP 주소가 아님.");

                device = new PlcDevice(settings.Name, address, settings.Port, catalog);
                engine = new WorkflowEngine(device, root.Resolve(settings.WorkflowFolder)!) { WatchFolder = true };
                engine.Reload();
                beforeStart?.Invoke(engine);
                // 기록 파일 등이 붙은 뒤, 클라이언트를 받기 전에 쓴다.
                var initValues = settings.WriteInitValues ? Runtime.InitValues.Write(device) : WriteReport.None;
                var snapshot = LoadSnapshot(root, settings, device);
                await device.StartAsync().ConfigureAwait(false);
                engine.Start();
                return new DeviceRuntime(settings, device, engine, null, initValues, snapshot);
            }
            catch (Exception ex)
            {
                // 어떤 예외든(MAP·IOConfig 형식, 포트, beforeStart 처리기 등) 이 장치만 실패로 남기고, 만든 것은 닫는다.
                engine?.Dispose();
                if (device != null)
                {
                    try
                    {
                        await device.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception closeError)
                    {
                        AppLog.HandlerFailed("장치 " + settings.Name + " 닫기(시작 실패 뒤)", closeError);
                    }
                }

                return new DeviceRuntime(settings, null, null, Describe(settings, ex))
                {
                    PortInUse = ex is SocketException socket && socket.SocketErrorCode == SocketError.AddressAlreadyInUse,
                };
            }
        }

        /// <summary>설정의 메모리 상태 파일을 쓴다. 파일을 읽지 못해도 장치는 띄운다(이유는 <see cref="WriteReport.Problems"/>에).</summary>
        private static async Task<DeviceRuntime> StartTcpAsync(EmulatorSettings root, DeviceSettings settings, Action<WorkflowEngine>? beforeStart, LabelStationEngine? label)
        {
            TcpEventHost? tcp = null;
            WorkflowEngine? engine = null;
            try
            {
                settings.Validate();
                var options = settings.Tcp!;
                tcp = options.CreateHost(settings);
                engine = new WorkflowEngine(settings.Name, root.Resolve(settings.WorkflowFolder)!, tcp, options.TextEncoding(), label, options.Label?.Role) { WatchFolder = true };
                engine.Reload(); beforeStart?.Invoke(engine); engine.Start();
                if (options.IsConnect)
                    await tcp.ConnectAsync(options.Host, settings.Port, TimeSpan.FromMilliseconds(options.ConnectTimeoutMs), engine.DispatchTcpAsync).ConfigureAwait(false);
                else await tcp.ListenAsync(IPAddress.Parse(settings.ListenAddress), settings.Port, engine.DispatchTcpAsync).ConfigureAwait(false);
                return new DeviceRuntime(settings, null, engine, null) { Tcp = tcp, Label=label };
            }
            catch (Exception error)
            {
                engine?.Dispose();
                if (tcp != null) { try { await tcp.StopAsync().ConfigureAwait(false); tcp.Dispose(); } catch (Exception close) { AppLog.HandlerFailed("TCP device close", close); } }
                return new DeviceRuntime(settings, null, null, Describe(settings, error))
                    { PortInUse = error is SocketException socket && socket.SocketErrorCode == SocketError.AddressAlreadyInUse };
            }
        }
        private static WriteReport LoadSnapshot(EmulatorSettings root, DeviceSettings settings, PlcDevice device)
        {
            var path = root.Resolve(settings.SnapshotFile);
            if (path is null) return WriteReport.None;
            try
            {
                return MemorySnapshot.Load(path).Apply(device);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is System.Text.Json.JsonException)
            {
                return new WriteReport(Array.Empty<string>(), new[] { "메모리 상태 파일을 읽지 못함(" + path + "): " + ErrorText.Of(ex) });
            }
        }

        private static string Describe(DeviceSettings settings, Exception ex)
        {
            if (ex is SocketException) return "포트 " + KoreanText.Object(settings.Port) + " 열지 못함: " + ErrorText.Of(ex);
            return ErrorText.Of(ex);
        }
    }
}
