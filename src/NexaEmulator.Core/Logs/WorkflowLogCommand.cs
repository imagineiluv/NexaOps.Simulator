using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NexaEmulator.Configuration;
using NexaEmulator.Runtime;
using NexaEmulator.Tags;
using NexaEmulator.Workflows;

namespace NexaEmulator.Logs
{
    /// <summary>콘솔의 <c>--workflow-from-log</c>: 로그에서 워크플로우 파일을 만든다. 장치를 띄우지 않고, 있는 파일은 덮어쓰지 않는다.</summary>
    internal static class WorkflowLogCommand
    {
        /// <summary>쓰지 못한 줄을 이만큼만 보인다.</summary>
        private const int ShownExcluded = 5;

        public static int Run(EmulatorSettings settings, HeadlessOptions options, TextWriter output)
        {
            int Fail(string text)
            {
                output.WriteLine("오류: " + text);
                return HeadlessExitCode.Settings;
            }

            var logPath = Path.GetFullPath(options.WorkflowFromLogPath!);
            if (!File.Exists(logPath)) return Fail("로그 파일이 없다(" + logPath + ").");
            if (options.WorkflowOutPath != null && !options.WorkflowOutPath.EndsWith(".workflow", StringComparison.OrdinalIgnoreCase))
                return Fail("--out '" + options.WorkflowOutPath + "'의 이름은 .workflow로 끝나야 한다(그런 파일만 돈다).");

            var problems = new List<string>();
            var folders = (options.LogFormatFolder is null ? Array.Empty<string>() : new[] { Path.GetFullPath(options.LogFormatFolder) }).Concat(PlcLogFormat.DefaultFolders());
            var formats = PlcLogFormat.LoadAll(folders, problems);
            foreach (var problem in problems) output.WriteLine("경고: 로그 형식 파일을 읽지 못했다: " + problem);

            PlcLogFile log;
            try
            {
                var text = PlcLog.ReadText(logPath);
                if (options.LogFormatName is null)
                {
                    log = PlcLog.Detect(text, formats);
                }
                else
                {
                    var format = formats.FirstOrDefault(f => string.Equals(f.Name, options.LogFormatName, StringComparison.OrdinalIgnoreCase));
                    if (format is null) return Fail("로그 형식 '" + options.LogFormatName + "'이 없다. 있는 형식: " + string.Join(", ", formats.Select(f => f.Name)) + ".");
                    log = new PlcLogFile(format, PlcLog.Read(text, format));
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                return Fail("로그 파일을 읽지 못했다(" + logPath + "): " + ex.Message);
            }

            output.WriteLine("로그 " + Path.GetFileName(logPath) + ": 형식 " + log.Format.Name + ", 값 " + log.Entries.Count + "건");
            if (log.Entries.Count == 0)
                return Fail("로그에서 태그 값을 찾지 못했다. 형식이 다르면 형식 파일(*.json)을 만들어 --formats 폴더에 두거나 --log-format으로 고른다.");

            var names = string.Join(", ", settings.Devices.Select(d => d.Name));
            var device = options.ReplayDevice != null ? settings.Devices.FirstOrDefault(d => string.Equals(d.Name, options.ReplayDevice, StringComparison.OrdinalIgnoreCase))
                : settings.Devices.Count == 1 ? settings.Devices[0]
                : Only(settings.Devices.Where(d => log.Devices.Contains(d.Name, StringComparer.OrdinalIgnoreCase)));
            if (device is null)
                return Fail(options.ReplayDevice != null ? "설정에 장치 '" + options.ReplayDevice + "'가 없다. 있는 장치: " + names : "어느 장치의 워크플로우인지 --device로 고른다. 있는 장치: " + names);

            var drivers = log.Devices;
            if (options.LogDriver != null && !drivers.Contains(options.LogDriver, StringComparer.OrdinalIgnoreCase))
                return Fail("로그에 드라이버 '" + options.LogDriver + "'의 줄이 없다. 로그의 드라이버: " + (drivers.Count == 0 ? "(적혀 있지 않음)" : string.Join(", ", drivers)));
            var entries = WorkflowFromLog.EntriesOf(log, options.LogDriver ?? device.Name);
            if (entries is null)
                return Fail("로그에 드라이버가 여럿인데(" + string.Join(", ", drivers) + ") 장치 '" + device.Name + "'와 같은 이름이 없다. 이 장치의 것을 --log-driver로 고른다(예: --log-driver " + drivers[0] + ").");
            try
            {
                entries = PlcLog.Select(entries, options.ReplayFrom, options.ReplayTo);
            }
            catch (ArgumentException ex)
            {
                return Fail(ex.Message);
            }

            TagCatalog catalog;
            try
            {
                catalog = TagCatalog.Load(settings.Resolve(device.MapFile)!, settings.Resolve(device.IoConfigFile), device.IoDriverName);
            }
            catch (Exception ex)
            {
                return Fail("장치 " + device.Name + "의 MAP을 읽지 못했다: " + ex.Message);
            }

            var found = WorkflowFromLog.Resolve(entries, catalog, options.LogWriterIsEquipment);
            var steps = found.Steps;
            if (options.LogTags != null)
            {
                var blocks = new HashSet<PlcBlock>();
                foreach (var tag in options.LogTags)
                {
                    if (!(catalog.FindBlock(tag) is PlcBlock block)) return Fail("--tags의 '" + tag + "'가 장치 " + device.Name + "의 MAP에 없다." + catalog.MissingBlock(tag).Hint);
                    blocks.Add(block);
                }

                steps = steps.Where(s => blocks.Contains(s.Block)).ToList();
            }

            if (found.Excluded.Count > 0)
            {
                output.WriteLine("알림: 쓰지 못한 줄 " + found.Excluded.Count + "건");
                foreach (var line in found.Excluded.Take(ShownExcluded)) output.WriteLine("  " + line);
                if (found.Excluded.Count > ShownExcluded) output.WriteLine("  …");
            }

            if (steps.Count == 0) return Fail("워크플로우로 만들 값이 없다.");

            var folder = settings.Resolve(string.IsNullOrWhiteSpace(device.WorkflowFolder) ? "workflows" : device.WorkflowFolder)!;
            var others = WorkflowEngine.LoadFolder(folder, null).Select(e => e.Model).ToList();
            var (id, name, path) = WorkflowFromLog.NextName(folder, others.Where(m => m != null).Select(m => m!.Id));
            if (options.WorkflowOutPath != null)
            {
                path = Path.GetFullPath(options.WorkflowOutPath);
                if (File.Exists(path)) return Fail("만들 파일이 이미 있다(" + path + "). 덮어쓰지 않는다: --out으로 다른 이름을 주거나 그 파일을 치운 뒤 다시 한다.");
                id = name = Path.GetFileNameWithoutExtension(path);
                if (others.Any(m => string.Equals(m?.Id, id, StringComparison.OrdinalIgnoreCase))) return Fail("장치 " + device.Name + "에 id가 '" + id + "'인 워크플로우가 이미 있다. --out으로 다른 이름을 준다.");
            }

            WorkflowFromLog made;
            try
            {
                made = WorkflowFromLog.Build(steps, id, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                made.Model.Save(path);
            }
            catch (Exception ex) when (ex is FormatException || ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
            {
                return Fail("워크플로우를 만들지 못했다: " + ex.Message);
            }

            output.WriteLine("값 " + steps.Count + "건에서 노드 " + made.Model.Nodes.Count + "개(쓰기 " + made.WriteCount + "건, 기다리기 " + made.WaitCount + "건)를 만들었다: " + path);
            if (made.Unchanged.Count > 0) output.WriteLine("알림: 앞 값과 같아 뺀 줄 " + made.Unchanged.Count + "건");
            var overlaps = WorkflowFromLog.WritersOfSame(made.Model, others, catalog);
            if (overlaps.Count > 0) output.WriteLine("경고: 같은 태그에 저절로 쓰는 워크플로우가 있어 같이 돌면 값이 겹친다: " + string.Join(", ", overlaps));
            output.WriteLine("트리거는 수동이다. 순서와 값을 확인한 뒤 화면에서 실행한다.");
            return HeadlessExitCode.Ok;
        }

        private static DeviceSettings? Only(IEnumerable<DeviceSettings> devices)
        {
            var list = devices.Take(2).ToList();
            return list.Count == 1 ? list[0] : null;
        }
    }
}
