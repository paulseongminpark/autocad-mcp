$root = Split-Path -Parent $PSScriptRoot
$exe = if ($env:AUTOCAD_MCP_EXE) { $env:AUTOCAD_MCP_EXE } else { Join-Path $root 'prebuilt\autocad-mcp.exe' }
if (-not (Test-Path -LiteralPath $exe)) {
  [Console]::Error.WriteLine("$exe is missing; build it with: dotnet publish $root\src\AutocadMcp.Host -c Release -o $root\prebuilt")
  exit 1
}
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch {}

$quotesTrailingSlash = $PSVersionTable.PSVersion -lt [version]'7.3'
$given = @($args | ForEach-Object {
  if ($quotesTrailingSlash -and $_ -is [string] -and $_ -match '\s' -and $_ -match '\\+$') { $_ + $Matches[0] } else { $_ }
})
$callerHome = $env:AUTOCAD_MCP_HOME
try {
  if (-not $callerHome) { $env:AUTOCAD_MCP_HOME = $root }
  & $exe router $given
}
finally { $env:AUTOCAD_MCP_HOME = $callerHome }
exit $LASTEXITCODE
