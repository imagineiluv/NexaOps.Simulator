using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Runs;
using Xunit;

namespace NexaTestBench.Wpf.Tests
{
    public sealed class WorkflowExportTests
    {
        [Fact]
        public void Selected_workflow_exports_a_reloadable_document_and_never_overwrites_or_connects() => PreviewTests.OnSta(() =>
        {
            string folder = Directory.CreateTempSubdirectory("testbench-export-").FullName;
            var model = new BenchViewModel(Path.Combine(AppContext.BaseDirectory, "profiles"), folder,
                _ => throw new InvalidOperationException("The export must never connect"), action => action());
            try
            {
                Assert.NotNull(model.Plan);
                string path = Path.Combine(folder, "selected.workflow.json");
                Assert.True(model.ExportWorkflow(path));
                byte[] saved = File.ReadAllBytes(path);
                var imported = ScenarioWorkflowCompiler.Import(model.Plan!, saved);
                Assert.Equal(saved, imported.ExportUtf8().ToArray());
                Assert.False(model.ExportWorkflow(path));
                Assert.Equal(saved, File.ReadAllBytes(path));
            }
            finally
            {
                model.DisposeAsync().AsTask().GetAwaiter().GetResult();
                Directory.Delete(folder, true);
            }
        });
    }
}
