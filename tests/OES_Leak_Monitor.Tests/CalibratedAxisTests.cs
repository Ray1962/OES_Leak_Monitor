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

        Assert.Contains("wavelength axis factory → calibrated", last!.AcquisitionWarning);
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
