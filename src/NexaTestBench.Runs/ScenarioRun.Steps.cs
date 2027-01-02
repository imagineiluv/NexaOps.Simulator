using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaTestBench.Core;
using NexaTestBench.Links;
using ConnectionState = NexaTestBench.Links.ConnectionState;

namespace NexaTestBench.Runs
{
    public sealed partial class ScenarioRun
    {
        // ---- 시험 대상이 보낸 것을 기다려 판정한다 ----

        private async Task<Outcome> HearMessageAsync(int index, Step step)
        {
            LinkItem item = ItemOf(step);
            if (Plan.Profile.Messages[step.Message!].Kind == "secs") EnsureSecsCapacity();
            SecsOperation? operation=ExpectedSecsOperation(index,step,item);
            Open(item);
            long? deadline = DeadlineOf(index);
            Arrival? found = null;
            await WaitOrMissAsync(() => (found = Find()) is not null || operation?.Error is not null || OperationLost(operation) || IsLost(item) || CannotOpen(item) || (Plan.Profile.Messages[step.Message!].Kind == "secs" && _secsCorrelationOverflow), deadline);
            if (Plan.Profile.Messages[step.Message!].Kind == "secs") EnsureSecsCapacity();
            if (OperationLost(operation)) throw new Halt("연결 끊김", "HSMS connection changed while its exact response was pending. No response confirmed or resent.");
            if (found is null)
            {
                if (IsLost(item)) throw Broken(item);
                string? others = Others();
                Outcome missed = Missed(deadline, CannotOpen(item) ? $"접속하지 않았습니다.{WhyNot(item)}" : operation?.Error ?? $"{WithinOf(index)} 오지 않았습니다.{others}", WhenLate);
                // 구별할 값만 다른 메시지가 왔으면 무엇이 달랐는지 보인다.
                return _inbox.LastOrDefault(arrival => !arrival.Taken && arrival.Item == item && EligibleSecsArrival(arrival,operation) && _messages.IsSameKind(step, arrival.Message)) is Arrival near
                    ? missed with { Checks = _messages.Compare(step, near.Message, mustAskAnswer: false), Content = _messages.ContentOf(step, near.Message) } : missed;
            }

            found.Taken = true;
            if(operation is not null)operation.Consumed=true;
            SecsMessage? question = (found.Message as HsmsMessage)?.Message;
            bool mustAskAnswer = question?.IsPrimary == true && Plan.Visible.Any(later => later > index && IsAnswerTo(later, step));
            IReadOnlyList<ValueCheck> checks = _messages.Compare(step, found.Message, mustAskAnswer);
            Outcome outcome = new(StepResult.Pass, found.Stamp) { Checks = checks, Content = _messages.ContentOf(step, found.Message) };
            if (IsTooEarly(step, found.Stamp, item)) {if(found.Message is HsmsMessage early)ObserveSecs(SecsObservationPhase.Rejected,item,early,index);return OutOfOrder(outcome);}
            _floor = (Math.Max(_floor.Stamp, found.Stamp), item, StepText.NameOf(step, Plan.Profile));
            bool matches=!checks.Any(check=>check.State==ValueState.Different);
            if(found.Message is HsmsMessage received)ObserveSecs(matches?SecsObservationPhase.Accepted:SecsObservationPhase.Rejected,item,received,index);
            if (matches) RecordAcceptedSecsPrimary(index,found);
            return checks.Any(check => check.State == ValueState.Different)
                ? outcome with { Result = StepResult.Fail, Mark = "내용 다름", Why = "받은 내용이 기대한 값과 다릅니다." }
                : outcome;

            Arrival? Find(bool late = false) => _inbox.FirstOrDefault(arrival => !arrival.Taken && arrival.Item == item && EligibleSecsArrival(arrival,operation) && (late || !(arrival.Stamp > deadline)) && _messages.IsExpected(step, arrival.Message));

            Outcome? WhenLate()
            {
                if (Find(late: true) is not Arrival came) return null;
                came.Taken = true;
                if(came.Message is HsmsMessage lateMessage)ObserveSecs(SecsObservationPhase.Late,item,lateMessage,index);
                Outcome late = LateOf(index, came.Stamp, "늦게 옴", "옴") with { Checks = _messages.Compare(step, came.Message, mustAskAnswer: false), Content = _messages.ContentOf(step, came.Message) };
                return late.Checks.Any(check => check.State == ValueState.Different) ? late with { Why = $"{late.Why} 내용도 다름." } : late;
            }

            string? Others() => _inbox.Where(arrival => !arrival.Taken && arrival.Item == item).Select(arrival => arrival.Message.Summary).ToArray() is { Length: > 0 } came
                ? $" 대신 온 메시지: {string.Join(", ", came)}" : null;
        }

