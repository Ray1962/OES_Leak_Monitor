using System.IO;

namespace OES_Leak_Monitor;

/// <summary>
/// Which wavelength axis a recording was taken on, from the first cell of its header (Core 0.1.14+):
/// <c>WaveLength[calibrated:{serial}/{folder}]</c> is the instrument's published calibrated axis;
/// <c>WaveLength[serial:…]</c> and plain <c>WaveLength</c> are the factory axis. The parser the
/// readers share (<c>RecordingCsvParser</c>) skips this cell, so the few places that care — the
/// Baseline Builder and Replay (#166) — read it here.
/// </summary>
public static class RecordingAxis
{
    private const string CalibratedPrefix = "WaveLength[calibrated:";

    /// <summary>The calibration <c>{serial}/{folder}</c> named by a header line; null on the factory axis.</summary>
    public static string? CalibrationOf(string? headerLine)
    {
        if (string.IsNullOrEmpty(headerLine)) return null;
        var line = headerLine.TrimStart('\uFEFF');
        int comma = line.IndexOf(',');
        var first = comma < 0 ? line : line[..comma];
        return first.StartsWith(CalibratedPrefix, StringComparison.Ordinal) && first.EndsWith(']') &&
               first.Length > CalibratedPrefix.Length + 1
            ? first[CalibratedPrefix.Length..^1]
            : null;
    }

    /// <summary>The calibration named by the first line of <paramref name="reader"/>; null on the factory axis.</summary>
    public static string? CalibrationOf(TextReader reader) => CalibrationOf(reader.ReadLine());
}
