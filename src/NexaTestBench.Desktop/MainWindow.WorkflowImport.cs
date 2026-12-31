using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Desktop
{
    public partial class MainWindow
    {
        partial void ConfigureWorkflowEditor(WorkflowEditorWindow editor)
        {
            editor.NativeImport = owner =>
            {
                var dialog = new NativeWorkflowImportWindow(NativeImportAdapter.Convert) { Owner = owner };
                return dialog.ShowDialog() == true ? dialog.DraftJson : null;
            };
        }
    }
}
