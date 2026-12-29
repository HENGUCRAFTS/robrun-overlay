<#
Builds the installer, and with -Publish puts it online so every installed copy updates itself.

  Try it here:   .\tools\release.ps1 -Version 0.3.0 -Notes "What changed"
  Send it out:   .\tools\release.ps1 -Version 0.3.0 -Notes "What changed" -Publish

Publishing needs UpdateRepo set in src\RobRunOverlay\RobRunOverlay.csproj and a GitHub login (gh auth login).
The matching source goes online first (tools\publish-source.ps1, if you have it). Your data stays on this PC.
-PackId, -OutDir and -NoShortcuts are for testing the installer without touching a real install.
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][string]$Notes,
    [switch]$Publish,
    [string]$PackId = 'RobRunOverlay',
    [string]$OutDir,
    [switch]$NoShortcuts
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$proj = Join-Path $root 'src\RobRunOverlay'
$csproj = Join-Path $proj 'RobRunOverlay.csproj'
$published = Join-Path $root 'releases'      # the last version that went online: the next small update is made from it
if (-not $OutDir) { $OutDir = Join-Path $root 'build' }
$app = Join-Path $OutDir 'app'
$pack = Join-Path $OutDir 'installer'

if (Test-Path 'D:\dotnet-sdk\dotnet.exe') { $env:DOTNET_ROOT = 'D:\dotnet-sdk'; $dotnet = 'D:\dotnet-sdk\dotnet.exe' } else { $dotnet = 'dotnet' }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
function Test-Exit($what) { if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)" } }

Push-Location $root
try {
    $repo = ([xml](Get-Content $csproj -Raw -Encoding UTF8)).SelectSingleNode('//UpdateRepo').InnerText.Trim()
    if ($Publish) {
        if (-not $repo) { throw 'Set <UpdateRepo> in RobRunOverlay.csproj first (https://github.com/name/repo).' }
        if (git status --porcelain) { throw 'There are uncommitted changes. Commit them first, so the release matches the code.' }
        if (git tag --list "v$Version") { throw "v$Version is already released. Pick a higher number." }
        $last = git tag --list 'v*' | ForEach-Object { [version]$_.Substring(1) } | Sort-Object | Select-Object -Last 1
        if ($last -and [version]$Version -le $last) { throw "v$last is already out. Installed copies only move to a higher number." }
        $gh = Get-Command gh -ErrorAction SilentlyContinue
        if (-not $gh) { throw 'GitHub CLI is missing. Install it with: winget install GitHub.cli' }
        $token = & $gh.Source auth token
        if ($LASTEXITCODE -ne 0 -or -not $token) { throw 'Not logged in to GitHub. Run: gh auth login' }
    }
    elseif (-not $repo) { Write-Warning 'UpdateRepo is empty: this installer works, but copies made from it can never update themselves.' }

    foreach ($d in $app, $pack) { if (Test-Path $d) { Remove-Item $d -Recurse -Force }; New-Item -ItemType Directory $d | Out-Null }

    Write-Host "Building $Version..."
    & $dotnet publish $proj -c Release -r win-x64 --self-contained true "-p:Version=$Version" -o $app -v q | Out-Host
    Test-Exit 'Build'

    Write-Host 'Running the self-tests...'
    $t = Start-Process (Join-Path $app 'RobRunOverlay.exe') '--selftest' -Wait -PassThru
    $log = Join-Path $app 'selftest.txt'
    if ($t.ExitCode -ne 0) { Get-Content $log | Select-String '^FAIL' | Out-Host; throw 'Self-tests failed. Nothing was packed.' }
    Remove-Item $log
    # A build must never carry someone's data.
    if (Test-Path (Join-Path $app 'data')) { throw 'The build folder has a data folder in it. Nothing was packed.' }

    # The previous full package lets the packer make a small "only what changed" download.
    if (Test-Path $published) {
        Get-ChildItem $published -Filter "$PackId-*-full.nupkg" | Sort-Object LastWriteTime | Select-Object -Last 1 | Copy-Item -Destination $pack
    }
    $notesFile = Join-Path $OutDir 'notes.md'
    [IO.File]::WriteAllText($notesFile, $Notes)
    $vpk = @('vpk', 'pack', '--packId', $PackId, '--packVersion', $Version, '--packDir', $app, '--mainExe', 'RobRunOverlay.exe', '--runtime', 'win10.0.19041-x64',
        '--packTitle', 'ROB RUN Overlay', '--packAuthors', 'ROB RUN Overlay', '--icon', (Join-Path $proj 'app.ico'),
        '--releaseNotes', $notesFile, '--outputDir', $pack, '--noPortable')
    if ($NoShortcuts) { $vpk += @('--shortcuts', 'None') }
    & $dotnet $vpk | Out-Host
    Test-Exit 'Packing'
    $setup = Get-ChildItem $pack -Filter '*Setup.exe' | Select-Object -First 1

    if ($Publish) {
        $source = Join-Path $PSScriptRoot 'publish-source.ps1'
        if (Test-Path $source) { & $source -Message "$Version`: $Notes" -Push }
        Write-Host "Publishing to $repo..."
        $env:VPK_TOKEN = $token
        try { & $dotnet vpk upload github --repoUrl $repo --outputDir $pack --publish --releaseName "ROB RUN Overlay $Version" --tag "v$Version" | Out-Host }
        finally { Remove-Item Env:\VPK_TOKEN }
        Test-Exit 'Publishing'
        git tag "v$Version"
        New-Item -ItemType Directory -Force $published | Out-Null
        Get-ChildItem $published -Filter '*.nupkg' | Remove-Item
        Get-ChildItem $pack -Filter "$PackId-$Version-full.nupkg" | Copy-Item -Destination $published
        Write-Host "Done. Friends install from: $repo/releases/latest"
    }
    Write-Host ("Installer: {0} ({1:N0} MB)" -f $setup.FullName, ($setup.Length / 1MB))
}
finally {
    & $dotnet build-server shutdown 2>$null | Out-Null
    Pop-Location
}