        private async Task<Outcome> HearSignalAsync(int index, Step step)
        {
            LinkItem plc = SignalLink!;
            (string signal, bool on) = (step.Signal!, step.On == true);
            Open(plc);
            long? deadline = DeadlineOf(index);
            Edge? found = null;
            // 먼저 와도 되는 신호는 시험을 시작하기 전부터 그 상태여도 된다.
            bool Already() => step.Early && plc.Signals?[signal] == on && _edges.All(edge => edge.Signal != signal);
            await WaitOrMissAsync(() => (found = Find()) is not null || Already() || IsLost(plc) || CannotOpen(plc), deadline);
            if (found is null)
            {
                if (Already()) return new(StepResult.Pass, BaseOf(index));
                if (IsLost(plc)) throw Broken(plc);
                return Missed(deadline, CannotOpen(plc) ? $"접속하지 않았습니다.{WhyNot(plc)}"
                    : $"{WithinOf(index)} 오지 않았습니다.{(plc.Signals?[signal] == on ? $" 앞에서부터 {(on ? "ON" : "OFF")}이라 바뀌는 것을 보지 못했습니다." : string.Empty)}", () => Find(late: true) is Edge came ? LateOf(index, came.Stamp, "늦게 옴", "옴") : null);
            }

            foreach (Edge edge in _edges.TakeWhile(edge => edge != found).Where(edge => edge.Signal == signal)) edge.Taken = true;
            found.Taken = true;
            Outcome outcome = new(StepResult.Pass, found.Stamp);
            if (IsTooEarly(step, found.Stamp, plc)) return OutOfOrder(outcome);
            _floor = (Math.Max(_floor.Stamp, found.Stamp), plc, StepText.NameOf(step, Plan.Profile));
            return outcome;

            Edge? Find(bool late = false) => _edges.FirstOrDefault(edge => !edge.Taken && edge.Signal == signal && edge.On == on && (late || !(edge.Stamp > deadline)));
        }

