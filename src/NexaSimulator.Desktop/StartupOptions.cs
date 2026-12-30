using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NexaGEM.Abstractions;
using NexaOps.Common.Wpf;
using NexaSimulator.Configuration;

namespace NexaSimulator.Desktop
{
    /// <summary>
    /// <c>NexaSimulator.exe</c>의 명령줄 선택. 바로 가기나 스크립트가 호스트 창과 장비 창을 한 번에 띄울 때 쓴다
    /// (<c>tools\Start-SecsPair.ps1</c>이 이렇게 띄운다).
    /// </summary>
    public sealed class StartupOptions
    {
        public const string Usage =
            "사용법: NexaSimulator.exe [파일.smd] [--profile 이름] [--role host|equipment] [--mode active|passive]\n" +
            "                          [--address 주소] [--port 포트] [--device 번호] [--connect]\n" +
            "\n" +
            "  파일.smd       띄우면서 여는 SMD. 없으면 지난번에 열었던 파일.\n" +
            "  --profile 이름 창 배치와 연결 설정을 이름마다 따로 기억(예: host, equipment). 창 제목에 이름 표시.\n" +
            "  --role         역할: host 또는 equipment.\n" +
            "  --mode         접속 방식: active(먼저 접속) 또는 passive(접속 대기).\n" +
            "  --address      Active면 붙을 주소, Passive면 받을 주소.\n" +
            "  --port         포트(1~65535).\n" +
            "  --device       Device ID(0~32767).\n" +
            "  --edit-only <absolute simulator.yaml> [--link <name>] : 연결하지 않고 SMD/시나리오를 편집합니다.\n" +
            "  --connect      띄우자마자 연결 시작.";

        /// <summary>띄우면서 열 SMD. 없으면 null.</summary>
        public string? SmdPath { get; set; }

        /// <summary>창 배치와 연결 설정을 따로 기억할 이름. 없으면 기본 파일.</summary>
        public string? Profile { get; set; }

        public EquipmentRole? Role { get; set; }

        public ConnectionMode? Mode { get; set; }

        public string? Address { get; set; }

        public int? Port { get; set; }

        public int? DeviceId { get; set; }

        /// <summary>띄우자마자 연결을 시작한다.</summary>
        public bool Connect { get; set; }
        public OfflineWorkspace? Workspace { get; private set; }
        public bool IsEditOnly => Workspace != null;

        /// <summary>창 배치와 연결 설정을 기억하는 파일(%LOCALAPPDATA%\NexaSimulator\layout.txt 또는 layout-이름.txt).</summary>
        public string LayoutFile => Profile is null
            ? LayoutStore.FileFor(SimulatorProduct.Name)
            : Path.Combine(SimulatorProduct.DataFolder, "layout-" + Profile + ".txt");

