[CmdletBinding()]
param(
  [string]$AutoCAD = 'C:\Program Files\Autodesk\AutoCAD 2027',
  [string]$ObjectARX = 'C:\ObjectARX 2027',
  [switch]$EngineOnly
)

$ErrorActionPreference = 'Stop'
$env:Path += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"

function Invoke-Checked([scriptblock]$Command) {
  Push-Location $PSScriptRoot
  try { & $Command }
  finally { Pop-Location }
  if ($LASTEXITCODE) { throw "failed: $Command" }
}

function Copy-ByReading([string[]]$From, [string]$Into) {
  foreach ($file in Get-Item $From) { [IO.File]::WriteAllBytes((Join-Path $Into $file.Name), [IO.File]::ReadAllBytes($file)) }
}

$commit = "-p:SourceRevisionId=$(& git -C $PSScriptRoot rev-parse HEAD)"
$source = "$PSScriptRoot\src"
$prebuilt = "$PSScriptRoot\prebuilt"
$of = "-p:AcadDir=$($AutoCAD.TrimEnd('\'))"
$made = (Invoke-Checked { dotnet msbuild "$source\AutocadMcp.Engine" -p:Configuration=Release $of -getProperty:AcadYear -getProperty:TargetDir } | ConvertFrom-Json).Properties
if (-not $made.AcadYear) { throw "$AutoCAD is not an AutoCAD 2025, 2026 or 2027: it has neither acdb25.dll nor acdb26.dll" }
$engine = "$prebuilt\$($made.AcadYear)"
New-Item -ItemType Directory -Force $engine | Out-Null

if ($made.AcadYear -eq '2027' -and -not $EngineOnly) {
  if (Test-Path $ObjectARX) {
    Invoke-Checked { & "$source\AutocadMcp.Objects\build.ps1" }
    Copy-ByReading "$source\AutocadMcp.Objects\bin\AutocadMcp.Objects.dbx" $engine
  }
  else { Write-Warning "$ObjectARX is missing: AutocadMcp.Objects.dbx stays as it is" }
}

Invoke-Checked { dotnet build "$source\AutocadMcp.Engine.Ui" -c Release $of $commit -nologo -v quiet }
Copy-ByReading "$($made.TargetDir)*.dll" $engine

if (-not $EngineOnly) {
  $published = "$source\AutocadMcp.Host\bin\publish"
  Invoke-Checked { dotnet publish "$source\AutocadMcp.Host" -c Release -o $published $commit -nologo -v quiet }
  Copy-ByReading "$published\autocad-mcp.exe", "$published\e_sqlite3.dll" $prebuilt
}
Get-ChildItem $engine, $prebuilt -File | Format-Table Length, FullName -AutoSize
