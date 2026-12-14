namespace DesktopOrganizer.Services.Models.SystemMetrics;

/// <summary>
/// <c>PDH_FMT_COUNTERVALUE_ITEM_W</c> formatted as <c>PDH_FMT_DOUBLE</c>. <see cref="Name"/> points into the
/// buffer that <c>PdhGetFormattedCounterArrayW</c> filled (null-terminated UTF-16).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PdhCounterValueItem
{
    /// <summary><c>PDH_CSTATUS_VALID_DATA</c>.</summary>
    public const uint StatusValidData = 0;

    /// <summary><c>PDH_CSTATUS_NEW_DATA</c>.</summary>
    public const uint StatusNewData = 1;

    /// <summary>Pointer to the null-terminated instance name.</summary>
    public nint Name;

    /// <summary>The formatted value.</summary>
    public PdhFormattedDouble Value;

    /// <summary>
    /// <c>PDH_FMT_COUNTERVALUE</c> with the <c>doubleValue</c> union member. A separate struct so its 8-byte
    /// alignment (from the union) is honoured on 32-bit as well.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct PdhFormattedDouble
    {
        /// <summary>Counter status (<c>PDH_CSTATUS_*</c>).</summary>
        public uint CStatus;

        /// <summary>The value.</summary>
        public double DoubleValue;
    }
}
