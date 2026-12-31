<#
.SYNOPSIS
  Build, test, package and deploy the Emby.Subremover plugin.

.EXAMPLE
  .\build.ps1                      # build + test + package (the default)
  .\build.ps1 test                 # just run the tests
  .\build.ps1 deploy -PluginsFolder "$env:APPDATA\Emby-Server\programdata\plugins"
#>
param(
    [ValidateSet('all', 'build', 'test', 'package', 'deploy')]
    [string]$Task = 'all',

    [string]$Configuration = 'Release',

    # Emby's plugins folder; deploy backs up the old DLL into a "subremover-backups" folder next to it first.
    [string]$PluginsFolder = $env:SUBREMOVER_PLUGINS_FOLDER
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$project   = 'src/Emby.Subremover/Emby.Subremover.csproj'
$outDir    = "src/Emby.Subremover/bin/$Configuration/netstandard2.0"
$dll       = Join-Path $outDir 'Emby.Subremover.dll'
# The name the plugin is installed under since 1.3.1; the old one is still built and was used before that.
$installName = 'Emby.SubTools.dll'
$oldName     = 'Emby.Subremover.dll'
$artifacts = Join-Path $PSScriptRoot 'artifacts'
$version   = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$alphaProps = 'src/Emby.Subremover/alpha.props'
$alphaDone  = 'src/Emby.Subremover/alpha.done'

function Step($name) { Write-Host "`n=== $name ===" -ForegroundColor Cyan }

# Local builds get the next alpha number (0.6.9-alpha.1, -alpha.2, ...) so each one can be told apart in Emby.
# Emby's plugin list shows it as 0.6.9.1, 0.6.9.2, ... The number starts again at 1 for a new version.
# GitHub Actions builds without alpha.props (it's git-ignored), so releases keep the plain version.
# A number is only used up once its build passes the tests (alpha.done), so a failed build is retried with the same one.
function Set-AlphaVersion {
    $number = 1
    $last = if (Test-Path $alphaDone) { (Get-Content $alphaDone -Raw).Trim() }
            elseif (Test-Path $alphaProps) { ([xml](Get-Content $alphaProps)).Project.PropertyGroup.Version }
    if ($last -match "^$([regex]::Escape($version))-alpha\.(\d+)$") { $number = [int]$Matches[1] + 1 }
    $script:version = "$version-alpha.$number"
    $numeric = (($version -split '-')[0]) + ".$number"
    @"
<Project>
  <!-- Written by build.ps1 for local builds; not committed. -->
  <PropertyGroup>
    <Version>$script:version</Version>
    <AssemblyVersion>$numeric</AssemblyVersion>
    <FileVersion>$numeric</FileVersion>
  </PropertyGroup>
</Project>
"@ | Set-Content $alphaProps -Encoding UTF8
}

Set-AlphaVersion

function Invoke-Build {
    Step "Build $version ($Configuration)"
    dotnet build $project -c $Configuration -nologo
    if ($LASTEXITCODE) { throw 'Build failed' }
}

function Invoke-Test {
    Step 'Test'
    dotnet test -c $Configuration
    if ($LASTEXITCODE) { throw "Tests failed - not packaging or deploying. The DLL in $outDir ($version) is untested; don't install it." }
    Set-Content $alphaDone $version
}

function Invoke-Package {
    Step 'Package'
    New-Item -ItemType Directory -Force $artifacts | Out-Null
    $commit = (git rev-parse --short HEAD 2>$null)
    $global:LASTEXITCODE = 0
    $name = "Emby.Subremover-$version" + $(if ($commit) { "-$commit" } else { '' })
    $packed = Join-Path $artifacts $installName
    Copy-Item $dll $packed -Force
    Compress-Archive -Path $packed -DestinationPath (Join-Path $artifacts "$name.zip") -Force
    Write-Host "Created artifacts\$name.zip (older builds stay in the artifacts folder)"
}

function Invoke-Deploy {
    if (-not $PluginsFolder) { throw 'Give -PluginsFolder (or set SUBREMOVER_PLUGINS_FOLDER) to deploy' }
    if (-not (Test-Path $PluginsFolder)) { throw "Plugins folder not found: $PluginsFolder" }
    Step "Deploy to $PluginsFolder"

    $target = Join-Path $PluginsFolder $installName
    foreach ($name in $installName, $oldName) {
        $installed = Join-Path $PluginsFolder $name
        if (-not (Test-Path $installed)) { continue }
        $backupDir = Join-Path (Split-Path $PluginsFolder -Parent) 'subremover-backups'
        New-Item -ItemType Directory -Force $backupDir | Out-Null
        $backup = Join-Path $backupDir ("{0}-{1:yyyyMMdd-HHmmss}.dll" -f [IO.Path]::GetFileNameWithoutExtension($name), (Get-Date))
        Copy-Item $installed $backup
        Write-Host "Backed up the installed plugin to $backup"
    }

    try {
        Copy-Item $dll $target -Force
        # Two copies of the plugin block each other: the one under the old name goes (it is backed up above).
        $old = Join-Path $PluginsFolder $oldName
        if (Test-Path $old) { Remove-Item $old -Force }
    }
    catch {
        throw "Could not copy the DLL (Emby may have it locked). Stop the Emby server, run deploy again, then start Emby. $_"
    }
    Write-Host 'Deployed. Restart Emby Server to load the new version.' -ForegroundColor Green
}

switch ($Task) {
    'build'   { Invoke-Build }
    'test'    { Invoke-Test }
    'package' { Invoke-Build; Invoke-Package }
    'deploy'  { Invoke-Build; Invoke-Test; Invoke-Package; Invoke-Deploy }
    'all'     { Invoke-Build; Invoke-Test; Invoke-Package }
}
