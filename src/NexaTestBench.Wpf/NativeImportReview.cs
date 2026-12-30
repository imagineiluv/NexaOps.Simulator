using System.IO;

namespace NexaTestBench.Wpf;

internal sealed record NativeImportSelection(
    string PlcWorkflow, string PlcMap, string SecsScenario, string SecsSmd,
    int Order, int SecsOwner, string SecsT3, string PlcAddress, string SecsAddress);

internal sealed record NativeImportPreview(string? DraftJson, string Diagnostic, bool RequiresReview);

/// <summary>One explicit preview and acceptance; changing any input invalidates the preview.</summary>
internal sealed class NativeImportReview(Func<NativeImportSelection, NativeImportPreview> convert)
{
    private NativeImportSelection? _selection;
    private NativeImportPreview? _preview;

    internal NativeImportPreview Preview(NativeImportSelection selection)
    {
        Invalidate();
        try
        {
            _preview = convert(selection);
            if (_preview.DraftJson is not null)
                _selection = selection;
            return _preview;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return new(null, ex.Message, false);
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
