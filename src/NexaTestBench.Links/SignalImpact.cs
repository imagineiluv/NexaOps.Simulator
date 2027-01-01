using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using NexaTestBench.Core;

namespace NexaTestBench.Links {

public sealed record SignalUse(string Mode,string Scenario,int? Index,string Reason,string? Kind);
public sealed record SignalImpact(string Profile,string? Equipment,string Tag,string Before,string After,
    string[] Links,SignalUse[] References,string[] Conflicts)
{
    public static SignalImpact Analyze(Profile profile,string tag,string address,CancellationToken stop)
    {
        if (!profile.Signals.TryGetValue(tag,out string? before)) throw new ArgumentException("Unknown signal.");
        PlcAddress next;
        var conflicts = new List<string>();
        try
        {
            next = PlcAddress.Parse(address);
            foreach (var signal in profile.Signals)
            {
                stop.ThrowIfCancellationRequested();
                if (signal.Key != tag && PlcAddress.Parse(signal.Value) == next) conflicts.Add(signal.Key);
            }
        }
        catch (FormatException) { throw new ArgumentException("All signal addresses must be supported PLC bits (M, L, X, Y, B or SM)."); }
        var uses = new List<SignalUse>();
        foreach (var mode in profile.Modes)
        foreach (var scenario in profile.ScenariosOf(mode))
        {
            stop.ThrowIfCancellationRequested();
            var plan = new ScenarioPlan(profile,mode,scenario);
            void Use(string reason,int? i = null) => uses.Add(new(mode.Id,scenario.Id,i,reason,
                i.HasValue ? plan.KindOf(i.Value).ToString() : null));
            if (scenario.Wave?.Contains(tag) == true) Use("wave");
            if (profile.SignalsOn.Contains(tag) && plan.Links.Any(l => l.Signals)) Use("initial-state");
            bool mayBeOn = false;
            foreach (int index in plan.Visible)
            {
                Step step = scenario.Steps[index];
                if (step.Signal == tag)
                {
                    Use("sig",index);
                    if (step.On == true) mayBeOn = true;
                }
                if (step.See?.On.Contains(tag) == true) Use("see.on",index);
                if (step.See?.Off.Contains(tag) == true) Use("see.off",index);
                if (step.See?.Read.Contains(tag) == true) Use("see.read",index);
                if (step.Off && mayBeOn) Use("possible-reset",index);
                if (plan.ChecksSafety && profile.SafetyOn.Contains(tag) && plan.KindOf(index) == StepKind.Send)
                    Use("interlock",index);
            }
        }
        return new(profile.Id,profile.Equipment,tag,before,PlcAddress.NameOf(next.Device,next.Number),
            profile.Links.Where(l => l.Signals).Select(l => l.Id).ToArray(),uses.ToArray(),conflicts.ToArray());
    }
}
}
