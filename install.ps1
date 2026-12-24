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
if (-not $status.autocad.found) { throw $status.autocad.reason }
if (-not $status.engine.present) { throw "There is no engine for $($status.autocad.console). Build one with build.ps1." }
Write-Host "autocad-mcp $($status.version)"
Write-Host "  AutoCAD     $($status.autocad.console)"
Write-Host "  engine      $($status.engine.version) for AutoCAD $($status.engine.year)"
Write-Host "  operations  $($status.registry.implemented)"

if ($Full) {
  Invoke-Checked { & $Python -m pip install --quiet --disable-pip-version-check -r "$PSScriptRoot\requirements-full.txt" }
  Write-Host '  Python      packages for DXF, IFC, STEP, mesh, point cloud, map, PDF and image files installed'
}

$found = if (Get-Command $Python -ErrorAction SilentlyContinue) { & $Python -c 'import sys; print(sys.executable)' }
$server = if ($found) { @{ command = "$found"; args = @("$PSScriptRoot\tools\cadagent_mcp.py", '--serve') } } else { @{ command = $exe; args = @('serve') } }

Write-Host ''
Write-Host 'Register this MCP server in your agent, then start a new session:'
@{ mcpServers = @{ 'autocad-mcp' = $server } } | ConvertTo-Json -Depth 4
if (-not $found) { Write-Host 'Python was not found, so the server runs from the repository. End your agent sessions before you pull a new version.' }
