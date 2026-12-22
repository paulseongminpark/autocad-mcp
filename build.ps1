[CmdletBinding()]
param([string]$AutoCAD = 'C:\Program Files\Autodesk\AutoCAD 2027')

$ErrorActionPreference = 'Stop'
$env:Path += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"

function Invoke-Dotnet {
  & dotnet @args --nologo --verbosity quiet
  if ($LASTEXITCODE) { throw "dotnet $args failed" }
}

$source = Join-Path $PSScriptRoot 'src'
$built = Join-Path $PSScriptRoot 'prebuilt'
$engine = Join-Path $built ((Split-Path -Leaf $AutoCAD) -replace '\D')
$published = Join-Path $source 'AutocadMcp.Host\bin\publish'
$commit = & git -C $PSScriptRoot rev-parse HEAD

Invoke-Dotnet build "$source\AutocadMcp.Engine.Ui" -c Release "-p:AcadDir=$AutoCAD"
Invoke-Dotnet publish "$source\AutocadMcp.Host" -c Release -o $published "-p:SourceRevisionId=$commit"

New-Item -ItemType Directory -Force $engine | Out-Null
Copy-Item "$source\AutocadMcp.Engine\bin\*.dll" $engine
Copy-Item "$published\autocad-mcp.exe", "$published\e_sqlite3.dll" $built
Get-Item "$engine\*.dll", "$built\*.exe", "$built\*.dll" | Format-Table Length, FullName -AutoSize
