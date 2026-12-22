using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Aqst.OesSpectrometer.Models;
using OES_Leak_Monitor;
using Xunit;

namespace OES_Leak_Monitor.Tests;

/// <summary>
/// Recordings say in their header which axis they were taken on (#166): a first cell
/// <c>WaveLength[calibrated:…]</c> is the published calibrated axis, anything else the factory
/// axis. The Baseline Builder and Replay treat a recording the way the engine treats a live frame
/// on the same axis — wavelength corrections only on the factory axis — and a baseline never pools
/// the two kinds.
/// </summary>
public class RecordedAxisTests
{
    private const string Version = "OS361AC55018866/20261222-213207";

    [Theory]
    [InlineData("WaveLength[calibrated:OS361AC55018866/20261222-213207],400.0,400.5", Version)]
    [InlineData("WaveLength[serial:OS361AC55018866],400.0,400.5", null)]
    [InlineData("WaveLength,400.0,400.5", null)]
    [InlineData("\uFEFFWaveLength[calibrated:OS361AC55018866/20261222-213207],400.0", Version)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_header_says_which_calibration_a_recording_is_on(string? header, string? expected)
    {
        Assert.Equal(expected, RecordingAxis.CalibrationOf(header));
    }

    [Fact]
    public void Corrections_apply_on_the_factory_axis_only()
    {
        var corrections = new List<WavelengthCorrection>
        {
            new() { Species = "Ar", WavelengthNm = 750.4, OffsetNm = 0.4 },
        };

        Assert.Single(WavelengthCalibration.LookupFor(corrections, calibratedAxis: false));
        Assert.Empty(WavelengthCalibration.LookupFor(corrections, calibratedAxis: true));
    }

    // --- Baseline Builder ----------------------------------------------------

    private static readonly DateTime Epoch = new(2026, 12, 23, 9, 0, 0);

    private static RecordingScan Scan(string path, bool calibratedAxis)
    {
        var wl = Enumerable.Range(0, 400).Select(i => (float)(300 + i * 0.5)).ToArray();
        var frames = Enumerable.Range(0, 100).Select(_ => wl.Select(_ => 2000f).ToArray()).ToList();
        var elapsed = Enumerable.Range(0, 100).Select(i => (double)i).ToList();
        var def = new RatioDefinition
        {
            Key = "R_test", DisplayName = "test", Enabled = true, MonitorMode = MonitorMode.AbsoluteIntensity, MinSnr = 0,
            Numerator = new LineRegion { Label = "X 350", CenterNm = 350, HalfWidthNm = 0.5, Mode = LineExtractMode.RawMean },
            Denominator = new LineRegion { Label = "X 400", CenterNm = 400, HalfWidthNm = 0.5, Mode = LineExtractMode.RawMean },
        };
        var gate = new PlasmaGate(new LoggerSettings
        {
            TriggerMode = TriggerMode.SpectrumPercentile, TriggerPercentile = 99, SaveStartThresholdIntensity = 100,
        });
        return BaselineBuilder.Scan(path, path, Epoch, wl, frames, elapsed, new[] { def }, gate, null, null,
            CancellationToken.None, calibratedAxis: calibratedAxis);
    }

    [Fact]
    public void A_baseline_built_from_calibrated_recordings_says_so()
    {
        var built = BaselineBuilder.Build(
            new[] { (Scan("a.csv", calibratedAxis: true), new SteadyWindow(0, 99)) },
            new BaselineBuildOptions { RunName = "cal", MinFrames = 60 });

        Assert.True(built.Accepted, built.Error);
        Assert.True(built.Run.Acquisition!.CalibratedAxis);
    }

    [Fact]
    public void Factory_and_calibrated_recordings_are_not_pooled()
    {
        var built = BaselineBuilder.Build(
            new[]
            {
                (Scan("factory.csv", calibratedAxis: false), new SteadyWindow(0, 99)),
                (Scan("calibrated.csv", calibratedAxis: true), new SteadyWindow(0, 99)),
            },
            new BaselineBuildOptions { RunName = "mixed", MinFrames = 60 });

        Assert.False(built.Accepted);
        Assert.Contains("factory.csv is on the factory wavelength axis and calibrated.csv on the calibrated one", built.Error);
    }

    // --- Replay --------------------------------------------------------------

    private static string Recording(string firstCell)
    {
        var path = Path.Combine(Path.GetTempPath(), $"replay-axis-{Guid.NewGuid():N}.csv");
        var sb = new StringBuilder($"{firstCell},400.0,400.5,401.0\n");
        for (int i = 0; i < 5; i++) sb.Append($"10:00:0{i}.000,1,2,3\n");
        File.WriteAllText(path, sb.ToString());
        return path;
    }

    private static SpectrumSample FirstReplayed(string path)
    {
        var src = new SpectrumReplaySource { Speed = SpectrumReplaySource.MaxSpeed };
        src.Load(path);
        src.Play();
        var device = new SpectrumSample
        {
            Timestamp = DateTime.Now, Wavelengths = new float[] { 400f, 400.5f, 401f },
            Intensities = new float[] { 1f, 1f, 1f }, SerialNumber = "TEST", IsSimulated = true,
        };
        // Replay runs on the wall clock; ten seconds leaves a slow CI agent plenty of room.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var tick = src.Advance(device);
            if (tick.Frames.Count > 0) return tick.Frames[0];
            Thread.Sleep(10);
        }
        throw new TimeoutException("the replay delivered nothing");
    }

    [Fact]
    public void A_replayed_calibrated_recording_is_on_the_calibrated_axis_and_a_factory_one_is_not()
    {
        var calibrated = Recording($"WaveLength[calibrated:{Version}]");
        var factory = Recording("WaveLength[serial:OS361AC55018866]");
        try
        {
            Assert.Equal(Version, CalibratedSpectrumSample.CalibrationOf(FirstReplayed(calibrated)));
            Assert.Null(CalibratedSpectrumSample.CalibrationOf(FirstReplayed(factory)));
        }
        finally
        {
            File.Delete(calibrated);
            File.Delete(factory);
        }
    }
}
