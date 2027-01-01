# Настройка

## `user_settings.json`

Файл находится в директории программы и хранит пользовательские настройки.

> **Примечание**: файл настроек не переносится между директориями автоматически. При обновлении или запуске новой сборки из другой директории (например `bin\Release\...\publish\`) скопируйте `user_settings.json` из старой директории программы в новую, иначе усиление громкости и максимальная громкость вернутся к значениям по умолчанию и звук станет тише.

```json
{
  "Hwdec": true,              // Аппаратное декодирование
  "FccPrefetchCount": 2,      // Количество FCC предварительной загрузки
  "EnableUdpOptimization": false,
  "SourceTimeoutSec": 3,      // Таймаут переключения источника (сек)
  "TimeshiftHours": 2,        // Длительность Timeshift (часы)
  "RecordingLocalDir": "recordings/{channel}",
  "Recording": {
    "Enabled": true,
    "SaveMode": "local_then_upload",
    "UploadMaxConcurrency": 1
  },
  "ScheduledReminders": [],
  "Language": "zh-CN",        // Язык интерфейса
  "ThemeMode": "System",      // Тема (Dark/Light/System)
  "ConfirmOnClose": true
}
```

## Параметры

- **Hwdec**: Включить аппаратное ускорение (по умолчанию `d3d11va`).
- **FccPrefetchCount**: Параллельная предварительная загрузка FCC, влияет на скорость и потребление ресурсов.
- **EnableUdpOptimization**: Включить оптимизацию UDP multicast.
- **SourceTimeoutSec**: Таймаут ожидания источника (сек).
- **TimeshiftHours**: Максимальная длительность перемотки назад (часы).
- **RecordingLocalDir**: Шаблон директории записи (поддерживает `{channel}`).
- **Recording.SaveMode**: Режим сохранения записи.
- **ScheduledReminders**: Список напоминаний с политиками "только напомнить/автозапуск".
- **Language**: Код языка интерфейса.
- **ThemeMode**: Тема приложения (Dark/Light/System).
- **ConfirmOnClose**: Показывать подтверждение при закрытии.

## Рекомендации

- Для сценариев напоминаний рекомендуется `ConfirmOnClose=true`.
- Для загрузки записанного рекомендуется настроить `Recording.UploadMaxConcurrency` под пропускную способность сети.
- При использовании удалённого хранилища настройте WebDAV.

## Библиотека логотипов (официальный ресурс)

В SrcBox доступна официальная библиотека логотипов **M3U Logos**: логотипы ТВ и радио (300×180 PNG) с онлайн-поиском, предпросмотром и скачиванием, тремя прямыми ссылками и JSON-индексом.

- **Онлайн-каталог**: <https://m3u-logos.srcbox.top/>
- **Файл индекса**: <https://m3u-logos.srcbox.top/api/v1/logos.json> (поля `name`, `aliases`, `path`)

Укажите адрес логотипов с плейсхолдером `{name}` в «Настройки → Логотипы», например (маршрут jsDelivr CDN):

```text
https://gcore.jsdelivr.net/gh/CGG888/m3u-logos@main/tv/{name}.png
```

`{name}` заменяется на название канала, например `CCTV1` → `/tv/CCTV1.png`.

| Маршрут | Префикс URL | Когда использовать |
|---------|-------------|--------------------|
| GitHub Raw | `https://raw.githubusercontent.com/CGG888/m3u-logos/main` | Прямые ссылки на источник, всегда актуально |
| jsDelivr (Gcore) | `https://gcore.jsdelivr.net/gh/CGG888/m3u-logos@main` | Ускорение через CDN, рекомендуется |
| gh-proxy.com | `https://gh-proxy.com/https://raw.githubusercontent.com/CGG888/m3u-logos/main` | Сети с ограниченным доступом к источнику |

Файлы лежат в каталогах `tv/` (ТВ) и `radio/` (радио); имена файлов чувствительны к регистру, всегда `.png`, имена с не-ASCII символами требуют URL-кодирования.
