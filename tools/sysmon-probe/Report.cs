using System.Globalization;
using System.IO;
using System.Text;
using SysmonProbe.Measure;
using SysmonProbe.Render;
using SysmonProbe.Samplers;

namespace SysmonProbe;

/// <summary>
/// Stored result of a <c>--baseline</c> run (plain key=value text file). <see cref="LoopCpuPercent"/> (CPU of the idle
/// sampling thread) is NaN and <see cref="WarmupSeconds"/> is -1 when read from a file written by an older probe.
/// </summary>
internal sealed record BaselineData(double CpuPercent, double LoopCpuPercent, long WorkingSet, long PrivateBytes, int DurationSeconds, int WarmupSeconds, string RecordedAt)
{
    public static BaselineData? TryLoad(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        double cpu = double.NaN;
        double loopCpu = double.NaN;
        long ws = -1;
        long priv = -1;
        var duration = 0;
        var warmup = -1;
        var at = "?";
        foreach (var line in File.ReadAllLines(path))
        {
            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            var key = line[..eq];
            var value = line[(eq + 1)..];
            switch (key)
            {
                case "cpu": _ = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out cpu); break;
                case "loopcpu": _ = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out loopCpu); break;
                case "ws": _ = long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out ws); break;
                case "private": _ = long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out priv); break;
                case "duration": _ = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out duration); break;
                case "warmup": _ = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out warmup); break;
                case "recorded": at = value; break;
                default: break;
            }
        }

        return double.IsNaN(cpu) || ws < 0 || priv < 0 ? null : new BaselineData(cpu, loopCpu, ws, priv, duration, warmup, at);
    }

    public void Save(string path)
    {
        var sb = new StringBuilder();
        sb.Append("cpu=").Append(this.CpuPercent.ToString("R", CultureInfo.InvariantCulture)).AppendLine();
        sb.Append("loopcpu=").Append(this.LoopCpuPercent.ToString("R", CultureInfo.InvariantCulture)).AppendLine();
        sb.Append("ws=").Append(this.WorkingSet.ToString(CultureInfo.InvariantCulture)).AppendLine();
        sb.Append("private=").Append(this.PrivateBytes.ToString(CultureInfo.InvariantCulture)).AppendLine();
        sb.Append("duration=").Append(this.DurationSeconds.ToString(CultureInfo.InvariantCulture)).AppendLine();
        sb.Append("warmup=").Append(this.WarmupSeconds.ToString(CultureInfo.InvariantCulture)).AppendLine();
        sb.Append("recorded=").Append(this.RecordedAt).AppendLine();
        File.WriteAllText(path, sb.ToString());
    }
}

/// <summary>
/// Report-time output (strings are only built here): the sampler table, SELF / BASELINE / RENDER / foreign lines,
/// sanity VALUES of every sampler, one CHECK line per threshold of §0.4 and the final <c>RESULT PASS|FAIL</c>.
/// </summary>
internal sealed class Report
{
    // Thresholds of docs/PLANS/system-monitor-plan.md §0.4.
    private const double MaxSamplersCpuDelta = 0.3;
    private const double MaxRenderCpuDelta = 0.2;
    private const long MaxPrivateDelta = 5L * 1024 * 1024;
    private const long MaxPrivateGrowth = 64L * 1024;
    private const double MaxCpuAvgMs = 0.1;
    private const double MaxNetAvgMs = 0.1;
    private const double MaxDiskAvgMs = 1.0;
    private const double MaxProcAvgMs = 2.0;
    private const double MaxGpuAvgMs = 5.0;

    private readonly StringBuilder csv = new();
    private readonly List<(string Name, bool Pass, string Detail)> checks = [];

    public required ProbeOptions Options { get; init; }

    public required ISampler[] Samplers { get; init; }

    public required SamplingLoop Loop { get; init; }

    public required int LogicalCores { get; init; }

    public ForeignProcessCost? Foreign { get; init; }

    public RenderHarness? Harness { get; init; }

    public BaselineData? Baseline { get; init; }

