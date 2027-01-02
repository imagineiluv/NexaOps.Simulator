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
        internal static object Create(McpWorkspace workspace,JsonObject args,CancellationToken token,Action<string,CancellationToken> validate)
        {
            string input=args["json"]!.GetValue<string>(),mapPath=args["map"]!.GetValue<string>(),path=args["path"]!.GetValue<string>();
            string revision=args["expectedRevision"]?.GetValue<string>()??throw new ArgumentException("Review revision required.");
            string draftRevision=args["expectedDraftRevision"]?.GetValue<string>()??throw new ArgumentException("Draft revision required.");
            string destination=workspace.ProjectDestination(path);
            var map=workspace.ReadNativeArtifact(mapPath,out string mapRevision,out byte[] bytes,".xml");
            var review=SignalSpecification.Review(input,map,mapPath,mapRevision,args["selectedRows"]?.AsArray(),revision,token,validate);
            if(!review.WorkflowValid||review.DraftRevision!=draftRevision)throw new ArgumentException("The reviewed selection or draft changed; preview again.");
            void Current()
            {
                token.ThrowIfCancellationRequested();
                if(workspace.ProjectDestination(path)!=destination)throw new InvalidOperationException("Project destination changed.");
                workspace.ReadNativeArtifact(mapPath,out string current,".xml");
                if(current!=mapRevision)throw new InvalidOperationException("MAP changed; preview again.");
            }
            var receipt=SignalSpecificationPackage.Create(destination,review,bytes,Current,token);
            return new{receipt.Created,receipt.Reused,receipt.ProjectId,receipt.Revision,receipt.DraftRevision,receipt.Executed,path};
        }
    }
}
