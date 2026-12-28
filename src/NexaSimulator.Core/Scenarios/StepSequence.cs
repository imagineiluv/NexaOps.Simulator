using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaFramework.Workflow.Runtime;
using NexaGEM.Abstractions;
using NexaGEM.Abstractions.Exceptions;
using NexaOps.Common;
using NexaSimulator.Secs;

namespace NexaSimulator.Scenarios
{
    public enum StepState
    {
        Running,
        Done,
        Failed,
    }

    /// <summary>단계 하나가 시작했거나 끝났다.</summary>
    public sealed class StepProgress
    {
        internal StepProgress(SecsStep step, string number, long round, StepState state, string text, string shortText, string? link, TimeSpan elapsed, bool? matched = null)
        {
            Matched = matched;
            Step = step;
            Number = number;
            Round = round;
            State = state;
            Text = text;
            ShortText = shortText;
            Link = link;
            Elapsed = elapsed;
        }

        public SecsStep Step { get; }

        /// <summary>조건 단계가 맞았는지. 아직 보지 않았거나 다른 단계면 null.</summary>
        public bool? Matched { get; }

        /// <summary>단계 번호. 되풀이나 조건 안의 단계는 "3-2".</summary>
        public string Number { get; }

        /// <summary>맨 바깥 단계인지(되풀이나 조건 안이 아닌지).</summary>
        public bool IsOutermost => Number.IndexOf('-') < 0;

        /// <summary>몇 번째 되풀이인지. 되풀이 안이 아니면 0. 되풀이 단계 자신은 지금 도는 번호.</summary>
        public long Round { get; }

        public StepState State { get; }

        /// <summary>한 일이나 실패한 까닭. 시작할 때는 비어 있다.</summary>
        public string Text { get; }

        /// <summary>화면의 결과 칸에 보일 짧은 글. 시작할 때는 비어 있다.</summary>
        public string ShortText { get; }

        /// <summary>쓴 연결의 이름. 연결을 쓰지 않는 단계면 null.</summary>
        public string? Link { get; }

        /// <summary>이 단계를 시작한 뒤 지난 시간.</summary>
        public TimeSpan Elapsed { get; }

        /// <summary>몇 번째 단계인지. 예: "3-2번째 단계(send S6F11_LotStarted)".</summary>
        public string Where => Number + "번째 단계(" + Step.DisplayName + ")";
    }

    /// <summary>
    /// 단계 목록을 차례로 한다. 한 단계가 실패하면 거기서 끝난다. 기대 시험과 시나리오가 같이 쓴다.
    /// </summary>
    /// <remarks>
    /// 부른 곳의 실행 맥락에서 이어 돈다(ConfigureAwait(false)를 쓰지 않는다). 화면에서 부르면 SMD를 화면 스레드에서만 만진다.
    /// </remarks>
    public sealed class StepSequence
    {
        internal static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

        /// <summary>답할 것을 기억하는 받은 메시지의 수.</summary>
        private const int MaxClaims = 100;

        private readonly object _gate = new object();
        private readonly IReadOnlyList<SecsStep> _steps;
        private readonly Func<SecsStep, IStepLink> _link;
        private readonly Action<StepProgress> _tell;

        // 연결마다, 앞의 receive가 맞춘 메시지의 번호. 그 뒤에 받은 것 가운데서 다음 receive를 찾는다.
        private readonly Dictionary<IStepLink, long> _cursors = new Dictionary<IStepLink, long>();

        // 도는 자리. 뒤로 갈수록 안쪽 묶음이다.
        private readonly List<Frame> _frames = new List<Frame>();

        // receive가 맞춘 메시지와 그 단계. 답을 고를 때(AnswerFor) 단계가 이미 지나갔어도 찾을 수 있게 둔다.
        private readonly Dictionary<(IStepLink, long), (SecsStep Step, long Round, Item? Body)> _preparedAnswers = new Dictionary<(IStepLink, long), (SecsStep, long, Item?)>();
        private readonly List<Claim> _claims = new List<Claim>();

        // 이름으로 받은 메시지의 본문. 보낼 값의 {received:메시지/항목}이 여기서 온다.
        private ReceivedBodies _received = ReceivedBodies.None;
        private bool _entered;

