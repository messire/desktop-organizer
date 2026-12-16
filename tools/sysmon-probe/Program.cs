using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using SysmonProbe.Measure;
using SysmonProbe.Render;
using SysmonProbe.Samplers;
using static SysmonProbe.NativeMethods;

namespace SysmonProbe;

/// <summary>
/// Stage 0 measurement spike of the system-monitor panel (docs/PLANS/system-monitor-plan.md). Measures what the
/// planned samplers cost in steady state (CPU, private bytes, allocations, per-call time), optionally the cost of a
/// layered vs opaque WPF window repainted at 1 Hz, and compares against a foreign process (Rainmeter.exe).
/// Exit codes: 0 = PASS, 1 = FAIL, 2 = launch error.
/// </summary>
internal static class Program
{
    private const string Version = "1.0";

    [STAThread]
    private static int Main(string[] args)
    {
        // The report uses Δ and ≤; the default OEM code page of a console cannot show them.
        Console.OutputEncoding = new UTF8Encoding(false);
        var options = ProbeOptions.Parse(args, out var error);
        if (options is null)
        {
            Console.Error.WriteLine("error: " + error);
            Console.Error.WriteLine(ProbeOptions.Usage);
            return 2;
        }

        if (options.Help)
        {
            Console.WriteLine(ProbeOptions.Usage);
            return 0;
        }

        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("error: Windows is required");
            return 2;
        }

        if (!SelfCheck(out var layoutError))
        {
            Console.Error.WriteLine("error: " + layoutError);
            return 2;
        }

