[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Path,

    [Parameter(Mandatory)]
    [string]$ProductName,

    [Parameter(Mandatory)]
    [string]$ProductVersion
)

$ErrorActionPreference = 'Stop'
$resolvedPath = (Resolve-Path -LiteralPath $Path -ErrorAction Stop).Path
$bytes = [System.IO.File]::ReadAllBytes($resolvedPath)

# Inno Setup stores version-info strings in fixed-width UTF-16 slots padded with spaces.
# SignPath matches the configured PE metadata exactly, so turn only that trailing padding
# into NUL characters in place. The resource offsets and lengths remain unchanged.
# Code page 28591 gives a lossless one-byte-per-character view on both Windows PowerShell and PowerShell 7.
$latin1 = [System.Text.Encoding]::GetEncoding(28591).GetString($bytes)
$fields = @(
    @{ Key = 'ProductName'; Expected = $ProductName },
    @{ Key = 'ProductVersion'; Expected = $ProductVersion }
)
$patchedFields = 0

foreach ($field in $fields) {
    $needleBytes = [System.Text.Encoding]::Unicode.GetBytes($field.Key + [char]0)
    $needle = [System.Text.Encoding]::GetEncoding(28591).GetString($needleBytes)
    $keyOffset = $latin1.IndexOf($needle, [System.StringComparison]::Ordinal)
    if ($keyOffset -lt 0) {
        throw "Version-info key '$($field.Key)' was not found in $resolvedPath"
    }
    if ($latin1.IndexOf($needle, $keyOffset + 1, [System.StringComparison]::Ordinal) -ge 0) {
        throw "Version-info key '$($field.Key)' is not unique in $resolvedPath"
    }

    $valueOffset = $keyOffset + $needleBytes.Length
    # VS_VERSIONINFO String values start on the next 32-bit boundary after the key.
    while (($valueOffset % 4) -ne 0) {
        $valueOffset++
    }
    if (($valueOffset + 2) -gt $bytes.Length) {
        throw "Version-info value for '$($field.Key)' extends past the end of $resolvedPath"
    }

    $chars = [System.Collections.Generic.List[char]]::new()
    while (($valueOffset + (2 * $chars.Count) + 1) -lt $bytes.Length) {
        $offset = $valueOffset + (2 * $chars.Count)
        $codeUnit = [System.BitConverter]::ToUInt16($bytes, $offset)
        if ($codeUnit -eq 0) {
            break
        }
        $chars.Add([char]$codeUnit)
    }
    if ((($valueOffset + (2 * $chars.Count) + 1) -ge $bytes.Length) -or ($chars.Count -eq 0)) {
        throw "Version-info value for '$($field.Key)' is empty or unterminated in $resolvedPath"
    }

    $rawValue = [string]::new($chars.ToArray())
    $normalized = $rawValue.TrimEnd([char]32)
    if ($normalized -cne $field.Expected) {
        throw "Version-info $($field.Key) is '$normalized', expected '$($field.Expected)'"
    }

    $paddingLength = $rawValue.Length - $normalized.Length
    for ($i = $normalized.Length; $i -lt $rawValue.Length; $i++) {
        $offset = $valueOffset + (2 * $i)
        if (($bytes[$offset] -ne 0x20) -or ($bytes[$offset + 1] -ne 0x00)) {
            throw "Version-info $($field.Key) has unexpected padding at byte offset $offset"
        }
        $bytes[$offset] = 0x00
    }
    if ($paddingLength -gt 0) {
        $patchedFields++
    }
    Write-Host "$($field.Key): '$normalized' (removed $paddingLength trailing space characters)"
}

if ($patchedFields -gt 0) {
    [System.IO.File]::WriteAllBytes($resolvedPath, $bytes)
}

$info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($resolvedPath)
if (($info.ProductName -cne $ProductName) -or ($info.ProductVersion -cne $ProductVersion)) {
    throw "Version metadata verification failed after normalization: '$($info.ProductName)' / '$($info.ProductVersion)'"
}
Write-Host "Normalized installer metadata: ProductName length=$($info.ProductName.Length), ProductVersion length=$($info.ProductVersion.Length)"
