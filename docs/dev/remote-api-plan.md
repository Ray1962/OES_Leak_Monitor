# Remote API — plan

Status: **implemented** — #158 (read-only), #159 (control), #160 (sample and docs), all merged
2026-12-21. **This file is the plan as agreed, kept for the record; it is no longer maintained.**
The current description is the component note `docs/dev/remote-api.md` (what was built, how it
differs from this plan, and why); the reference for client writers is
`docs/remote-api-reference-zh-TW.md`. Where this plan and the code disagree, the code and
`remote-api.md` win. Decided 2026-12-21 in a design interview (Q1–Q19 below). A Traditional
Chinese copy lives at `docs/remote-api-plan-zh-TW.md` (+ generated HTML).

Differences from this plan, as built: the token setting arrived with PR 2 rather than PR 1;
`RemoteApiSettings` is in `Remote/`, and `StatusMapper` became `RemoteMapper`; a device command
already in effect answers 200 instead of an error; `goldenRunCaptureFinished` carries the final
outcome of a remote capture (`stored`, `onLoss`); `fault` is published only when a fault begins
or ends.

## Goal

Let **another program on the same PC**, written in-house in **VB.NET**, drive a leak-check run
(connect → start → capture / select a Golden Run → watch the alarm → stop) and receive the
App's state and results as **JSON**.

This is the first interface through which anything outside the UI may *act*. SECS was kept
read-only on purpose ("information, not control", `secs-interface.md`), and it stays that way;
the Remote API does not change it. What makes control acceptable here is an explicit
**Local / Remote** hand-over that an operator can always take back.

## Decisions

| # | Decision |
|---|---|
| Q1 | Client: an in-house program on **the same PC**. Listen on loopback only. |
| Q2 | Scope: **read + run the leak-check flow**. No configuration changes remotely. |
| Q3 | Transport: **localhost HTTP + JSON via `System.Net.HttpListener`**. No ASP.NET Core / Kestrel (it would pull the `Microsoft.AspNetCore.App` framework into the self-contained publish). |
| Q4 | **Local / Remote control mode.** Local: remote commands are refused (`409`), queries always work. Remote: the UI's corresponding buttons are disabled. Switching back to Local always succeeds. |
| Q5 | Switching **to Remote needs Engineer+**. Switching back to Local needs no sign-in. |
| Q6 | The mode **survives a restart** (unattended recovery). Stored in its own file, not `settings.json`. |
| Q7 | Losing the client changes nothing: acquisition and judging continue, the App stays in Remote, the UI shows "last remote contact N s ago". No heartbeat required. |
| Q8 | Commands: connect/disconnect, start/stop acquisition, select Golden Run, capture/cancel Golden Run, acknowledge alarm, reset runtime state. **Not**: ratio set, thresholds, monitor mode, save, Replay, test mode. |
| Q9 | A remote GR capture carries its decision up front: `onLoss` = `"keep-old"` (default) or `"replace"`. **No modal dialog for a remotely started capture**; the result goes to JSON and the system log. |
| Q10 | A command returns **once it has taken effect** (≤ 30 s, else `504` with current state). GR capture returns `202` once the capture has *started*; its result arrives as an event / in status. |
| Q11 | Push: **Server-Sent Events** on `GET /api/v1/events`, numbered, resumable with `Last-Event-ID`; `GET /api/v1/status` is the snapshot. |
| Q12 | Events: see list below; per-frame data only on request, **throttled to 1 Hz** (`?samples=1`). |
| Q13 | Test-mode and Replay data **are sent**, tagged `source: "live" \| "test" \| "replay"` on every event and at the top of status. |
| Q14 | **Commands (POST) need `Authorization: Bearer <token>`**; GET and the event stream don't. Wrong token → `401` + a system-log entry. Remote actions are audited as user `Remote`. |
| Q15 | A client library **`OesLeakMonitor.RemoteClient` targeting netstandard2.0** (DTOs + client with SSE reconnect), referenced by both the App and the VB.NET program. |
| Q16 | `/api/v1/...`; camelCase; **enums as strings** (decoupled from the SECS order-encoded enums); ISO 8601 with offset; one error shape `{"error":{"code","message"}}` with stable codes; unknown fields are ignored. |
| Q17 | UI: a remote-control strip on the **Monitor tab** beside the recorder strip; settings in a **Remote API** section of the Configuration tab; tooltips on disabled buttons. |
| Q18 | Three PRs: read-only → control → sample + docs. |
| Q19 | This plan lives in `docs/dev/` (English, not shipped). |

