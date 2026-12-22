[CmdletBinding()]
param(
  [switch]$Full,
  [string]$Python = 'python'
)

$ErrorActionPreference = 'Stop'
$exe = "$PSScriptRoot\prebuilt\autocad-mcp.exe"

function Invoke-Checked([scriptblock]$Command) {
  $told = & $Command
  if ($LASTEXITCODE) { throw "failed with exit code ${LASTEXITCODE}: $Command" }
  $told
}

if (-not (Test-Path -LiteralPath $exe)) { throw "$exe is missing. Pull the repository again, or build it with build.ps1." }
$status = Invoke-Checked { & $exe status } | ConvertFrom-Json
if (-not $status.autocad.found) { throw 'AutoCAD (accoreconsole.exe) was not found under Program Files\Autodesk.' }
if (-not $status.engine.present) { throw "There is no engine for $($status.autocad.console). Build one with build.ps1 (Visual Studio, ObjectARX and .NET SDK)." }
Write-Host "autocad-mcp $($status.version)"
Write-Host "  AutoCAD     $($status.autocad.console)"
Write-Host "  engine      $($status.engine.version)"
Write-Host "  operations  $($status.registry.implemented)"

if ($Full) {
  Invoke-Checked { & $Python -m pip install --quiet --disable-pip-version-check -r "$PSScriptRoot\requirements-full.txt" }
  Write-Host '  Python      packages for DXF, IFC, STEP, mesh, point cloud, map, PDF and image files installed'
}

Write-Host ''
Write-Host 'Register this MCP server in your agent, then start a new session:'
@{ mcpServers = @{ 'autocad-mcp' = @{ command = $exe; args = @('serve') } } } | ConvertTo-Json -Depth 4
