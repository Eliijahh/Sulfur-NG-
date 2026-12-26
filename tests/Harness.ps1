param(
    [Parameter(Mandatory=$true)][string]$Scenario,
    [string]$Args = "",
    [int]$TimeoutSeconds = 360,
    [string]$SulfurDir = "C:\Program Files (x86)\Steam\steamapps\common\SULFUR",
    [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $env:LOCALAPPDATA 'SulfurNGPlus\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }
$harnessProj = Join-Path $root 'src\SulfurNGPlus.TestHarness\SulfurNGPlus.TestHarness.csproj'
$harnessDll = Join-Path $root 'src\SulfurNGPlus.TestHarness\bin\Release\net472\SulfurNGPlus.TestHarness.dll'
if (-not $SkipBuild) {
    $env:DOTNET_CLI_UI_LANGUAGE = 'en'
    & $dotnet build $harnessProj -c Release --nologo -p:SulfurDir="$SulfurDir" | Out-Host
    if ($LASTEXITCODE) { throw 'Harness build failed.' }
}
if (-not (Test-Path $harnessDll)) { throw "Harness DLL missing: $harnessDll" }

Get-Process Sulfur -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.Id -Force }
Start-Sleep -Seconds 2

$pluginDir = Join-Path $SulfurDir 'BepInEx\plugins\SulfurNGPlus.Harness'
New-Item -ItemType Directory -Force -Path $pluginDir | Out-Null
Copy-Item -LiteralPath $harnessDll -Destination (Join-Path $pluginDir 'SulfurNGPlus.TestHarness.dll') -Force

$configDir = Join-Path $SulfurDir 'BepInEx\config\SulfurNGPlus'
$harnessDir = Join-Path $configDir 'harness'
New-Item -ItemType Directory -Force -Path $harnessDir | Out-Null
$commandPath = Join-Path $harnessDir 'command.txt'
$resultPath = Join-Path $harnessDir 'result.json'
Remove-Item -LiteralPath $resultPath -Force -ErrorAction SilentlyContinue
$lines = @("scenario=$Scenario", "out=result.json")
if ($Args.Trim().Length -gt 0) {
    $lines += ($Args -split '\s+' | Where-Object { $_.Length -gt 0 })
}
Set-Content -LiteralPath $commandPath -Value $lines -Encoding ASCII

$steam = 'C:\Program Files (x86)\Steam\steam.exe'
Start-Process -FilePath $steam -ArgumentList '-applaunch', '2124120' | Out-Null
$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
$final = $null
$seenGame = $false
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 1000
    if (Get-Process Sulfur -ErrorAction SilentlyContinue) { $seenGame = $true }
    if (Test-Path $resultPath) {
        try {
            $text = Get-Content -LiteralPath $resultPath -Raw
            if ($text.Trim().EndsWith('}')) {
                $json = $text | ConvertFrom-Json
                if ($json.PSObject.Properties.Name -contains 'status') { $final = $json; break }
            }
        } catch { }
    }
    if ($seenGame -and -not (Get-Process Sulfur -ErrorAction SilentlyContinue)) {
        Start-Sleep -Seconds 2
        if (Test-Path $resultPath) {
            $text = Get-Content -LiteralPath $resultPath -Raw
            try { $json = $text | ConvertFrom-Json; if ($json.PSObject.Properties.Name -contains 'status') { $final = $json; break } } catch { }
        }
        if (-not $final) { throw 'SULFUR exited before the harness produced a final result.' }
    }
}
Start-Sleep -Seconds 2
Get-Process Sulfur -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.Id -Force }
if (-not $final) {
    $partial = if (Test-Path $resultPath) { Get-Content -LiteralPath $resultPath -Raw } else { '(no result file)' }
    throw "Harness timed out after $TimeoutSeconds s. Partial result: $partial"
}
$final | ConvertTo-Json -Depth 12
if ($final.status -ne 'ok') { exit 2 }