## API

Base: `http://localhost:{port}/api/v1` (default port 5180, configurable).

### Queries (no token)

| Method & path | Returns |
|---|---|
| `GET /status` | `StatusDto` (below) |
| `GET /goldenruns` | stored run names, the active one, capture time of each |
| `GET /events[?samples=1]` | `text/event-stream`; `Last-Event-ID` header resumes |

### Commands (token; refused with `409 NotInRemoteMode` while Local)

| Method & path | Body | Returns when | Maps to |
|---|---|---|---|
| `POST /device/connect` | — | `IsConnected` true, or failure | `DeviceViewModel.ConnectCommand` |
| `POST /device/disconnect` | — | `IsConnected` false | `DisconnectCommand` |
| `POST /acquisition/start` | — | `IsAcquiring` true | `StartCommand` |
| `POST /acquisition/stop` | — | `IsAcquiring` false | `StopCommand` |
| `POST /goldenrun/select` | `{name}` | active run changed | `LeakMonitorEngine.SelectGoldenRun` (via the VM setter so the UI follows) |
| `POST /goldenrun/capture` | `{name, seconds, onLoss}` | capture started → `202` | `BeginGoldenRunCapture` |
| `POST /goldenrun/capture/cancel` | — | capture cancelled | `CancelGoldenRunCapture` |
| `POST /alarm/acknowledge` | — | latch cleared | `LeakMonitorEngine.Acknowledge("Remote")` |
| `POST /runtime/reset` | `{clearAlarms, reason}` | reset done | `ResetRuntimeState` / `ResetExperiment` |

Every command response body is the `StatusDto` as it stands after the command.

### Error codes

| HTTP | `code` | When |
|---|---|---|
| 400 | `BadRequest` | malformed body, missing/invalid parameter |
| 401 | `Unauthorized` | missing or wrong token |
| 404 | `GoldenRunNotFound` | select/capture names a run that doesn't exist (select only) |
| 409 | `NotInRemoteMode` | the App is in Local |
| 409 | `InvalidState` | e.g. acknowledge with nothing latched, start while not connected, capture while not acquiring, capture already running |
| 409 | `Busy` | the device is `IsBusy` |
| 504 | `Timeout` | the effect didn't appear within the limit; body carries current status |

### `StatusDto` (draft)

```jsonc
{
  "apiVersion": "1",
  "source": "live",               // live | test | replay
  "time": "2026-12-21T14:03:05.123+08:00",
  "controlMode": "Remote",        // Local | Remote
  "device": { "connected": true, "acquiring": true, "busy": false, "testMode": false, "status": "..." },
  "overallLevel": "Normal",       // Idle | Normal | Warning | Alarm
  "plasmaPresent": true,
  "process": { "class": "A", "state": "...", "stepIndex": 3 },
  "toolEvent": { "state": "InWindow", "windowClass": "...", "lastCeid": 0 },
  "goldenRun": {
    "active": "2026-12-21",
    "capture": { "running": false, "secondsRemaining": 0 },
    "lastCaptureResult": null      // GoldenRunCaptureResultDto, see events
  },
  "leakRate": { "value": null, "calibrationStatus": "..." },
  "ratios": [
    { "key": "...", "name": "N2 357 / Ar", "role": "Alarm", "mode": "Ratio",
      "value": 0.0, "smoothed": 0.0, "state": "Normal", "raisedBy": "None",
      "percentOfBaseline": 0.0, "sigmaScore": null, "snr": 0.0,
      "warn": 0.0, "alarm": 0.0, "stepRise": null }
  ],
  "lastBatch": null                // BatchSummaryDto
}
```

