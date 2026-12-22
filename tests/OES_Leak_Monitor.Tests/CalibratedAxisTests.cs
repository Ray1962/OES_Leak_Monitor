using System;
using System.Collections.Generic;
using Aqst.OesSpectrometer.Models;
using OES_Leak_Monitor;
using Xunit;

namespace OES_Leak_Monitor.Tests;

/// <summary>
/// The published wavelength calibration (#166). A frame on the calibrated axis already sits on the
/// true wavelengths, so the per-line wavelength corrections — written to follow the factory axis's
/// drift — must not be added on top; a factory-axis frame still gets them. A Golden Run records
/// which kind of axis it was captured on, and only a change of kind says "capture a new one".
/// </summary>
public class CalibratedAxisTests
{
    private const string Calibration = "OS361AC55018866/20261222-213207";

    private static LeakMonitorSettings Corrected()
    {
        var settings = LeakMonitorSettings.CreateDefault();
        settings.Enabled = true;
        settings.WavelengthCorrections.Add(new WavelengthCorrection { Species = "N2", WavelengthNm = 337.1, OffsetNm = 0.10 });
        settings.WavelengthCorrections.Add(new WavelengthCorrection { Species = "Ar", WavelengthNm = 750.4, OffsetNm = 0.30 });
        return settings;
    }

    private static readonly DateTime Epoch = new(2026, 12, 23, 9, 0, 0);

    /// <summary>A flat frame on a 0.5 nm axis from 200 to 900 nm.</summary>
    private static SpectrumSample Frame(bool calibrated, double seconds = 0, double startNm = 200)
    {
        var wl = new float[1401];
        var inten = new float[wl.Length];
        for (int i = 0; i < wl.Length; i++)
        {
            wl[i] = (float)(startNm + i * 0.5);
            inten[i] = 1000f;
        }
        return calibrated
            ? new CalibratedSpectrumSample
            {
                Timestamp = Epoch.AddSeconds(seconds), Wavelengths = wl, Intensities = inten,
                IntegrationTime = 10, AverageCount = 1, SerialNumber = "OS361AC55018866",
                WavelengthCalibration = Calibration,
            }
            : new SpectrumSample
            {
                Timestamp = Epoch.AddSeconds(seconds), Wavelengths = wl, Intensities = inten,
                IntegrationTime = 10, AverageCount = 1, SerialNumber = "OS361AC55018866",
            };
    }

    [Fact]
    public void Calibrated_frames_are_measured_at_the_catalog_wavelengths_and_factory_frames_at_the_corrected_ones()
    {
        using var engine = new LeakMonitorEngine(Corrected());
        Assert.Equal(337.2, engine.SlotTable.Slot(1)!.SignalWavelengthNm, 6);

        engine.ProcessSample(Frame(calibrated: true));

        Assert.Equal(337.1, engine.SlotTable.Slot(1)!.SignalWavelengthNm, 6);
        Assert.Equal(750.4, engine.SlotTable.Slot(1)!.ReferenceWavelengthNm, 6);

        engine.ProcessSample(Frame(calibrated: false, seconds: 1));

        Assert.Equal(337.2, engine.SlotTable.Slot(1)!.SignalWavelengthNm, 6);
        Assert.Equal(750.7, engine.SlotTable.Slot(1)!.ReferenceWavelengthNm, 6);
    }

    [Fact]
    public void Ratio_edits_reloaded_on_a_calibrated_axis_still_take_no_correction()
    {
        using var engine = new LeakMonitorEngine(Corrected());
        engine.ProcessSample(Frame(calibrated: true));

        engine.ReloadRatios();

        Assert.Equal(337.1, engine.SlotTable.Slot(1)!.SignalWavelengthNm, 6);
    }

