param(
    [string[]]$Scenes = @('live-collapsed', 'live-expanded', 'detail', 'playing', 'settings', 'drawer-tab')
)

$ErrorActionPreference = 'Stop'

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$index = (Join-Path $here 'index.html') -replace '\\', '/'
$indexUrl = 'file:///' + $index

$candidates = @(
    'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe',
    'C:\Program Files\Microsoft\Edge\Application\msedge.exe',
    'C:\Program Files\Google\Chrome\Application\chrome.exe'
)
$browser = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $browser) { throw 'No Edge/Chrome found.' }

$profile = Join-Path $env:TEMP ('srcbox-vod-shoot-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $profile | Out-Null

$names = @{
    'live-collapsed' = '01-live-dock-collapsed'
    'live-expanded'  = '02-live-dock-expanded'
    'detail'         = '03-vod-detail'
    'playing'        = '04-vod-playing'
    'settings'       = '05-settings-vod'
    'drawer-tab'     = '06-drawer-vod-tab'
}

try {
    foreach ($scene in $Scenes) {
        $out = Join-Path $here ($names[$scene] + '.png')
        $url = "$indexUrl`?scene=$scene"
        & $browser --headless=new --disable-gpu --no-first-run --no-default-browser-check `
            --hide-scrollbars --disable-extensions --force-device-scale-factor=2 `
            --window-size=1440,1000 --run-all-compositor-stages-before-draw `
            --user-data-dir=$profile --screenshot=$out $url | Out-Null
        if (-not (Test-Path $out)) { throw "Screenshot failed: $scene" }
        $item = Get-Item $out
        Write-Host ("{0,-30} {1,9:N0} bytes" -f $item.Name, $item.Length)
    }
}
finally {
    if (Test-Path $profile) { Remove-Item -Recurse -Force $profile -ErrorAction SilentlyContinue }
}
