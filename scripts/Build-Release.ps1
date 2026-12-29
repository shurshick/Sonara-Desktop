param([string]$InnoCompiler)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$stagingRoot = Join-Path $repo 'artifacts\release-staging'
$dist = Join-Path $repo 'dist'
$version = '0.8.1.0'

function Run([string]$label, [scriptblock]$command) {
    Write-Host "== $label =="
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$label завершился с кодом $LASTEXITCODE" }
}

function Assert-GeneratedPath([string]$path) {
    $full = [IO.Path]::GetFullPath($path)
    $prefix = $repo.TrimEnd('\') + '\'
    if (-not $full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or
        $full -eq $repo -or $full -eq (Join-Path $repo 'artifacts')) {
        throw "Недопустимый путь очистки: $full"
    }
    $current = $full
    while ($current -ne $repo) {
        if (Test-Path -LiteralPath $current) {
            $item = Get-Item -LiteralPath $current -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Путь очистки проходит через ссылку: $current"
            }
        }
        $current = [IO.Path]::GetDirectoryName($current)
    }
}

if (-not $InnoCompiler) {
    $candidate = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($candidate) { $InnoCompiler = $candidate.Source }
    else {
        foreach ($path in @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
            "$env:ProgramFiles\Inno Setup 6\ISCC.exe")) {
            if (Test-Path -LiteralPath $path -PathType Leaf) { $InnoCompiler = $path; break }
        }
    }
}
if (-not $InnoCompiler -or -not (Test-Path -LiteralPath $InnoCompiler -PathType Leaf)) {
    throw 'Не найден Inno Setup 6 (ISCC.exe). Установите Inno Setup 6.3.3 или передайте -InnoCompiler <путь к ISCC.exe>.'
}

Push-Location $repo
try {
    Run 'Restore locked mode' { dotnet restore WebRadio.sln --locked-mode }
    Run 'Тесты Release' { dotnet test tests\WebRadio.Tests\WebRadio.Tests.csproj -c Release --no-restore }
    foreach ($arch in @('x86', 'x64')) {
        Run "Сборка Release $arch" { dotnet build WebRadio.sln -c Release -p:Platform=$arch --no-restore }
    }

    Assert-GeneratedPath $stagingRoot
    if (Test-Path -LiteralPath $stagingRoot) { Remove-Item -LiteralPath $stagingRoot -Recurse -Force }
    New-Item -ItemType Directory -Path $stagingRoot,$dist -Force | Out-Null
    foreach ($name in @('WebRadio-Setup-x86.exe','WebRadio-Setup-x64.exe',
        'WebRadio-Portable-x86.zip','WebRadio-Portable-x64.zip','SHA256SUMS.txt')) {
        $old = Join-Path $dist $name
        Assert-GeneratedPath $old
        if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Force }
    }

    foreach ($arch in @('x86','x64')) {
        $source = Join-Path $repo "src\WebRadio.App\bin\$arch\Release\net48"
        $common = Join-Path $stagingRoot "WebRadio-Installer-$arch"
        $portable = Join-Path $stagingRoot "WebRadio-Portable-$arch"
        if (-not (Test-Path -LiteralPath (Join-Path $source 'WebRadio.App.exe'))) {
            throw "Нет Release-сборки ${arch}: $source"
        }
        New-Item -ItemType Directory -Path $common,(Join-Path $common 'libvlc') -Force | Out-Null
        Get-ChildItem -LiteralPath $source -File | Where-Object {
            $_.Extension -eq '.dll' -or $_.Extension -eq '.exe' -or $_.Name -eq 'WebRadio.App.exe.config'
        } | Copy-Item -Destination $common
        Copy-Item -LiteralPath (Join-Path $source 'assets') -Destination $common -Recurse
        Copy-Item -LiteralPath (Join-Path $source $arch) -Destination $common -Recurse
        Copy-Item -LiteralPath (Join-Path $source "libvlc\win-$arch") -Destination (Join-Path $common 'libvlc') -Recurse
        foreach ($notice in 'LICENSE','USER_GUIDE.md','DISCLAIMER.md','PRIVACY.md','THIRD_PARTY.md','licenses') {
            Copy-Item -LiteralPath (Join-Path $repo $notice) -Destination $common -Recurse
        }
        New-Item -ItemType Directory -Path (Join-Path $common 'assets\station-logos') -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $repo 'assets\station-logos\README.md') -Destination (Join-Path $common 'assets\station-logos')
        & (Join-Path $PSScriptRoot 'Verify-Package.ps1') -PackagePath $common -Architecture $arch -ExpectedVersion $version
        if ($LASTEXITCODE -ne 0) { throw "Проверка staging $arch не прошла" }

        Copy-Item -LiteralPath $common -Destination $portable -Recurse
        New-Item -ItemType File -Path (Join-Path $portable 'portable.flag') -Force | Out-Null
        New-Item -ItemType Directory -Path (Join-Path $portable 'Data\data'),
            (Join-Path $portable 'Data\logs'),(Join-Path $portable 'Data\cache') -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $repo 'installer\Portable-README.txt') -Destination (Join-Path $portable 'README.txt')
        & (Join-Path $PSScriptRoot 'Verify-Package.ps1') -PackagePath $portable -Architecture $arch -ExpectedVersion $version -Portable

        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = Join-Path $dist "WebRadio-Portable-$arch.zip"
        [IO.Compression.ZipFile]::CreateFromDirectory($portable, $zip,
            [IO.Compression.CompressionLevel]::Optimal, $true)
        $extract = Join-Path $stagingRoot "extract-$arch"
        New-Item -ItemType Directory -Path $extract | Out-Null
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $extract)
        & (Join-Path $PSScriptRoot 'Verify-Package.ps1') -PackagePath (Join-Path $extract "WebRadio-Portable-$arch") -Architecture $arch -ExpectedVersion $version -Portable

        Run "Установщик $arch" {
            & $InnoCompiler /Q "/DArch=$arch" "/DStageDir=$common" "/DOutputDir=$dist" (Join-Path $repo 'installer\WebRadio.iss')
        }
        if (-not (Test-Path -LiteralPath (Join-Path $dist "WebRadio-Setup-$arch.exe"))) {
            throw "Установщик $arch не создан"
        }
        $setupVersion = (Get-Item -LiteralPath (Join-Path $dist "WebRadio-Setup-$arch.exe")).VersionInfo.FileVersion.Trim()
        if ($setupVersion -ne $version) { throw "Установщик $arch имеет версию $setupVersion вместо $version" }
    }

    $lines = foreach ($name in @('WebRadio-Setup-x86.exe','WebRadio-Setup-x64.exe',
        'WebRadio-Portable-x86.zip','WebRadio-Portable-x64.zip')) {
        $file = Join-Path $dist $name
        if (-not (Test-Path -LiteralPath $file)) { throw "Нет артефакта: $name" }
        $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $name"
    }
    [IO.File]::WriteAllLines((Join-Path $dist 'SHA256SUMS.txt'), $lines, (New-Object System.Text.UTF8Encoding($false)))
    $lines | Write-Output
}
finally { Pop-Location }
