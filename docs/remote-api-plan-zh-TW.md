# 遠端控制 API 計畫 — 讓外部程式以 JSON 控制 OES Leak Monitor

> 狀態:**已實作。** #158(唯讀)、#159(控制)、#160(範例與文件)已於 2026-12-21 合併。
> **本文件保留當初定案的計畫作為紀錄,不再更新。** 實際做出來的樣子、與計畫的差異和原因,見 `dev/remote-api.md`;
> 給撰寫控制程式同仁的參考手冊是 [`remote-api-reference-zh-TW.md`](remote-api-reference-zh-TW.md)。計畫與程式不一致時,以程式和這兩份文件為準。
>
> 與計畫不同之處:token 設定在 PR 2 才加入;裝置已在要求的狀態時,指令直接回 200 而非錯誤;
> 遠端擷取 GR 的最終結果(`stored`、`onLoss`)放在同一個 `goldenRunCaptureFinished` 事件;`fault` 只在故障開始或結束時送出。
>
> 2026-12-21 經設計訪談(Q1–Q19)定案。英文版:[`dev/remote-api-plan.md`](dev/remote-api-plan.md)。

## 1. 目標

讓**同一台 PC 上**、我們自己用 **VB.NET** 寫的程式,能跑完一次測漏流程
(連線 → 開始量測 → 擷取或選擇 Golden Run → 監看警報 → 停止),
並以 **JSON** 取得 App 的狀態與結果。

這是第一個能讓 UI 以外的東西**動作**的介面。SECS 刻意保持唯讀
(「information, not control」,見 `dev/secs-interface.md`),這點不變,Remote API 也不改動它。
這裡之所以可以開放控制,靠的是一個明確的 **Local / Remote 交接**:操作員隨時都能把控制權拿回來。

## 2. 決定

| # | 決定 |
|---|---|
| Q1 | 對象:**同一台 PC** 上的自家程式。只聽 loopback。 |
| Q2 | 範圍:**讀取 + 跑測漏流程**。不能從遠端改設定。 |
| Q3 | 傳輸:**localhost HTTP + JSON,用 `System.Net.HttpListener`**。不用 ASP.NET Core / Kestrel(會把 `Microsoft.AspNetCore.App` 整個框架帶進自包含的 publish)。 |
| Q4 | **Local / Remote 控制模式。** Local 時遠端指令一律拒絕(`409`),查詢永遠可用。Remote 時 UI 上對應的按鈕變灰。切回 Local 一定成功。 |
| Q5 | **切到 Remote 需要 Engineer 以上**;切回 Local 不必登入。 |
| Q6 | 模式**重開 App 後保留**(無人值守自動接手)。存在獨立檔案,不放 `settings.json`。 |
| Q7 | 外部程式失聯時什麼都不改變:量測與判定照常、維持 Remote,UI 顯示「最後遠端聯繫:N 秒前」。不需要心跳。 |
| Q8 | 指令:連線/斷線、開始/停止量測、選擇 Golden Run、擷取/取消 Golden Run、確認警報、重置執行狀態。**不含**:比值組、門檻、監控模式、存檔、Replay、測試模式。 |
| Q9 | 遠端擷取 GR 時,決定在下指令時就帶上:`onLoss` = `"keep-old"`(預設)或 `"replace"`。**遠端發起的擷取一律不跳對話框**,結果寫進 JSON 與系統日誌。 |
| Q10 | 指令**等到動作生效才回應**(上限 30 s,逾時回 `504` 並附當下狀態)。GR 擷取例外:擷取**開始**就回 `202`,結果之後透過事件或狀態取得。 |
| Q11 | 推播:**Server-Sent Events**,`GET /api/v1/events`,事件有編號,可用 `Last-Event-ID` 接續;`GET /api/v1/status` 提供快照。 |
| Q12 | 事件清單見下;逐幀數據只在訂閱時送,**節流為 1 Hz**(`?samples=1`)。 |
| Q13 | 測試模式與 Replay 的數據**照樣送出**,每則事件和狀態頂層都標 `source: "live" \| "test" \| "replay"`。 |
| Q14 | **控制指令(POST)須帶 `Authorization: Bearer <token>`**;GET 與事件流不需要。token 錯誤 → `401` + 一筆系統日誌。遠端動作在稽核日誌記為使用者 `Remote`。 |
| Q15 | 提供 client 類別庫 **`OesLeakMonitor.RemoteClient`,目標 netstandard2.0**(DTO + 含 SSE 重連的 client),App 與 VB.NET 程式共用。 |
| Q16 | 路徑 `/api/v1/...`;欄位 camelCase;**列舉一律用字串**(與靠宣告順序編碼的 SECS 列舉脫鉤);時間用 ISO 8601 帶時區;錯誤固定格式 `{"error":{"code","message"}}`,`code` 不變;不認識的欄位忽略。 |
| Q17 | UI:在 **Monitor 分頁**的錄製狀態列旁加一條遠端控制列;設定放在 Configuration 分頁的 **Remote API** 區塊;停用的按鈕加 tooltip。 |
| Q18 | 分三個 PR:唯讀 → 控制 → 範例與文件。 |
| Q19 | 計畫放在 `docs/dev/`(英文、不隨 publish 發出);本中文版放在 `docs/`。 |

