using System.Globalization;
using System.IO;

namespace SysmonProbe;

/// <summary>Sampler selection flags for <c>--samplers</c>.</summary>
[Flags]
internal enum SamplerSet
{
    None = 0,
    Cpu = 1,
    Proc = 2,
    Gpu = 4,
    Net = 8,
    Disk = 16,
    Ping = 32,
    Lan = 64,
    Wan = 128,
    All = Cpu | Proc | Gpu | Net | Disk | Ping | Lan | Wan,
}

/// <summary>GPU method for <c>--gpu</c>.</summary>
internal enum GpuMode
{
    D3dkmt,
    Pdh,
    Both,
    None,
}

/// <summary>Render harness mode for <c>--render</c>.</summary>
internal enum RenderMode
{
    None,
    Layered,
    Opaque,
}

/// <summary>Parsed command line (docs/PLANS/system-monitor-plan.md §0.2).</summary>
internal sealed class ProbeOptions
{
    public const string Usage =
        "usage: sysmon-probe [--duration 120] [--warmup 10] [--samplers all|cpu,proc,gpu,net,disk,ping,lan,wan]\n" +
        "                    [--gpu d3dkmt|pdh|both|none] [--render none|layered|opaque] [--render-size 420x900]\n" +
        "                    [--ping-host 1.1.1.1] [--wan] [--compare Rainmeter] [--baseline]\n" +
        "                    [--baseline-file <path>] [--csv <path>]\n" +
        "exit codes: 0 = PASS, 1 = FAIL, 2 = launch error";

    public int DurationSeconds { get; private set; } = 120;

    public int WarmupSeconds { get; private set; } = 10;

    public SamplerSet Samplers { get; private set; } = SamplerSet.All;

    public GpuMode Gpu { get; private set; } = GpuMode.D3dkmt;

    public RenderMode Render { get; private set; } = RenderMode.None;

    public double RenderWidth { get; private set; } = 420;

    public double RenderHeight { get; private set; } = 900;

    public string PingHost { get; private set; } = "1.1.1.1";

    public bool Wan { get; private set; }

    public string? Compare { get; private set; }

    public bool Baseline { get; private set; }

    public string BaselineFile { get; private set; } = Path.Combine(AppContext.BaseDirectory, "sysmon-probe-baseline.txt");

    public string? CsvPath { get; private set; }

    public bool Help { get; private set; }

    /// <summary>Notes about implicit adjustments (printed in the header).</summary>
    public List<string> Notes { get; } = [];

