using System;
using System.Collections.Generic;
using System.IO;
using NexaOps.Common;

namespace NexaEmulator.Workflows
{
    /// <summary>여러 워크플로우 파일의 그룹을 한꺼번에 바꾼다.</summary>
    public static class WorkflowGroups
    {
        /// <summary>파일마다 그룹을 바꿔 저장한다. 이미 그 그룹이면 건드리지 않는다. 바꾸지 못한 파일과 사유를 돌려준다(나머지는 바꾼다).</summary>
        public static IReadOnlyList<string> Set(IEnumerable<string> paths, string? group)
        {
            if (paths is null) throw new ArgumentNullException(nameof(paths));
            var failed = new List<string>();
            foreach (var path in paths)
            {
                try
                {
                    var model = WorkflowModel.Load(path);
                    if (model.Group == GroupChoice.Clean(group)) continue;
                    model.Group = group;
                    model.Save(path);
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
                {
                    failed.Add(Path.GetFileName(path) + ": " + ErrorText.Of(ex));
                }
            }

            return failed;
        }
    }
}
