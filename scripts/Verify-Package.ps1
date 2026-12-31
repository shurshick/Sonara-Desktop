param(
    [Parameter(Mandatory = $true)][string]$PackagePath,
    [Parameter(Mandatory = $true)][ValidateSet('x86', 'x64')][string]$Architecture,
    [string]$ExpectedVersion = '0.8.2.0',
    [switch]$Portable
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $PackagePath).Path
$opposite = if ($Architecture -eq 'x86') { 'x64' } else { 'x86' }
$machine = if ($Architecture -eq 'x86') { 0x14c } else { 0x8664 }

function Require-File([string]$relative) {
    $path = Join-Path $root $relative
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Отсутствует файл: $relative" }
    return $path
}

function Get-PeMachine([string]$path) {
    $stream = [IO.File]::OpenRead($path)
    try {
        $reader = New-Object IO.BinaryReader($stream)
        $stream.Position = 0x3c
        $peOffset = $reader.ReadInt32()
        if ($peOffset -lt 0 -or $peOffset -gt ($stream.Length - 6)) { throw "Некорректный PE: $path" }
        $stream.Position = $peOffset
        if ($reader.ReadUInt32() -ne 0x4550) { throw "Некорректный PE: $path" }
        return [int]$reader.ReadUInt16()
    }
    finally { $stream.Dispose() }
}

$exe = Require-File 'WebRadio.App.exe'
foreach ($file in @('WebRadio.App.exe.config', 'WebRadio.Core.dll', 'WebRadio.Infrastructure.dll',
    'LICENSE','USER_GUIDE.md','DISCLAIMER.md','PRIVACY.md','THIRD_PARTY.md',
    'licenses\LGPL-2.1.txt','licenses\dotnet-MIT.txt','licenses\Newtonsoft-MIT.txt','assets\station-logos\README.md',
    'LibVLCSharp.dll', 'System.Data.SQLite.dll', 'Newtonsoft.Json.dll',
    'Microsoft.Extensions.DependencyInjection.dll', 'Microsoft.Extensions.Logging.dll',
    'assets\stations.json', 'assets\sonara-catalog.json', 'assets\sonara-rankings.json', 'assets\web-radio-catalog.json', 'assets\sonara-0.6.2.ico',
    "$Architecture\SQLite.Interop.dll", "libvlc\win-$Architecture\libvlc.dll",
    "libvlc\win-$Architecture\libvlccore.dll",
    "libvlc\win-$Architecture\plugins\access\libhttp_plugin.dll",
    "libvlc\win-$Architecture\plugins\access\libhttps_plugin.dll",
    "libvlc\win-$Architecture\plugins\codec\libavcodec_plugin.dll",
    "libvlc\win-$Architecture\plugins\codec\libmpg123_plugin.dll")) {
    [void](Require-File $file)
}

foreach ($relative in @("$opposite\SQLite.Interop.dll", "libvlc\win-$opposite",
    'libvlc\win-arm64', 'WebRadio.Tests.dll')) {
    if (Test-Path -LiteralPath (Join-Path $root $relative)) { throw "Лишний файл или архитектура: $relative" }
}
if (Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object { $_.Extension -in @('.pdb', '.nupkg') }) {
    throw 'Пакет содержит отладочные или временные файлы.'
}
if (Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object { $_.Extension -in @('.db', '.log') -or $_.Name -match '^web-radio\.db-' }) {
    throw 'Пакет содержит пользовательскую базу или лог.'
}

foreach ($relative in @('WebRadio.App.exe', "$Architecture\SQLite.Interop.dll",
    "libvlc\win-$Architecture\libvlc.dll",
    "libvlc\win-$Architecture\plugins\codec\libavcodec_plugin.dll")) {
    $found = Get-PeMachine (Join-Path $root $relative)
    if ($found -ne $machine) { throw ("Неверная архитектура PE: $relative (0x{0:X})" -f $found) }
}
foreach ($nativeRoot in @((Join-Path $root $Architecture), (Join-Path $root "libvlc\win-$Architecture"))) {
    foreach ($dll in Get-ChildItem -LiteralPath $nativeRoot -Recurse -File -Filter '*.dll') {
        $found = Get-PeMachine $dll.FullName
        if ($found -ne $machine) { throw ("Неверная архитектура PE: $($dll.FullName) (0x{0:X})" -f $found) }
    }
}

$version = (Get-Item -LiteralPath $exe).VersionInfo.FileVersion
if ($version -ne $ExpectedVersion) { throw "Версия EXE $version, ожидалась $ExpectedVersion" }
if ($Portable) {
    [void](Require-File 'portable.flag')
    [void](Require-File 'README.txt')
    if (-not (Test-Path -LiteralPath (Join-Path $root 'Data') -PathType Container)) {
        throw 'Нет каталога Data для Portable.'
    }
} elseif (Test-Path -LiteralPath (Join-Path $root 'portable.flag')) {
    throw 'Установочная сборка содержит portable.flag.'
}

Write-Output "Проверен пакет $Architecture ($ExpectedVersion): $root"
