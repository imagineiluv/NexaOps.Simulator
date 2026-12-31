using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace NexaTestBench.Desktop
{
    public sealed partial class BenchViewModel
    {
        internal string? CurrentRecordWirePath=>Record is { } run&&_book.WireOf(run) is string path&&File.Exists(path)?path:null;
    }
}
