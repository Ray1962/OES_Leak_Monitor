# OES Leak Monitor

An actinometry-based air-leak detector for a single plasma chamber: it watches emission
lines in the chamber's own light, judges them against a leak-free Golden Run, and reports
what it finds to the operator and to the fab host.

This glossary is the definition of record for the project's own words. Terms are listed
only where an agent reading the code would otherwise get them wrong — either because the
word means something narrower here than in general use, or because two things in this
repo answer to the same word.

## Leak detection

**Ratio**:
One configured entry in the set of things being watched — a signal line, the way it is
extracted, its thresholds, and (only where it divides) a reference line. Named for the
usual case, not a guarantee: an entry set to absolute intensity divides by nothing and
its reference line takes no part in the reading.

**Monitored value**:
The single number a ratio produces from each frame, and the thing every judgement is
actually made against. What it means depends on the entry's mode, so it is the subject of
every statement about units, pedestals and comparability.

**Signal line / reference line**:
Within a ratio, the line being asked about and the line it is divided by. A reference line
exists to cancel drift in plasma conditions; where an entry does not divide, it has none.

**Golden Run**:
A named, stored record of what every ratio reads with no leak present, captured over a
window and kept with the conditions it was captured under. It is the thing today's
readings mean something relative to; the tool has no absolute scale of its own. It
describes **one** steady operating point, and one of them is active at a time — a recipe
with several needs several, switched by hand. See `docs/adr/0001`.

**Recipe / run / step**:
A recipe is the named process program; a run is one execution of it; a step is a stretch of
a run with its own setpoints. A Golden Run is named for the recipe but describes only one
step of it.

**Steady segment**:
The part of a step where the operating point actually holds still — the only thing a
baseline can be taken from. A soft start's first seconds belong to the step but not to its
steady segment, which is why the segment sometimes has to be chosen after the fact, from
the recorded trace, rather than by standing at the tool for a minute.

**Baseline build**:
Producing a Golden Run from recordings already on disk instead of from live frames. It
exists for the runs a live capture cannot reach: one that ramps before it settles, and one
too short to fill a capture window on its own, several of which are pooled into one
baseline.

**Golden Run baseline**:
One ratio's share of a Golden Run — its mean and scatter. A ratio can lack one while
others have theirs, and it is then unjudgeable rather than normal. It is asked to be two
things at once: the reference point a reading is compared against, and the divisor that
every percentage, threshold factor and leak-rate fit divides by. Only the second needs a
mean clear of zero — which is why a baseline can be refused for a line that is behaving
exactly as it should.

**Absent-line baseline**:
A Golden Run baseline whose leak-free value is the noise floor, because the species being
watched is not in the chamber unless there is a leak. It is this tool's ordinary condition
rather than a failed capture: what is being detected is the line's appearance, not its
change. Such a quantity cannot be judged as a fraction of its own mean, so it belongs in
σ units.

**Reactant-gas regime**:
A recipe that deliberately admits the species being watched. The line is then present with
no leak, so its presence is not evidence of one, and a leak shows only as a small increment
on a large signal.

**Plasma gate**:
The test for whether a frame is worth judging at all, phrased as "would the recorder be
saving this frame". Deliberately the same measurement the logger's trigger makes, so the
gate and the recorder can never disagree about whether the plasma is on.

**Pedestal**:
The part of a reading that is continuum rather than line — present only when a monitored
quantity subtracts nothing. A quantity carrying one cannot be judged as a fraction of its
Golden Run baseline, which is why it is the single predicate that switches thresholds, display,
slope and calibration into σ units.

**Low signal**:
The condition of a monitored entry whose line is too close to the noise to be believed.
It is held out of the composite judgement rather than reported as normal — an unreadable
entry is not a passing one.

**Latched**:
Of an alarm: still asserted after the condition that raised it has gone. Only a human
acknowledgement clears it, and that clearing is always attributable to a named user.

**Sustained confirmation**:
The requirement that a threshold stay crossed for a stated number of seconds before the
state changes. It is what separates a leak from a spike.

**Judging path**:
One way of deciding whether a ratio's reading is a leak: a pair of Warn / Alarm levels, the
sustained confirmation for each, and a latch of its own. A ratio has up to two — against its
Golden Run baseline, and against its rolling baseline — and its state is the more severe of
the ones it runs. Which path raised an alarm is part of the alarm.