        /// <summary>연결, 신호, 받은 횟수처럼 메시지 하나로 알 수 없는 것을 본다.</summary>
        private async Task<Outcome> SeeAsync(int index, Step step, Sight see)
        {
            LinkItem? open = see.Open is null ? null : ItemOf(see.Open), closed = see.Closed is null ? null : ItemOf(see.Closed), plc = see.Signals.Any() ? SignalLink : null;
            if (open is not null) Reopen(open);
            if (plc is not null) Open(plc);
            LinkItem[] carriers = see.Count.Where(count => Plan.Profile.Messages[count.Message].Kind == "json")
                .SelectMany(count => Plan.CountedAs(count.Message, count.Times)).Select(ItemOf).Distinct().ToArray();
            foreach (LinkItem carrier in carriers.Where(carrier => !_met.Contains(carrier))) await ReachAsync(carrier);
            long from = BaseOf(index);
            long? deadline = DeadlineOf(index);
            bool cut = false;

            bool IsOpen() => open is null || open.Status.State == ConnectionState.Connected;
            bool IsClosed() => closed is null || closed.Status.State != ConnectionState.Connected || _lost.GetValueOrDefault(closed, long.MinValue) >= _floor.Stamp;
            bool IsSet() => plc is null || (plc.Signals is { } levels && see.On.All(signal => levels[signal]) && see.Off.All(signal => !levels[signal]) && see.Read.All(_reads.ContainsKey));
            bool IsMet() => IsOpen() && IsClosed() && IsSet();

            bool met = await WaitOrMissAsync(() => IsMet() || (open is not null && CannotOpen(open)) || (cut = plc is not null && (IsLost(plc) || CannotOpen(plc))), deadline) && IsMet();
            if (!met && cut && plc != open) throw Broken(plc!);

            long stamp = LastStamp();
            ValueCheck[] checks = Checks();
            if (!met || stamp > deadline)
            {
                string within = WithinOf(index);
                Outcome missed = !IsOpen() || open is not null && stamp > deadline
                    ? Missed(deadline, open is not null && CannotOpen(open) ? $"접속하지 않았습니다.{WhyNot(open)}" : $"{within} 접속하지 않았습니다.", WhenLate("늦게 접속", "접속"))
                    : !IsClosed() ? Missed(deadline, $"{within} 연결을 끊지 않았습니다.", WhenLate("늦게 끊김", "연결 끊김")) with { Mark = "끊기지 않음" }
                    : see.On.Concat(see.Off).Any(signal => Level(signal).State == ValueState.Different) ? Missed(deadline, $"{within} 신호가 기대한 값이 되지 않았습니다.", WhenLate("늦게 바뀜", "기대한 값이 됨")) with { Mark = "신호 다름" }
                    : Missed(deadline, $"{within} 신호를 읽지 않았습니다.", WhenLate("늦게 읽음", "읽음")) with { Mark = "읽지 않음" };
                return missed with { Checks = checks };
            }

            if (see.For is not double watch) return new(StepResult.Pass, stamp) { Checks = checks };
            // 중계 서버와 끊긴 동안에는 시험 대상이 보내도 받지 못한다. 받지 않은 것을 맞다고 하지 않는다.
            LinkItem? Deaf() => carriers.FirstOrDefault(carrier => carrier.Setup.Role == LinkRole.Join && IsLost(carrier));
            bool IsOver() => see.Count.Any(count => CountOf(count) > count.Times);
            long end = After(carriers.Select(carrier => _connected.GetValueOrDefault(carrier, stamp)).Append(stamp).Max(), Bcl.Seconds(watch));
            bool over = await UntilAsync(() => IsOver() || Deaf() is not null, end) && IsOver();
            if (!over && Deaf() is LinkItem lost) throw Broken(lost);
            ValueCheck[] counts = see.Count.Select(count => (count, came: CountOf(count))).Select(item =>
                new ValueCheck($"받은 {item.count.Message}", $"{item.count.Times}건", $"{item.came}건", item.came == item.count.Times ? ValueState.Same : ValueState.Different)).ToArray();
            Outcome outcome = new(StepResult.Pass, over ? _time.GetTimestamp() : end) { Checks = checks.Concat(counts).ToArray() };
            return counts.All(count => count.State == ValueState.Same) ? outcome
                : outcome with { Result = StepResult.Fail, Mark = "횟수 다름", Why = over ? "정해진 횟수보다 많이 받았습니다." : $"{watch:0.###}초 동안 지켜봤지만 받은 횟수가 다릅니다." };

            // 언제 맞았는지는 마지막으로 맞은 일의 시각으로 정한다.
            long LastStamp() => new[]
            {
                from,
                open is null ? from : _connected.GetValueOrDefault(open, from),
                closed is null ? from : _lost.GetValueOrDefault(closed, from),
            }.Concat(see.On.Concat(see.Off).Select(signal => _changes.GetValueOrDefault(signal, from))).Concat(see.Read.Select(signal => _reads.GetValueOrDefault(signal, from))).Max();

            ValueCheck[] Checks() => see.On.Concat(see.Off).Select(Level).Concat(see.Read.Select(Reading)).ToArray();

            Func<Outcome?> WhenLate(string mark, string what) => () => IsMet() ? LateOf(index, LastStamp(), mark, what) with { Checks = Checks() } : null;

            ValueCheck Level(string signal)
            {
                bool expected = see.On.Contains(signal);
                string actual = plc!.Signals is { } levels ? levels[signal] ? "ON" : "OFF" : "읽지 못함";
                return new(NameOf(signal), expected ? "ON" : "OFF", actual, actual == (expected ? "ON" : "OFF") ? ValueState.Same : ValueState.Different);
            }

            ValueCheck Reading(string signal) => new(NameOf(signal), "읽음", _reads.ContainsKey(signal) ? "읽음" : "읽지 않음", _reads.ContainsKey(signal) ? ValueState.Same : ValueState.Different);
        }