    [Fact]
    public void A_golden_run_captured_on_the_factory_axis_asks_for_a_new_one_on_the_calibrated_axis()
    {
        var settings = Corrected();
        settings.GoldenRuns.Add(new GoldenRun
        {
            Name = "G",
            // Written before #166: no calibratedAxis field, so it reads as the factory axis.
            Acquisition = new AcquisitionFingerprint { AxisLength = 1401, AxisStartNm = 200, AxisEndNm = 900 },
        });
        settings.ActiveGoldenRun = "G";
        using var engine = new LeakMonitorEngine(settings);
        engine.ConfigureAcquisition(new DeviceSettings { IntegrationTimeMs = 10, AverageCount = 1 });
        LeakMonitorSnapshot? last = null;
        engine.SampleProcessed += (_, s) => last = s;

        engine.ProcessSample(Frame(calibrated: true));

        Assert.NotNull(last);
        Assert.Contains("wavelength axis factory → calibrated", last.AcquisitionWarning);
    }

    [Fact]
    public void A_stored_fingerprint_without_the_axis_kind_reads_as_the_factory_axis()
    {
        // As written before #166: no calibratedAxis key, and before the axis fields too.
        var stored = System.Text.Json.JsonSerializer.Deserialize<AcquisitionFingerprint>(
            """{"integrationTimeMs":10,"averageCount":1}""",
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase })!;
        var live = new AcquisitionFingerprint
        {
            IntegrationTimeMs = 10, AverageCount = 1,
            AxisLength = 1401, AxisStartNm = 200, AxisEndNm = 900, CalibratedAxis = true,
        };