Built from the immutable `LeakMonitorSnapshot` / `RatioSnapshot` plus `ToolEventStatus` and the
device VM's flags. Enum names are mapped explicitly in the DTO layer (never `(int)` casts), so
reordering or appending a SECS enum can't change the JSON.

### Events

Each SSE message: `id: <n>`, `event: <type>`, `data: {"type","time","source","data":{…}}`.

| `type` | Raised on |
|---|---|
| `controlModeChanged` | Local ↔ Remote; `by` = `ui:<user>` / `startup` |
| `connectionChanged` | connect / disconnect / device fault |
| `acquisitionStarted` / `acquisitionStopped` | with `by` = `ui` / `remote` |
| `alarmLevelChanged` | composite level change, with the ratios that caused it and the guard rows as they read on that frame (`LeakAlarmEventArgs.Guards`) |
| `acknowledged` | with who and which ratios were cleared |
| `runtimeReset` | with reason and cleared ratios |
| `goldenRunCaptureStarted` / `goldenRunCaptureFinished` | finished carries `GoldenRunCaptureResultDto`: `accepted`, `stored`, dropped ratios + reasons, lost ratios, `onLoss` applied |
| `goldenRunSelected` | active run changed |
| `batchCompleted` / `stepCompleted` | `BatchSummary` / `StepSummary` |
| `fault` | device error; the same family as SECS ALID 012–014 |
| `sample` | only with `?samples=1`; at most 1 Hz; the `ratios` array + `overallLevel` |

Ring buffer of the last 500 non-sample events for `Last-Event-ID` replay. `sample` events are
not replayed. If the requested id is older than the buffer, the server sends a `resync` event and
the client should re-read `/status`.

## Design rules

- **The server reads, it doesn't compute.** Same rule as `SecsBridge`: it holds a volatile
  reference to the latest snapshot and DTO-maps on request. No measurement state of its own.
- **Threading.** Engine events fire on the acquisition thread; the server never blocks them —
  they enqueue into a single event channel, drained by a background writer to each SSE client.
  Commands are marshalled to the WPF `Dispatcher`; the HTTP thread then awaits the
  `PropertyChanged` / engine event that proves the effect (Q10), with the 30 s limit.
- **Mode gating.** `DeviceViewModel.ActionsAllowed` becomes `IsOperatorOrHigher && !IsRemote`;
  the Leak Monitor capture / acknowledge / reset commands' `CanExecute` gain the same `!IsRemote`.
  The gate lives in one place (`MainViewModel`), like the role gate.
