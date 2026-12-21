# Remote API

A localhost HTTP + JSON interface through which an in-house program on the same PC reads the
App's state and results and runs a leak check. The program's side is the
`OesLeakMonitor.RemoteClient` library and `samples/VbRemoteDemo`. The JSON reference written for
the people who write that program is `docs/remote-api-reference-zh-TW.md`.

It is the first interface that lets something other than the UI **act**. SECS stays read-only
("information, not control", `secs-interface.md`) and the Remote API does not touch it. Control
is opened here only through an explicit **Local / Remote hand-over** that an operator can always
take back.

## Where it lives

| Piece | Role |
|---|---|
| `src/OesLeakMonitor.RemoteClient/` (netstandard2.0) | The contract: DTOs, `RemoteJson` options, error codes, event types. `OesRemoteClient`: one method per query or command, `ListenAsync` for the event stream with reconnect and `Last-Event-ID`. The App references the **project**, so the server and the client cannot disagree about a field name. |
| `Remote/RemoteApiServer` | `HttpListener` on `http://localhost:{port}/`. Routing, the token check, body parsing, the error shape, the SSE writer. It reads and parses; it decides nothing. |
| `Remote/RemoteEventHub` | Numbered events, a 500-event replay buffer, `resync`, 1 Hz `sample` on request, bounded per-client queues. |
| `Remote/RemoteMapper` | Engine types → DTOs. Pure. |
| `Remote/RemoteApiHost` | Fed by `MainViewModel` the way `SecsBridge` is. It holds the latest of each fact, builds `/status`, publishes events, owns the server and the token. |
| `Remote/RemoteControlState` | Local / Remote, persisted in `remote-control.json`. |
| `Remote/RemoteCommandExecutor` + `IRemoteControlTarget` | Carries out one command at a time: checks, acts on the UI thread, waits for the effect. `MainViewModel.RemoteTarget` is the App behind the interface. |
| `Remote/RemoteApiSettings` | `remoteApi { enabled, port, token }` in `settings.json`. |
| `samples/VbRemoteDemo/` | VB.NET console app, net48: read-only by default; `--run` runs the flow. |

## Decisions (the plan's Q1–Q19, as built)

Code comments cite these by number.

| # | Decision |
|---|---|
| Q1 | The client is an in-house program on **the same PC**. Loopback only. |
| Q2 | Scope: **read, and run the leak-check flow**. Nothing remote changes configuration (ratio set, thresholds, monitor mode, Replay, test mode, saving). |
| Q3 | `System.Net.HttpListener`, not ASP.NET Core: Kestrel would pull the `Microsoft.AspNetCore.App` framework into the self-contained publish. Prefix `http://localhost:{port}/`, which binds as a normal user, with no URL ACL (verified). `127.0.0.1` or `+` would need one. |
| Q4 | **Local / Remote.** In Local every command answers 409 `NotInRemoteMode`, and queries always work. In Remote the matching UI controls are disabled. |
| Q5 | Switching to Remote needs **Engineer+**. Switching back to Local needs **no sign-in**: stopping a program must never wait for a password. |
| Q6 | The mode **survives a restart** (unattended recovery), and the start is logged `RemoteControlRestored`. It is stored in its own file and never through `SettingsService`, so a switch cannot flush unsaved Configuration edits. |
| Q7 | Losing the client changes nothing. No heartbeat; the Monitor strip shows the last contact and the open event streams. |
| Q8 | Nine commands: connect, disconnect, start, stop, select / capture / cancel Golden Run, acknowledge, reset. |
| Q9 | A remote Golden Run capture carries its decision up front, `onLoss` = `keep-old` (default) or `replace`. **No dialog**, either when it starts or when it finishes. |
| Q10 | A command answers **once its effect shows** (≤ 30 s, then 504 with the status at that moment). A capture answers 202 once begun. |
| Q11–Q12 | SSE on `/api/v1/events`, numbered, resumable. Per-frame `sample` only with `?samples=1`, at most 1 Hz. |
| Q13 | Test-mode and replay data are sent too, tagged `source` = `live` / `test` / `replay`. |
| Q14 | Commands need `Authorization: Bearer <token>`; queries and the stream do not. An empty token means no command is accepted. Remote actions are audited as `User=Remote`. |
| Q15 | The client library targets **netstandard2.0** (a VB.NET program on .NET Framework 4.6.2+ or .NET 8). |
| Q16 | `/api/v1`, camelCase, enums as **names**, ISO 8601 with the App's local offset, one error shape `{"error":{"code","message"},"status"}`. Unknown fields are ignored both ways. |
| Q17 | The Control strip sits on the Monitor tab; the settings are a Remote API section of the Configuration tab. |
| Q18 | Delivered as three PRs: read-only #158, control #159, sample and docs. |