    public static string Mb(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + "MB";

    public static string SignedKb(long bytes) =>
        (bytes >= 0 ? "+" : string.Empty) + (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + "KB";

    /// <summary>Writes the report and returns the exit code (0 PASS, 1 FAIL).</summary>
    public int Write(TextWriter output)
    {
        var start = this.Loop.SteadyStart;
        var end = this.Loop.SteadyEnd;
        var wall = (end.Timestamp - start.Timestamp) / (double)System.Diagnostics.Stopwatch.Frequency;
        var selfCpu = SelfCost.CpuPercent(end.ProcessCpu100Ns - start.ProcessCpu100Ns, wall, this.LogicalCores);
        var loopCpu = SelfCost.CpuPercent(end.ThreadCpu100Ns - start.ThreadCpu100Ns, wall, this.LogicalCores);
        var gc0 = end.Gc0 - start.Gc0;
        var gc1 = end.Gc1 - start.Gc1;
        var gc2 = end.Gc2 - start.Gc2;
        var privateGrowth = end.PrivateBytes - start.PrivateBytes;
        var processAlloc = end.AllocatedBytes - start.AllocatedBytes;
        var rendering = this.Options.Render != RenderMode.None;

        var sb = new StringBuilder();
        sb.Append("SAMPLER     period  calls  avg_ms  p95_ms  max_ms  alloc_B/call  est_cpu%").AppendLine();
        this.csv.AppendLine("kind,name,period_s,calls,avg_ms,p95_ms,max_ms,alloc_b_per_call,est_cpu_pct");
        foreach (var s in this.Samplers)
        {
            var st = s.Stats;
            var p95 = st.P95Ms();
            var estCpu = wall <= 0 ? 0 : st.TotalMs / 1000.0 / (wall * this.LogicalCores) * 100.0;
            sb.Append(s.Name.PadRight(12))
              .Append((s.PeriodSeconds.ToString(CultureInfo.InvariantCulture) + "s").PadRight(8))
              .Append(st.Calls.ToString(CultureInfo.InvariantCulture).PadRight(7))
              .Append(F(st.AverageMs, "0.000").PadRight(8))
              .Append(F(p95, "0.000").PadRight(8))
              .Append(F(st.MaxMs, "0.000").PadRight(8))
              .Append(F(st.AllocatedBytesPerCall, "0").PadRight(14))
              .Append(F(estCpu, "0.0000"))
              .AppendLine();
            this.csv.Append("sampler,").Append(s.Name).Append(',').Append(s.PeriodSeconds.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(st.Calls.ToString(CultureInfo.InvariantCulture)).Append(',').Append(F(st.AverageMs, "0.0000")).Append(',')
                .Append(F(p95, "0.0000")).Append(',').Append(F(st.MaxMs, "0.0000")).Append(',')
                .Append(F(st.AllocatedBytesPerCall, "0")).Append(',').Append(F(estCpu, "0.00000")).AppendLine();
        }

        if (this.Samplers.Length == 0)
        {
            sb.Append("(no samplers: --baseline)").AppendLine();
        }

        sb.Append("SELF        cpu%(machine)=").Append(F(selfCpu, "0.000"))
          .Append("  samplerThread cpu%=").Append(F(loopCpu, "0.000"))
          .Append("  ws=").Append(Mb(end.WorkingSet))
          .Append("  private=").Append(Mb(end.PrivateBytes))
          .Append("  Δprivate(run)=").Append(SignedKb(privateGrowth))
          .Append("  gc0=").Append(gc0.ToString(CultureInfo.InvariantCulture))
          .Append(" gc1=").Append(gc1.ToString(CultureInfo.InvariantCulture))
          .Append(" gc2=").Append(gc2.ToString(CultureInfo.InvariantCulture))
          .Append("  alloc(process)=").Append(F(processAlloc / 1024.0, "0.0")).Append("KB")
          .Append("  alloc(loop)=").Append(this.Loop.SteadyAllocatedBytes.ToString(CultureInfo.InvariantCulture)).Append('B')
          .Append("  alloc(loopOverhead)=").Append(this.Loop.LoopOverheadBytes.ToString(CultureInfo.InvariantCulture)).Append('B')
          .Append("  wall=").Append(F(wall, "0.0")).Append('s')
          .AppendLine();
        this.Summary("self_cpu_pct", F(selfCpu, "0.0000"));
        this.Summary("sampler_thread_cpu_pct", F(loopCpu, "0.0000"));
        this.Summary("ws_bytes", end.WorkingSet.ToString(CultureInfo.InvariantCulture));
        this.Summary("private_bytes", end.PrivateBytes.ToString(CultureInfo.InvariantCulture));
        this.Summary("private_growth_bytes", privateGrowth.ToString(CultureInfo.InvariantCulture));
        this.Summary("gc0", gc0.ToString(CultureInfo.InvariantCulture));
        this.Summary("alloc_loop_bytes", this.Loop.SteadyAllocatedBytes.ToString(CultureInfo.InvariantCulture));
        this.Summary("alloc_loop_overhead_bytes", this.Loop.LoopOverheadBytes.ToString(CultureInfo.InvariantCulture));

        if (this.Options.Baseline)
        {
            sb.Append("BASELINE    recorded now: cpu%=").Append(F(selfCpu, "0.000"))
              .Append("  loopThread cpu%=").Append(F(loopCpu, "0.000"))
              .Append("  ws=").Append(Mb(end.WorkingSet)).Append("  private=").Append(Mb(end.PrivateBytes))
              .Append("  file=").Append(this.Options.BaselineFile).AppendLine();
        }
        else if (this.Baseline is { } b)
        {
            sb.Append("BASELINE    cpu%=").Append(F(b.CpuPercent, "0.000"))
              .Append("  loopThread cpu%=").Append(double.IsNaN(b.LoopCpuPercent) ? "n/a" : F(b.LoopCpuPercent, "0.000"))
              .Append("  ws=").Append(Mb(b.WorkingSet)).Append("  private=").Append(Mb(b.PrivateBytes))
              .Append("  (duration=").Append(b.DurationSeconds.ToString(CultureInfo.InvariantCulture)).Append('s')
              .Append(" warmup=").Append(b.WarmupSeconds < 0 ? "n/a" : b.WarmupSeconds.ToString(CultureInfo.InvariantCulture) + "s")
              .Append(" recorded ").Append(b.RecordedAt).Append(')')
              .AppendLine();
        }
        else
        {
            sb.Append("BASELINE    n/a (no baseline file: run with --baseline first; CPU is then compared in absolute terms, privΔ is not gated)").AppendLine();
        }

        // The baseline process already contains the idle sampling thread (empty 1 Hz tick), so the render share is
        // (process − sampling thread) − (baseline process − baseline sampling thread); subtracting the whole baseline
        // together with the whole sampling thread would count the idle loop thread twice. An old baseline file without
        // loopcpu falls back to subtracting the whole baseline (render slightly under-estimated; NOTE below).
        var baseCpu = this.Baseline?.CpuPercent ?? 0;
        var baseLoopCpu = this.Baseline is { } bl && !double.IsNaN(bl.LoopCpuPercent) ? bl.LoopCpuPercent : 0;
        var samplersCpuDelta = rendering ? loopCpu : selfCpu - baseCpu;
        var renderCpuDelta = (selfCpu - loopCpu) - (baseCpu - baseLoopCpu);
        long? privateDelta = this.Baseline is { } bb ? end.PrivateBytes - bb.PrivateBytes : null;

        if (this.Harness is { } h)
        {
            sb.Append("RENDER      mode=").Append(h.Layered ? "layered" : "opaque")
              .Append("  frames=").Append(h.Frames.ToString(CultureInfo.InvariantCulture))
              .Append("  avg_frame_ms=").Append(F(h.Frames == 0 ? 0 : SamplerStats.TicksToMs(h.FrameTicks) / h.Frames, "0.000"))
              .Append("  max_frame_ms=").Append(F(SamplerStats.TicksToMs(h.MaxFrameTicks), "0.000"))
              .Append("  cpu%Δ=").Append(F(renderCpuDelta, "0.000"))
              .Append(this.Baseline is null ? " (no baseline: includes runtime)" : string.Empty)
              .AppendLine();
            this.Summary("render_cpu_delta_pct", F(renderCpuDelta, "0.0000"));
        }
        else
        {
            sb.Append("RENDER      n/a (--render none)").AppendLine();
        }

        if (this.Foreign is { } f)
        {
            var label = f.ImageName[..^4].ToUpperInvariant();
            sb.Append(label.PadRight(12));
            f.Append(sb, wall, this.LogicalCores);
            sb.AppendLine();
            if (f.EverSeen)
            {
                this.Summary("foreign_cpu_pct", F(f.CpuPercent(wall, this.LogicalCores), "0.0000"));
            }
        }
        else
        {
            sb.Append("COMPARE     n/a (no --compare)").AppendLine();
        }

        sb.Append("VALUES      (last sample of each sampler, for sanity against Task Manager)").AppendLine();
        foreach (var s in this.Samplers)
        {
            sb.Append("  ").Append(s.Name.PadRight(11));
            s.AppendValues(sb);
            sb.AppendLine();
        }

        if (this.Loop.SamplerErrors > 0)
        {
            sb.Append("ERRORS      sampler exceptions=").Append(this.Loop.SamplerErrors.ToString(CultureInfo.InvariantCulture))
              .Append(" first: ").Append(this.Loop.FirstSamplerError).AppendLine();
        }

        if (!this.Options.Baseline && this.Baseline is { } bn)
        {
            if (bn.DurationSeconds != this.Options.DurationSeconds || bn.WarmupSeconds != this.Options.WarmupSeconds)
            {
                sb.Append("NOTE        baseline was recorded with duration=").Append(bn.DurationSeconds.ToString(CultureInfo.InvariantCulture))
                  .Append("s warmup=").Append(bn.WarmupSeconds < 0 ? "n/a" : bn.WarmupSeconds.ToString(CultureInfo.InvariantCulture) + "s")
                  .Append(", this run uses duration=").Append(this.Options.DurationSeconds.ToString(CultureInfo.InvariantCulture))
                  .Append("s warmup=").Append(this.Options.WarmupSeconds.ToString(CultureInfo.InvariantCulture))
                  .Append("s; deltas to the baseline are less comparable (re-record it with the same values)").AppendLine();
            }

            if (this.Harness is not null && double.IsNaN(bn.LoopCpuPercent))
            {
                sb.Append("NOTE        baseline file has no loopcpu (older probe): render cpu%Δ subtracts the idle loop thread twice; re-record the baseline").AppendLine();
            }
        }

        if (this.Harness is not null && (this.Foreign is null || !this.Foreign.Matches("dwm.exe")))
        {
            sb.Append("NOTE        render cpu%Δ excludes DWM composition (done in dwm.exe); compare layered vs opaque with --compare dwm").AppendLine();
        }

        if (!this.Loop.HighResolutionTimer)
        {
            sb.Append("NOTE        high-resolution waitable timer unavailable; using a regular waitable timer").AppendLine();
        }

        output.Write(sb.ToString());

        if (this.Options.Baseline)
        {
            new BaselineData(selfCpu, loopCpu, end.WorkingSet, end.PrivateBytes, this.Options.DurationSeconds, this.Options.WarmupSeconds, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
                .Save(this.Options.BaselineFile);
            this.Summary("result", "PASS");
            this.WriteCsv(output);
            output.WriteLine("RESULT PASS baseline recorded (cpu%=" + F(selfCpu, "0.000") + " private=" + Mb(end.PrivateBytes) + ") file=" + this.Options.BaselineFile);
            return 0;
        }

        // ---- checks (§0.4)
        this.Check(
            "cpuΔ samplers",
            samplersCpuDelta <= MaxSamplersCpuDelta,
            F(samplersCpuDelta, "0.000") + "% ≤ " + F(MaxSamplersCpuDelta, "0.0") + "%"
                + (rendering ? " (sampler thread only, render running)" : this.Baseline is null ? " (absolute: no baseline)" : " (vs baseline)"));

        if (this.Harness is not null)
        {
            this.Check("cpuΔ render", renderCpuDelta <= MaxRenderCpuDelta, F(renderCpuDelta, "0.000") + "% ≤ " + F(MaxRenderCpuDelta, "0.0") + "%");
        }

        if (privateDelta is { } pd)
        {
            if (rendering)
            {
                this.Info("privΔ vs baseline", Mb(pd) + " (not gated with --render: WPF is loaded)");
            }
            else
            {
                this.Check("privΔ vs baseline", pd <= MaxPrivateDelta, Mb(pd) + " ≤ " + Mb(MaxPrivateDelta));
            }
        }
        else
        {
            this.Info("privΔ vs baseline", "n/a (no baseline)");
        }

        this.Check("private growth (run)", privateGrowth <= MaxPrivateGrowth, SignedKb(privateGrowth) + " ≤ +64KB");
        var loopAlloc = this.Loop.SteadyAllocatedBytes + this.Loop.LoopOverheadBytes;
        this.Check(
            "alloc in loop",
            loopAlloc == 0,
            this.Loop.SteadyAllocatedBytes.ToString(CultureInfo.InvariantCulture) + " B samplers (WAN excluded) + "
                + this.Loop.LoopOverheadBytes.ToString(CultureInfo.InvariantCulture) + " B loop overhead == 0");
        if (rendering)
        {
            this.Info("gc0 (run)", gc0.ToString(CultureInfo.InvariantCulture) + " (not gated with --render: WPF allocates on the UI thread)");
        }
        else
        {
            this.Check("gc0 (run)", gc0 == 0, gc0.ToString(CultureInfo.InvariantCulture) + " == 0");
        }

        this.CheckAvg("cpu", MaxCpuAvgMs);
        this.CheckAvg("net", MaxNetAvgMs);
        this.CheckAvg("disk", MaxDiskAvgMs);
        this.CheckAvg("proc", MaxProcAvgMs);

        var gpuChoice = this.ChooseGpu(out var gpuAvg);
        if (gpuChoice is not null)
        {
            this.Check("gpu " + gpuChoice + " avg", gpuAvg <= MaxGpuAvgMs, F(gpuAvg, "0.000") + "ms ≤ " + F(MaxGpuAvgMs, "0") + "ms");
        }

        if (this.Loop.SamplerErrors > 0)
        {
            this.Check("sampler exceptions", false, this.Loop.SamplerErrors.ToString(CultureInfo.InvariantCulture) + " == 0");
        }

        var pass = true;
        var renderPass = true;
        foreach (var c in this.checks)
        {
            var status = c.Detail.EndsWith("[info]", StringComparison.Ordinal) ? "info " : c.Pass ? "pass " : "FAIL ";
            output.WriteLine("CHECK       " + status + c.Name + ": " + c.Detail);
            pass &= c.Pass;
            if (c.Name == "cpuΔ render")
            {
                renderPass = c.Pass;
            }
        }

        var result = new StringBuilder();
        result.Append("RESULT ").Append(pass ? "PASS" : "FAIL")
              .Append(" cpuΔ=").Append(F(samplersCpuDelta, "0.000"))
              .Append(" privΔ=").Append(privateDelta is { } p ? Mb(p) : "n/a")
              .Append(" allocSteady=").Append(this.Loop.SteadyAllocatedBytes.ToString(CultureInfo.InvariantCulture))
              .Append(" gpuChoice=").Append(gpuChoice ?? "n/a")
              .Append(" render=").Append(this.Harness is null ? "n/a" : renderPass ? "PASS" : "FAIL");
        this.Summary("result", pass ? "PASS" : "FAIL");
        this.WriteCsv(output);
        output.WriteLine(result.ToString()); // always the last line
        return pass ? 0 : 1;
    }

    private static string F(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    private void CheckAvg(string name, double maxMs)
    {
        foreach (var s in this.Samplers)
        {
            if (s.Name == name && s.Stats.Calls > 0)
            {
                this.Check(name + " avg", s.Stats.AverageMs <= maxMs, F(s.Stats.AverageMs, "0.000") + "ms ≤ " + F(maxMs, "0.0") + "ms");
            }
        }
    }

    private string? ChooseGpu(out double avg)
    {
        string? choice = null;
        avg = double.MaxValue;
        foreach (var s in this.Samplers)
        {
            var initError = s switch
            {
                GpuD3dkmtSampler d => d.InitError,
                GpuPdhSampler p => p.InitError,
                _ => "not a gpu sampler",
            };
            if (initError is null && s.Stats.Calls > 0 && s.Stats.AverageMs < avg)
            {
                avg = s.Stats.AverageMs;
                choice = s.Name[4..]; // "gpu-d3dkmt" → "d3dkmt"
            }
        }

        return choice;
    }

    private void Check(string name, bool pass, string detail)
    {
        this.checks.Add((name, pass, detail));
        this.Summary("check:" + name, pass ? "pass" : "FAIL");
    }

    private void Info(string name, string detail) => this.checks.Add((name, true, detail + " [info]"));

    private void Summary(string key, string value) => this.csv.Append("summary,").Append(key).Append(',').Append(value).AppendLine();

    private void WriteCsv(TextWriter output)
    {
        if (this.Options.CsvPath is null)
        {
            return;
        }

        File.WriteAllText(this.Options.CsvPath, this.csv.ToString(), new UTF8Encoding(false));
        output.WriteLine("CSV         " + this.Options.CsvPath);
    }
}
