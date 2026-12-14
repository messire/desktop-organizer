using System.Diagnostics;
using SysmonProbe.Measure;
using SysmonProbe.Render;
using SysmonProbe.Samplers;
using static SysmonProbe.NativeMethods;

namespace SysmonProbe;

/// <summary>
/// The main loop: one dedicated thread, a high-resolution waitable timer (Thread.Sleep fallback) to the next
/// deadline, no Task/async. Warmup runs every sampler normally without recording; at steady start the self-cost
/// snapshot is taken and per-call recording begins. With <c>--gpu both</c> D3DKMT runs during the first half of the
/// steady window and PDH during the second (both run during warmup). Nothing in the steady loop allocates: the per-call
/// allocation counter (GC.GetAllocatedBytesForCurrentThread) is the proof.
/// </summary>
internal sealed class SamplingLoop : IDisposable
{
    private readonly ISampler[] samplers;
    private readonly bool[] enabled;
    private readonly long[] next;
    private readonly int d3dIndex;
    private readonly int pdhIndex;
    private readonly ForeignProcessCost? foreign;
    private readonly RenderHarness? harness;
    private readonly int warmupSeconds;
    private readonly int durationSeconds;
    private nint timer;

    public SamplingLoop(ISampler[] samplers, int d3dIndex, int pdhIndex, ForeignProcessCost? foreign, RenderHarness? harness, int warmupSeconds, int durationSeconds)
    {
        this.samplers = samplers;
        this.enabled = new bool[samplers.Length];
        Array.Fill(this.enabled, true);
        this.next = new long[samplers.Length];
        this.d3dIndex = d3dIndex;
        this.pdhIndex = pdhIndex;
        this.foreign = foreign;
        this.harness = harness;
        this.warmupSeconds = warmupSeconds;
        this.durationSeconds = durationSeconds;
    }

    public SelfCost SteadyStart { get; private set; }

    public SelfCost SteadyEnd { get; private set; }

    /// <summary>Gets the bytes allocated by the sampling thread inside sampler calls during steady state (WAN excluded).</summary>
    public long SteadyAllocatedBytes { get; private set; }

    /// <summary>Gets the bytes allocated by the sampling thread during steady state outside sampler calls (loop overhead).</summary>
    public long LoopOverheadBytes { get; private set; }

    public int SamplerErrors { get; private set; }

    public string? FirstSamplerError { get; private set; }

    public bool HighResolutionTimer { get; private set; }

    public bool Completed { get; private set; }

    public void Run()
    {
        var freq = Stopwatch.Frequency;
        this.CreateTimer();
        var start = Stopwatch.GetTimestamp();
        var steadyStart = start + (this.warmupSeconds * freq);
        var end = steadyStart + (this.durationSeconds * freq);
        var half = steadyStart + (this.durationSeconds * freq / 2);
        var gpuBoth = this.d3dIndex >= 0 && this.pdhIndex >= 0;
        var switched = false;
        var recording = false;
        var idleNext = start;
        long loopAllocStart = 0;
        long samplerAllocSteady = 0;

        for (var i = 0; i < this.next.Length; i++)
        {
            this.next[i] = start;
        }

        while (true)
        {
            var now = Stopwatch.GetTimestamp();
            if (now >= end)
            {
                break;
            }

            if (!recording && now >= steadyStart)
            {
                recording = true;
                if (gpuBoth)
                {
                    this.enabled[this.pdhIndex] = false;
                }

                if (this.foreign is not null)
                {
                    this.foreign.Recording = true;
                }

                if (this.harness is not null)
                {
                    this.harness.Recording = true;
                }

                this.SteadyStart = SelfCost.Capture();
                loopAllocStart = GC.GetAllocatedBytesForCurrentThread();
            }

            if (gpuBoth && recording && !switched && now >= half)
            {
                switched = true;
                this.enabled[this.d3dIndex] = false;
                this.enabled[this.pdhIndex] = true;
                this.next[this.pdhIndex] = now;
            }

            for (var i = 0; i < this.samplers.Length; i++)
            {
                if (!this.enabled[i] || now < this.next[i])
                {
                    continue;
                }

                var sampler = this.samplers[i];
                var allocBefore = GC.GetAllocatedBytesForCurrentThread();
                var t0 = Stopwatch.GetTimestamp();
                try
                {
                    sampler.Sample(t0);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    this.SamplerErrors++;
                    this.FirstSamplerError ??= sampler.Name + ": " + ex.GetType().Name + ": " + ex.Message;
                }

                var t1 = Stopwatch.GetTimestamp();
                var allocated = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                if (recording)
                {
                    sampler.Stats.Record(t1 - t0, allocated);
                    if (!sampler.ExcludedFromAllocationGate)
                    {
                        samplerAllocSteady += allocated;
                    }
                }

                var period = sampler.PeriodSeconds * freq;

                // Skip missed deadlines after a stall but keep the phase of the schedule.
                do
                {
                    this.next[i] += period;
                }
                while (this.next[i] <= t1);
            }

            // Next deadline.
            var deadline = end;
            for (var i = 0; i < this.samplers.Length; i++)
            {
                if (this.enabled[i] && this.next[i] < deadline)
                {
                    deadline = this.next[i];
                }
            }

            if (this.samplers.Length == 0)
            {
                // --baseline: an empty 1 Hz tick, so the baseline has the same timer wakeups as a real run.
                if (now >= idleNext)
                {
                    idleNext = now + freq;
                }

                deadline = Math.Min(deadline, idleNext);
            }

            if (!recording)
            {
                deadline = Math.Min(deadline, steadyStart);
            }
            else if (gpuBoth && !switched)
            {
                deadline = Math.Min(deadline, half);
            }

            this.WaitUntil(deadline);
        }

        var loopAllocTotal = GC.GetAllocatedBytesForCurrentThread() - loopAllocStart;
        this.SteadyEnd = SelfCost.Capture();
        if (this.foreign is not null)
        {
            this.foreign.Recording = false;
        }

        if (this.harness is not null)
        {
            this.harness.Recording = false;
        }

        this.SteadyAllocatedBytes = samplerAllocSteady;
        this.LoopOverheadBytes = Math.Max(0, loopAllocTotal - this.SamplerAllocTotal());
        this.Completed = true;
    }

    public void Dispose()
    {
        if (this.timer != 0)
        {
            _ = CloseHandle(this.timer);
            this.timer = 0;
        }
    }

    private long SamplerAllocTotal()
    {
        long total = 0;
        foreach (var s in this.samplers)
        {
            total += s.Stats.AllocatedBytes;
        }

        return total;
    }

    private unsafe void CreateTimer()
    {
        this.timer = CreateWaitableTimerExW(0, null, CreateWaitableTimerHighResolution, TimerAllAccess);
        this.HighResolutionTimer = this.timer != 0;
        if (this.timer == 0)
        {
            this.timer = CreateWaitableTimerExW(0, null, 0, TimerAllAccess);
        }
    }

    private unsafe void WaitUntil(long deadline)
    {
        var remaining = deadline - Stopwatch.GetTimestamp();
        if (remaining <= 0)
        {
            return;
        }

        if (this.timer != 0)
        {
            // Relative due time: negative, in 100 ns units.
            var due = -(long)(remaining * (1e7 / Stopwatch.Frequency));
            if (due == 0)
            {
                due = -1;
            }

            if (SetWaitableTimer(this.timer, &due, 0, 0, 0, false))
            {
                _ = WaitForSingleObject(this.timer, Infinite);
                return;
            }
        }

        Thread.Sleep((int)Math.Ceiling(remaining * 1000.0 / Stopwatch.Frequency));
    }
}
