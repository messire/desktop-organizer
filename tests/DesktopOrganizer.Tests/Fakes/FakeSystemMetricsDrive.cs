namespace DesktopOrganizer.Tests.Fakes;

/// <summary>
/// One logical drive of <see cref="FakeSystemMetricsApi"/>.
/// </summary>
internal sealed class FakeSystemMetricsDrive
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FakeSystemMetricsDrive"/> class.
    /// </summary>
    /// <param name="letter">Drive letter.</param>
    /// <param name="driveType">Win32 drive type (3 = fixed).</param>
    /// <param name="freeBytes">Free bytes.</param>
    /// <param name="totalBytes">Total bytes.</param>
    public FakeSystemMetricsDrive(char letter, uint driveType, ulong freeBytes, ulong totalBytes)
    {
        Letter = letter;
        DriveType = driveType;
        FreeBytes = freeBytes;
        TotalBytes = totalBytes;
        QuerySucceeds = true;
    }

    /// <summary>Gets the drive letter.</summary>
    public char Letter { get; }

    /// <summary>Gets the Win32 drive type.</summary>
    public uint DriveType { get; }

    /// <summary>Gets the free bytes.</summary>
    public ulong FreeBytes { get; }

    /// <summary>Gets the total bytes.</summary>
    public ulong TotalBytes { get; }

    /// <summary>Gets or sets a value indicating whether the free-space query succeeds.</summary>
    public bool QuerySucceeds { get; set; }
}
