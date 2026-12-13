using AltMate;
using System.Diagnostics;

internal static class AltMatePerfRegression
{
    internal static void Run()
    {
        var c = new AltMatePerfCapture(200, 100);
        c.ObserveFramework(1);
        c.ObserveFramework(5);
        for (int i = 1; i <= 101; i++)
            c.Record(AltMatePerfStage.InventoryScan, i, i);
        Check(c.Summary() is null && c.Running, "no percentile sorting while capturing");
        c.ObserveFramework(200);
        c.Record(AltMatePerfStage.SharedSave, 99, 201);
        var stats = c.Summary() ?? throw new InvalidOperationException("result required");
        var item = stats[(int)AltMatePerfStage.InventoryScan];
        double ticksPerMs = Stopwatch.Frequency / 1000d;
        Check(item.Total == 101 && item.Retained == 100 &&
            Math.Abs(item.P95Ms * ticksPerMs - 96) < 0.00001 &&
            Math.Abs(item.P99Ms * ticksPerMs - 100) < 0.00001 &&
            Math.Abs(item.MaxMs * ticksPerMs - 101) < 0.00001, "bounded ring and nearest-rank tail percentiles");
        Check(stats[(int)AltMatePerfStage.FrameworkGap].Total == 1 &&
            stats[(int)AltMatePerfStage.SharedSave].Total == 0, "deadline and no samples after stop");
        Check(ReferenceEquals(stats, c.Summary()), "summary is cached, not sorted on every draw");

        // Warm the entire loop, including any runtime OSR and tiered JIT transition.
        var allocations = new long[4];
        for (var run = 0; run < allocations.Length; run++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            OffStateLoop();
            allocations[run] = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Check(allocations[^1] == 0 && allocations[^2] == 0,
            $"off-state instrumentation allocates nothing after warmup: {string.Join(", ", allocations)}");
        Console.WriteLine("PASS: opt-in capture timeout, bounded sampling, tail percentiles, and zero-allocation off state.");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void OffStateLoop()
    {
        for (var i = 0; i < 100_000; i++)
            AltMatePerf.Measure(AltMatePerfStage.LinkUpdate).Dispose();
    }

    private static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }
}