        /// <param name="steps">검사를 마친 단계.</param>
        /// <param name="link">단계가 쓸 연결.</param>
        /// <param name="tell">단계가 시작하거나 끝날 때 부른다.</param>
        public StepSequence(IReadOnlyList<SecsStep> steps, Func<SecsStep, IStepLink> link, Action<StepProgress> tell)
        {
            _steps = steps ?? throw new ArgumentNullException(nameof(steps));
            _link = link ?? throw new ArgumentNullException(nameof(link));
            _tell = tell ?? throw new ArgumentNullException(nameof(tell));
        }

        /// <summary>지금 하는 단계. 멈췄을 때 어디서 멈췄는지 적는 데 쓴다.</summary>
        public StepProgress? Current { get; private set; }

        /// <summary>이 연결에서 <paramref name="number"/>번 뒤에 받은 것부터 본다. 정하지 않으면 기억하는 것을 모두 본다.</summary>
        public void StartAfter(IStepLink link, long number)
        {
            lock (_gate) _cursors[link] = number;
        }

        /// <summary>모든 단계를 끝내면 참, 하나가 실패하면 거짓. 멈추면 <see cref="OperationCanceledException"/>.</summary>
        public async Task<bool> RunAsync(CancellationToken stop)
        {
            try
            {
                stop.ThrowIfCancellationRequested();
                return _steps.Count == 0 || await RunGraphAsync(new SecsWorkflow(_steps), 0, stop);
            }
            finally
            {
                IsOver = true;
            }
        }

        /// <summary>다 돌았는지(실패하거나 멈춘 것도).</summary>
        internal bool IsOver { get; private set; }

        /// <summary>
        /// 받은 요청에 답할 단계가 있으면 그 답(receive의 answer). 없으면 null이고, 평소처럼 자동 응답이 답한다.
        /// 아직 그 단계에 이르지 않았어도 다음에 이 메시지를 맞출 receive의 답을 쓴다.
        /// </summary>
        public SecsMessage? AnswerFor(IStepLink link, SecsMessage request)
        {
            long number = 0;
            SecsStep? step = null;
            long round = 0;
            ReceivedBodies received;
            lock (_gate)
            {
                number = link.Received.NumberOf(request);
                var claim = _claims.LastOrDefault(c => ReferenceEquals(c.Link, link) && c.Number == number);
                if (claim != null)
                {
                    (step, round, received) = (claim.Step, claim.Round, claim.Received);
                }
                else
                {
                    received = _received;
                    // 조건을 미리 볼 때 쓰는 값. 앞으로 새로 받을 메시지의 옛 값으로는 보지 않는다.
                    var sure = _received;
                    var sending = _frames.LastOrDefault()?.Sending;
                    _cursors.TryGetValue(link, out var cursor);
                    foreach (var (next, at) in Upcoming(group => Holds(group, sure)))
                    {
                        if (next.IsSend)
                        {
                            sure = sure.Without(next.Reply);
                            // 답을 받자마자 온 요청이다. 보내기 단계가 그 답을 아직 적지 않았어도 값으로 쓴다.
                            if (sending is { } sent && ReferenceEquals(sent.Step, next) && ReplyTo(sent, link, number) is { } arrived)
                            {
                                sure = sure.With(sent.Link.Smd, next.Reply!, arrived.Entry.Body?.Item);
                                received = received.With(sent.Link.Smd, next.Reply!, arrived.Entry.Body?.Item);
                            }

                            sending = null;
                        }

                        if (!next.IsReceive) continue;
                        sure = sure.Without(next.Receive);
                        if (!ReferenceEquals(_link(next), link)) continue;
                        if (Matches(link.Smd, next.Receive!, request.Stream, request.Function, request.Root, next.Values).Same)
                        {
                            (step, round) = (next, at);
                            received = received.With(link.Smd, next.Receive!, request.Root);
                            break;
                        }

                        // 이 요청보다 먼저 왔지만 아직 그 단계에 이르지 않은 메시지의 값도 답에 쓸 수 있다.
                        var earlier = link.Received.After(cursor).FirstOrDefault(m => m.Number < number && Matches(link.Smd, next.Receive!, m.Entry.Stream, m.Entry.Function, m.Entry.Body?.Item, next.Values).Same);
                        if (earlier is null) continue;
                        cursor = earlier.Number;
                        received = received.With(link.Smd, next.Receive!, earlier.Entry.Body?.Item);
                        sure = sure.With(link.Smd, next.Receive!, earlier.Entry.Body?.Item);
                    }
                }
            }

            var reply = step is null ? null : Answer(link, step, round, received, request);
            if (step != null && reply != null && number > 0)
            {
                lock (_gate)
                {
                    if (_preparedAnswers.Count >= MaxClaims) _preparedAnswers.Remove(_preparedAnswers.Keys.First());
                    _preparedAnswers[(link, number)] = (step, round, reply.Root);
                }
            }
            return reply;
        }

