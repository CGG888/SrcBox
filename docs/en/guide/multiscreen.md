# Multi-Screen Playback

SrcBox supports multi-screen playback, allowing you to watch multiple channels simultaneously, ideal for monitoring or comparing programs.

## Overview

| Feature | Description |
|---------|-------------|
| **Multi-Screen Modes** | 4-screen, 6-screen, 9-screen simultaneous playback |
| **Quick Selection** | 1-9 number keys to directly select corresponding screen |
| **Channel Switching** | ↑↓ keys to switch previous/next channel |
| **Source Switching** | ←→ keys to switch previous/next source |
| **Tray Entry** | Quick access from system tray menu |

---

## Decoding and Volume

| Setting / Behavior | Description |
|--------------------|-------------|
| **Multi-screen decoder** | Settings → Video → Multi-screen decoder: Auto (default, prefers hardware copy-back decoding and falls back to software when hardware is unavailable or keeps dropping frames), Hardware first, Software |
| **Actual decode status** | Right-click a tile → Play control shows the decoder that tile is actually using (hardware name, or Software / fallback) |
| **Global decoder** | Auto follows the global Decoder setting; when the global decoder is Software, multi-screen also uses software decoding |
| **Unified volume** | Multi-screen volume is global: adjusting it on any tile applies to every tile and the context menu shows the shared value; the initial value comes from the playback volume setting |

---

## Opening Multi-Screen

### Method 1: Keyboard Shortcuts

| Shortcut | Function |
|----------|----------|
| `Ctrl+4` | Open 4-screen playback |
| `Ctrl+6` | Open 6-screen playback |
| `Ctrl+9` | Open 9-screen playback |

### Method 2: Tray Menu

1. Right-click the system tray icon
2. Select "Multi-Screen"
3. Choose screen count (4/6/9 screens)

---

## Screen Selection

After opening multi-screen, press number keys to select corresponding screen:

| Shortcut | Function |
|----------|----------|
| `1-9` | Select corresponding screen |

The selected screen will display a highlight border, indicating current focus.

---

## Channel Switching

In multi-screen mode:

| Shortcut | Function |
|----------|----------|
| `↑` | Switch to previous channel |
| `↓` | Switch to next channel |

Channel switching only affects the currently selected screen.

---

## Source Switching

Channels with multiple sources can switch sources in multi-screen:

| Shortcut | Function |
|----------|----------|
| `←` | Switch to previous source |
| `→` | Switch to next source |

### Source Switching Button

The "Switch Source" button at the bottom of multi-screen window shows the source list for current channel. Click to select and switch.

---

## Exiting Multi-Screen

| Shortcut | Function |
|----------|----------|
| `ESC` | Exit multi-screen, return to normal mode |

---

## Use Cases

### Monitoring
- Watch multiple channels simultaneously
- Ideal for security, director monitoring scenarios

### Comparison
- Compare programs from different channels at the same time slot
- Great for sports events, news broadcasts

### Presentation
- Teaching demonstrations requiring multiple channels
- Meeting presentations with multi-screen content

---

## Shortcut Summary

| Shortcut | Function |
|----------|----------|
| `Ctrl+4` | Open 4-screen mode |
| `Ctrl+6` | Open 6-screen mode |
| `Ctrl+9` | Open 9-screen mode |
| `1-9` | Select corresponding screen |
| `↑` | Switch to previous channel |
| `↓` | Switch to next channel |
| `←` | Switch to previous source |
| `→` | Switch to next source |
| `ESC` | Exit multi-screen playback |

---

## Related Features

- [Reminder](./reminder) - Schedule recordings during multi-screen playback
- [Keyboard Shortcuts](./keyboard-shortcuts) - View complete shortcut reference