**Rolling baseline**:
A ratio's own recent past used as its reference — the median of its last few minutes of
readings, leaving out the most recent seconds. Judging against it is **step judging**: it
follows a slow drift in the leak-free level and still sees a leak that arrives as a step,
which a Golden Run cannot do once the level has drifted by more than the leak moves it. It
needs no Golden Run, and is blind by construction to a leak present from ignition or one
that grows slowly.

**Rise**:
How far a ratio's smoothed reading sits above its rolling baseline, as a fraction. The step
path's Warn and Alarm levels are rises, with no σ term.

**Frozen reference**:
A rolling baseline held at its pre-event value while the rise is at or above the Warn
level, so a leak that lasts longer than the look-back window is not absorbed into the
reference it is measured against.

**Warm-up**:
The seconds after the smoothing restarts (plasma on, a reset) during which the rolling
baseline has too little history to judge. The step path says nothing then; it is not the
same as having no baseline.

**% vs reference**:
The single axis both ratio trend charts plot on: 0 is the reference. A step-judged ratio
plots its rise (×100); a Golden-Run-judged ratio plots its percent of Golden Run minus 100.
The chart plots what is judged, so the curve and the alarm cannot disagree. It is a display
quantity only — the row's % column, the ratio CSV and the SECS value stay percent of
Golden Run (100 = baseline).

**Composite level**:
The single Normal / Warning / Alarm verdict for the whole tool, formed from the
individual entries' states. Entries that are unreadable take no part in it.

**Acknowledge**:
The act of a named person ending a latched alarm. It is the only thing that clears a
latch, so an alarm that ends without one ended by itself — which is a fact about the tool,
not about the chamber.

**Dropout**:
A brief closure of the plasma gate with good frames either side of it: an instrument
fault, and counted as one. The plasma genuinely going off is longer and is not a dropout.

**Factory ratio set**:
The ratios the tool ships with. Factory here means what one machine's known-leak
measurement actually selected, not what the textbook would suggest — several of the
obvious choices were tried on that machine and did not move.

**Acquisition fingerprint**:
The set of hardware settings a measurement was taken under. Two readings taken under
different fingerprints are not comparable, whatever their numbers say.

## Quantitative leak rate

**Leak rate**:
The estimated size of the leak in mbar·L/s. It exists only where the tool has been shown
a leak of known size; without that it has an opinion about direction, not magnitude.

**Calibrated leak**:
A physical leak element of known rate, admitted deliberately so the tool can learn the
relationship between what it sees and what is actually leaking. It must be the same gas
the tool is meant to detect.

**Calibration point**:
One observation pairing a known leak rate with the rise each monitored entry showed
under it.

**Sensitivity**:
Per entry, how much that entry moves per unit of leak. Inverting it is what turns an
observation back into a leak rate.

## Emission lines

**Continuum**:
The broad background under a line, estimated by interpolating between two windows placed
either side of it. Two of the three extraction modes subtract it; the third deliberately
does not.
_Avoid_: baseline on its own — it means both this and a Golden Run baseline. Always
qualify it: continuum baseline, or Golden Run baseline.

**SNR**:
A line's height against the local continuum noise, used here as a gate rather than as a
figure of merit. A reading that subtracts no continuum has no SNR at all — unknown, which
is not the same as high.

**Extraction mode**:
How a number is pulled out of the spectrum at a wavelength: peak height, integrated area,
or the raw mean with nothing subtracted. Two readings taken in different modes are in
different units and are not comparable.

**Correction (wavelength)**:
An additive offset applied to a catalog line's wavelength to follow axis drift. It is a
property of the line, so correcting it once re-aligns every place that line is used.
Corrections follow the **factory axis**: frames on the **calibrated axis** are measured
without them.

**Factory axis**:
The wavelength axis the spectrometer reports from its own factory coefficients. It drifts,
which is what corrections follow. Every frame is on it unless calibration is applied.