        /// <summary>돌기 전에, 이 메시지는 첫 단계(receive)가 맞춘 것으로 적어 둔다. 메시지를 받아 시작하는 시나리오가 쓴다.</summary>
        internal void ClaimFirst(IStepLink link, ReceivedMessage message)
        {
            lock (_gate) _claims.Add(new Claim(link, message.Number, _steps[0], 0, _received.With(link.Smd, _steps[0].Receive!, message.Entry.Body?.Item)));
        }

        /// <summary>메시지가 적어 둔 것(SxFy 또는 SMD의 이름)과 맞는지. 이름이면 그 정의와 형식이(시키면 값도) 맞아야 한다.</summary>
        internal static (bool Same, bool SameSxFy, string Differences) Matches(SmdFile smd, string expected, byte stream, byte function, Item? body, bool values)
        {
            if (SecsStep.TrySxFy(expected, out var s, out var f)) return (s == stream && f == function, s == stream && f == function, string.Empty);
            var definition = StepChecker.Find(smd, expected);
            if (definition is null || definition.Stream != stream || definition.Function != function) return (false, false, string.Empty);
            var differences = SmdCheck.Compare(body, definition.Body, values);
            return (differences.Count == 0, true, string.Join(" / ", differences));
        }

        private static SecsMessage? Answer(IStepLink link, SecsStep step, long round, ReceivedBodies received, SecsMessage request)
        {
            if (string.IsNullOrWhiteSpace(step.Answer)) return null;
            var definition = StepChecker.Find(link.Smd, step.Answer!);
            if (definition is null) return null;
            return definition.Function == 0 ? request.CreateAbort() : request.CreateReply(StepValues.Apply(definition, step.Set, round, received, true).Body?.ToItem(sending: true));
        }

        internal WorkflowRunResult? LastRun { get; private set; }