        /// <summary>테스터가 켠 신호를 끄고, 앞에서 켜진 신호가 설비 것까지 모두 꺼졌는지 본다.</summary>
        private async Task<Outcome> CheckOffAsync(int index, Step step)
        {
            await PaceAsync(index);
            long from = _time.GetTimestamp();
            await TurnOffAsync();
            string[] signals = SignalsOnBefore(index).ToArray();
            LinkItem plc = SignalLink!;
            long? deadline = DeadlineOf(index, from);
            bool off = await WaitOrMissAsync(() => IsLost(plc) || AreOff(), deadline);
            if (IsLost(plc)) throw Broken(plc);
            return off ? new(StepResult.Pass, LastStamp()) { From = from, Checks = Checks() }
                : Missed(deadline, $"{WithinOf(index)} 모두 꺼지지 않았습니다.", () => AreOff() ? LateOf(index, LastStamp(), "늦게 꺼짐", "모두 OFF", from) with { Checks = Checks() } : null) with { Mark = "신호 다름", Checks = Checks() };

            bool AreOff() => plc.Signals is { } levels && signals.All(signal => !levels[signal]);
            long LastStamp() => Math.Max(from, signals.Select(signal => _changes.GetValueOrDefault(signal, from)).DefaultIfEmpty(from).Max());
            ValueCheck[] Checks() => signals.Select(signal => new ValueCheck(NameOf(signal), "OFF", plc.Signals![signal] ? "ON" : "OFF", plc.Signals[signal] ? ValueState.Different : ValueState.Same)).ToArray();
        }

        // ---- 사람에게 묻는다 ----

        private async Task<Outcome> AskAsync(int index, Step step)
        {
            if (step.Off) await TurnOffAsync();
            if (Alone is not null)
            {
                // 사람이 보는 동안 시험 대상이 할 일을 하도록 예시만큼 사이를 둔다.
                await PaceAsync(index);
                TakeIfCame(step);
                return new(StepResult.Unchecked, _time.GetTimestamp()) { Mark = "확인 못 함", Why = "확인할 사람 없이 시험했습니다. OK로 세지 않습니다. 창에서 다시 시험해 확인하세요." };
            }

            Ask(RunPrompt.Answer);
            await UntilAsync(() => _given is Reply);
            TakeIfCame(step);
            (StepResult result, string? note) = (Reply)_given!;
            Outcome outcome = new(result, _time.GetTimestamp()) { Note = note };
            return result switch
            {
                StepResult.Fail => outcome with { Mark = "다름", Why = "사람이 다르다고 판정했습니다.", Note = note ?? "내용을 적지 않음" },
                StepResult.Unchecked => outcome with { Mark = "확인 못 함", Why = "OK로 세지 않습니다. 다시 시험해 확인하세요." },
                _ => outcome,
            };
        }

        /// <param name="deadline">테스터가 보낼 때의 제한 시간. 넘기면 설비가 먼저 멈춘 뒤라 보내지 않는다.</param>
        private async Task AskFinishAsync(long? deadline = null)
        {
            if (Alone is not null) throw new Halt("답할 사람 없음", $"적힌 일을 마쳤는지 답할 사람이 없어 시험을 중단했습니다. {NotCounted}");
            Ask(RunPrompt.Finish);
            if (!await UntilAsync(() => _given is RunPrompt.Finish, deadline))
                throw new Halt("답이 늦음", $"{Plan.LimitOf(Position!.Value)!.Seconds:0.###}초 안에 마쳤다는 답이 없어 보내지 않고 시험을 중단했습니다. {NotCounted}");
        }

        // ---- 테스터가 맡은 쪽의 일을 한다 ----

