namespace CustomDock.Core;

/// <summary>One reading of DockHub's own cost: processor time and memory at a moment.</summary>
public readonly record struct PerfSample(DateTime AtUtc, TimeSpan Cpu, long WorkingSet, long PrivateBytes, bool UserIdle);

/// <summary>The arithmetic behind the performance figures, apart from the process so it can be tested.</summary>
public static class PerfMath
{
    /// <summary>Share of the whole machine used between two readings, in percent (all cores together are 100).</summary>
    public static double CpuPercent(PerfSample before, PerfSample after, int cores)
    {
        double wall = (after.AtUtc - before.AtUtc).TotalMilliseconds;
        if (wall <= 0 || cores <= 0) return 0;
        double cpu = Math.Max(0, (after.Cpu - before.Cpu).TotalMilliseconds);
        return Math.Clamp(cpu / (wall * cores) * 100, 0, 100);
    }

    /// <summary>
    /// Average processor use over the readings; with <paramref name="idleOnly"/>, only over the stretches where the
    /// user was away (both ends idle), which is the figure that should be close to zero. Null without such a stretch.
    /// </summary>
    public static double? AverageCpu(IReadOnlyList<PerfSample> samples, int cores, bool idleOnly = false)
    {
        TimeSpan cpu = TimeSpan.Zero, wall = TimeSpan.Zero;
        for (int i = 1; i < samples.Count; i++)
        {
            var (a, b) = (samples[i - 1], samples[i]);
            if (idleOnly && !(a.UserIdle && b.UserIdle)) continue;
            if (b.AtUtc <= a.AtUtc) continue;
            cpu += b.Cpu > a.Cpu ? b.Cpu - a.Cpu : TimeSpan.Zero;
            wall += b.AtUtc - a.AtUtc;
        }
        if (wall <= TimeSpan.Zero || cores <= 0) return null;
        return Math.Clamp(cpu.TotalMilliseconds / (wall.TotalMilliseconds * cores) * 100, 0, 100);
    }

    public static double Megabytes(long bytes) => bytes / 1024.0 / 1024.0;

    /// <summary>True when the startup took longer than the budget (the CI check warns then).</summary>
    public static bool OverBudget(TimeSpan startup, TimeSpan budget) => startup > budget;
}