        private async Task<bool> RunGraphAsync(SecsWorkflow graph, long rounds, CancellationToken cancellation)
        {
            var frame = new Frame(graph.Steps, rounds);
            bool outermost;
            lock (_gate)
            {
                outermost = _frames.Count == 0;
                _frames.Add(frame);
                _entered = true;
            }

            try
            {
                var result = await graph.RunAsync(ExecuteStepAsync, cancellation);
                if (outermost) LastRun = result;
                cancellation.ThrowIfCancellationRequested();
                if (result.Status == WorkflowRunStatus.Succeeded) return true;
                if (Current?.State == StepState.Failed) return false;
                throw new InvalidOperationException(result.Fault?.Message ?? "워크플로우 실행 실패 · " + result.Status);
            }
            finally
            {
                lock (_gate) _frames.Remove(frame);
            }

            async Task<WorkflowNodeResult> ExecuteStepAsync(int i, string number, CancellationToken stop)
            {
                lock (_gate) frame.Move(i);
                var started = DateTimeOffset.Now;
                var step = graph.Steps[i];
                var link = step.UsesLink ? _link(step) : null;
                void Tell(StepState state, string text, string shortText, long? round = null, bool? matched = null)
                {
                    var progress = new StepProgress(step, number, round ?? rounds, state, text, shortText, link?.Name, DateTimeOffset.Now - started, matched);
                    Current = progress;
                    _tell(progress);
                }

                Tell(StepState.Running, string.Empty, string.Empty);
                var delay = step.DelayValue;
                if (delay > TimeSpan.Zero) await Task.Delay(delay, stop);
                stop.ThrowIfCancellationRequested();
                if (step.IsIf)
                {
                    ReceivedBodies received;
                    lock (_gate) received = _received;
                    var condition = StepCondition.Parse(step.If!);
                    bool holds;
                    string actual;
                    try
                    {
                        holds = condition.Holds(received, out actual);
                    }
                    catch (SmdException ex)
                    {
                        Tell(StepState.Failed, "조건을 보지 못했다. " + ex.Message, "조건 확인 못함");
                        return WorkflowNodeResult.Failed(ex.Message);
                    }

                    var value = condition.Item + " = " + (actual.Trim().Length == 0 ? "빈 값" : actual.Trim());
                    if (holds)
                    {
                        // 되풀이 번호는 바깥 것을 이어 쓴다.
                        Tell(StepState.Running, "조건이 맞아 안의 단계를 한다: " + value, "맞음: " + value, matched: true);
                        if (!await RunGraphAsync(graph.Body(i), rounds, stop))
                            return WorkflowNodeResult.Failed(Current!.Where + ": " + Current.Text);
                    }

                    Tell(StepState.Done, (holds ? "조건이 맞아 안의 단계를 했다: " : "조건이 맞지 않아 건너뛰었다: ") + value, (holds ? "맞음: " : "건너뜀: ") + value, matched: holds);
                    return new WorkflowNodeResult(WorkflowNodeStatus.Succeeded);
                }

                if (step.IsRepeat)
                {
                    long total = step.Repeat ?? 0;
                    for (long round = 1; total == 0 || round <= total; round++)
                    {
                        Tell(StepState.Running, string.Empty, string.Empty, round);
                        if (!await RunGraphAsync(graph.Body(i), round, stop))
                            return WorkflowNodeResult.Failed(Current!.Where + ": " + Current.Text);
                        // 안의 단계가 모두 기다림 없이 끝나도 다른 일이 끼어들 수 있게 한다.
                        await Task.Yield();
                        stop.ThrowIfCancellationRequested();
                    }

                    Tell(StepState.Done, total.ToString(CultureInfo.InvariantCulture) + "번 되풀이했다", total.ToString(CultureInfo.InvariantCulture) + "번 완료", total);
                    return new WorkflowNodeResult(WorkflowNodeStatus.Succeeded);
                }

                var (ok, text, brief) = step.IsWait ? await ConnectedAsync(step, link!, stop)
                    : step.IsSend ? await SendAsync(step, link!, frame, rounds, stop)
                    : step.IsReceive ? await ReceiveAsync(step, link!, frame, rounds, stop)
                    : (true, "쉬었다: " + DurationText.Format(delay), "완료");
                Tell(ok ? StepState.Done : StepState.Failed, text, brief);
                return ok ? new WorkflowNodeResult(WorkflowNodeStatus.Succeeded) : WorkflowNodeResult.Failed(text);
            }
        }

        private static async Task<(bool Ok, string Text, string Brief)> ConnectedAsync(SecsStep step, IStepLink link, CancellationToken stop)
        {
            var started = DateTimeOffset.Now;
            while (!link.IsConnected)
            {
                if (!await PauseAsync(step.WithinValue, started, stop))
                    return (false, DurationText.Format(step.WithinValue) + " 안에 붙지 않았다. 상태: " + link.StateText, DurationText.Words(step.WithinValue) + " 안에 연결 안 됨");
            }

            return (true, "붙었다(" + (DateTimeOffset.Now - started).TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) + "초)", "연결됨");
        }

