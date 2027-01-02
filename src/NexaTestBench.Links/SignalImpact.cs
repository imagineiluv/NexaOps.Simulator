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
    public bool Typed { get; init; }
    public string Representation { get; init; } = "BIT";
    public int Points { get; init; } = 1;
    public double Multiplier { get; init; } = 1;
    public bool ReadOnly { get; init; }
    public static SignalImpact Analyze(Profile profile,string tag,string address,CancellationToken stop)
    {
        if (profile.PlcItems.TryGetValue(tag,out var native)) return AnalyzeTyped(profile,tag,native,address,stop);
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
            foreach (var item in profile.PlcItems)
            {
                stop.ThrowIfCancellationRequested();
                if(item.Value.ValidationError is not null) throw new ArgumentException("Resolve invalid typed PLC items before impact review.");
                if(item.Value.IsBitDevice && item.Value.DeviceCode==next.Device && item.Value.PhysicalStart<=next.Number && next.Number<item.Value.PhysicalEnd) conflicts.Add(item.Key);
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
    private static SignalImpact AnalyzeTyped(Profile profile,string tag,PlcItemDefinition source,string address,CancellationToken stop)
    {
        if(source.ValidationError is not null) throw new ArgumentException("Resolve the invalid source typed PLC item.");
        var target=new PlcItemDefinition(address,source.RepresentationName,source.Points,source.Multiplier,source.ReadOnly);
        if(target.ValidationError is string problem) throw new ArgumentException("Invalid typed PLC address or span: "+problem);
        if(target.DeviceCode!=source.DeviceCode || target.IsBitDevice!=source.IsBitDevice || target.IsWordBit!=source.IsWordBit)
            throw new ArgumentException("Relocate within the same native device area and address kind.");
        var conflicts=new List<string>();
        foreach(var item in profile.PlcItems)
        {
            stop.ThrowIfCancellationRequested();
            if(item.Value.ValidationError is not null) throw new ArgumentException("Resolve invalid typed PLC items before impact review.");
            if(item.Key!=tag && target.Overlaps(item.Value)) conflicts.Add(item.Key);
        }
        foreach(var signal in profile.Signals)
        {
            stop.ThrowIfCancellationRequested();
            var bit=PlcAddress.Parse(signal.Value);
            if(target.IsBitDevice && bit.Device==target.DeviceCode && target.PhysicalStart<=bit.Number && bit.Number<target.PhysicalEnd)
                conflicts.Add(signal.Key);
        }
        var uses=new List<SignalUse>();
        foreach(var mode in profile.Modes)
        foreach(var scenario in profile.ScenariosOf(mode))
        {
            stop.ThrowIfCancellationRequested();
            var plan=new ScenarioPlan(profile,mode,scenario);
            foreach(int index in plan.Visible)
            {
                stop.ThrowIfCancellationRequested();
                if(scenario.Steps[index].PlcItem==tag)
                    uses.Add(new(mode.Id,scenario.Id,index,"plcItem",plan.KindOf(index).ToString()));
            }
        }
        return new(profile.Id,profile.Equipment,tag,source.Address,target.CanonicalAddress,
            profile.Links.Where(link=>link.Signals&&link.Kind=="mc3e").Select(link=>link.Id).ToArray(),uses.ToArray(),conflicts.ToArray())
            {Typed=true,Representation=source.RepresentationName,Points=source.Points,Multiplier=source.Multiplier,ReadOnly=source.ReadOnly};
    }
}
}
