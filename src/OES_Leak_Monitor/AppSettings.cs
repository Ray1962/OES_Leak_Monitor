using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Aqst.OesApp.Core;

namespace OES_Leak_Monitor;

public sealed class AppSettings : IJsonOnDeserialized
{
    public string Version { get; set; } = "1.0";

    public List<DeviceSettings> Devices { get; set; } = new() { NewDevice(), NewDevice() };

    /// <summary>
    /// A fresh settings.json connects to the spectrometer, not to the synthetic generator. The
    /// framework ships <c>DeviceSettings.ForceTestMode = true</c>, which suits a demo but means
    /// a new PC — or one whose settings.json was deleted or rebuilt — runs the whole leak
    /// monitor on a sine wave until someone finds the checkbox on the Engineer-gated
    /// Configuration tab. There is nothing on screen that says the frames are fake except a
    /// "Test Mode: True" in the DevicePanel footer, and the CSVs it writes carry the ordinary
    /// prefix. Only the factory value changes: a stored <c>"forceTestMode": true</c> is a
    /// decision someone saved and is still honoured.
    /// </summary>
    public const bool DefaultForceTestMode = false;

    /// <summary>A <see cref="DeviceSettings"/> carrying this app's factory values.</summary>
    public static DeviceSettings NewDevice() => new() { ForceTestMode = DefaultForceTestMode };

    /// <summary>Trigger wavelength for a fresh settings.json — the N2 337.1 nm band head, kept
    /// to one decimal place (the line is at 337.1, not a round 337). Overrides the
    /// Aqst.OesApp.Core <c>LoggerSettings</c> default of 387 nm.</summary>
    public const float DefaultTriggerWavelengthNm = 337.1f;

    /// <summary>
    /// The recorder is armed on a fresh settings.json. The framework default is disarmed, which
    /// suits a general-purpose logger but not this one: a leak monitor that isn't recording has
    /// nothing to show when someone asks what the tool was doing an hour ago, and the arming
    /// switch lives on the Engineer-gated Configuration tab where an Operator never sees it.
    /// Only the factory value changes — a settings.json that says <c>"enabled": false</c> is a
    /// decision someone made and saved, and it is still honoured.
    /// </summary>
    public const bool DefaultLoggerEnabled = true;

    public LoggerSettings Logger { get; set; } = new()
    {
        TriggerWavelength = DefaultTriggerWavelengthNm,
        Enabled = DefaultLoggerEnabled,
    };
    public AccessControlConfig AccessControl { get; set; } = new();

    /// <summary>
    /// Put the device's frames on its published wavelength calibration
    /// (<c>%ProgramData%\Aqst\WavelengthCalibration</c>, written by OES_WavelengthCalibrator) when
    /// one fits. <b>Off by default</b>, unlike DualOes: the calibrated axis moves every line window,
    /// so the Golden Run and the leak-rate calibration have to be redone when it is turned on
    /// (#166). On a calibrated axis the wavelength corrections are not applied. No editor: set it
    /// in settings.json and restart.
    /// </summary>
    public bool ApplyWavelengthCalibration { get; set; }

    /// <summary>Actinometry leak-monitoring model configuration and Golden Run baselines.</summary>
    public LeakMonitorSettings LeakMonitor { get; set; } = LeakMonitorSettings.CreateDefault();

    /// <summary>
    /// Housekeeping for the data folder: when expired day folders are compressed (never
    /// deleted) and when to warn about free space. A settings.json predating this section
    /// gets the defaults.
    /// </summary>
    public DataRetentionSettings DataRetention { get; set; } = new();

    /// <summary>
    /// SECS/GEM equipment interface. Absent from a settings.json predating it, which leaves
    /// the interface disabled — see <see cref="SecsSettings.Enabled"/>.
    /// </summary>
    public SecsSettings Secs { get; set; } = new();

    /// <summary>
    /// Local HTTP + JSON interface for an in-house program on the same PC
    /// (docs/dev/remote-api.md). Absent from a settings.json predating it, which leaves it
    /// off — see <see cref="Remote.RemoteApiSettings.Enabled"/>.
    /// </summary>
    public Remote.RemoteApiSettings RemoteApi { get; set; } = new();

