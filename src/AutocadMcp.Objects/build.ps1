$ErrorActionPreference = "Stop"
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$toolset = & $vswhere -products * -find "MSBuild\Microsoft\VC\*\Platforms\x64\PlatformToolsets\v143\Toolset.props" | Select-Object -First 1
if (-not $toolset) { throw "Visual Studio with the v143 C++ toolset is not installed" }
$msbuild = $toolset.Substring(0, $toolset.IndexOf("\MSBuild\")) + "\MSBuild\Current\Bin\amd64\MSBuild.exe"
& $msbuild "$PSScriptRoot\AutocadMcp.Objects.vcxproj" -t:Rebuild -p:Configuration=Release -p:Platform=x64 -v:minimal -nologo
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Get-FileHash "$PSScriptRoot\bin\AutocadMcp.Objects.dbx"