        Assert.False(stored.CalibratedAxis);
        Assert.Equal("wavelength axis factory → calibrated", live.Differences(stored));
    }

    // --- switching axis while judging or capturing ----------------------------

    private const double Line = 350.0;

    /// <summary>A frame on a 0.5 nm axis from 300 nm whose 348–352 nm band reads <paramref name="level"/>,
    /// wide enough that the corrected and the catalog window both see it.</summary>
    private static SpectrumSample LineFrame(double seconds, double level, bool calibrated)
    {
        const int n = 1000;
        var wl = new float[n];
        var inten = new float[n];
        for (int i = 0; i < n; i++)
        {
            wl[i] = (float)(300.0 + i * 0.5);
            inten[i] = Math.Abs(wl[i] - Line) <= 2.0 ? (float)level : 1000f + (i % 2 == 0 ? 1f : -1f);
        }
        var t = Epoch.AddSeconds(seconds);
        return calibrated
            ? new CalibratedSpectrumSample
            {
                Timestamp = t, Wavelengths = wl, Intensities = inten, SerialNumber = "OS361AC55018866",
                IsSimulated = true, WavelengthCalibration = Calibration,
            }
            : new SpectrumSample
            {
                Timestamp = t, Wavelengths = wl, Intensities = inten, SerialNumber = "OS361AC55018866",
                IsSimulated = true,
            };
    }

    /// <summary>One alarm ratio on N2 350 nm, corrected by +0.5 nm on the factory axis.</summary>
    private static LeakMonitorEngine LineEngine()
    {
        var settings = new LeakMonitorSettings { Enabled = true, SuppressAlarmsInTestMode = false, RequireTwoForAlarm = false };
        settings.WavelengthCorrections.Add(new WavelengthCorrection { Species = "N2", WavelengthNm = Line, OffsetNm = 0.5 });
        settings.Ratios.Add(new RatioDefinition
        {
            Key = "R", DisplayName = "R", Enabled = true, Role = RatioRole.Alarm,
            MonitorMode = MonitorMode.AbsoluteIntensity, MinSnr = 0,
            SigmaWarn = 3, SigmaAlarm = 6, EmaTauSeconds = 0.1, ConfirmSeconds = 2.0,
            Numerator = new LineRegion { Label = "N2 350.0", CenterNm = Line, HalfWidthNm = 0.5, Mode = LineExtractMode.RawMean },
            Denominator = new LineRegion { Label = "X 500", CenterNm = 500, HalfWidthNm = 0.5, Mode = LineExtractMode.RawMean },
        });
        var engine = new LeakMonitorEngine(settings);
        engine.ConfigureTrigger(new LoggerSettings
        {
            TriggerMode = TriggerMode.SpectrumPercentile, TriggerPercentile = 99, SaveStartThresholdIntensity = 100,
        });
        return engine;
    }

    private static double Feed(LeakMonitorEngine engine, double from, double seconds, double level, bool calibrated)
    {
        double t = from;
        for (; t < from + seconds; t += 0.5) engine.ProcessSample(LineFrame(t, level, calibrated));
        return t;
    }

    [Fact]
    public void A_latched_alarm_survives_the_switch_to_the_calibrated_axis()
    {
        using var engine = LineEngine();
        engine.BeginGoldenRunCapture("b", seconds: 2);
        double t = Feed(engine, 0, 3, 1000, calibrated: false);
        t = Feed(engine, t, 4, 2000, calibrated: false);
        t = Feed(engine, t, 2, 1000, calibrated: false);
        Assert.True(engine.HasLatchedAlarm);
        Assert.Equal(350.5, engine.SlotTable.Slot(1)!.SignalWavelengthNm, 6);

        Feed(engine, t, 0.5, 1000, calibrated: true);

        Assert.Equal(350.0, engine.SlotTable.Slot(1)!.SignalWavelengthNm, 6);
        Assert.True(engine.HasLatchedAlarm);
    }

    [Fact]
    public void A_capture_across_a_switch_of_axis_is_discarded_and_says_why()
    {
        using var engine = LineEngine();
        GoldenRunCaptureResult? result = null;
        engine.GoldenRunCaptureFinished += (_, r) => result = r;
        LeakMonitorSnapshot? last = null;
        engine.SampleProcessed += (_, s) => last = s;
        engine.BeginGoldenRunCapture("across", seconds: 10);
        double t = Feed(engine, 0, 3, 1000, calibrated: false);

        Feed(engine, t, 0.5, 1000, calibrated: true);

        Assert.NotNull(result);
        Assert.False(result.Accepted);
        Assert.Equal("across", result.Run.Name);
        Assert.Contains("wavelength axis changed", Assert.Single(result.Rejected).Reason);
        Assert.False(last!.CaptureActive);
        Assert.DoesNotContain(engine.Settings.GoldenRuns, g => g.Name == "across");
    }

    [Fact]
    public void The_engine_says_which_axis_the_frames_it_judges_are_on()
    {
        using var engine = LineEngine();
        var seen = new List<string?>();
        engine.WavelengthAxisChanged += (_, c) => seen.Add(c);

        double t = Feed(engine, 0, 1, 1000, calibrated: false);
        t = Feed(engine, t, 1, 1000, calibrated: true);
        Feed(engine, t, 1, 1000, calibrated: false);

        Assert.Equal(new string?[] { Calibration, null }, seen);
    }

    [Fact]
    public void A_new_calibration_of_an_already_calibrated_axis_is_not_a_change()
    {
        var calibratedBefore = new AcquisitionFingerprint { AxisLength = 1401, AxisStartNm = 200, AxisEndNm = 900, CalibratedAxis = true };
        var recalibrated = new AcquisitionFingerprint { AxisLength = 1401, AxisStartNm = 200.1, AxisEndNm = 899.9, CalibratedAxis = true };

        Assert.Equal("", recalibrated.Differences(calibratedBefore));
    }

    [Fact]
    public void Leaving_the_calibrated_axis_is_reported_too()
    {
        var calibrated = new AcquisitionFingerprint { AxisLength = 1401, AxisStartNm = 200, AxisEndNm = 900, CalibratedAxis = true };
        var factory = new AcquisitionFingerprint { AxisLength = 1401, AxisStartNm = 200, AxisEndNm = 900 };

        Assert.Equal("wavelength axis calibrated → factory", factory.Differences(calibrated));
    }

    [Theory]
    [InlineData(false, null, "off")]
    [InlineData(true, null, "factory axis")]
    [InlineData(true, Calibration, "not applied")]
    public void The_wavelength_tab_says_whether_the_corrections_apply(bool on, string? version, string expected)
    {
        var text = WavelengthCorrectionViewModel.AxisStatusText(on, version);

        Assert.Contains(expected, text);
        if (version is not null) Assert.Contains(version, text);
    }
}