        /// <summary>명령줄 인자(프로그램 이름을 뺀 것)를 읽는다. 틀리면 이유를 담은 <see cref="ArgumentException"/>.</summary>
        public static StartupOptions Parse(IReadOnlyList<string> args)
        {
            if (args is null) throw new ArgumentNullException(nameof(args));
            var options = new StartupOptions();
            string? workspacePath = null, workspaceLink = null;
            string Value(ref int index, string option, string example)
            {
                if (index + 1 >= args.Count) throw new ArgumentException(option + " 뒤에 값 필요(예: " + option + " " + example + ").");
                return args[++index];
            }

            int Whole(string text, string option, int min, int max)
            {
                if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
                    throw new ArgumentException(option + " '" + text + "' 사용 불가. " + min.ToString(CultureInfo.InvariantCulture) + "~" + max.ToString(CultureInfo.InvariantCulture) + " 사이의 수 필요.");
                return value;
            }

            for (var i = 0; i < args.Count; i++)
            {
                var arg = args[i];
                switch (arg.ToLowerInvariant())
                {
                    case "--edit-only":
                        if (workspacePath != null) throw new ArgumentException("--edit-only는 한 번만 지정하세요.");
                        workspacePath = Value(ref i, arg, @"C:\Project\simulator.yaml");
                        break;
                    case "--link":
                        if (workspaceLink != null) throw new ArgumentException("--link는 한 번만 지정하세요.");
                        workspaceLink = Value(ref i, arg, "EQ01");
                        break;
                    case "--profile":
                    {
                        var name = Value(ref i, arg, "host").Trim();
                        if (name.Length == 0 || name.Length > 40 || !name.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'))
                            throw new ArgumentException("--profile '" + name + "' 사용 불가. 글자·숫자·-·_만 쓴 40자 이하의 이름 필요.");
                        options.Profile = name;
                        break;
                    }

                    case "--role":
                    {
                        var role = Value(ref i, arg, "host").ToLowerInvariant();
                        if (role != "host" && role != "equipment") throw new ArgumentException("--role은 host 또는 equipment만 가능('" + args[i] + "').");
                        options.Role = role == "host" ? EquipmentRole.Host : EquipmentRole.Equipment;
                        break;
                    }

                    case "--mode":
                    {
                        var mode = Value(ref i, arg, "active").ToLowerInvariant();
                        if (mode != "active" && mode != "passive") throw new ArgumentException("--mode는 active 또는 passive만 가능('" + args[i] + "').");
                        options.Mode = mode == "active" ? ConnectionMode.Active : ConnectionMode.Passive;
                        break;
                    }

                    case "--address":
                        options.Address = Value(ref i, arg, "127.0.0.1").Trim();
                        if (options.Address.Length == 0) throw new ArgumentException("--address에 주소 필요.");
                        break;
                    case "--port":
                        options.Port = Whole(Value(ref i, arg, "5000"), arg, 1, 65535);
                        break;
                    case "--device":
                        options.DeviceId = Whole(Value(ref i, arg, "0"), arg, 0, 32767);
                        break;
                    case "--connect":
                        options.Connect = true;
                        break;
                    default:
                        if (arg.StartsWith("-", StringComparison.Ordinal)) throw new ArgumentException("알 수 없는 옵션 '" + arg + "'.");
                        if (string.IsNullOrWhiteSpace(arg)) break;
                        if (options.SmdPath != null) throw new ArgumentException("SMD 파일은 하나만 가능('" + options.SmdPath + "', '" + arg + "').");
                        options.SmdPath = arg;
                        break;
                }
            }

            if (workspacePath != null)
            {
                if (options.Connect || options.SmdPath != null || options.Profile != null || options.Role.HasValue ||
                    options.Mode.HasValue || options.Address != null || options.Port.HasValue || options.DeviceId.HasValue)
                    throw new ArgumentException("--edit-only는 --link 외의 실행/설정 옵션과 함께 사용할 수 없습니다.");
                options.Workspace = OfflineWorkspace.Load(workspacePath, workspaceLink);
            }
            else if (workspaceLink != null) throw new ArgumentException("--link는 --edit-only와 함께 사용하세요.");
            return options;
        }

        /// <summary>명령줄로 준 연결 설정을 창이 읽는 배치에 적는다(창은 이 값으로 칸을 채우고, 닫을 때 그대로 기억한다).</summary>
        public void ApplyTo(LayoutStore layout)
        {
            if (layout is null) throw new ArgumentNullException(nameof(layout));
            if (Workspace is OfflineWorkspace workspace) { workspace.ApplyTo(layout); return; }
            if (Role is EquipmentRole role) layout["secs.role"] = role == EquipmentRole.Host ? "host" : "equipment";
            if (Mode is ConnectionMode mode) layout["secs.mode"] = mode == ConnectionMode.Active ? "active" : "passive";
            if (Address != null) layout["secs.address"] = Address;
            if (Port is int port) layout["secs.port"] = port.ToString(CultureInfo.InvariantCulture);
            if (DeviceId is int device) layout["secs.device"] = device.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Validated, read-only little bridge from a headless YAML workspace to the native editor.
    /// YAML is authoritative: the editor does not serialize or rewrite it, including other links and advanced fields.</summary>
    public sealed class OfflineWorkspace
    {
        private OfflineWorkspace(string path, SecsLinkSettings link, string? smd, string? scenarios)
        {
            SettingsPath = path; Link = link; SmdPath = smd; ScenarioFolder = scenarios;
        }

        public string SettingsPath { get; }
        public SecsLinkSettings Link { get; }
        public string? SmdPath { get; }
        public string? ScenarioFolder { get; }

        public static OfflineWorkspace Load(string path, string? wanted)
        {
            try
            {
                string full = LocalPath(path);
                if (!new[] { ".yaml", ".yml" }.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase) || !File.Exists(full))
                    throw new ArgumentException("기존 simulator.yaml (.yaml/.yml) 파일이 필요합니다.");
                var settings = SimulatorSettings.Load(full); // Current core parser + validation; never opens a session.
                var link = wanted == null && settings.Secs.Count == 1
                    ? settings.Secs[0]
                    : settings.Secs.SingleOrDefault(s => string.Equals(s.Name.Trim(), wanted?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (link == null)
                    throw new ArgumentException("설정의 연결 이름을 --link로 지정하세요. 연결: " + string.Join(", ", settings.Secs.Select(s => s.Name)));
                string? smd = settings.Resolve(link.SmdFile);
                if (smd != null)
                {
                    smd = LocalPath(smd);
                    if (!File.Exists(smd)) throw new ArgumentException("선택한 연결의 SMD 파일이 없습니다.");
                }
                string? scenarios = settings.Resolve(link.ScenarioFolder);
                if (scenarios != null)
                {
                    scenarios = LocalPath(scenarios);
                    // Do not follow remote/reparse scenario files while importing.
                    if (Directory.Exists(scenarios))
                        foreach (var file in Directory.EnumerateFiles(scenarios, "*.scenario.yaml")) LocalPath(file);
                }
                return new OfflineWorkspace(full, link, smd, scenarios);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is NotSupportedException)
            { throw new ArgumentException("SECS 작업공간을 읽을 수 없습니다: " + ex.Message, ex); }
        }

        private static string LocalPath(string path)
        {
            // A fully qualified drive path, no network shares, device paths, mapped network drives or reparse points.
            if (string.IsNullOrWhiteSpace(path) || path.Length < 3 || !char.IsLetter(path[0]) || path[1] != ':' ||
                (path[2] != '\\' && path[2] != '/') || path.Substring(2).Contains(":"))
                throw new ArgumentException("절대 로컬 드라이브 경로가 필요합니다.");
            string full = Path.GetFullPath(path);
            var drive = new DriveInfo(Path.GetPathRoot(full));
            if (drive.DriveType == DriveType.Network) throw new ArgumentException("네트워크 드라이브는 편집 전용 모드에서 열지 않습니다.");
            var ancestors = new Stack<string>();
            for (string? part = full; part != null; part = Path.GetDirectoryName(part)) ancestors.Push(part);
            foreach (string part in ancestors)
            {
                try
                {
                    if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                        throw new ArgumentException("재분석 지점/링크 경로는 열지 않습니다.");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            return full;
        }

        public void ApplyTo(LayoutStore layout)
        {
            var options = Link.ToSession();
            layout["secs.role"] = options.Role == EquipmentRole.Host ? "host" : "equipment";
            layout["secs.mode"] = options.Mode == ConnectionMode.Active ? "active" : "passive";
            layout["secs.address"] = options.Address;
            layout["secs.port"] = Number(options.Port);
            layout["secs.device"] = Number(options.DeviceId);
            layout["secs.t3"] = Number(options.T3);
            layout["secs.t5"] = Number(options.T5);
            layout["secs.t6"] = Number(options.T6);
            layout["secs.t7"] = Number(options.T7);
            layout["secs.t8"] = Number(options.T8);
            layout["secs.linktest"] = Number(options.LinkTest);
            layout["secs.s1f13"] = options.SendS1F13 ? "1" : "0";
            layout["secs.autoreply"] = Link.AutoReply.ToLowerInvariant();
            layout["secs.more"] = "1";
            layout["secs.link"] = "1";
        }
        private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
    }
}