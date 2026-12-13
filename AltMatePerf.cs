using System;
using System.Diagnostics;
using System.Threading;

namespace AltMate;

internal enum AltMatePerfStage
{
    FrameworkGap, LinkUpdate, LinkMessages, SharedReload, SharedSave, InventoryScan, WindowDraw,
}

internal readonly record struct AltMatePerfStats(int Retained, long Total, double P95Ms, double P99Ms, double MaxMs);

internal static class AltMatePerf
{
    private static AltMatePerfCapture? capture;

    internal static AltMatePerfCapture? Current => Volatile.Read(ref capture);

    internal static void Start(int seconds)
    {
        var timestamp = Stopwatch.GetTimestamp();
        Volatile.Write(ref capture, new AltMatePerfCapture(timestamp + Stopwatch.Frequency * Math.Clamp(seconds, 1, 60)));
    }

    internal static void ObserveFramework()
    {
        if (Current is { Running: true } active)
            active.ObserveFramework(Stopwatch.GetTimestamp());
    }

    internal static Scope Measure(AltMatePerfStage stage) =>
        Current is { Running: true } active ? new(active, stage, Stopwatch.GetTimestamp()) : default;

    internal readonly struct Scope(AltMatePerfCapture active, AltMatePerfStage stage, long started) : IDisposable
    {
        public void Dispose()
        {
            if (active is null)
                return;
            var now = Stopwatch.GetTimestamp();
            active.Record(stage, now - started, now);
        }
    }
}

internal sealed class AltMatePerfCapture
{
    private readonly object gate = new();
    private readonly long endsAt;
    private readonly Metric[] stats;
    private bool running = true;
    private long? lastFramework;
    private AltMatePerfStats[]? snapshot;

    internal AltMatePerfCapture(long endsAt, int capacity = 8192)
    {
        this.endsAt = endsAt;
        var stages = Enum.GetValues<AltMatePerfStage>();
        stats = new Metric[stages.Length];
        for (var i = 0; i < stats.Length; i++)
            stats[i] = new Metric(capacity);
    }

    internal bool Running => Volatile.Read(ref running);

    internal void ObserveFramework(long now)
    {
        lock (gate)
        {
            if (!IsOpen(now))
                return;
            if (lastFramework is { } previous && now >= previous)
                stats[(int)AltMatePerfStage.FrameworkGap].Add(now - previous);
            lastFramework = now;
        }
    }

    internal void Record(AltMatePerfStage stage, long duration, long now)
    {
        lock (gate)
        {
            if (IsOpen(now) && duration >= 0)
                stats[(int)stage].Add(duration);
        }
    }

    internal void Stop()
    {
        lock (gate) Volatile.Write(ref running, false);
    }

    internal AltMatePerfStats[]? Summary()
    {
        lock (gate)
        {
            if (running)
                return null;
            if (snapshot is not null)
                return snapshot;
            var results = new AltMatePerfStats[stats.Length];
            for (var i = 0; i < results.Length; i++)
                results[i] = stats[i].Summarize();
            return snapshot = results;
        }
    }

    private bool IsOpen(long now)
    {
        if (now >= endsAt)
            Volatile.Write(ref running, false);
        return running;
    }

    private sealed class Metric(int capacity)
    {
        private readonly long[] ring = new long[capacity];
        private int cursor;
        private long total;

        internal void Add(long value)
        {
            ring[cursor] = value;
            cursor = (cursor + 1) % ring.Length;
            total++;
        }

        internal AltMatePerfStats Summarize()
        {
            var retained = (int)Math.Min(total, ring.Length);
            if (retained == 0)
                return default;
            var values = ring.AsSpan(0, retained).ToArray();
            Array.Sort(values);
            double Milliseconds(long ticks) => ticks * (1000d / Stopwatch.Frequency);
            long At(int percentile) => values[(retained * percentile + 99) / 100 - 1];
            return new(retained, total, Milliseconds(At(95)), Milliseconds(At(99)), Milliseconds(values[^1]));
        }
    }
}
