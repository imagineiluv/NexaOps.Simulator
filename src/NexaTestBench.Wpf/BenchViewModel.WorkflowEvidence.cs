using System.IO;
namespace NexaTestBench.Wpf;
public sealed partial class BenchViewModel
{
    internal string? CurrentRecordWirePath=>Record is { } run&&_book.WireOf(run) is string path&&File.Exists(path)?path:null;
}
