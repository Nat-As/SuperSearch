<#
.SYNOPSIS
  Builds the portable release zip. Used by the release workflow and for local testing.
.EXAMPLE
  ./build/publish.ps1 -Version 0.0.1
  # -> artifacts/SuperSearch-win-x64.zip and artifacts/SHA256SUMS.txt
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$stage = Join-Path $artifacts "SuperSearch-$Version-$Runtime"
# Stable asset name, so https://github.com/<repo>/releases/latest/download/SuperSearch-win-x64.zip always works.
$zip = Join-Path $artifacts "SuperSearch-$Runtime.zip"

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must look like 1.2.3 (got '$Version')." }
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }
New-Item -ItemType Directory -Force $stage | Out-Null

$common = @(
    '-c', 'Release', '-r', $Runtime, '--self-contained', 'true',
    "-p:Version=$Version",
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true',
    '-p:PublishReadyToRun=true',
    '-p:DebugType=none',
    '-p:GenerateDocumentationFile=false'
)

foreach ($project in 'SuperSearch.App', 'SuperSearch.Cli') {
    $out = Join-Path $artifacts "publish-$project"
    dotnet publish (Join-Path $root "src/$project") @common -o $out
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $project" }
    Get-ChildItem $out -Filter *.exe | Copy-Item -Destination $stage
}

# Portable mode: settings are kept next to the program (see SettingsStore).
$settings = New-Item -ItemType Directory -Force (Join-Path $stage 'SuperSearch.settings')
@'
SuperSearch keeps its settings in this folder, so they travel with the program.
Delete this folder to keep settings in %APPDATA%\SuperSearch instead.
'@ | Set-Content -Encoding utf8 (Join-Path $settings 'README.txt')

Copy-Item (Join-Path $root 'LICENSE') (Join-Path $stage 'LICENSE.txt')
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.md') (Join-Path $stage 'THIRD-PARTY-NOTICES.md')

Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $(Split-Path -Leaf $zip)" | Set-Content -Encoding ascii (Join-Path $artifacts 'SHA256SUMS.txt')

Get-ChildItem $stage -Recurse -File | ForEach-Object { '{0,10:N0} KB  {1}' -f ($_.Length / 1KB), $_.FullName.Substring($stage.Length + 1) }
'{0,10:N0} KB  {1}' -f ((Get-Item $zip).Length / 1KB), (Split-Path -Leaf $zip)
"SHA256 $hash"
