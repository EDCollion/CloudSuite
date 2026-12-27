param([Parameter(Mandatory=$true)][string]$GameBin,[string]$HarmonyPath)
$ErrorActionPreference = 'Stop'
$GameBin = (Resolve-Path $GameBin).Path
if (!$HarmonyPath) { $HarmonyPath = Join-Path $GameBin '0Harmony.dll' }
$HarmonyPath = (Resolve-Path $HarmonyPath).Path
Push-Location $PSScriptRoot
try {
  New-Item -ItemType Directory -Force refs | Out-Null
  Copy-Item $HarmonyPath refs/0Harmony.dll
  Copy-Item (Join-Path $GameBin 'HalflingCore.dll') refs/
  dotnet run --project tools/newrefgen -- (Join-Path $GameBin 'Cosmoteer.dll') refs/Cosmoteer.dll
  if ($LASTEXITCODE) { throw 'Reference generation failed' }
  dotnet build src/CloudSuite.csproj -c Release
  if ($LASTEXITCODE) { throw 'Build failed' }
  Copy-Item src/bin/Release/net10.0/CloudSuite.dll CloudSuite/
} finally { Pop-Location }
