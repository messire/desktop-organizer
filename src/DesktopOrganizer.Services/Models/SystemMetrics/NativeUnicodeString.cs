namespace DesktopOrganizer.Services.Models.SystemMetrics;

/// <summary>
/// <c>UNICODE_STRING</c>: a counted, not necessarily null-terminated UTF-16 string. <see cref="Buffer"/> points
/// into memory owned by whoever filled the enclosing structure (for process information: the caller's buffer).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NativeUnicodeString
{
    /// <summary>Length of the string in bytes (not characters), without a terminator.</summary>
    public ushort Length;

    /// <summary>Capacity of <see cref="Buffer"/> in bytes.</summary>
    public ushort MaximumLength;

    /// <summary>Pointer to the first UTF-16 code unit, or zero.</summary>
    public nint Buffer;
}