        private async Task<(bool Ok, string Text, string Brief)> SendAsync(SecsStep step, IStepLink link, Frame frame, long round, CancellationToken stop)
        {
            var definition = StepChecker.Find(link.Smd, step.Send!);
            if (definition is null) return (false, "SMD에 메시지 '" + step.Send!.Trim() + "'가 없다.", "SMD에 메시지 없음");
            var title = definition.SxFyW + " " + definition.Name;
            SecsMessage? reply;
            try
            {
                ReceivedBodies received;
                lock (_gate)
                {
                    received = _received;
                    frame.Sending = (step, link, link.Received.LastNumber);
                }

                var body = StepValues.Apply(definition, step.Set, round, received, true).Body?.ToItem(sending: true);
                reply = await StoppableAsync(link.SendAsync(definition.Stream, definition.Function, definition.Wait, body, definition.Name), stop);
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                return (false, title + "를 보내지 못했다. 연결을 멈췄다.", "연결 중지됨");
            }
            catch (InvalidOperationException ex)
            {
                return (false, ex.Message + (link.IsConnected ? string.Empty : " 앞에 wait: connected 단계를 둔다."), link.IsConnected ? "전송 실패" : "연결 안 됨");
            }
            catch (SecsTimeoutException ex)
            {
                return (false, title + "의 답을 받지 못했다. " + SecsSession.Explain(ex), "답 없음");
            }
            catch (Exception ex) when (ex is SecsException || ex is System.IO.IOException || ex is System.Net.Sockets.SocketException
                                       || ex is SmdException || ex is FormatException || ex is OverflowException)
            {
                return (false, title + "를 보내지 못했다. " + SecsSession.Explain(ex), "전송 실패");
            }

            var replyText = reply is null ? string.Empty : "S" + reply.Stream + "F" + reply.Function;
            if (!string.IsNullOrWhiteSpace(step.Reply))
            {
                if (reply is null) return (false, definition.Name + "은 답을 기다리는 요청(W)이 아니어서 reply를 볼 수 없다.", "답 없는 메시지");
                var (same, sameSxFy, differences) = Matches(link.Smd, step.Reply!, reply.Stream, reply.Function, reply.Root, step.Values);
                if (!same) return (false, "답 " + replyText + "이 reply(" + step.Reply!.Trim() + ")와 다르다" + (sameSxFy ? ": " + differences : "."), "답이 다름: " + replyText);
                lock (_gate) _received = _received.With(link.Smd, step.Reply!, reply.Root);
            }

            if (reply != null && AckReceipt.Name(reply.Stream, reply.Function) is string knownAck &&
                !AckReceipt.TryRead(reply, out _))
                return (false, knownAck + " format/code cannot be verified.", "ACK verification failed");

            if (step.AckCode.HasValue)
            {
                if (reply == null || !AckReceipt.TryRead(reply, out var code))
                    return (false, "ACK format could not be verified.", "ACK verification failed");
                if (code != step.AckCode.Value)
                    return (false, "Expected ACK " + step.AckCode.Value + ", received " + code, "ACK differs");
                return (true, "Expected ACK " + code + " received; process completion not verified.", "ACK matched");
            }

            if (reply != null && AckReceipt.TryRead(reply, out var transportCode) && transportCode != 0)
                return (true, "보냄: " + title + " → 답 " + replyText + " (transport only, ACK " + transportCode + "; process completion not verified)", "Transport only, ACK " + transportCode);

            return (true, "보냄: " + title + (reply is null ? string.Empty : " → 답 " + replyText), reply is null ? "보냄" : "보냄, 답 " + replyText);
        }