**Calibrated axis**:
The wavelength axis of an instrument's published calibration (written by
OES_WavelengthCalibrator, named `{serial}/{folder}`), applied when `applyWavelengthCalibration`
is on. It sits on the true wavelengths, so lines are measured at their catalog wavelengths. A
Golden Run records which of the two axes it was captured on, not which calibration.

**User line**:
A site's own emission line, layered over the fixed built-in catalog. It always carries a
marked species name so that a label naming one can never be mistaken for a built-in.

## Recorded data

**Recording**:
One written CSV, read back. It is a file, not an episode: a long save is several
recordings, and reading one back never implies reading the whole episode.

**Save session**:
The episode itself — the stretch from the recorder opening a file to it closing one,
which may span several recordings as they rotate.
_Avoid_: run on its own. It means a Golden Run, a plasma process, or a launch of the app,
depending on who is speaking. Say which.

**Archive**:
A day's recordings compressed into a single file in place. Ageing data is archived, never
deleted — the retention decision belongs to whoever owns the data, not to this tool, and
an archived day stays fully readable.

**Trigger threshold**:
The intensity above which the recorder considers something to be happening and starts
writing. The same number decides whether the plasma gate is open, so it is never only a
recording setting.

## Measuring, and not measuring

**Test mode**:
The state in which spectra are synthetic rather than measured. It is entered on purpose
when there is no hardware, and also as a fallback when hardware fails to load — which is
why it is stated on screen and in the log rather than inferred.

**Test-mode fallback**:
A connect that succeeded, reported healthy, and is nonetheless producing synthetic
spectra. The most dangerous state the tool has, because everything downstream of it looks
normal.

**Replay**:
Feeding a previously recorded spectrum file back through the live pipeline to judge the
detection itself rather than the chamber. Test mode is part of its meaning, not a
precondition bolted on: measured frames are never replaced, and anything a replay writes
is marked as such so it can never be read back as measurement.
_Avoid_: simulation. It named a removed predecessor that resampled recordings onto the
synthetic axis, and survives only as a settings key that now points at a replay file.

## Talking to the fab host

**Chamber code**:
The two digits identifying which chamber this instance speaks for, stamped into every id
the host sees. The unstamped value is not a chamber — it is the mark of a profile that
has not been configured yet.

**Stamping**:
Rewriting a site profile's ids with the chamber code at start-up, and refusing to start
if the result would claim ids belonging to another kind of sensor.

**Effective profile**:
The stamped copy that is actually served to the host, kept apart from the site-editable
original so that the file a person edits is never the file the host is answered from.

**Tool event**:
One of the main tool's own process events (its CEID, e.g. PM3 ProcessStart), forwarded by
the fab's EAP — on site over the EAP link (the OES connecting out to the EAP as a SECS host and
reading its forwarded event reports), since the
OES's SECS host is the FDC; S2F41 `TOOL_EVENT` from a SECS host is the other way in, and
both are handled identically. Information, not a command: it tells the monitor which
process is running and changes nothing else. A CEID the table does not map is acknowledged
and ignored.
_Avoid_: remote command (for the idea) — it is the only one, and it controls nothing.

**Process window**:
The stretch between a mapped Start and its End, naming the process class the tool is
running. Inside one, a ratio scoped to that class judges and every other class-scoped ratio
stands down; a ratio with no class judges regardless. It is the authority on which process
is running — the spectral classifier is only checked against it.
_Avoid_: step (a plasma step is the stretch the plasma is lit, decided from the spectrum;
a window is what the tool said, and the two need not line up).

**Tool-event context**:
Where the tool events have put the monitor: not in use, unknown, in a window, or outside
any window. Unknown — before the first edge, after a window outlives its time limit, or
while suppressed — means judging exactly as without tool events, never judging nothing.
Outside any window says no window is open; whether plasma is lit is a separate fact.

**Suppressed**:
Of tool events: received and tracked, but not applied to the frames now arriving, because
those frames are not the chamber now — always during a replay, and on synthetic test-mode
spectra unless asked. The context reads unknown while it lasts.

## Applying a change

**Staged**:
Of a setting: edited and saved now, taking effect only when acquisition next restarts.
The measurement running right now was defined by the values it started with.

**Hot-applied**:
Of a setting: taking effect on the next frame. Used where a staged value would leave two
parts of the system disagreeing for the rest of the run.
