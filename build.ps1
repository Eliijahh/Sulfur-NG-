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

$dll = "$PSScriptRoot\src\SulfurNGPlus\bin\Release\net472\SulfurNGPlus.dll"
$files = @("$PSScriptRoot\src\SulfurNGPlus\bin\Release\net472\SulfurNGPlus.Rules.dll", $dll)
# BepInEx uses .NET Framework. Use a fresh Windows PowerShell process for each run.
& powershell.exe -NoProfile -File "$PSScriptRoot\tests\Smoke.ps1" -SulfurDir $SulfurDir -Plugin $dll
if ($LASTEXITCODE) { throw 'Plugin verification failed.' }

$relative = 'BepInEx\plugins\SulfurNGPlus'
$stage = "$PSScriptRoot\artifacts\$relative"
New-Item -ItemType Directory -Path $stage -Force | Out-Null
Copy-Item -LiteralPath $files -Destination $stage -Force
Write-Host "Staged: $stage"
if ($Install) {
    if (Get-Process -Name Sulfur -ErrorAction SilentlyContinue) { throw 'Close SULFUR before installing.' }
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