        private async Task<Outcome> PerformAsync(int index, Step step)
        {
            if (Todo is not null && !PassesOn(index) && step.Do?.For(Plan.Mode) is not null)
            {
                await AskFinishAsync(DeadlineOf(index));
                Ask(RunPrompt.None);
            }
            else await PaceAsync(index);

            long stamp = _time.GetTimestamp();
            if (step.Off)
            {
                await TurnOffAsync();
            }
            else if (step.Message is not null && Plan.KindOf(index) == StepKind.Send && ScenarioPlan.LinksOf(Plan.Profile, Plan.Mode, step).Count > 0)
            {
                return await SendMessageAsync(index, step);
            }
            else if (step.PlcItem is not null)
            {
                return await WriteFieldAsync(step);
            }
            else if (step.Signal is not null)
            {
                await ReachAsync(SignalLink!);
                stamp = await WriteAsync(step.Signal, step.On == true);
                _floor = (stamp, SignalLink, StepText.NameOf(step, Plan.Profile));
            }
            else if (step.See is Sight see)
            {
                if (see.Closed is not null)
                {
                    _desk.Disconnect(ItemOf(see.Closed));
                    _lost[ItemOf(see.Closed)] = stamp;
                    SecsConnectionLeft(ItemOf(see.Closed));
                }

                if (see.Open is not null)
                {
                    Reopen(ItemOf(see.Open));
                    await ReachAsync(ItemOf(see.Open));
                }

                if (see.Signals.Any()) await ReachAsync(SignalLink!);
                // 시험 대상이 시작할 수 있게 만드는 상태라, 신호를 끄는 단계에서 되돌리지 않는다.
                foreach (string signal in see.On) await WriteAsync(signal, on: true, keep: false);
                foreach (string signal in see.Off) await WriteAsync(signal, on: false);
            }

            return new(StepResult.Done, stamp);
        }

        private async Task<Outcome> SendMessageAsync(int index, Step step)
        {
            LinkItem item = ItemOf(step);
            await ReachAsync(item);
            SecsMessage? question = null;
            HsmsMessage? acceptedQuestion=null;
            bool isSecs = Plan.Profile.Messages[step.Message!].Kind == "secs";
            if(isSecs)EnsureSecsCapacity();
            if (isSecs && SecsName.Of(step.Message!).Function % 2 == 0)
            {
                acceptedQuestion = AcceptedQuestionFor(index, step, item) ?? throw new Halt("보내지 못함", $"답할 메시지를 받지 않아 {Korean.Josa(step.Message!, "을", "를")} 보내지 못했습니다. {NotCounted}");
                question=acceptedQuestion.Message;
            }

            bool wantsAnswer = isSecs && question is null && Plan.Visible.Any(later => later > index && IsAnswerTo(later, step));
            LinkMessage message = _messages.Build(step, question, wantsAnswer);
            await MakeSureAsync(Korean.Josa(step.Message!, "을", "를"));
            long stamp = _time.GetTimestamp();
            SecsOperation? operation=null;
            if(message is HsmsMessage hsms)
            {
                if(wantsAnswer)_sentSecsOperations[index]=operation=BeginSecsOperation(item,stamp);
                message=hsms with { SessionEpoch=acceptedQuestion?.SessionEpoch,OperationId=operation?.Id };
            }
            var sendingSecs=message as HsmsMessage;
            if(sendingSecs!=null)ObserveSecs(SecsObservationPhase.SendRequested,item,sendingSecs,index,headerKnown:acceptedQuestion!=null);
            Task sending = _desk.SendAsync(item, message, _over.Token);
            // 답을 요청한 SECS 메시지는 답이 올 때까지 끝나지 않는다. 답은 받은 메시지로도 오므로 여기서 기다리지 않는다.
            if (operation is not null) _ = WatchAsync(sending, operation,index,sendingSecs!);
            else
            {
                try
                {
                    await sending;
                    if(sendingSecs!=null)ObserveSecs(SecsObservationPhase.LocalSendCompleted,item,sendingSecs,index,headerKnown:acceptedQuestion!=null);
                }
                catch (Exception error) when (error is not Halt)
                {
                    if(sendingSecs!=null)ObserveSecs(SecsObservationPhase.SendOutcomeUnknown,item,sendingSecs,index,headerKnown:acceptedQuestion!=null);
                    throw IsLost(item) ? Broken(item) : new Halt("보내지 못함", $"메시지를 보내지 못해 시험을 중단했습니다. {NotCounted} {error.Message}");
                }
            }

            _floor = (stamp, item, StepText.NameOf(step, Plan.Profile));
            return new(StepResult.Done, stamp) { Content = _messages.ContentOf(step, message) };
        }

        private async Task WatchAsync(Task sending, SecsOperation operation,int index,HsmsMessage message)
        {
            try
            {
                await sending;
                ObserveSecs(SecsObservationPhase.LocalSendCompleted,operation.Item,message,index,headerKnown:false);
            }
            catch (OperationCanceledException) when (_over.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                ObserveSecs(SecsObservationPhase.SendOutcomeUnknown,operation.Item,message,index,headerKnown:false);
                operation.Error = error is NexaGEM.Abstractions.Exceptions.SecsTimeoutException ? "T3 시간 안에 답하지 않았습니다." : $"보낸 메시지에 답하지 않았습니다. {error.Message}";
                Wake();
            }
        }