    /// <summary>
    /// How much history the two live trend charts keep — the Monitor tab's Wavelength Trend and
    /// the Leak Monitor's % -of-baseline chart. One setting for both: they sit in the same app
    /// and are read together, and a run whose interesting stretch is 45 minutes long is 45
    /// minutes long on both. Clamped to
    /// <see cref="MinTrendRetentionMinutes"/>..<see cref="MaxTrendRetentionMinutes"/> on load —
    /// the charts hold every point in memory, so the ceiling is a real limit, not a preference.
    /// </summary>
    public int TrendRetentionMinutes { get; set; } = DefaultTrendRetentionMinutes;

    public const int DefaultTrendRetentionMinutes = 30;
    public const int MinTrendRetentionMinutes = 1;
    /// <summary>8 hours. At 5 Hz that is ~144 000 points per line and six lines on the Monitor
    /// trend, which OxyPlot still draws — beyond it the chart, not the data, becomes the
    /// problem. Use Recordings to review anything longer.</summary>
    public const int MaxTrendRetentionMinutes = 480;

    /// <summary>
    /// Optional full-spectrum CSV played back as the spectrum stream while in Test Mode
    /// (no spectrometer attached). Null/empty → use the built-in synthetic generator.
    /// Persisted so the last-used simulation file is reused on the next launch.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SimulationCsvPath { get; set; }

    /// <summary>
    /// Fast-forward factor the Replay tab last used. Persisted so re-running the same
    /// validation does not start at 1× every time. Clamped on load to the range
    /// <see cref="SpectrumReplaySource"/> accepts.
    /// </summary>
    public double ReplaySpeed { get; set; } = 1;

    /// <summary>
    /// Wavelengths the Recordings line view last plotted. A review preference rather than a
    /// measurement setting — which is why it lives here and not in <see cref="LeakMonitor"/> —
    /// persisted because §1.1's line-selection procedure means opening several recordings in a
    /// row to compare the same handful of candidate lines. Empty → the trigger wavelength.
    /// </summary>
    public List<double> RecordingsWavelengths { get; set; } = new();

    // Pre-list schema kept for one-shot migration from v0.x settings.json.
    // Deserializer fills these; OnDeserialized folds them into Devices and nulls them
    // so the next Save emits only the new `devices` array.
    [JsonInclude]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeviceSettings? Device1 { get; set; }

    [JsonInclude]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeviceSettings? Device2 { get; set; }

    public void OnDeserialized()
    {
        Devices ??= new();
        if (Device1 is not null) { EnsureAt(0); Devices[0] = Device1; Device1 = null; }
        if (Device2 is not null) { EnsureAt(1); Devices[1] = Device2; Device2 = null; }
        while (Devices.Count < 2) Devices.Add(NewDevice());

        // A settings.json predating the leak monitor has no `leakMonitor` key; an older
        // one may have the section but an empty ratio list. Either way, fold in the
        // factory ratios so the monitor always has something to compute.
        LeakMonitor ??= LeakMonitorSettings.CreateDefault();
        if (LeakMonitor.Ratios is null || LeakMonitor.Ratios.Count == 0)
            LeakMonitor.Ratios = LeakMonitorSettings.CreateDefault().Ratios;
        LeakMonitor.GoldenRuns ??= new();
        LeakMonitor.WavelengthCorrections ??= new();
        LeakMonitor.UserSpectralLines ??= new();
        RecordingsWavelengths ??= new();
        DataRetention ??= new();
        Secs ??= new();
        // A settings.json predating this key deserializes to 0, which would leave both trend
        // charts empty. Clamp rather than reject: any out-of-range value has an obvious
        // intent-preserving nearest legal value.
        TrendRetentionMinutes = TrendRetentionMinutes <= 0
            ? DefaultTrendRetentionMinutes
            : Math.Clamp(TrendRetentionMinutes, MinTrendRetentionMinutes, MaxTrendRetentionMinutes);
        // Same treatment for a file predating the Replay tab (deserializes to 0).
        ReplaySpeed = ReplaySpeed <= 0
            ? 1
            : Math.Clamp(ReplaySpeed, SpectrumReplaySource.MinSpeed, SpectrumReplaySource.MaxSpeed);
    }

    private void EnsureAt(int idx)
    {
        while (Devices.Count <= idx) Devices.Add(new());
    }
}
