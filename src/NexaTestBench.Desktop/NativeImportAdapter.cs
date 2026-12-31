using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal static class NativeImportAdapter
    {
        internal static NativeImportPreview Convert(NativeImportSelection selection)
        {
            try
            {
                double? t3 = null;
                if (!string.IsNullOrWhiteSpace(selection.SecsT3))
                {
                    if (!double.TryParse(selection.SecsT3, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) || !Bcl.IsFinite(parsed) || parsed <= 0)
                        return new(null, "T3는 유한한 양수(초)를 입력하세요.", false);
                    t3 = parsed;
                }
                var request = new NativeWorkflowImportRequest
                {
                    PlcWorkflow = Read(selection.PlcWorkflow, ".workflow"),
                    PlcMap = Read(selection.PlcMap, ".xml"),
                    SecsScenario = Read(selection.SecsScenario, ".yaml", ".yml"),
                    SecsSmd = Read(selection.SecsSmd, ".smd", ".xml"),
                    Order = selection.Order switch { 1 => NativeImportOrder.PlcThenSecs, 2 => NativeImportOrder.SecsThenPlc, _ => NativeImportOrder.Unspecified },
                    ExplicitStepOrder = selection.Order == 3 || !string.IsNullOrWhiteSpace(selection.ExplicitStepOrderText) ? selection.ExplicitStepOrderText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()).Where(line => line.Length > 0).ToArray() : null,
                    SecsOwner = selection.SecsOwner switch { 1 => NativeSecsOwner.TcHost, 2 => NativeSecsOwner.ClientEquipment, _ => null },
                    PlcAddress = selection.PlcAddress.Trim(), SecsAddress = selection.SecsAddress.Trim(), SecsT3Seconds = t3
                };
                var result = NativeWorkflowImporter.Import(request);
                var messages = new List<string> {
                    result.IsSuccess ? $"초안 변환 완료: 원본 {result.Sources.Count}개, 단계 {result.Steps.Count}개. 실행 전 반드시 검토하세요." : "변환할 수 없는 원본 또는 설정입니다. 자동 실행하지 않습니다."
                };
                messages.AddRange(result.Diagnostics.Select(d => $"{d.Severity} [{d.Code}] {d.Source} / {d.Location}: {d.Message}"));
                messages.AddRange(result.Sources.Select(s => $"{s.Kind} {s.Name} SHA256 {s.Sha256}"));
                string diagnostic = string.Join(Environment.NewLine, messages);
                if (diagnostic.Length > SimulatorWorkspace.DiagnosticLimit)
                    diagnostic = diagnostic[..SimulatorWorkspace.DiagnosticLimit] + Environment.NewLine + "[표시 제한]";
                return new(result.IsSuccess ? result.DraftJson : null, diagnostic, result.RequiresReview);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                return new(null, FileTrouble.Of(ex, "다시 변환", reading: true), false);
            }
        }

        private static NativeImportArtifact? Read(string path, params string[] extensions)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var file = NativeImportFileReader.Read(path, extensions);
            return new NativeImportArtifact(file.Name, file.Content);
        }
    }
}
