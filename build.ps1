param(
    [string]$SulfurDir = "${env:ProgramFiles(x86)}\Steam\steamapps\common\SULFUR",
    [switch]$Install
)
$ErrorActionPreference = 'Stop'
$sdk = "$env:LOCALAPPDATA\SulfurNGPlus\dotnet\dotnet.exe"
if (!(Test-Path $sdk)) { $sdk = 'dotnet.exe' }
$SulfurDir = (Resolve-Path -LiteralPath $SulfurDir).Path
& $sdk build "$PSScriptRoot\SulfurNGPlus.sln" -c Release "-p:SulfurDir=$SulfurDir" --nologo
if ($LASTEXITCODE) { throw 'Release build failed.' }
& $sdk test "$PSScriptRoot\tests\SulfurNGPlus.Rules.Tests" -c Release --no-build --nologo
if ($LASTEXITCODE) { throw 'Rules tests failed.' }
& $sdk test "$PSScriptRoot\tests\SulfurNGPlus.Compatibility.Tests" -c Release --no-build --nologo
if ($LASTEXITCODE) { throw 'Compatibility tests failed.' }

$output = "$PSScriptRoot\src\SulfurNGPlus.Npc\bin\Release\net472"
$dll = "$output\SulfurNGPlus.dll"
$files = @("$output\SulfurNGPlus.Rules.dll", $dll, "$output\SulfurNGPlus.Npc.dll")
$pack = "$PSScriptRoot\content\Penitent"
$packRelative = 'BepInEx\plugins\NpcFramework\Characters\Penitent'
$assets = @("$pack\character.json", "$pack\penitent.png", "$pack\book.png")
# BepInEx uses .NET Framework. Use a fresh Windows PowerShell process for each run.
& powershell.exe -NoProfile -File "$PSScriptRoot\tests\Smoke.ps1" -SulfurDir $SulfurDir -Plugin $dll
if ($LASTEXITCODE) { throw 'Plugin verification failed.' }

$relative = 'BepInEx\plugins\SulfurNGPlus'
$stage = "$PSScriptRoot\artifacts\$relative"
New-Item -ItemType Directory -Path $stage -Force | Out-Null
Copy-Item -LiteralPath $files -Destination $stage -Force
$packStage = "$PSScriptRoot\artifacts\$packRelative"
New-Item -ItemType Directory -Path $packStage -Force | Out-Null
Copy-Item -LiteralPath $assets -Destination $packStage -Force
Write-Host "Staged: $stage"
if ($Install) {
    if (Get-Process -Name Sulfur -ErrorAction SilentlyContinue) { throw 'Close SULFUR before installing.' }
    $packTarget = Join-Path $SulfurDir $packRelative
    if (Test-Path "$packTarget\character.json") {
        $existing = Get-Content -Raw -LiteralPath "$packTarget\character.json" | ConvertFrom-Json
        if ($existing.id -cne 'sulfur.ngplus.penitent' -or $existing.service -cne 'sulfur.ngplus.penance') {
            throw "Conflicting character at $packTarget"
        }
        # F7 writes the user's placement directly into the manifest.
        $assets = $assets | Where-Object { $_ -notlike '*\character.json' }
    }
    New-Item -ItemType Directory -Path $packTarget -Force | Out-Null
    Copy-Item -LiteralPath $assets -Destination $packTarget -Force
    foreach ($asset in $assets) {
        $installed = Join-Path $packTarget (Split-Path $asset -Leaf)
        if ((Get-FileHash $asset).Hash -ne (Get-FileHash $installed).Hash) { throw "Asset verification failed: $installed" }
    }
    Write-Host "Installed character: $packTarget"
    $target = Join-Path $SulfurDir $relative
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    Copy-Item -LiteralPath $files -Destination $target -Force
    foreach ($file in $files) {
        $installed = Join-Path $target (Split-Path $file -Leaf)
        if ((Get-FileHash $file).Hash -ne (Get-FileHash $installed).Hash) {
            throw "Installed file verification failed: $installed"
        }
        Write-Host "Installed: $installed"
    }
}
