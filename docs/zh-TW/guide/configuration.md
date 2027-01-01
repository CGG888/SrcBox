# 配置說明

## `user_settings.json`

位於程式執行目錄，存儲使用者偏好設定。

> **提示**：設定檔不會跨目錄自動遷移。升級或從其他目錄（例如 `bin\Release\...\publish\`）執行新版本時，請將舊程式目錄的 `user_settings.json` 複製到新程式目錄，否則音量增益、最大音量等設定會回到預設值，聽起來會比之前小聲。

```json
{
  "Hwdec": true,              // 硬體解碼開關
  "FccPrefetchCount": 2,      // FCC 預取數量
  "EnableUdpOptimization": false,
  "SourceTimeoutSec": 3,      // 換源超時時間（秒）
  "TimeshiftHours": 2,        // 時移回看時長（小時）
  "RecordingLocalDir": "recordings/{channel}",
  "Recording": {
    "Enabled": true,
    "SaveMode": "local_then_upload",
    "UploadMaxConcurrency": 1
  },
  "ScheduledReminders": [],
  "Language": "zh-CN",        // 介面語言
  "ThemeMode": "System",      // 主題模式 (Dark/Light/System)
  "ConfirmOnClose": true
}
```

## 參數說明

- **Hwdec**: 開啟硬體加速（預設使用 `d3d11va`）。
- **FccPrefetchCount**: FCC 預取並行數量，影響切台速度與資源佔用平衡。
- **EnableUdpOptimization**: UDP 組播優化開關。
- **SourceTimeoutSec**: 換源超時時間（秒），若來源無效則嘗試下一個。
- **TimeshiftHours**: 時移回看的最大時長（小時）。
- **RecordingLocalDir**: 錄播預設目錄模板（支援 `{channel}`）。
- **Recording.SaveMode**: 錄製保存模式（本地/上傳優先策略）。
- **ScheduledReminders**: 預約列表持久化資料，含「僅提醒/自動播放」策略。
- **Language**: 介面語言代碼（如 `zh-CN`, `en-US`）。
- **ThemeMode**: 應用程式主題模式（深色/淺色/跟隨系統）。
- **ConfirmOnClose**: 關閉視窗時是否彈出確認框（可最小化到系統匣）。

## 預約與錄播建議

- 預約播放場景建議保持 `ConfirmOnClose=true`，避免誤關導致錯過提醒。
- 錄播上傳場景建議按網路能力調整 `Recording.UploadMaxConcurrency`。
- 使用遠端儲存時建議同時配置 WebDAV（見設定頁「錄播」分組）。

## 台標庫（官方資源）

SrcBox 提供官方台標庫 **M3U Logos**：收錄電視與廣播台標（300×180 PNG），支援線上搜尋、預覽與下載，並提供三條直鏈線路與 JSON 索引。

- **線上瀏覽**：<https://m3u-logos.srcbox.top/>
- **索引檔案**：<https://m3u-logos.srcbox.top/api/v1/logos.json>（含 `name`、`aliases`、`path` 等欄位）

在播放器「設定 → 台標設定」的台標地址中填寫含 `{name}` 佔位符的範本，例如（jsDelivr CDN 線路）：

```text
https://gcore.jsdelivr.net/gh/CGG888/m3u-logos@main/tv/{name}.png
```

播放器會將 `{name}` 替換為頻道名後請求台標圖片，如 `CCTV1` → `/tv/CCTV1.png`。

| 線路 | URL 前綴 | 適用場景 |
|------|----------|----------|
| GitHub Raw | `https://raw.githubusercontent.com/CGG888/m3u-logos/main` | 原站直鏈、即時更新 |
| jsDelivr (Gcore) | `https://gcore.jsdelivr.net/gh/CGG888/m3u-logos@main` | CDN 加速，適合播放器批次載入（推薦） |
| gh-proxy.com | `https://gh-proxy.com/https://raw.githubusercontent.com/CGG888/m3u-logos/main` | 直連原站受限的網路 |

圖片平鋪在 `tv/`（電視）或 `radio/`（廣播）目錄下；檔案名區分大小寫、統一 `.png`，含中文或特殊字元的檔案名需 URL 編碼。
