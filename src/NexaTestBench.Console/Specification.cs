using System;
using System.Threading;
using System.Text.Json.Nodes;
using NexaTestBench.Core;

namespace NexaTestBench.ConsoleHost
{
    internal static class Specification
    {
        internal static object Preview(McpWorkspace workspace,JsonObject args,CancellationToken token,Action<string,CancellationToken> validate)
            => SignalSpecification.PreviewLegacy(args["json"]!.GetValue<string>(),()=>workspace.ReadNativeArtifact(args["map"]!.GetValue<string>(),".xml"),token,validate);
        internal static object Review(McpWorkspace workspace,JsonObject args,CancellationToken token,Action<string,CancellationToken> validate)
        {
            string mapPath=args["map"]!.GetValue<string>();
            var map=workspace.ReadNativeArtifact(mapPath,out string mapRevision,".xml");
            return SignalSpecification.Review(args["json"]!.GetValue<string>(),map,mapPath,mapRevision,
                args["selectedRows"]?.AsArray(),(string?)args["expectedRevision"],token,validate);
        }
    }
}
