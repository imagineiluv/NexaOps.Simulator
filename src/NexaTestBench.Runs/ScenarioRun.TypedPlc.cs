using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.Runs
{
    public sealed partial class ScenarioRun
    {
        private const int MaximumTypedObservations = 4096;
        private sealed class FieldArrival
        {
            internal FieldArrival(PlcFieldCame came) => Came = came;
            internal PlcFieldCame Came { get; }
            internal bool Taken { get; set; }
        }
        private readonly List<FieldArrival> _typedObservations = new();
        private bool _typedOverflow;

        private void HearField(PlcFieldCame came)
        {
            if (!Plan.Visible.Any(index => Plan.Scenario.Steps[index].PlcItem == came.Field &&
                                          Plan.KindOf(index) == StepKind.Auto)) return;
            _typedObservations.RemoveAll(x => x.Taken);
            if (_typedObservations.Count >= MaximumTypedObservations) { _typedOverflow = true; return; }
            _typedObservations.Add(new FieldArrival(came));
        }

        private async Task<Outcome> HearFieldAsync(int index, Step step)
        {
            LinkItem plc = ItemOf(step);
            string name = step.PlcItem!;
            PlcItemDefinition field = Plan.Profile.PlcItems[name];
            string expected = field.Decode(field.Encode(step.PlcValue!));
            Open(plc);
            long? deadline = DeadlineOf(index);
            FieldArrival? found = null;

            await WaitOrMissAsync(() => (found = Find()) is not null || _typedOverflow || IsLost(plc) || CannotOpen(plc), deadline);
            if (_typedOverflow) throw new Halt("PLC evidence overflow", "Typed PLC observation capacity exceeded; no result can be confirmed.");
            if (IsLost(plc)) throw Broken(plc);
            if (found is null)
            {
                FieldArrival? mismatch = _typedObservations.LastOrDefault(x => !x.Taken && x.Came.Item == plc && x.Came.Field == name);
                return Missed(deadline, CannotOpen(plc) ? $"PLC disconnected.{WhyNot(plc)}" : $"No fresh PLC value '{name}' matched within {WithinOf(index)}.",
                    () => Find(late: true) is FieldArrival late ? LateOf(index, late.Came.Stamp, "Late PLC value", name) with { Checks = Checks(late.Came.Value) } : null)
                    with { Checks = mismatch is null ? Array.Empty<ValueCheck>() : Checks(mismatch.Came.Value) };
            }
            foreach (FieldArrival older in _typedObservations.TakeWhile(x => !ReferenceEquals(x, found)).Where(x => x.Came.Item == plc && x.Came.Field == name))
                older.Taken = true;
            found.Taken = true;
            Outcome outcome = new(StepResult.Pass, found.Came.Stamp) { Checks = Checks(found.Came.Value) };
            if (IsTooEarly(step, found.Came.Stamp, plc)) return OutOfOrder(outcome);
            _floor = (Math.Max(_floor.Stamp, found.Came.Stamp), plc, StepText.NameOf(step, Plan.Profile));
            return outcome;

            FieldArrival? Find(bool late = false) => _typedObservations.FirstOrDefault(x => !x.Taken && x.Came.Item == plc &&
                x.Came.Field == name && x.Came.Value == expected && (late || !(x.Came.Stamp > deadline)));
            ValueCheck[] Checks(string actual) => new[] { new ValueCheck(name, expected, actual, actual == expected ? ValueState.Same : ValueState.Different) };
        }

        private async Task<Outcome> WriteFieldAsync(Step step)
        {
            LinkItem plc = ItemOf(step);
            string name = step.PlcItem!;
            PlcItemDefinition field = Plan.Profile.PlcItems[name];
            string expected = field.Decode(field.Encode(step.PlcValue!));
            await ReachAsync(plc);
            await MakeSureAsync(name);
            if (_stop) throw Stopped();
            long sent = _time.GetTimestamp();
            try
            {
                string actual = await _desk.WriteFieldAsync(plc, name, expected, _over.Token);
                if (actual != expected)
                    throw new Halt("PLC read-back mismatch", $"Typed PLC field '{name}' did not read back exactly. No automatic resend.");
                if (IsLost(plc) || _lost.GetValueOrDefault(plc, long.MinValue) >= sent) throw Broken(plc);
                long stamp = _time.GetTimestamp();
                // A valid peer can respond while the exact read-back is still in flight.
                _floor = (sent, plc, StepText.NameOf(step, Plan.Profile));
                return new(StepResult.Done, stamp) { Checks = new[] { new ValueCheck(name, expected, actual, ValueState.Same) } };
            }
            catch (Exception error) when (error is not Halt)
            {
                throw IsLost(plc) ? Broken(plc) : new Halt("PLC write outcome unknown", $"Typed PLC field '{name}' write/read-back not confirmed. No automatic resend: {error.Message}");
            }
        }
    }
}