        /// <summary>시나리오가 받기로 했거나 답하기로 한 메시지인지 본다. 일부러 답하지 않는 시나리오도 있어, 이런 메시지에는 저절로 답하지 않는다.</summary>
        private bool IsAwaited(LinkItem item, LinkMessage message) => Plan.Visible.Any(index =>
        {
            Step step = Plan.Scenario.Steps[index];
            if (step.Message is null || !ScenarioPlan.LinksOf(Plan.Profile, Plan.Mode, step).Contains(item.Setup.Link)) return false;
            if (!ScenarioPlan.Sends(step, Plan.Mode)) return _messages.IsExpected(step, message);
            // 받는 단계 없이 답만 적은 시나리오면 그 요청은 모두 시나리오가 답한다.
            return message is HsmsMessage { Message: var secs } && Plan.Profile.Messages[step.Message].Kind == "secs" && SecsName.Of(step.Message) == (secs.Stream, (byte)(secs.Function + 1)) &&
                !Plan.Visible.Any(other => other < index && IsAnswerTo(step, Plan.Scenario.Steps[other]));
        });

        /// <summary>나중 단계가 이 SECS 메시지의 답인지 본다.</summary>
        private bool IsAnswerTo(int later, Step asked) => IsAnswerTo(Plan.Scenario.Steps[later], asked);

        private bool IsAnswerTo(Step step, Step asked)
        {
            if (step.Message is null || asked.Message is null || Plan.Profile.Messages[step.Message].Kind != "secs" || Plan.Profile.Messages[asked.Message].Kind != "secs") return false;
            (byte stream, byte function) = SecsName.Of(asked.Message);
            return step.Reply && !asked.Reply && SecsName.Of(step.Message) == (stream, function + 1) &&
                step.From==asked.To && step.To==asked.From &&
                ScenarioPlan.LinksOf(Plan.Profile,Plan.Mode,step).Any(link=>ScenarioPlan.LinksOf(Plan.Profile,Plan.Mode,asked).Contains(link));
        }

        private async Task<Outcome> PassTimeAsync(int index)
        {
            long stamp = _time.GetTimestamp();
            // 다음 일을 테스터가 하면 여기서 기다린다. 시험 대상이나 사람이 하면 바로 넘어가 그 일을 기다린다.
            if (NextOf(index) is int next && Plan.KindOf(next) is not (StepKind.Auto or StepKind.Manual))
                await UntilAsync(() => false, After(stamp, GapOf(index, next)));
            return new(StepResult.Done, stamp);
        }

        private async Task<Outcome> ShowAsync(int index, Step step)
        {
            if (step.Do?.For(Plan.Mode) is null) await PaceAsync(index);
            else if (!PassesOn(index)) await AskFinishAsync();

            TakeIfCame(step);
            return new(StepResult.Done, _time.GetTimestamp());
        }

        /// <summary>판정하지 않는 단계의 메시지가 이미 왔으면, 뒤 단계가 그것을 기다리던 것으로 잘못 보지 않게 치운다.</summary>
        private void TakeIfCame(Step step)
        {
            if (step.Message is null || ScenarioPlan.LinksOf(Plan.Profile, Plan.Mode, step).FirstOrDefault() is not ProfileLink link) return;
            if (_inbox.FirstOrDefault(arrival => !arrival.Taken && arrival.Item.Setup.Link == link && _messages.IsExpected(step, arrival.Message)) is Arrival came) came.Taken = true;
        }

        /// <summary>프로필의 예시 시각만큼 사이를 둔다.</summary>
        private async Task PaceAsync(int index)
        {
            if (PreviousOf(index) is not int before) return;
            long stamp = _stamps[before];
            await UntilAsync(() => false, After(stamp, GapOf(before, index)));
        }

        private TimeSpan GapOf(int before, int index) => Bcl.Seconds(Math.Max(0, Plan.Scenario.Steps[index].Time - Plan.Scenario.Steps[before].Time));

