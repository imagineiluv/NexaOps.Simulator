using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal sealed record NativeImportSelection(
        string PlcWorkflow, string PlcMap, string SecsScenario, string SecsSmd,
        int Order, int SecsOwner, string SecsT3, string PlcAddress, string SecsAddress, string ExplicitStepOrderText = "");

    internal sealed record NativeImportPreview(string? DraftJson, string Diagnostic, bool RequiresReview);

    /// <summary>One explicit preview and acceptance; changing any input invalidates the preview.</summary>
    internal sealed class NativeImportReview
    {
        private readonly Func<NativeImportSelection, NativeImportPreview> _convert;

        public NativeImportReview(Func<NativeImportSelection, NativeImportPreview> convert)
        {
            _convert = convert;
        }

        private NativeImportSelection? _selection;
        private NativeImportPreview? _preview;

        internal NativeImportPreview Preview(NativeImportSelection selection)
        {
            Invalidate();
            try
            {
                _preview = _convert(selection);
                if (_preview.DraftJson is not null)
                    _selection = selection;
                return _preview;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                return new(null, FileTrouble.Of(ex, "다시 변환", reading: true), false);
            }
        }

        internal string? Accept(NativeImportSelection selection)
        {
            if (_selection != selection) return null;
            string? draft = _preview?.DraftJson;
            Invalidate();
            return draft;
        }

        internal void Invalidate()
        {
            _selection = null;
            _preview = null;
        }
    }
}
