using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Wpf
{
    public sealed partial class BenchViewModel
    {
        internal int? ActiveCanvasStepIndex=>_run?.Position;
    }
}
