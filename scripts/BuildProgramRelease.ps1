[CmdletBinding()]
param(
    [string]$Version = '',
    [string]$Tag = '',
    [string]$OutputDirectory = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$projectPath = Join-Path $repoRoot 'src\ArkPet\ArkPet.csproj'
if (-not $Version) {
    [xml]$projectXml = Get-Content -LiteralPath $projectPath -Raw
    $Version = ($projectXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1).Trim()
}
if ($Version -cnotmatch '\A\d+\.\d+\.\d+\z') {
    throw "Program version must be three numeric parts (X.Y.Z): $Version"
}

if (-not $Tag) {
    $Tag = "v$Version"
}
if ($Tag -cnotmatch '\Av\d+\.\d+(\.\d+)?\z') {
    throw "Program tag must match vX.Y or vX.Y.Z: $Tag"
}

if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $repoRoot "artifacts\program-v$Version"
}
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) {
    throw "Output directory already exists. Choose a fresh path: $output"
}

$publishDir = Join-Path $output 'publish'
$archiveName = 'ArkPet-win-x64.zip'
$archivePath = Join-Path $output $archiveName
$manifestPath = Join-Path $output 'release-manifest.json'

[void][IO.Directory]::CreateDirectory($output)
dotnet publish $projectPath -c Release -r win-x64 --self-contained true -o $publishDir
if ($LASTEXITCODE -ne 0) {
    throw 'Program publish failed.'
}

$assemblyPath = Join-Path $publishDir 'data\ArkPet.dll'
if (-not (Test-Path -LiteralPath $assemblyPath -PathType Leaf)) {
    throw "Expected published assembly at $assemblyPath."
}
$assemblyVersion = [Reflection.AssemblyName]::GetAssemblyName($assemblyPath).Version
$expectedVersion = [Version]"$Version.0"
if ($assemblyVersion -ne $expectedVersion) {
    throw "Published assembly version ($assemblyVersion) does not match expected version ($expectedVersion)."
}

Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $archivePath
$archiveItem = Get-Item -LiteralPath $archivePath
$archiveHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $archivePath).Hash.ToLowerInvariant()

[ordered]@{
    tag = $Tag
    assets = @(
        [ordered]@{
            name = $archiveName
            size = [int64]$archiveItem.Length
            digest = "sha256:$archiveHash"
        }
    )
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM

Get-FileHash -Algorithm SHA256 -LiteralPath $archivePath, $manifestPath
