namespace NexaTestBench.Core
{
    // Offsets originate from a single monotonic clock. Each segment is exclusive within an invocation.
    public sealed record CycleSegment(string Id, string Device, string Kind, long? StartUs, long? EndUs, string[] After);
    public sealed record CycleTrace(string Schema, string Verdict, CycleSegment[] Segments, long? SimulatedUs);
}