        private async Task<(bool Ok, string Text, string Brief)> ReceiveAsync(SecsStep step, IStepLink link, Frame frame, long round, CancellationToken stop)
        {
            var started = DateTimeOffset.Now;
            string? near = null; // SxFy는 맞지만 정의와 달랐던 것
            while (true)
            {
                long foundNumber = 0;
                LogEntry? found = null;
                var received = ReceivedBodies.None;
                lock (_gate)
                {
                    _cursors.TryGetValue(link, out var cursor);
                    foreach (var message in link.Received.After(cursor))
                    {
                        var entry = message.Entry;
                        var (same, sameSxFy, differences) = Matches(link.Smd, step.Receive!, entry.Stream, entry.Function, entry.Body?.Item, step.Values);
                        if (same && entry.Problem == null && entry.Notes.Count == 0)
                        {
                            found = entry; foundNumber = message.Number;
                            _cursors[link] = message.Number;
                            received = _received = _received.With(link.Smd, step.Receive!, entry.Body?.Item);
                            _claims.Add(new Claim(link, message.Number, step, round, received));
                            if (_claims.Count > MaxClaims) _claims.RemoveAt(0);
                            frame.Passed = true;
                            break;
                        }

                        if (sameSxFy) near = differences;
                    }
                }

                if (found != null)
                {
                    var other = link.Role == EquipmentRole.Host ? EquipmentRole.Equipment : EquipmentRole.Host;
                    var name = !SecsStep.TrySxFy(step.Receive, out _, out _) ? step.Receive!.Trim() :
                        SmdCheck.Find(link.Smd, found.Stream, found.Function, found.Body?.Item, other).Definition?.Name ?? string.Empty;
                    var answer = found.Wait && !string.IsNullOrWhiteSpace(step.Answer) ? StepChecker.Find(link.Smd, step.Answer!) : null;
                    if (!string.IsNullOrWhiteSpace(step.Answer) && answer == null)
                        return (false, "Received request cannot be answered as specified (W bit or definition missing).", "Reply not verified");
                    Item? expectedAnswer = null;
                    if (answer != null)
                    {
                        try
                        {
                            // 답은 연결이 따로 고른다(AnswerFor). 받은 값을 넣지 못해 답이 나가지 않았으면 여기서 알린다.
                            expectedAnswer = answer.Function == 0 ? null : StepValues.Apply(answer, step.Set, round, received, false).Body?.ToItem();
                        }
                        catch (SmdException ex)
                        {
                            return (false, found.SxFy + "을 받았지만 답 " + answer.Name + "을 만들지 못했다. " + ex.Message, "답을 만들지 못함");
                        }
                    }

                    if (answer != null)
                    {
                        if (!(link is IStepWireEvidence evidence))
                            return (false, "Reply transport evidence unavailable.", "Reply not verified");
                        while (true)
                        {
                            // Dynamic placeholders are resolved exactly once when the answer is constructed;
                            // compare the planned body, never a later timestamp/sequence preview.
                            lock (_gate)
                            {
                                if (_preparedAnswers.TryGetValue((link, foundNumber), out var prepared) &&
                                    ReferenceEquals(prepared.Step, step) && prepared.Round == round)
                                    expectedAnswer = prepared.Body;
                            }
                            if (evidence.HasSentReply(found, answer.Function, expectedAnswer)) break;
                            if (!link.IsConnected || !await PauseAsync(step.WithinValue, started, stop))
                                return (false, "Reply was constructed but no correlated transport write was observed.", "Reply not verified");
                        }
                    }

                    return (true, "받음: " + found.SxFy + (name.Length > 0 ? " " + name : string.Empty) + (answer is null ? string.Empty : " → 답 " + answer.SxFy + " " + answer.Name), answer is null ? "받음" : "받음, 답 " + answer.SxFy);
                }

                if (!await PauseAsync(step.WithinValue, started, stop))
                    return (false, DurationText.Format(step.WithinValue) + " 안에 받지 못했다." + (near is null ? string.Empty : " 받은 것은 정의와 다르다: " + near), DurationText.Words(step.WithinValue) + (near is null ? " 안에 받지 못함" : " 안에 맞는 메시지 없음"));
            }
        }

        /// <summary>조금 쉰다. 제한 시간이 이미 지났으면 거짓. 제한이 0이면 끝없이 기다린다.</summary>
        private static async Task<bool> PauseAsync(TimeSpan within, DateTimeOffset started, CancellationToken stop)
        {
            var pause = PollInterval;
            if (within > TimeSpan.Zero)
            {
                var left = started + within - DateTimeOffset.Now;
                if (left <= TimeSpan.Zero) return false;
                if (left < pause) pause = left;
            }

            await Task.Delay(pause, stop);
            return true;
        }

        /// <summary>답을 기다리는 중에도 바로 멈출 수 있게 한다. 보낸 것은 되돌리지 않는다.</summary>
        private static async Task<SecsMessage?> StoppableAsync(Task<SecsMessage?> send, CancellationToken stop)
        {
            if (!send.IsCompleted)
            {
                using var wake = CancellationTokenSource.CreateLinkedTokenSource(stop);
                await Task.WhenAny(send, Task.Delay(Timeout.Infinite, wake.Token));
                wake.Cancel();
                if (!send.IsCompleted)
                {
                    _ = send.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    stop.ThrowIfCancellationRequested();
                }
            }

            return await send;
        }