## 3. API

基底:`http://localhost:{port}/api/v1`(預設 port 5180,可設定)。

### 3.1 查詢(不需 token)

| 方法與路徑 | 回傳 |
|---|---|
| `GET /status` | `StatusDto`(見 §3.4) |
| `GET /goldenruns` | 已存的 GR 名稱、目前使用中的一筆、每筆的擷取時間 |
| `GET /events[?samples=1]` | `text/event-stream`;帶 `Last-Event-ID` header 可接續 |

### 3.2 控制指令(需 token;Local 時回 `409 NotInRemoteMode`)

| 方法與路徑 | Body | 何時回應 | 對應現有程式 |
|---|---|---|---|
| `POST /device/connect` | — | `IsConnected` 變 true,或失敗 | `DeviceViewModel.ConnectCommand` |
| `POST /device/disconnect` | — | `IsConnected` 變 false | `DisconnectCommand` |
| `POST /acquisition/start` | — | `IsAcquiring` 變 true | `StartCommand` |
| `POST /acquisition/stop` | — | `IsAcquiring` 變 false | `StopCommand` |
| `POST /goldenrun/select` | `{name}` | 使用中的 GR 已換 | `LeakMonitorEngine.SelectGoldenRun`(經 VM 的 setter,讓 UI 同步) |
| `POST /goldenrun/capture` | `{name, seconds, onLoss}` | 擷取已開始 → `202` | `BeginGoldenRunCapture` |
| `POST /goldenrun/capture/cancel` | — | 擷取已取消 | `CancelGoldenRunCapture` |
| `POST /alarm/acknowledge` | — | latch 已清除 | `LeakMonitorEngine.Acknowledge("Remote")` |
| `POST /runtime/reset` | `{clearAlarms, reason}` | 重置完成 | `ResetRuntimeState` / `ResetExperiment` |

每個指令的回應 body 都是指令執行後的 `StatusDto`。

### 3.3 錯誤碼

| HTTP | `code` | 情況 |
|---|---|---|
| 400 | `BadRequest` | body 格式錯誤、參數缺漏或不合法 |
| 401 | `Unauthorized` | 沒帶 token 或 token 錯誤 |
| 404 | `GoldenRunNotFound` | 選擇的 GR 名稱不存在(只用於 select) |
| 409 | `NotInRemoteMode` | App 目前在 Local |
| 409 | `InvalidState` | 例如沒有 latch 卻要 Ack、未連線就要開始、未量測就要擷取、擷取已在進行中 |
| 409 | `Busy` | 裝置正在 `IsBusy` |
| 504 | `Timeout` | 時限內沒看到動作生效;body 附當下狀態 |

### 3.4 `StatusDto`(草案)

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
    "lastCaptureResult": null      // GoldenRunCaptureResultDto,見事件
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

由不可變的 `LeakMonitorSnapshot` / `RatioSnapshot`,加上 `ToolEventStatus` 與裝置 VM 的旗標組成。
列舉名稱在 DTO 層逐一明確對應(絕不用 `(int)` 轉型),SECS 列舉重排或新增值都不會改變 JSON。

