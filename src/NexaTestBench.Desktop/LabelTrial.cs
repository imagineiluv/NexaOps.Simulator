using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using ZXing;

namespace NexaTestBench.Desktop {

internal sealed class LabelTrial : LabelSession {
    internal LabelTrial(IReadOnlyList<LinkSetup> setups,string trigger,string? fixedCode) : base(setups,trigger,fixedCode) { }
    public static ZXing.Rendering.PixelData Barcode(string value) =>
        new BarcodeWriterPixelData
        {
            Format = BarcodeFormat.CODE_128,
            Options = new ZXing.Common.EncodingOptions { Height = 110, Width = 650, Margin = 30, PureBarcode = true }
        }.Write(value);
}
}