        /// <summary>보내는 중인 단계의 답이 이미 와 있으면 그것.</summary>
        /// <param name="before">같은 연결로 온 요청의 번호. 그보다 먼저 온 것만 본다.</param>
        private static ReceivedMessage? ReplyTo((SecsStep Step, IStepLink Link, long After) sent, IStepLink link, long before) =>
            string.IsNullOrWhiteSpace(sent.Step.Reply) || !ReferenceEquals(sent.Link, link) ? null
                : link.Received.After(sent.After).FirstOrDefault(m => m.Number < before && Matches(link.Smd, sent.Step.Reply!, m.Entry.Stream, m.Entry.Function, m.Entry.Body?.Item, sent.Step.Values).Same);

        /// <summary>조건이 맞는 것을 지금 알 수 있는지. 아직 받지 않은 값이면 거짓이다.</summary>
        private static bool Holds(SecsStep group, ReceivedBodies received)
        {
            try
            {
                return StepCondition.Parse(group.If!).Holds(received, out _);
            }
            catch (SmdException)
            {
                return false;
            }
        }

        /// <summary>앞으로 할 단계와 그때의 되풀이 번호. 되풀이는 한 바퀴만 더 본다(그 뒤는 같은 단계다).</summary>
        /// <param name="enter">조건 안의 단계도 볼지. 그 조건에 이르렀을 때 부른다.</param>
        private IEnumerable<(SecsStep Step, long Round)> Upcoming(Func<SecsStep, bool> enter)
        {
            if (!_entered)
            {
                // 시작했지만 아직 첫 단계에 들어가지 않았다.
                foreach (var next in Flat(_steps, 0, enter)) yield return next;
            }

            for (var depth = _frames.Count - 1; depth >= 0; depth--)
            {
                var frame = _frames[depth];
                // 안쪽을 도는 묶음 단계와, 이미 맞춘 receive는 지나간 것으로 본다.
                var from = depth < _frames.Count - 1 || frame.Passed ? frame.Index + 1 : frame.Index;
                foreach (var next in Flat(frame.Steps.Skip(from), frame.Round, enter)) yield return next;
                if (depth == 0) yield break;

                var owner = _frames[depth - 1].Steps[_frames[depth - 1].Index];
                if (owner.Repeat == 0 || frame.Round < owner.Repeat)
                    foreach (var next in Flat(frame.Steps, frame.Round + 1, enter)) yield return next;
            }
        }

        private static IEnumerable<(SecsStep Step, long Round)> Flat(IEnumerable<SecsStep> steps, long round, Func<SecsStep, bool> enter)
        {
            foreach (var step in steps)
            {
                if (!step.IsGroup)
                {
                    yield return (step, round);
                    continue;
                }

                if (step.IsIf && !enter(step)) continue;
                foreach (var inner in Flat(step.Steps!, step.IsIf ? round : 1, enter)) yield return inner;
            }
        }

        private sealed class Frame
        {
            public Frame(IReadOnlyList<SecsStep> steps, long round)
            {
                Steps = steps;
                Round = round;
            }

            public IReadOnlyList<SecsStep> Steps { get; }

            public long Round { get; }

            public int Index { get; private set; }

            /// <summary>지금 단계(receive)가 메시지를 맞췄는지.</summary>
            public bool Passed { get; set; }

            /// <summary>지금 단계(send)가 보내기 시작했으면 그 연결과, 그때까지 받은 것의 번호.</summary>
            public (SecsStep Step, IStepLink Link, long After)? Sending { get; set; }

            public void Move(int index)
            {
                Index = index;
                Passed = false;
                Sending = null;
            }
        }

        private sealed class Claim
        {
            public Claim(IStepLink link, long number, SecsStep step, long round, ReceivedBodies received)
            {
                Link = link;
                Number = number;
                Step = step;
                Round = round;
                Received = received;
            }

            public IStepLink Link { get; }

            public long Number { get; }

            public SecsStep Step { get; }

            public long Round { get; }

            /// <summary>이 메시지까지 받은 것. 답을 늦게 골라도 그 뒤에 받은 값이 섞이지 않는다.</summary>
            public ReceivedBodies Received { get; }
        }
    }
}