        private void Reopen(LinkItem item)
        {
            if (item.Status.State == ConnectionState.Connected) return;
            _met.Remove(item);
            if (!item.Status.IsOpen) _desk.Connect(item);
        }

        /// <summary>신호를 바꾸고 바꾸기 시작한 때를 돌려준다.</summary>
        private async Task<long> WriteAsync(string signal, bool on, bool keep = true)
        {
            LinkItem plc = SignalLink!;
            // 켜 둔 신호를 끄는 것은 비상일 때도 막지 않는다.
            if (on) await MakeSureAsync($"{signal} 신호를");
            long stamp = _time.GetTimestamp();
            // 보내는 도중에 멈추면 켜졌는지 알 수 없다. 켜기 전에 적고, OFF를 확인한 뒤에 지운다.
            if (on && keep && !_on.Contains(signal)) _on.Add(signal);
            bool done;
            try
            {
                done = await SignalWriter.WriteAsync(_desk, plc, signal, on);
            }
            catch (Exception error)
            {
                throw IsLost(plc) ? Broken(plc) : new Halt("쓰지 못함", $"{signal} 신호를 바꾸지 못해 시험을 중단했습니다. {NotCounted} {error.Message}");
            }

            if (!done)
            {
                throw on
                    ? new Halt("아직 OFF", $"{signal} 신호를 켰지만 다시 읽으니 아직 OFF라 시험을 중단했습니다. {NotCounted}")
                    : new Halt("아직 ON", $"{signal} 신호를 껐지만 다시 읽으니 아직 ON이라 시험을 중단했습니다. {NotCounted}");
            }

        if (ValueChanged != null && SafeWatchName(signal))
            ValueChanged(Position,"tag." + signal,"confirmed-write",null,on ? 1 : 0);
            if (!on) _on.Remove(signal);
            return stamp;
        }

        /// <summary>실제 설비에 보내기 직전에 PLC의 안전 신호를 다시 읽는다. 하나라도 ON이 아니거나 읽지 못하면 보내지 않고 시험을 중단한다.</summary>
        /// <remarks>앞 단계에서 본 값과 정한 간격으로 읽어 둔 값은 그사이에 바뀌었을 수 있어 쓰지 않는다.</remarks>
        private async Task MakeSureAsync(string what)
        {
            if (Plan.Mode.Caution is null || SignalLink is not LinkItem plc) return;
            await ReachAsync(plc);
            var off = new List<string>();
            foreach (string signal in Plan.Profile.SafetyOn)
            {
                try
                {
                    if (!await _desk.ReadAsync(plc, signal, _over.Token)) off.Add(NameOf(signal));
                }
                catch (Exception error)
                {
                    throw IsLost(plc) ? Broken(plc) : new Halt("안전 확인 못 함", $"{signal} 신호를 읽지 못해 {what} 보내지 않고 시험을 중단했습니다. {NotCounted} {error.Message}");
                }
            }

            // 읽는 동안 사람이 중지했거나 연결이 끊겼을 수 있다.
            if (_stop) throw Stopped();
            if (IsLost(plc)) throw Broken(plc);
            if (off.Count > 0) throw new Halt("보내지 않음", $"{string.Join(", ", off)} 신호가 OFF라 {what} 보내지 않고 시험을 중단했습니다. {NotCounted}");
        }

        private async Task TurnOffAsync()
        {
            if (_on.Count == 0) return;
            await ReachAsync(SignalLink!);
            foreach (string signal in _on.ToArray()) await WriteAsync(signal, on: false);
        }

        // ---- 판정에 쓰는 작은 것 ----

        /// <summary>조건이 맞으면 true. 제한 시간이 없으면 사람이 오지 않음으로 적을 수 있다.</summary>
        private async Task<bool> WaitOrMissAsync(Func<bool> met, long? deadline)
        {
            if (deadline is null) Ask(RunPrompt.Miss);
            bool came = await UntilAsync(() => met() || _given is RunPrompt.Miss, deadline, Grace) && met();
            if (!came && Alone is not null && IsTimedFromPerson(Position!.Value))
                throw new Halt("답할 사람 없음", $"사람이 확인한 때부터 제한 시간을 재는 단계입니다. 확인할 사람이 없어 늦었는지 알 수 없으므로 시험을 중단했습니다. {NotCounted}");
            return came;
        }