- **No dialogs for remote-started work.** `LeakMonitorViewModel` must know whether a capture was
  started remotely and, if so, skip the modal and apply `onLoss` via
  `ConfirmCapturedRun(run, keep: onLoss == "replace")`. A capture started from the UI behaves as
  today (and can't be started from the UI while Remote — the button is disabled).
- **Persistence.** `remote-control.json` beside `settings.json`, written atomically (temp +
  `File.Move(overwrite:true)`) at the moment of switching. Never through `SettingsService`, so
  a mode switch can't flush unsaved Configuration edits. A start in Remote logs
  `RemoteControlRestored`.
- **Settings.** `RemoteApiSettings { Enabled=false, Port=5180, Token }` in `AppSettings`, edited in
  the Configuration tab, **hot-applied** on Apply (listener restarted). Token: "Generate" and
  "Copy" buttons; never written to logs.
- **Audit.** Every accepted command → `SystemLogger` entry `RemoteCommand` (path, result).
  Acknowledge passes `"Remote"` as user so `LeakMonitorAcknowledged` names it. Rejected
  commands (401/409) are logged too, rate-limited.
- **Last contact.** Any request or open SSE stream updates `LastRemoteContact`; the Monitor strip
  shows it and the number of open SSE streams.

## Projects

- `src/OesLeakMonitor.RemoteClient/` — netstandard2.0, depends only on `System.Text.Json`
  (NuGet, 8.x). DTOs, `JsonSerializerOptions` (camelCase + `JsonStringEnumConverter`),
  `OesRemoteClient` with async methods per command, an event per SSE type, reconnect with
  `Last-Event-ID`, `RemoteApiException` carrying `code`.
- The App references it as a `ProjectReference` so server and client share one DTO definition.
- Add it to `OES_Leak_Monitor.sln` **by hand** (x64 configurations only — no `dotnet sln add`).
- Server code in `src/OES_Leak_Monitor/Remote/`: `RemoteApiServer` (listener + routing),
  `RemoteEventHub` (channel, ring buffer, SSE writers, 1 Hz sample throttle),
  `RemoteControlState` (mode + persistence), `RemoteCommandExecutor` (dispatcher + wait-for-effect),
  `StatusMapper`.

## Delivery

### PR 1 — read-only

- RemoteClient library (DTOs, read side of the client).
- `RemoteApiServer`, `GET /status`, `GET /goldenruns`, `GET /events` (+ `samples=1`, ring buffer).
- `RemoteApiSettings` + Configuration-tab section.
- Changes no existing behaviour; with `Enabled=false` nothing listens.

### PR 2 — control

- `RemoteControlState`, `remote-control.json`, Monitor-tab strip, button gating + tooltips.
- Token check; the nine command endpoints; wait-for-effect; error codes.
- Remote GR capture with `onLoss`, no modal.
- Client: command methods.

### PR 3 — sample and docs

- `samples/VbRemoteDemo/` VB.NET console app: connect → start → capture GR → watch events →
  acknowledge → stop.
- `docs/dev/remote-api.md` (replaces this file) + CLAUDE.md component-list line.
- A JSON format reference for the VB.NET developers.
- Pack `OesLeakMonitor.RemoteClient` as a nupkg into `LocalPackages`.

## Verify first (before PR 2)

1. **Device commands from code.** `Aqst.OesApp.Wpf` 0.1.17's `DeviceViewModel` exposes
   `ConnectCommand` / `DisconnectCommand` / `StartCommand` / `StopCommand` and the observable
   `IsConnected` / `IsAcquiring` / `IsBusy`, so executing the command on the dispatcher and
   awaiting the property is expected to work without a NuGet change. Confirm the commands are
   public and that a failed connect is observable (status text / `IsBusy` falling back).
   If not, the fallback is a NuGet change — see `nuget-packages.md`.
2. **`HttpListener` without admin.** Confirm that the prefix `http://localhost:{port}/` binds as a
   normal user on the target PC (no `netsh http add urlacl`). Use `localhost`, not `127.0.0.1` or
   `+`, in the prefix.
3. **Where the capture dialogs are raised** in `LeakMonitorViewModel` (`GoldenRunCaptureFinished`
   handler and the `NeedsConfirmation` path) — that is where the remote flag must be checked.

## Tests

- xUnit integration tests: start `RemoteApiServer` on a free port with a fake snapshot source and
  a fake command target; drive it with the real `OesRemoteClient`. Covers each endpoint, each
  error code, token, Local refusal, SSE ordering, `Last-Event-ID` resume, `resync`, sample
  throttle, enum-as-string mapping.
- `RemoteControlState` persistence round-trip and atomic write.
- Manual (`run-app`): Local/Remote strip and gating, Engineer gate on switching, restart in Remote,
  a full VB demo run in **test mode**, a remote GR capture showing no dialog.

## Out of scope

- Network access from another machine (would need a non-loopback prefix, URL ACL, TLS or at least
  a stronger token story).
- Any configuration change over the API.
- Replacing or extending SECS.
