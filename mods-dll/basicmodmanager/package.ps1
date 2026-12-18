param(
    [string]$Configuration = 'Release',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'bin'),
    [switch]$RequireClient
)

$ErrorActionPreference = 'Stop'
dotnet build (Join-Path $PSScriptRoot 'basicmodmanager.csproj') -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$build = Join-Path $PSScriptRoot "bin/$Configuration/net10.0"
$manifest = Get-Content -Raw -LiteralPath (Join-Path $build 'modinfo.json') | ConvertFrom-Json
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$archive = Join-Path $OutputDirectory "$($manifest.modid)-$($manifest.version).zip"
$paths = @(
    Join-Path $build 'basicmodmanager.dll'
    Join-Path $build 'modinfo.json'
    Join-Path $PSScriptRoot 'README.md'
    Join-Path $PSScriptRoot '../../LICENSE'
)
$assets = Join-Path $build 'assets'
if (Test-Path -LiteralPath $assets) { $paths += $assets }
Compress-Archive -LiteralPath $paths -DestinationPath $archive -Force
if ($RequireClient) {
    $manifest.requiredOnClient = $true
    $zip = [IO.Compression.ZipFile]::Open($archive, [IO.Compression.ZipArchiveMode]::Update)
    try {
        $zip.GetEntry('modinfo.json').Delete()
        $writer = [IO.StreamWriter]::new($zip.CreateEntry('modinfo.json').Open())
        try { $writer.Write(($manifest | ConvertTo-Json -Depth 10)) } finally { $writer.Dispose() }
    } finally {
        $zip.Dispose()
    }
}
Get-Item -LiteralPath $archive