    /// <summary>Parses the arguments; returns null and sets <paramref name="error"/> on invalid input.</summary>
    public static ProbeOptions? Parse(string[] args, out string? error)
    {
        var o = new ProbeOptions();
        error = null;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            string? Value()
            {
                if (i + 1 >= args.Length)
                {
                    return null;
                }

                i++;
                return args[i];
            }

            switch (arg)
            {
                case "--help":
                case "-h":
                case "/?":
                    o.Help = true;
                    break;
                case "--duration":
                    if (!TryPositive(Value(), out var duration))
                    {
                        error = "--duration expects a positive number of seconds";
                        return null;
                    }

                    o.DurationSeconds = duration;
                    break;
                case "--warmup":
                    if (!int.TryParse(Value(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var warmup) || warmup < 0)
                    {
                        error = "--warmup expects a non-negative number of seconds";
                        return null;
                    }

                    o.WarmupSeconds = warmup;
                    break;
                case "--samplers":
                    if (!TryParseSamplers(Value(), out var set))
                    {
                        error = "--samplers expects all or a comma list of cpu,proc,gpu,net,disk,ping,lan,wan";
                        return null;
                    }

                    o.Samplers = set;
                    break;
                case "--gpu":
                    switch (Value())
                    {
                        case "d3dkmt": o.Gpu = GpuMode.D3dkmt; break;
                        case "pdh": o.Gpu = GpuMode.Pdh; break;
                        case "both": o.Gpu = GpuMode.Both; break;
                        case "none": o.Gpu = GpuMode.None; break;
                        default:
                            error = "--gpu expects d3dkmt|pdh|both|none";
                            return null;
                    }

                    break;
                case "--render":
                    switch (Value())
                    {
                        case "none": o.Render = RenderMode.None; break;
                        case "layered": o.Render = RenderMode.Layered; break;
                        case "opaque": o.Render = RenderMode.Opaque; break;
                        default:
                            error = "--render expects none|layered|opaque";
                            return null;
                    }

                    break;
                case "--render-size":
                    var size = Value();
                    var x = size?.IndexOf('x', StringComparison.OrdinalIgnoreCase) ?? -1;
                    if (size is null || x <= 0
                        || !TryPositive(size[..x], out var w) || !TryPositive(size[(x + 1)..], out var h))
                    {
                        error = "--render-size expects WIDTHxHEIGHT in DIP, e.g. 420x900";
                        return null;
                    }

                    o.RenderWidth = w;
                    o.RenderHeight = h;
                    break;
                case "--ping-host":
                    var host = Value();
                    if (string.IsNullOrWhiteSpace(host))
                    {
                        error = "--ping-host expects a host name or IPv4 address";
                        return null;
                    }

                    o.PingHost = host;
                    break;
                case "--wan":
                    o.Wan = true;
                    break;
                case "--compare":
                    var name = Value();
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        error = "--compare expects a process image name, e.g. Rainmeter";
                        return null;
                    }

                    o.Compare = name;
                    break;
                case "--baseline":
                    o.Baseline = true;
                    break;
                case "--baseline-file":
                    var file = Value();
                    if (string.IsNullOrWhiteSpace(file))
                    {
                        error = "--baseline-file expects a path";
                        return null;
                    }

                    o.BaselineFile = Path.GetFullPath(file);
                    break;
                case "--csv":
                    var csv = Value();
                    if (string.IsNullOrWhiteSpace(csv))
                    {
                        error = "--csv expects a path";
                        return null;
                    }

                    o.CsvPath = Path.GetFullPath(csv);
                    break;
                default:
                    error = "unknown argument: " + arg;
                    return null;
            }
        }

        o.Normalize();
        return o;
    }

    public bool Has(SamplerSet flag) => (this.Samplers & flag) != 0;

    private static bool TryPositive(string? text, out int value) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value > 0;

    private static bool TryParseSamplers(string? text, out SamplerSet set)
    {
        set = SamplerSet.None;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part)
            {
                case "all": set |= SamplerSet.All; break;
                case "cpu": set |= SamplerSet.Cpu; break;
                case "proc": set |= SamplerSet.Proc; break;
                case "gpu": set |= SamplerSet.Gpu; break;
                case "net": set |= SamplerSet.Net; break;
                case "disk": set |= SamplerSet.Disk; break;
                case "ping": set |= SamplerSet.Ping; break;
                case "lan": set |= SamplerSet.Lan; break;
                case "wan": set |= SamplerSet.Wan; break;
                default: return false;
            }
        }

        return set != SamplerSet.None;
    }

    private void Normalize()
    {
        // WAN is opt-in: it only runs with --wan (and --wan alone enables it).
        if (this.Wan)
        {
            this.Samplers |= SamplerSet.Wan;
        }
        else if (this.Has(SamplerSet.Wan))
        {
            this.Samplers &= ~SamplerSet.Wan;
            if ((this.Samplers & ~SamplerSet.Wan) != SamplerSet.None)
            {
                this.Notes.Add("wan skipped: pass --wan to enable the WAN request");
            }
        }

        if (!this.Has(SamplerSet.Gpu))
        {
            this.Gpu = GpuMode.None;
        }
        else if (this.Gpu == GpuMode.None)
        {
            this.Samplers &= ~SamplerSet.Gpu;
        }

        if (this.Baseline)
        {
            this.Samplers = SamplerSet.None;
            this.Gpu = GpuMode.None;
            this.Compare = null;
            if (this.Render != RenderMode.None)
            {
                this.Notes.Add("--baseline ignores --render: the baseline is the bare runtime + timer loop");
                this.Render = RenderMode.None;
            }

            return;
        }

        if ((this.Gpu != GpuMode.None || this.Compare is not null) && !this.Has(SamplerSet.Proc))
        {
            this.Samplers |= SamplerSet.Proc;
            this.Notes.Add("proc enabled implicitly: gpu/--compare read the process snapshot");
        }
    }
}