## How it is built, and why

- **The server reads; it does not compute.** This is `SecsBridge`'s rule. `RemoteApiHost` holds the
  latest snapshot, device state, golden-run list, last capture and last batch, and maps them on
  request. The API and the SECS interface therefore cannot disagree about the tool.
- **Nothing waits on a client.** Engine events arrive on the acquisition thread and are published
  into the hub.
  - Each subscriber has a bounded queue.
  - A subscriber that cannot keep up is **disconnected**, not silently skipped. It reconnects,
    replays from `Last-Event-ID`, and gets `resync` if it fell out of the 500-event buffer.
  - A silently dropped `alarmLevelChanged` would be the one event that mattered.
- **Enums as names, decoupled from SECS.** Several engine enums are SECS wire formats whose order is
  the encoding. The mapper writes names explicitly and never `(int)`, so reordering one cannot
  change the JSON.
- **A pedestal reading reports `sigmaScore`, never `percentOfBaseline`.** For a `RawMean` numerator
  the engine's `PercentOfBaseline` holds a σ-score (`ratio-csv-sigma-score-zh-TW.md`). A client
  reading it as a percentage would be wrong by construction.
- **Commands run on the UI thread, one at a time.** The executor checks the state and acts in a
  single UI-thread visit, so nothing changes between the check and the action. It then polls the
  device on the UI thread every 50 ms for the effect.
  - Connect and start also watch `IsBusy`: busy, then idle without the effect, is a **502
    DeviceError** carrying the device's status text.
  - A device command already in effect answers 200, so a client can retry.
- **The gate.** `MainViewModel.ApplyActionGates` is the single place that decides who may act:
  - `DeviceViewModel.ActionsAllowed = IsOperatorOrHigher && !Remote`.
  - `LeakMonitorViewModel.SetRemote` disables capture, cancel, acknowledge and the baseline picker.
  - Reset Run gains `!IsRemoteControl`.
  - The device buttons live in the NuGet's `DevicePanel` and bind straight to their commands, so
    `RemoteTarget.Run` opens `ActionsAllowed` for one `Execute`. It does this on the UI thread and
    closes it in `finally`, so nothing can render or click in between.
- **Remote capture settling.** `LeakMonitorViewModel.BeginRemoteCapture` records the `onLoss`
  (`_remoteCapture`, volatile because the engine-event hook reads it on the acquisition thread).
  When the capture finishes, `SettleRemoteCapture` applies the onLoss. If the result
  `NeedsConfirmation`, it calls `ConfirmCapturedRun(run, keep: replace)`.
  - It raises `RemoteCaptureSettled`, so `goldenRunCaptureFinished` carries the **final** outcome
    (`stored`, `onLoss`) in one event rather than a "needs confirmation" followed by a second one.
  - `MainViewModel`'s engine hook skips the half-way result while `RemoteCapturePending`.
- **Status follows a command at once.** The engine shows a capture start or cancel, and an
  acknowledge's level change, only from its next frame. A command's answer must not show the old
  state, so the host keeps two overrides:
  - `_captureOverride`, set by `OnCaptureBegun` / `OnCaptureCancelled`;
  - `_levelOverride`, set by `OnAlarmStateChanged`.
  The capture override is cleared when a frame agrees. A frame computed before the action and
  delivered after it does not count. `goldenRunCaptureStarted` is published from `OnCaptureBegun`
  with the run's name; frame-edge detection remains only as a fallback.
- **Faults are published on a transition only.** The App restates "not lost" on every device
  property change, and a client told that a fault cleared which never began would have to
  second-guess every clear.
- **A deliberate Disconnect raises `ConnectionLost`.** This is the SECS rule
  (`ReportDeviceHealthToSecs`): an OES that has stopped watching is the same fact either way.
- **The token** is 32 random bytes in URL-safe Base64, compared in constant time. It is read per
  request, so Apply takes a new one without a restart, and it is never logged.
  - `RemoteApiConfigured` logs only whether a token is set.
  - A wrong token is a **warning** (someone else's mistake, not the App's), at most once a minute:
    a program stuck on an old token retries forever.
- **Audit.** Every command → `RemoteCommand`, with its parameters and outcome, `User=Remote`.
  - Mode changes → `RemoteControlChanged` with `By=ui:<user>`.
  - A remote reset is `ExperimentReset` with `User=Remote`; with `clearAlarms` the engine logs
    `LeakMonitorAlarmLatchCleared` with the reason.
  - A remote acknowledge passes `"Remote"` as the user.

