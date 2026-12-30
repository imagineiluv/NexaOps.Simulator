using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

// WPF pack resources share a process-wide package cache; concurrent STA fixture
// creation is not representative of the single-instance desktop UI and races in
// Application.LoadComponent. Exercise each independent STA fixture serially.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