### 3.5 事件

每則 SSE 訊息:`id: <n>`、`event: <type>`、`data: {"type","time","source","data":{…}}`。

| `type` | 觸發時機 |
|---|---|
| `controlModeChanged` | Local ↔ Remote;`by` = `ui:<使用者>` / `startup` |
| `connectionChanged` | 連線/斷線/裝置故障 |
| `acquisitionStarted` / `acquisitionStopped` | 附 `by` = `ui` / `remote` |
| `alarmLevelChanged` | 綜合等級改變,附造成改變的比值,以及當幀的 Guard 讀數(`LeakAlarmEventArgs.Guards`) |
| `acknowledged` | 附執行者與清除了哪些比值 |
| `runtimeReset` | 附原因與清除了哪些比值 |
| `goldenRunCaptureStarted` / `goldenRunCaptureFinished` | 結束時附 `GoldenRunCaptureResultDto`:`accepted`、`stored`、被丟掉的比值與原因、會失去的比值、實際套用的 `onLoss` |
| `goldenRunSelected` | 使用中的 GR 換了 |
| `batchCompleted` / `stepCompleted` | `BatchSummary` / `StepSummary` |
| `fault` | 裝置錯誤;與 SECS ALID 012–014 同一類 |
| `sample` | 只在 `?samples=1` 時送;最多 1 Hz;`ratios` 陣列 + `overallLevel` |

保留最近 500 則非 sample 事件的環狀緩衝,供 `Last-Event-ID` 補送;`sample` 不補送。
要求的 id 比緩衝還舊時,伺服器送一則 `resync` 事件,client 應重新讀取 `/status`。

## 4. 設計規則

- **伺服器只讀、不計算。** 與 `SecsBridge` 同一原則:持有最新快照的 volatile 參照,收到請求時才轉成 DTO,自己不保存任何量測狀態。
- **執行緒。** 引擎事件在擷取執行緒上觸發,伺服器絕不阻塞它們 —— 事件丟進單一 channel,由背景 writer 送給每條 SSE 連線。
  指令一律排到 WPF `Dispatcher` 上執行,HTTP 執行緒再等待能證明動作生效的 `PropertyChanged` 或引擎事件(Q10),上限 30 s。
- **模式閘門。** `DeviceViewModel.ActionsAllowed` 改為 `IsOperatorOrHigher && !IsRemote`;Leak Monitor 的擷取/確認/重置指令的 `CanExecute` 也加上 `!IsRemote`。
  閘門集中在一個地方(`MainViewModel`),和角色閘門一樣。
- **遠端發起的工作不跳對話框。** `LeakMonitorViewModel` 必須知道擷取是不是遠端發起的;若是,略過對話框,並以
  `ConfirmCapturedRun(run, keep: onLoss == "replace")` 套用 `onLoss`。從 UI 發起的擷取行為不變(而且 Remote 時 UI 按鈕是灰的,根本發起不了)。
- **保存。** `remote-control.json` 放在 `settings.json` 旁邊,在切換的當下以原子寫入(temp 檔 + `File.Move(overwrite:true)`)存檔。
  **不經過 `SettingsService`**,所以切換模式不會把 Configuration 分頁上未存的編輯一起寫出去。以 Remote 狀態啟動時記一筆 `RemoteControlRestored`。
- **設定。** `AppSettings` 新增 `RemoteApiSettings { Enabled=false, Port=5180, Token }`,在 Configuration 分頁編輯,Apply 後**即時套用**(listener 重啟)。
  token 有「產生」與「複製」按鈕,絕不寫進日誌。
- **稽核。** 每個被接受的指令 → `SystemLogger` 一筆 `RemoteCommand`(路徑、結果)。Ack 以 `"Remote"` 為使用者,讓 `LeakMonitorAcknowledged` 記得是誰。
  被拒絕的指令(401/409)也記錄,但限制頻率。
- **最後聯繫。** 任何請求或開著的 SSE 連線都會更新 `LastRemoteContact`;Monitor 分頁的控制列顯示它,以及目前開著的 SSE 連線數。

## 5. 專案結構

