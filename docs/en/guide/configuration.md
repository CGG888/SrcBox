# Configuration

## `user_settings.json`

Located in the application run directory, stores user preferences.

> **Note**: settings do not migrate between directories. When upgrading or running a new build from another directory (for example `bin\Release\...\publish\`), copy `user_settings.json` from the old program directory to the new one; otherwise volume gain and max volume fall back to defaults and playback sounds quieter.

```json
{
  "Hwdec": true,              // Hardware decoding
  "FccPrefetchCount": 2,      // FCC prefetch count
  "EnableUdpOptimization": false,
  "SourceTimeoutSec": 3,      // Source switch timeout (seconds)
  "TimeshiftHours": 2,        // Timeshift duration (hours)
  "RecordingLocalDir": "recordings/{channel}",
  "Recording": {
    "Enabled": true,
    "SaveMode": "local_then_upload",
    "UploadMaxConcurrency": 1
  },
  "ScheduledReminders": [],
  "Language": "en-US",        // Interface language
  "ThemeMode": "System",      // Theme mode (Dark/Light/System)
  "ConfirmOnClose": true
}
```

## Parameters

- **Hwdec**: Enables hardware acceleration (d3d11va by default).
- **FccPrefetchCount**: FCC prefetch parallelism balancing zap speed and resource usage.
- **EnableUdpOptimization**: UDP multicast optimization switch.
- **SourceTimeoutSec**: Time to wait before switching sources if one fails.
- **TimeshiftHours**: Maximum duration to look back in the live stream.
- **RecordingLocalDir**: Recording directory template (supports `{channel}` token).
- **Recording.SaveMode**: Recording persistence policy (local/upload priority).
- **ScheduledReminders**: Persisted schedule entries, including remind-only and auto-play actions.
- **Language**: UI language code (e.g., `en-US`, `zh-CN`).
- **ThemeMode**: Application theme preference.
- **ConfirmOnClose**: Whether to show close confirmation (supports minimize-to-tray flow).

## Scheduling and Recording Notes

- Keep `ConfirmOnClose=true` for scheduling-heavy workflows to avoid missing due reminders.
- Tune `Recording.UploadMaxConcurrency` based on available network bandwidth.
- When using remote storage, configure WebDAV in the recording settings section.

## Logo Library (Official Resource)

SrcBox ships with the official logo library **M3U Logos**: TV & radio logos (300×180 PNG) that can be searched, previewed and downloaded online, with three direct-link routes and a JSON index.

- **Browse online**: <https://m3u-logos.srcbox.top/>
- **Index file**: <https://m3u-logos.srcbox.top/api/v1/logos.json> (`name`, `aliases`, `path` fields)

Fill the logo address in "Settings → Logo" with a `{name}` template, for example (jsDelivr CDN route):

```text
https://gcore.jsdelivr.net/gh/CGG888/m3u-logos@main/tv/{name}.png
```

`{name}` is replaced by the channel name, e.g. `CCTV1` → `/tv/CCTV1.png`.

| Route | URL prefix | Use case |
|-------|------------|----------|
| GitHub Raw | `https://raw.githubusercontent.com/CGG888/m3u-logos/main` | Origin direct links, always fresh |
| jsDelivr (Gcore) | `https://gcore.jsdelivr.net/gh/CGG888/m3u-logos@main` | CDN acceleration, recommended for players |
| gh-proxy.com | `https://gh-proxy.com/https://raw.githubusercontent.com/CGG888/m3u-logos/main` | Networks where the origin is unreachable |

Images are flat under `tv/` (TV) or `radio/` (radio); filenames are case-sensitive, always `.png`, and non-ASCII names must be URL-encoded.
