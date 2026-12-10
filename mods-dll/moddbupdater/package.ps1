param(
    [string]$Configuration = 'Release',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'bin')
)

$ErrorActionPreference = 'Stop'
dotnet build (Join-Path $PSScriptRoot 'moddbupdater.csproj') -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$build = Join-Path $PSScriptRoot "bin/$Configuration/net10.0"
$manifest = Get-Content -Raw -LiteralPath (Join-Path $build 'modinfo.json') | ConvertFrom-Json
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$archive = Join-Path $OutputDirectory "$($manifest.modid)-$($manifest.version).zip"
$paths = @(Join-Path $build 'moddbupdater.dll'; Join-Path $build 'modinfo.json')
$assets = Join-Path $build 'assets'
if (Test-Path -LiteralPath $assets) { $paths += $assets }
Compress-Archive -LiteralPath $paths -DestinationPath $archive -Force
Get-Item -LiteralPath $archive
