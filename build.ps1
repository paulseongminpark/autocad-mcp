[CmdletBinding()]
param(
  [string]$AutoCAD = 'C:\Program Files\Autodesk\AutoCAD 2027',
  [string]$ObjectARX = 'C:\ObjectARX 2027'
)

$ErrorActionPreference = 'Stop'
$env:Path += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"

function Invoke-Checked([scriptblock]$Command) {
  & $Command
  if ($LASTEXITCODE) { throw "failed: $Command" }
}

$source = "$PSScriptRoot\src"
$prebuilt = "$PSScriptRoot\prebuilt"
$engine = "$prebuilt\$((Split-Path -Leaf $AutoCAD) -replace '\D')"
$published = "$source\AutocadMcp.Host\bin\publish"
$commit = & git -C $PSScriptRoot rev-parse HEAD
New-Item -ItemType Directory -Force $engine | Out-Null

if (Test-Path $ObjectARX) {
  Invoke-Checked { & "$source\AutocadMcp.Objects\build.ps1" }
  Copy-Item "$source\AutocadMcp.Objects\bin\AutocadMcp.Objects.dbx" $engine
}
else { Write-Warning "$ObjectARX is missing: AutocadMcp.Objects.dbx stays as it is" }

Invoke-Checked { dotnet build "$source\AutocadMcp.Engine.Ui" -c Release "-p:AcadDir=$AutoCAD" -nologo -v quiet }
Invoke-Checked { dotnet publish "$source\AutocadMcp.Host" -c Release -o $published "-p:SourceRevisionId=$commit" -nologo -v quiet }
Copy-Item "$source\AutocadMcp.Engine\bin\*.dll" $engine
Copy-Item "$published\autocad-mcp.exe", "$published\e_sqlite3.dll" $prebuilt
Get-ChildItem $engine, $prebuilt -File | Format-Table Length, FullName -AutoSize
