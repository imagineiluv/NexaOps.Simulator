using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.Desktop
{
    public sealed partial class BenchViewModel
    {
        /// <summary>Save the actual Framework document without running or replacing an existing file.</summary>
        public bool ExportWorkflow(string path)
        {
            if (!CanChangeSelection || Plan is not { } plan) return false;
            string? temp = null;
            try
            {
                string destination = Path.GetFullPath(path);
                if (File.Exists(destination)) { ShowNotice("이미 있는 파일입니다. 새 파일 이름을 선택하세요."); return false; }
                byte[] document = ScenarioWorkflowCompiler.Compile(plan).ExportUtf8().ToArray();
                temp = Path.Combine(Path.GetDirectoryName(destination)!, ".workflow-" + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllBytes(temp, document);
                File.Move(temp, destination);
                ShowNotice("Framework 워크플로우를 저장했습니다. 설비 실행은 하지 않았습니다.");
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { ShowNotice("워크플로우 저장 실패: " + FileTrouble.Of(ex, "다시 저장", elsewhere: true)); return false; }
            finally
            {
                try { if (temp is not null && File.Exists(temp)) File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