## Things that went wrong, so they are not done again

- **A POST with no body at all is answered 411 by HTTP.sys**, before the App sees the request.
  `curl -X POST` without `-d` does this. `HttpClient` and `WebClient` send `Content-Length: 0` and
  are fine. The reference document tells client writers to send `{}` or an empty body.
- **`+` and non-ASCII text were escaped** (`\u002B`, `\u88FD`) by System.Text.Json's default
  encoder. `RemoteJson` uses `UnsafeRelaxedJsonEscaping`. That is safe here: the output is JSON
  for a program and is never embedded in HTML.
- **`default(DateTime)` at a positive UTC offset threw** (`ArgumentOutOfRange`, before year 1).
  `RemoteMapper.Time(default)` is `""`, and `frameTime` is null before the first frame.
- **Times are written in the App's local offset**, including the UTC-stored Golden Run capture
  time. That one went out as `+00:00` until the VB demo printed it beside every other `+08:00`.
- **A spurious `fault ConnectionLost set:false`** was published on every device property change
  until faults became transitions.
- **Capture status lagged a frame.** `capture` answered with `running: false` and `cancel` with
  `true`, until the overrides above. Found only by running it against the device.
- **Selecting a Golden Run persists `settings.json` at once** (`ConfigurationChanged` →
  `PersistLeakMonitorSettings`). So does a capture that is stored. Keep this in mind when you
  verify on a machine whose settings must not change.
- **VB.NET treats `“` `”` as string delimiters.** A curly-quoted name inside an interpolated string
  broke the sample's build. The sample uses ASCII punctuation in its console text, which also
  survives a cp950 console.

## The client package

`OesLeakMonitor.RemoteClient` packs as a nupkg (version in its csproj, 1.0.0 at first). Bump the
version whenever the contract changes. `apiVersion` in the JSON changes only on a breaking change.

```
dotnet pack src\OesLeakMonitor.RemoteClient\OesLeakMonitor.RemoteClient.csproj -c Release -o <dir>
```

- **Copy it into `LocalPackages`** for the in-house program. The App itself does not consume the
  package; it references the project. CI therefore needs nothing on GitHub Packages for it.
- **Depends only on `System.Text.Json` 8.x**, which supports .NET Framework 4.6.2+.

## The sample

`samples/VbRemoteDemo` is in the solution (x64, like everything else) and targets net48, the usual
shape of an in-house VB.NET program. It references the client project; a real program references
the nupkg instead.

```
VbRemoteDemo [--url http://localhost:5180/] [--token <token> | env OESLM_REMOTE_TOKEN] [--run]
             [--capture <name> [--seconds 60] [--replace]] [--watch <seconds>]
```

- **Without `--run`** it only reads: status, Golden Runs, events until Enter.
- **With `--run`** it runs connect → start → (capture) → watch → acknowledge if an alarm is latched
  → stop.
- **Exit codes:** 0 ok, 1 no App, 2 bad arguments, 3 Local or wrong token, 4 another refusal.
- **`--capture` stores a Golden Run** when it succeeds, and that writes `settings.json`.

## Testing

Automated:
- `RemoteEventHubTests`
- `RemoteMapperTests`
- `RemoteSseParserTests`
- `RemoteApiServerTests` and `RemoteApiCommandRoutingTests` (a real socket, driven by the real
  client)
- `RemoteCommandExecutorTests` (a fake App whose device reacts asynchronously through Busy)
- `RemoteApiHostTests`
- `RemoteControlStateTests`
- `GoldenRunJudgingTests.HasLatchedAlarm_*`

By hand (`run-app`):
- Enable the API and Generate a token on the Configuration tab, press Apply, then Switch to Remote
  on the Monitor tab.
- Then drive it with `curl.exe` or the sample.
- **Before anything acquires, point the logger's Base Directory at a scratch folder and check the
  "Effective:" line shows it.** The Ratio CSV writes on every frame while acquiring, and on this dev
  machine the configured folder is a synced cloud drive. One verification run wrote there because
  the edit had not taken.
- Apply without Save keeps `settings.json` as it was. Delete `remote-control.json` afterwards.

## Out of scope

- Access from another machine. That needs a non-loopback prefix, a URL ACL and TLS, or at least a
  stronger token story.
- Configuration changes, Replay, test mode.
- A heartbeat, or any automatic hand-back on client loss.