        /// <param name="whenLate">제한 시간이 지난 뒤에라도 왔는지 본다. 접속하지 못한 것처럼 시간이 남았는데 그만둔 단계에는 쓰지 않는다.</param>
        private Outcome Missed(long? deadline, string why, Func<Outcome?>? whenLate = null) => new(StepResult.Fail, deadline ?? _time.GetTimestamp())
        {
            Missed = true, Mark = "오지 않음", Why = _given is RunPrompt.Miss ? "사람이 오지 않음으로 기록했습니다." : why,
            WhenLate = _time.GetTimestamp() >= deadline ? whenLate : null,
        };

        /// <summary>제한 시간을 넘겨 온 것. NG는 그대로이고, 온 때와 제한 시간을 적는다.</summary>
        /// <param name="from">제한 시간을 다른 때부터 쟀으면 그때.</param>
        private Outcome LateOf(int index, long stamp, string mark, string what, long? from = null)
        {
            (double used, double limit) = (Seconds(from ?? BaseOf(index), stamp), Plan.LimitOf(index)!.Seconds);
            // 조금 늦은 것을 한 자리로 줄이면 제한 시간 안에 온 것처럼 보인다.
            string time = used.ToString(Math.Round(used, 1) > limit ? "0.0" : Math.Round(used, 2) > limit ? "0.00" : "0.000", CultureInfo.InvariantCulture);
            return new(StepResult.Fail, stamp) { Late = true, From = from, Mark = mark, Why = $"{time}초에 {what}. 제한 {limit.ToString("0.###", CultureInfo.InvariantCulture)}초 넘김." };
        }

        private string WithinOf(int index) => Plan.LimitOf(index) is StepLimit limit ? $"{limit.Seconds:0.###}초 안에" : "시험하는 동안";

        private bool IsTooEarly(Step step, long stamp, LinkItem item) => !step.Early && stamp < _floor.Stamp && (_floor.Item == item || stamp < After(_floor.Stamp, -(Blur + LagOf(_floor.Item))));

        /// <summary>정한 간격으로 읽는 신호는 실제로 바뀐 때보다 늦게 안다.</summary>
        private static TimeSpan LagOf(LinkItem? item) =>
            item is { Setup: { Role: LinkRole.Dial, Link: { Signals: true } } setup } ? Bcl.Seconds(2 * (setup.Options.FirstOrDefault(option => option.Name == LinkOptionNames.Poll)?.Number ?? 0.1)) : TimeSpan.Zero;

        private Outcome OutOfOrder(Outcome outcome) => outcome with { Result = StepResult.Fail, Mark = "순서 다름", Why = $"앞 단계 {_floor.Name}보다 먼저 왔습니다." };

        private int CountOf((string Message, int Times) count)
        {
            string message = count.Message;
            MessageDefinition definition = Plan.Profile.Messages[message];
            (Step Step, LinkItem Item)[] coming = definition.Kind == "json" ? Plan.CountedAs(message, count.Times).Select(step => (step, ItemOf(step))).Select(item => ((Step Step, LinkItem Item))item).ToArray() : Array.Empty<(Step Step, LinkItem Item)>();
            return _inbox.Count(arrival => arrival.Message switch
            {
                FrameMessage frame => frame.Frame.IsRequest && frame.Frame.Name == message,
                HsmsMessage secs => definition.Kind == "secs" && SecsName.Of(message) == (secs.Message.Stream, secs.Message.Function),
                JsonMessage json => coming.Any(each => each.Item == arrival.Item && _messages.IsCounted(each.Step, json)),
                _ => false,
            });
        }

        /// <summary>앞 단계에서 켜고 아직 끄지 않은 신호. 설비가 켠 것도 넣는다.</summary>
        private IEnumerable<string> SignalsOnBefore(int index)
        {
            var on = new List<string>();
            foreach (Step step in Plan.Visible.Where(before => before < index).Select(before => Plan.Scenario.Steps[before]))
            {
                if (step.Off) on.Clear();
                if (step.Signal is null) continue;
                on.Remove(step.Signal);
                if (step.On == true) on.Add(step.Signal);
            }

            return on;
        }

        private string NameOf(string signal) => $"{signal} {Plan.Profile.Signals[signal]}";
    }
}