- `src/OesLeakMonitor.RemoteClient/` —— netstandard2.0,只相依 `System.Text.Json`(NuGet 8.x)。
  內含 DTO、`JsonSerializerOptions`(camelCase + `JsonStringEnumConverter`)、
  `OesRemoteClient`(每個指令一個 async 方法、每種 SSE 事件一個 event、以 `Last-Event-ID` 自動重連)、帶 `code` 的 `RemoteApiException`。
- App 以 `ProjectReference` 引用它,伺服器與 client 共用同一份 DTO 定義。
- **手動**加進 `OES_Leak_Monitor.sln`(只有 x64 組態,不可用 `dotnet sln add`)。
- 伺服器端程式放在 `src/OES_Leak_Monitor/Remote/`:`RemoteApiServer`(listener + 路由)、
  `RemoteEventHub`(channel、環狀緩衝、SSE writer、1 Hz sample 節流)、
  `RemoteControlState`(模式 + 保存)、`RemoteCommandExecutor`(dispatcher + 等待生效)、`StatusMapper`。

## 6. 交付

### PR 1 —— 唯讀

- RemoteClient 類別庫(DTO、client 的讀取部分)。
- `RemoteApiServer`、`GET /status`、`GET /goldenruns`、`GET /events`(含 `samples=1`、環狀緩衝)。
- `RemoteApiSettings` 與 Configuration 分頁區塊。
- 不改變任何現有行為;`Enabled=false` 時什麼都不聽。

### PR 2 —— 控制

- `RemoteControlState`、`remote-control.json`、Monitor 分頁控制列、按鈕停用與 tooltip。
- token 驗證;九個指令端點;等待生效;錯誤碼。
- 遠端 GR 擷取的 `onLoss`,不跳對話框。
- client:指令方法。

### PR 3 —— 範例與文件

- `samples/VbRemoteDemo/` VB.NET 主控台程式:連線 → 開始 → 擷取 GR → 監看事件 → Ack → 停止。
- `docs/dev/remote-api.md`(取代英文計畫)並在 CLAUDE.md 元件清單加一行。
- 給 VB.NET 開發人員的 JSON 格式參考文件。
- 把 `OesLeakMonitor.RemoteClient` 打包成 nupkg 放進 `LocalPackages`。

## 7. 先驗證(PR 2 之前)

1. **從程式呼叫裝置指令。** `Aqst.OesApp.Wpf` 0.1.17 的 `DeviceViewModel` 有
   `ConnectCommand` / `DisconnectCommand` / `StartCommand` / `StopCommand`,以及可觀察的
   `IsConnected` / `IsAcquiring` / `IsBusy`,所以在 dispatcher 上執行指令、再等屬性變化,預期不必改 NuGet。
   要確認這些指令是 public,以及連線失敗看得出來(狀態文字、`IsBusy` 回落)。
   若做不到,退路是改 NuGet —— 見 `dev/nuget-packages.md`。
2. **`HttpListener` 不需系統管理員。** 確認 `http://localhost:{port}/` 在目標 PC 上以一般使用者就能綁定(不需 `netsh http add urlacl`)。
   prefix 用 `localhost`,不用 `127.0.0.1` 或 `+`。
3. **擷取對話框在哪裡跳出。** `LeakMonitorViewModel` 裡 `GoldenRunCaptureFinished` 的處理與 `NeedsConfirmation` 路徑 —— 遠端旗標就要在那裡檢查。

## 8. 測試

- xUnit 整合測試:在空閒 port 啟動 `RemoteApiServer`,配假的快照來源與假的指令目標,用真正的 `OesRemoteClient` 去打。
  涵蓋每個端點、每個錯誤碼、token、Local 拒絕、SSE 順序、`Last-Event-ID` 接續、`resync`、sample 節流、列舉轉字串。
- `RemoteControlState` 保存的往返與原子寫入。
- 手動(`run-app`):Local/Remote 控制列與按鈕停用、切換的 Engineer 權限、以 Remote 重開、
  在**測試模式**下跑一次完整的 VB 範例、遠端擷取 GR 不跳對話框。

## 9. 不在範圍內

- 從另一台機器透過網路存取(需要非 loopback 的 prefix、URL ACL、TLS,至少也要更強的 token 機制)。
- 透過 API 改任何設定。
- 取代或擴充 SECS。