        var cores = Environment.ProcessorCount;
        var foreign = options.Compare is null ? null : new ForeignProcessCost(options.Compare);
        var samplers = new List<ISampler>();
        try
        {
            int d3dIndex;
            int pdhIndex;
            try
            {
                BuildSamplers(options, cores, foreign, samplers, out d3dIndex, out pdhIndex);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Net.Sockets.SocketException or ArgumentException)
            {
                Console.Error.WriteLine("error: sampler initialisation failed: " + ex.Message);
                return 2;
            }

            WriteHeader(options, cores, samplers);
            var harness = options.Render == RenderMode.None
                ? null
                : new RenderHarness(options.Render == RenderMode.Layered, options.RenderWidth, options.RenderHeight);
            var bothGpu = options.Gpu == GpuMode.Both;
            using var loop = new SamplingLoop(
                [.. samplers],
                bothGpu ? d3dIndex : -1,
                bothGpu ? pdhIndex : -1,
                foreign,
                harness,
                options.WarmupSeconds,
                options.DurationSeconds);

            var loopError = RunLoop(loop, harness);
            if (loopError is not null || !loop.Completed)
            {
                Console.Error.WriteLine("error: sampling loop failed: " + (loopError?.ToString() ?? "did not complete"));
                return 2;
            }

            var report = new Report
            {
                Options = options,
                Samplers = [.. samplers],
                Loop = loop,
                LogicalCores = cores,
                Foreign = foreign,
                Harness = harness,
                Baseline = options.Baseline ? null : BaselineData.TryLoad(options.BaselineFile),
            };
            return report.Write(Console.Out);
        }
        finally
        {
            foreach (var s in samplers)
            {
                s.Dispose();
            }
        }
    }

    private static Exception? RunLoop(SamplingLoop loop, RenderHarness? harness)
    {
        Exception? failure = null;
        if (harness is null)
        {
            var thread = new Thread(() =>
            {
                try
                {
                    loop.Run();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    failure = ex;
                }
            })
            {
                Name = "sysmon-probe sampler",
            };
            thread.Start();
            thread.Join();
            return failure;
        }

        // Render mode: the WPF dispatcher owns this (STA) thread; the sampling loop runs on its own thread and shuts
        // the application down when the measurement window ends.
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var sampler = new Thread(() =>
        {
            try
            {
                loop.Run();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failure = ex;
            }
            finally
            {
                app.Dispatcher.BeginInvoke(() =>
                {
                    harness.Close();
                    app.Shutdown();
                });
            }
        })
        {
            Name = "sysmon-probe sampler",
        };

        app.Startup += (_, _) =>
        {
            harness.Show();
            sampler.Start();
        };
        try
        {
            _ = app.Run();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure ??= ex; // e.g. the window could not be shown; the sampler thread may never have started
        }

        if (sampler.ThreadState != ThreadState.Unstarted)
        {
            sampler.Join();
        }

        return failure;
    }

    private static void BuildSamplers(ProbeOptions o, int cores, ForeignProcessCost? foreign, List<ISampler> samplers, out int d3dIndex, out int pdhIndex)
    {
        d3dIndex = -1;
        pdhIndex = -1;
        int Calls(int period) => (o.DurationSeconds / period) + 4;

        if (o.Has(SamplerSet.Cpu))
        {
            samplers.Add(new CpuCoreSampler(Calls(1)));
        }

        ProcessSampler? processes = null;
        if (o.Has(SamplerSet.Proc))
        {
            processes = new ProcessSampler(Calls(2), cores, foreign);
            samplers.Add(processes);
        }

        // GPU samplers read the process snapshot taken in the same tick, so they are registered after "proc".
        if (processes is not null && (o.Gpu == GpuMode.D3dkmt || o.Gpu == GpuMode.Both))
        {
            d3dIndex = samplers.Count;
            samplers.Add(new GpuD3dkmtSampler(Calls(2), processes));
        }

        if (processes is not null && (o.Gpu == GpuMode.Pdh || o.Gpu == GpuMode.Both))
        {
            pdhIndex = samplers.Count;
            samplers.Add(new GpuPdhSampler(Calls(2), processes));
        }

        if (o.Has(SamplerSet.Net))
        {
            samplers.Add(new NetSampler(Calls(1)));
        }

        if (o.Has(SamplerSet.Disk))
        {
            samplers.Add(new DiskSampler(Calls(30)));
        }

        if (o.Has(SamplerSet.Ping))
        {
            samplers.Add(new PingSampler(Calls(5), o.PingHost));
        }

        if (o.Has(SamplerSet.Lan))
        {
            samplers.Add(new LanIpSampler(Calls(60)));
        }

        if (o.Has(SamplerSet.Wan))
        {
            samplers.Add(new WanIpSampler(Calls(15 * 60)));
        }
    }

    private static void WriteHeader(ProbeOptions o, int cores, List<ISampler> samplers)
    {
        var names = new List<string>(samplers.Count);
        foreach (var s in samplers)
        {
            names.Add(s.Name);
        }
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"sysmon-probe {Version}  cores={cores}  duration={o.DurationSeconds}s  warmup={o.WarmupSeconds}s  gpu={o.Gpu.ToString().ToLowerInvariant()}  render={o.Render.ToString().ToLowerInvariant()}  baseline={(o.Baseline ? "record" : "compare")}"));
        Console.WriteLine("os=" + Environment.OSVersion.VersionString + "  samplers=" + (names.Count == 0 ? "none" : string.Join(',', names)) + (o.Compare is null ? string.Empty : "  compare=" + o.Compare));
        foreach (var note in o.Notes)
        {
            Console.WriteLine("note: " + note);
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"measuring: {o.WarmupSeconds}s warmup + {o.DurationSeconds}s steady state; keep the machine idle..."));
    }

    /// <summary>Verifies the 64-bit struct layouts the samplers read through raw pointers.</summary>
    private static unsafe bool SelfCheck(out string? error)
    {
        error = null;
        if (!Environment.Is64BitProcess)
        {
            error = "a 64-bit process is required (struct layouts are the 64-bit ones)";
            return false;
        }

        var checks = new (string Name, long Actual, long Expected)[]
        {
            ("sizeof(SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION)", sizeof(SystemProcessorPerformanceInformation), 48),
            ("SYSTEM_PROCESS_INFORMATION.CreateTime", Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.CreateTime)), 32),
            ("SYSTEM_PROCESS_INFORMATION.ImageName", Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.ImageName)), 56),
            ("SYSTEM_PROCESS_INFORMATION.UniqueProcessId", Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.UniqueProcessId)), 80),
            ("SYSTEM_PROCESS_INFORMATION.WorkingSetSize", Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.WorkingSetSize)), 144),
            ("SYSTEM_PROCESS_INFORMATION.PagefileUsage", Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.PagefileUsage)), 184),
            ("sizeof(MIB_IF_ROW2)", sizeof(MibIfRow2), 1352),
            ("sizeof(PDH_FMT_COUNTERVALUE_ITEM_W)", sizeof(PdhFmtCounterValueItemDouble), 24),
            ("PDH_FMT_COUNTERVALUE_ITEM_W.doubleValue", Marshal.OffsetOf<PdhFmtCounterValueItemDouble>(nameof(PdhFmtCounterValueItemDouble.DoubleValue)), 16),
            ("sizeof(D3DKMT_ADAPTERINFO)", sizeof(D3dkmtAdapterInfo), 20),
            ("sizeof(PROCESS_MEMORY_COUNTERS_EX)", sizeof(ProcessMemoryCountersEx), 80),
            ("ICMP_ECHO_REPLY.Data", Marshal.OffsetOf<IcmpEchoReply>(nameof(IcmpEchoReply.Data)), 16),
            ("sizeof(D3DKMT_ENUMADAPTERS2)", sizeof(D3dkmtEnumAdapters2), 16),
        };

        foreach (var (name, actual, expected) in checks)
        {
            if (actual != expected)
            {
                error = string.Create(CultureInfo.InvariantCulture, $"layout check failed: {name} = {actual}, expected {expected}");
                return false;
            }
        }

        return true;
    }
}
