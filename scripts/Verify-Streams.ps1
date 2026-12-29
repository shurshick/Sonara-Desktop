param(
    [string]$Catalog = (Join-Path $PSScriptRoot "..\assets\stations.json"),
    [int]$Seconds = 5
)

$ErrorActionPreference = "Stop"
$stations = Get-Content -LiteralPath $Catalog -Raw | ConvertFrom-Json
$failed = $false

foreach ($station in $stations) {
    $probeFile = [System.IO.Path]::GetTempFileName()
    $errorFile = [System.IO.Path]::GetTempFileName()
    try {
        $output = & curl.exe -L --max-time $Seconds --output $probeFile --silent --show-error `
            --stderr $errorFile --write-out "%{http_code}|%{content_type}|%{size_download}|%{url_effective}" $station.streamUrl
        $parts = $output -split "\|"
        $bytes = (Get-Item -LiteralPath $probeFile).Length
        $ok = $parts.Count -ge 3 -and $parts[0] -eq "200" -and $bytes -gt 1024
        if (-not $ok) { $failed = $true }
        [pscustomobject]@{
            Station = $station.name
            Ok = $ok
            Http = $parts[0]
            ContentType = $parts[1]
            BytesRead = $bytes
        }
    }
    finally {
        Remove-Item -LiteralPath $probeFile -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $errorFile -Force -ErrorAction SilentlyContinue
    }
}

if ($failed) { exit 1 }
