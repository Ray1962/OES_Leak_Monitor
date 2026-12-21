# OES Leak Monitor Remote API 參考手冊

給撰寫控制程式的工程師看:同一台 PC 上的程式如何透過 HTTP + JSON 讀取 OES Leak Monitor 的狀態與結果，並執行一次測漏流程。

- 維護者看的設計說明:`dev/remote-api.md`。
- 可以直接執行的 VB.NET 範例:`samples/VbRemoteDemo`。
- API 版本:`apiVersion` = `"1"`;用戶端套件 `OesLeakMonitor.RemoteClient` 1.0.0。

## 目錄

- [1. 先決條件:App 端要做的設定](#1-先決條件app-端要做的設定)
- [2. 共通規則](#2-共通規則)
- [3. 查詢](#3-查詢)
- [4. 指令](#4-指令)
- [5. 錯誤碼](#5-錯誤碼)
- [6. 狀態文件 /status](#6-狀態文件-status)
- [7. 事件流](#7-事件流)
- [8. 列舉值](#8-列舉值)
- [9. 在 VB.NET 中使用](#9-在-vbnet-中使用)
- [10. 常見問題](#10-常見問題)

## 1. 先決條件:App 端要做的設定

1. 以 Engineer 以上的身分登入 App,進入 **Configuration** 分頁。在「Remote API」那一列:
   - 勾選 **Enable on localhost port**,埠號預設 5180。
   - 按 **Generate** 產生 token,再按 **Copy** 複製,貼到你的程式設定裡。
2. 按 **Apply** 立即生效,按 **Save** 才會在重開後保留。右邊的狀態文字會顯示 `Listening on http://localhost:5180/`。
3. 要下指令時,在 **Monitor** 分頁的 Control 列按 **Switch to Remote**(需要 Engineer 以上)。
   - 切到 Remote 後,App 上對應的按鈕會鎖住,改由你的程式操作。
   - 任何人(不必登入)都能按 **Switch to Local** 把控制權拿回來。拿回來之後,你的指令一律回 `409 NotInRemoteMode`。
   - 這個模式在 App 重開後會保留。

查詢和事件流隨時都能用,不需要 token,也不需要 Remote 模式。

API 只聽 `localhost`,網路上的其他電腦連不到。

## 2. 共通規則

| 項目 | 規則 |
|---|---|
| 位址 | `http://localhost:5180/api/v1/...`(埠號依 App 設定) |
| 指令驗證 | 每個指令(POST)都要帶 `Authorization: Bearer <token>`;查詢(GET)不用 |
| 指令 body | `Content-Type: application/json`。沒有參數的指令送 `{}` 或空 body(`Content-Length: 0`)。**完全不帶 body 的 POST 會被 Windows 的 HTTP.sys 直接回 411**,到不了 App |
| 欄位名稱 | camelCase。大小寫不拘也能讀入;不認得的欄位會被忽略,雙向都是 |
| 列舉值 | 一律是**名稱字串**(例如 `"Alarm"`),不是數字。可能會新增值,程式要能容忍沒見過的值 |
| 時間 | ISO 8601,帶 App 所在時區的偏移:`2026-12-21T19:29:38.717+08:00`。還沒有值時是 `""` 或 `null` |
| 數值 | 沒有值時是 `null`,絕不會出現 `NaN` |
| 資料來源 | 每份狀態與每個事件都有 `source`:`live`(真實光譜儀)/`test`(測試模式模擬光譜)/`replay`(錄檔重播) |
| 錯誤 | HTTP 狀態碼加上 `{"error":{"code","message"},"status":{…}}`。程式判斷用 `code`(固定不變);`message` 給人看。指令被拒時,`status` 帶當下的狀態 |

## 3. 查詢

| 方法與路徑 | 回傳 |
|---|---|
| `GET /api/v1/status` | 狀態文件(第 6 節) |
| `GET /api/v1/goldenruns` | `{"active":"<目前使用的名稱或 null>","runs":[{"name","captured","durationSeconds","baselines"}]}` |
| `GET /api/v1/events` | 事件流(第 7 節);加 `?samples=1` 另外收逐幀數據 |

## 4. 指令

每個指令都在**效果出現之後**才回應,回傳的 body 就是那之後的狀態文件。所以可以接著下一個指令,不必另外輪詢。

| 方法與路徑 | Body | 成功 | 可能的錯誤 |
|---|---|---|---|
| `POST /api/v1/device/connect` | — | 200,已連線(真實光譜儀約 1 秒) | `Busy`、`InvalidState`、`DeviceError`、`Timeout` |
| `POST /api/v1/device/disconnect` | — | 200,已斷線 | `Busy`、`InvalidState`、`Timeout` |
| `POST /api/v1/acquisition/start` | — | 200,量測中 | `InvalidState`(尚未連線)、`Busy`、`DeviceError`、`Timeout` |
| `POST /api/v1/acquisition/stop` | — | 200,已停止 | `Busy`、`InvalidState`、`Timeout` |
| `POST /api/v1/goldenrun/select` | `{"name":"recipe-20261126"}` | 200,已成為使用中的 baseline | `BadRequest`(沒給 name)、`GoldenRunNotFound` |
| `POST /api/v1/goldenrun/capture` | `{"name":"Ar 300","seconds":60,"onLoss":"keep-old"}` | **202**,擷取已開始;結果由 `goldenRunCaptureFinished` 事件送出 | `BadRequest`、`InvalidState`(不在量測中、或已在擷取) |
| `POST /api/v1/goldenrun/capture/cancel` | — | 200,已取消 | `InvalidState`(沒有在擷取) |
| `POST /api/v1/alarm/acknowledge` | — | 200,鎖住的警報已解除 | `InvalidState`(沒有鎖住的警報) |
| `POST /api/v1/runtime/reset` | `{"clearAlarms":false}`,或 `{"clearAlarms":true,"reason":"換下一批"}` | 200,已重設 | `BadRequest`(清警報卻沒給 reason) |

所有指令還可能回:
- `401 Unauthorized`:token 錯誤或沒帶。
- `409 NotInRemoteMode`:App 在 Local。

各指令的細節:
- **connect、disconnect、start、stop**:裝置已經在要求的狀態時直接回 200,所以重送是安全的。
- **capture 的參數**:
  - `seconds` 限 5–600;省略時用 App 設定的長度。
  - `onLoss` 決定一個情況:新擷取的結果會讓**同名**的已存 Golden Run 失去某些比值的 baseline 時,要怎麼處理。
    - `keep-old`(預設)丟掉新的,舊的保持不變。
    - `replace` 用新的取代。
  - 遠端開始的擷取不會在 App 上跳出任何對話框。
- **select 與 capture 都會寫入 App 的設定檔**:select 一定會;capture 在存成功時會。結果和在 App 上手動操作完全相同。
- **reset 的兩種模式**:
  - `clearAlarms:false` 等同 Monitor 分頁的 Reset Run:換新的記錄檔、清除趨勢,但保留鎖住的警報。
  - `clearAlarms:true` 會一併清除鎖住的警報,`reason` 會寫進 App 的日誌。
- **acknowledge** 在 App 日誌裡記為 `User=Remote`。所有指令和結果也都記在 App 的系統日誌(`RemoteCommand`)。

## 5. 錯誤碼

| HTTP | `code` | 意思 |
|---|---|---|
| 400 | `BadRequest` | body 不是合法 JSON,或參數缺少、超出範圍 |
| 401 | `Unauthorized` | token 錯誤、沒帶,或 App 沒有設定 token |
| 404 | `NotFound` | 沒有這個路徑 |
| 404 | `GoldenRunNotFound` | 指定名稱的 Golden Run 不存在 |
| 405 | `MethodNotAllowed` | 方法錯誤(查詢只收 GET,指令只收 POST) |
| 409 | `NotInRemoteMode` | App 在 Local,由操作員控制 |
| 409 | `InvalidState` | 目前狀態不能做這件事(`message` 會說明) |
| 409 | `Busy` | 裝置正在處理另一件事 |
| 502 | `DeviceError` | 裝置嘗試了但沒成功(`message` 帶裝置的狀態文字) |
| 504 | `Timeout` | 30 秒內沒看到效果;指令可能稍後仍會完成,請重讀 `/status` |
| 500 | `Internal` | App 內部錯誤 |

## 6. 狀態文件 /status

以下是真實光譜儀剛停止量測時的實際輸出(`ratios` 只留第一筆):

```json
{
  "apiVersion": "1",
  "source": "live",
  "time": "2026-12-21T19:29:38.717+08:00",
  "controlMode": "Remote",
  "device": { "connected": true, "acquiring": false, "busy": false, "testMode": false, "status": "Connected" },
  "frameTime": "2026-12-21T19:29:38.547+08:00",
  "overallLevel": "Idle",
  "plasmaPresent": true,
  "process": { "class": "Recipe", "state": "Classified", "stepIndex": 1 },
  "toolEvent": { "state": "Unknown", "windowClass": "", "lastCeid": 0 },
  "goldenRun": {
    "active": "recipe-20261126",
    "capture": { "running": false, "progress": 0 },
    "lastCaptureResult": null
  },
  "leakRate": { "calibration": null, "calibrationStatus": "NotCalibrated", "value": null, "sigma": null, "confidence": null },
  "ratios": [
    {
      "key": "R_N2357_Ar", "name": "N2 357 / Ar 750", "role": "Alarm", "mode": "Ratio",
      "state": "NoPlasma", "raisedBy": "",
      "value": null, "smoothed": null, "percentOfBaseline": null, "sigmaScore": null,
      "baselineMean": 0.019266822511584025, "baselineSigma": 0.00069004402531501,
      "warn": 0.025046869265059234, "alarm": 0.026973551516217633,
      "slopePerMinute": 0, "numeratorSnr": -2.451187782131771, "denominatorSnr": 298.3623902077886,
      "stepRise": null, "plasmaPresent": false
    }
  ],
  "lastBatch": {
    "index": 1, "start": "2026-12-21T19:29:33.652+08:00", "end": "2026-12-21T19:29:38.547+08:00",
    "steps": [
      { "index": 1, "class": "Recipe", "start": "2026-12-21T19:29:33.652+08:00", "end": "2026-12-21T19:29:38.547+08:00",
        "durationSeconds": 4.895706, "frames": 31, "complete": false, "medians": {} }
    ]
  }
}
```

| 欄位 | 說明 |
|---|---|
| `controlMode` | `Local` / `Remote` |
| `device` | 光譜儀:連線、量測中、忙碌、測試模式、狀態文字 |
| `frameTime` | 最新一幀的時間;還沒有幀時是 `null` |
| `overallLevel` | 綜合警報等級:`Idle` / `Normal` / `Warning` / `Alarm` |
| `plasmaPresent` | 這一幀判定有電漿 |
| `process` | 製程分類:`class` 是目前 step 的類別(尚未判定時是 `""`),`state` 見第 8 節 |
| `toolEvent` | 機台事件(EAP)的狀態;沒啟用時是 `Disabled` |
| `goldenRun.active` | 使用中的 baseline 名稱;沒有時是 `null` |
| `goldenRun.capture` | 擷取是否進行中,以及進度(0–1) |
| `goldenRun.lastCaptureResult` | 最近一次擷取的結果,格式同 `goldenRunCaptureFinished` 事件;還沒有時是 `null` |
| `leakRate` | 漏率估計;沒有校正時 `value` 是 `null` |
| `ratios[]` | 每個監看中的比值,見下表 |
| `lastBatch` | 最近一個完成的批次,含各 step 的時間、幀數與各比值中位數(`medians`) |

`ratios[]` 的欄位:

| 欄位 | 說明 |
|---|---|
| `key` / `name` | 固定識別碼(改名也不變)/顯示名稱 |
| `role` | `Alarm`(參與警報)/ `TrendOnly`(只看趨勢)/ `Guard`(防護條件) |
| `mode` | `Ratio`(兩條線的比值)/ `AbsoluteIntensity`(單線強度) |
| `state` | 這個比值的判定,見第 8 節 |
| `raisedBy` | 哪條判定路徑讓它升級:`""`、`GoldenRun`、`Step`,或兩者都有時 `GoldenRun,Step` |
| `value` / `smoothed` | 這一幀的原始值/平滑後的值 |
| `percentOfBaseline` | 相對 baseline 的百分比(100 = 和 baseline 一樣) |
| `sigmaScore` | 分子含連續背景(pedestal)時改用 σ 分數,此時 `percentOfBaseline` 是 `null`。兩者只會有一個有值。σ 分數同樣以 100 為基準,剛好落在 Warn 門檻時是 120(推導見 `ratio-csv-sigma-score-zh-TW.md`) |
| `baselineMean` / `baselineSigma` | Golden Run baseline 的平均與標準差 |
| `warn` / `alarm` | 這個比值的警告/警報門檻,單位與 `value` 相同 |
| `slopePerMinute` | 每分鐘的變化斜率 |
| `numeratorSnr` / `denominatorSnr` | 分子/分母譜線的訊噪比 |
| `stepRise` | step 判定時相對同類 step 的升幅;沒有時是 `null` |

## 7. 事件流

`GET /api/v1/events` 是 Server-Sent Events(`text/event-stream`),連線會一直保持。每則訊息長這樣:

```
id: 42
event: alarmLevelChanged
data: {"type":"alarmLevelChanged","time":"2026-12-21T19:30:01.120+08:00","source":"live","data":{"oldLevel":"Normal","newLevel":"Warning","ratios":[…],"guards":[…]}}

```

- **斷線續傳**:每則事件有遞增的 `id`。重連時帶 `Last-Event-ID: <最後收到的 id>`,App 會補送中間漏掉的事件。App 保留最近 500 則。
- **漏太多時**:斷線太久、要的 id 已不在保留範圍內時,App 會先送一則沒有 id 的 `resync` 事件。收到時請重讀 `/status`。
- **跟不上時**:程式收得太慢、App 端的佇列滿了時,App 會**主動斷開**這條連線,而不是默默丟掉事件。重連並帶上 `Last-Event-ID` 即可補齊。
- **註解行**:以 `:` 開頭的行是註解。連上時有一行 `: connected`,之後每 15 秒有一行 `: ping`,程式忽略即可。
- **用戶端套件**:`OesRemoteClient.ListenAsync` 會自動處理以上所有細節。

| `type` | 何時 | `data` 內容 |
|---|---|---|
| `controlModeChanged` | Local ↔ Remote | `mode`、`by`(`ui:<使用者>` 或重開時的 `startup`) |
| `connectionChanged` | 連線或斷線 | `connected`、`testMode`、`status` |
| `acquisitionStarted` / `acquisitionStopped` | 開始或停止量測 | `by`:`ui` 或 `remote` |
| `alarmLevelChanged` | 綜合警報等級改變 | `oldLevel`、`newLevel`、`ratios`(造成改變、處於 Warning/Alarm 的比值)、`guards` |
| `acknowledged` | 警報被解除 | `user`、`clearedRatios`、`oldLevel`、`newLevel` |
| `runtimeReset` | 重設 | `reason`、`clearAlarms` |
| `goldenRunCaptureStarted` | 擷取開始 | `name` |
| `goldenRunCaptureFinished` | 擷取結束(遠端擷取為最終結果) | `name`、`accepted`、`needsConfirmation`、`stored`、`onLoss`、`baselines`、`active`、`rejected[]`、`lost[]`(`{name, reason}`) |
| `goldenRunSelected` | 使用中的 baseline 改變 | `name` |
| `stepCompleted` | 一個製程 step 結束 | `index`、`class`、`start`、`end`、`durationSeconds`、`frames`、`complete`、`medians` |
| `batchCompleted` | 一個批次結束 | `index`、`start`、`end`、`steps[]` |
| `fault` | 設備故障開始或結束 | `fault`(第 8 節)、`set`、`detail` |
| `sample` | 只在 `?samples=1` 時;最多每秒一則;不補送 | `frameTime`、`overallLevel`、`plasmaPresent`、`ratios[]` |
| `resync` | 見上 | — |

`goldenRunCaptureFinished` 怎麼讀:
- `stored: true` 代表新的 baseline 已存入,並成為使用中的那一個。
- `stored: false` 有兩種情況:
  - 沒有任何比值產生可用的 baseline:`accepted: false`,原因列在 `rejected[]`。
  - 依 `onLoss: keep-old` 丟掉:`needsConfirmation: true`,會失去的比值列在 `lost[]`。

主動 Disconnect 也會送出 `fault` 的 `ConnectionLost`(`set: true`),重新連上時會清除。這和 App 報給 SECS 的規則相同:OES 停止監看,不論原因都算。

## 8. 列舉值

| 欄位 | 值 |
|---|---|
| `overallLevel`、`oldLevel`、`newLevel` | `Idle`、`Normal`、`Warning`、`Alarm` |
| `ratios[].state` | `Normal`、`Warning`、`Alarm`、`NoPlasma`、`LowSignal`、`NoBaseline`、`Disabled`、`Observing`、`NotApplicable` |
| `ratios[].role` | `Alarm`、`TrendOnly`、`Guard` |
| `ratios[].mode` | `Ratio`、`AbsoluteIntensity` |
| `process.state` | `NotConfigured`、`NoStep`、`Deciding`、`Classified`、`Unclassified` |
| `toolEvent.state` | `Disabled`、`Unknown`、`InWindow`、`OutsideWindow` |
| `leakRate.calibrationStatus` | `NotCalibrated`、`Active`、`BaselineMismatch` |
| `fault` | `ConnectionLost`、`AcquisitionError`、`DataWriteFailure` |
| `source` | `live`、`test`、`replay` |
| `controlMode` | `Local`、`Remote` |
| `onLoss` | `keep-old`、`replace` |

## 9. 在 VB.NET 中使用

建議參考 `OesLeakMonitor.RemoteClient` 套件:它是 netstandard2.0,.NET Framework 4.6.2 以上或 .NET 8 都能用。套件放在本機 NuGet 來源 `LocalPackages`。

```vb
Imports OesLeakMonitor.RemoteClient

Dim http As New Net.Http.HttpClient() With {.Timeout = TimeSpan.FromSeconds(40)}  ' 比 30 秒的等待上限長
Dim client As New OesRemoteClient(New Uri("http://localhost:5180/"), http) With {.Token = myToken}

Dim cts As New Threading.CancellationTokenSource()
Dim listening = client.ListenAsync(
    Sub(e)
        If e.Type = RemoteEventTypes.GoldenRunCaptureFinished Then
            Dim r = e.DataAs(Of GoldenRunCaptureResultDto)()
            Console.WriteLine($"{r.Name}: stored={r.Stored}")
        End If
    End Sub, includeSamples:=False, cancellationToken:=cts.Token)

Try
    Await client.ConnectAsync()
    Await client.StartAcquisitionAsync()
    Await client.CaptureGoldenRunAsync("Ar 300", 60, RemoteOnLoss.KeepOld)   ' 202:已開始
    ' …等 goldenRunCaptureFinished…
    Await client.StopAcquisitionAsync()
Catch ex As RemoteApiException When ex.Code = RemoteErrorCodes.NotInRemoteMode
    ' 操作員還沒切到 Remote,或已經拿回控制權
End Try
```

- **完整範例**:`samples/VbRemoteDemo/Program.vb`,含參數解析、錯誤處理與事件處理。不帶 `--run` 時只讀不寫。
- **`HttpClient` 的逾時**要比 30 秒長,因為指令最多會等 30 秒才回 504。
- **事件 callback** 在背景執行緒上執行。WinForms/WPF 程式要更新畫面時,請自行切回 UI 執行緒。
- **不用套件時**,直接以 HTTP 呼叫也行:
  - 指令帶 `Authorization` 標頭,body 送 `{}`。
  - 事件流逐行讀取:`id:`、`event:`、`data:` 累積到空白行為止,就是一則事件。

## 10. 常見問題

| 現象 | 原因與處理 |
|---|---|
| 連不上 | App 沒開,或 Configuration 分頁的 Remote API 沒勾、沒按 Apply。狀態文字會說明沒在聽的原因(例如埠號被占用) |
| POST 回 411 | 請求完全沒帶 body。送 `{}`,或確保送出 `Content-Length: 0` |
| 一直回 `401` | token 不對。App 上按 Generate 之後要按 Apply 才生效,舊 token 隨即失效 |
| 一直回 `409 NotInRemoteMode` | App 在 Local。請操作員到 Monitor 分頁按 Switch to Remote |
| 回 `504 Timeout` | 30 秒內沒看到效果,指令可能稍後仍會完成。重讀 `/status` 再決定 |
| 收到 `resync` | 漏掉的事件超過 App 的保留量。重讀 `/status` |
| 程式斷線後 App 會怎樣 | 不會怎樣。量測與判定照常進行,App 保持在 Remote,Monitor 分頁顯示最後一次聯絡的時間 |
| 想從另一台電腦控制 | 不支援。API 只聽 localhost |
