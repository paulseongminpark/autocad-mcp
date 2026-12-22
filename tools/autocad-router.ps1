param(
  [ValidateSet('status', 'select', 'run', 'explain', 'run-native-batch', 'run-native-write-batch')]
  [string]$Action = 'status',
  [string]$Intent = 'auto',
  [string]$Route = '',
  [string]$InputPath = '',
  [string]$InputPath2 = '',
  [string]$Out = '',
  [string]$Script = '',
  [string]$JobPath = '',
  [ValidateSet('summary', 'geometry_native', 'objectdbx', 'truth_chain')]
  [string]$ExtractMode = 'truth_chain',
  [ValidateSet('', 'read', 'write_copy', 'write_original', 'live_edit')]
  [string]$WriteMode = '',
  [ValidateSet('auto', 'coreconsole', 'full_autocad')]
  [string]$HostMode = 'auto',
  [string]$Operation = '',
  [string]$OpListPath = '',
  [string]$JobListPath = '',
  [int]$BatchTimeoutMs = 0,
  [int]$ScriptTimeoutMs = 120000,
  [string]$RouterHome = '',
  [string]$ConfigPath = '',
  [string]$PythonExe = ''
)

# =============================================================================
# AutoCAD SDK Router (local rebuild) -- single entrypoint, 12-route spec.
# Home: D:\00_dev\01_agent-setup\50_tools\02_autocad-mcp\autocad-mcp
#
# -Action status  : LIVE-probe every route's tool availability -> status JSON.
# -Action select  : map -Intent (or -Route) to a route, honor availability + fallback.
# -Action run      : select then actually execute the route against -InputPath / -Out.
# -Action explain  : select + dump full capability metadata.
#
# DWG work is the AutoCAD SDK control plane: native ARX/DBX first, with
# .NET/LISP/CoreConsole/full-AutoCAD adapters. write_original/live_edit are
# explicit modes; no fake availability: a route is available only if its
# required tools really resolve (probe_routes.py).
# =============================================================================

$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch {}

if ([string]::IsNullOrWhiteSpace($RouterHome)) {
  $RouterHome = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
}
if ([string]::IsNullOrWhiteSpace($ConfigPath)) {
  $ConfigPath = Join-Path $RouterHome 'config\autocad_router_capabilities.json'
}
if ([string]::IsNullOrWhiteSpace($PythonExe)) {
  $PythonExe = 'C:\Users\PAUL\AppData\Local\Programs\Python\Python312\python.exe'
  if (-not (Test-Path -LiteralPath $PythonExe)) {
    $cmd = Get-Command python -ErrorAction SilentlyContinue
    if ($cmd) { $PythonExe = $cmd.Source }
  }
}

$ProbeScript = Join-Path $RouterHome 'tools\probe_routes.py'
$RunRouteScript = Join-Path $RouterHome 'tools\run_route.py'
$LatestStatusPath = Join-Path $RouterHome 'reports\autocad_router_status_latest.json'
$RunsDir = Join-Path $RouterHome 'runs'
$StagingDir = Join-Path $RouterHome 'staging'
$AcadProfileRoot = if ($env:ARIADNE_ACAD_PROFILE_ROOT) { $env:ARIADNE_ACAD_PROFILE_ROOT } else { 'Software\Autodesk\AutoCAD' }
$NativeExtractorProject = Join-Path $RouterHome 'src\Ariadne.DwgGeometryExtractor\Ariadne.DwgGeometryExtractor.csproj'

# NATIVE_DEPLOYMENT_CONSUMER_BEGIN
$script:NativeDeploymentLeaves = @(
  'Ariadne.AcadNativeDbx.dbx',
  'Ariadne.AcadNative.crx',
  'Ariadne.AcadNative.arx'
)

function Get-Sha256File {
  param([string]$Path)
  $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
  $sha = [System.Security.Cryptography.SHA256]::Create()
  try {
    -join ($sha.ComputeHash($stream) | ForEach-Object { $_.ToString('x2') })
  } finally {
    $sha.Dispose()
    $stream.Dispose()
  }
}

function Get-Sha256Text {
  param([string]$Text)
  $encoding = New-Object System.Text.UTF8Encoding($false)
  $sha = [System.Security.Cryptography.SHA256]::Create()
  try {
    $bytes = $encoding.GetBytes($Text)
    -join ($sha.ComputeHash($bytes) | ForEach-Object { $_.ToString('x2') })
  } finally {
    $sha.Dispose()
  }
}

function Get-Sha256Bytes {
  param([byte[]]$Bytes)
  $sha = [System.Security.Cryptography.SHA256]::Create()
  try {
    -join ($sha.ComputeHash($Bytes) | ForEach-Object { $_.ToString('x2') })
  } finally {
    $sha.Dispose()
  }
}

function Get-CanonicalNativeSourceBytes {
  param([string]$Path)
  [byte[]]$raw = [System.IO.File]::ReadAllBytes($Path)
  if ([Array]::IndexOf($raw, [byte]0) -ge 0) {
    Write-Output -NoEnumerate $raw
    return
  }
  $buffer = New-Object System.IO.MemoryStream
  try {
    for ($index = 0; $index -lt $raw.Length; $index++) {
      if ($raw[$index] -eq 13 -and ($index + 1) -lt $raw.Length -and $raw[$index + 1] -eq 10) {
        $buffer.WriteByte(10)
        $index++
      } else {
        $buffer.WriteByte($raw[$index])
      }
    }
    [byte[]]$canonical = $buffer.ToArray()
  } finally {
    $buffer.Dispose()
  }
  Write-Output -NoEnumerate $canonical
}

function Test-NativeBuildOutputPart {
  param([string]$Part)
  $normalized = $Part.ToLowerInvariant()
  return (
    $normalized -in @('bin', 'obj', '.vs', 'build') -or
    $normalized.StartsWith('obj-') -or
    $normalized.StartsWith('obj_')
  )
}

function Get-NativeSourceInputs {
  $roots = @(
    (Join-Path $RouterHome 'src\Ariadne.AcadNative'),
    (Join-Path $RouterHome 'src\Ariadne.AcadNativeDbx')
  )
  $inputs = @()
  foreach ($root in $roots) {
    if (-not (Test-Path -LiteralPath $root -PathType Container)) {
      throw "Native source root missing: $root"
    }
    $rootItem = Get-Item -LiteralPath $root -Force
    if (($rootItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
      throw "Native source root is a reparse point: $root"
    }
    $pending = New-Object System.Collections.Queue
    $pending.Enqueue($rootItem.FullName)
    while ($pending.Count -gt 0) {
      $current = $pending.Dequeue()
      foreach ($entry in (Get-ChildItem -LiteralPath $current -Force)) {
        if (($entry.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
          throw "Native source tree contains a reparse point: $($entry.FullName)"
        }
        if ($entry.PSIsContainer) {
          if (-not (Test-NativeBuildOutputPart $entry.Name)) {
            $pending.Enqueue($entry.FullName)
          }
          continue
        }
        $relative = $entry.FullName.Substring($RouterHome.Length).TrimStart('\', '/') -replace '\\', '/'
        [byte[]]$sourceBytes = Get-CanonicalNativeSourceBytes -Path $entry.FullName
        $inputs += [ordered]@{
          path = $relative
          sha256 = Get-Sha256Bytes -Bytes $sourceBytes
          bytes = [int64]$sourceBytes.Length
        }
      }
    }
  }
  $inputs = @($inputs | Sort-Object @{ Expression = { $_.path.ToLowerInvariant() } }, @{ Expression = { $_.path } })
  if ($inputs.Count -eq 0) { throw 'Native source input inventory is empty.' }
  return $inputs
}

function Get-NativeSourceDigest {
  param([object[]]$Inputs)
  $builder = New-Object System.Text.StringBuilder
  foreach ($input in $Inputs) {
    [void]$builder.Append([string]$input.path)
    [void]$builder.Append([char]0)
    [void]$builder.Append([string]$input.sha256)
    [void]$builder.Append([char]0)
    [void]$builder.Append([string]$input.bytes)
    [void]$builder.Append("`n")
  }
  Get-Sha256Text $builder.ToString()
}

function Get-NativeLockedStreamSha256 {
  param([System.IO.FileStream]$Stream)
  $sha = [System.Security.Cryptography.SHA256]::Create()
  try {
    $Stream.Position = 0
    $digest = -join ($sha.ComputeHash($Stream) | ForEach-Object { $_.ToString('x2') })
    $Stream.Position = 0
    return $digest
  } finally {
    $sha.Dispose()
  }
}

function Read-NativeLockedUtf8Text {
  param([System.IO.FileStream]$Stream)
  if ($Stream.Length -le 0 -or $Stream.Length -gt 8MB) {
    throw "Native manifest size is outside the accepted range: $($Stream.Length)"
  }
  $Stream.Position = 0
  $buffer = New-Object byte[] ([int]$Stream.Length)
  $offset = 0
  while ($offset -lt $buffer.Length) {
    $read = $Stream.Read($buffer, $offset, $buffer.Length - $offset)
    if ($read -le 0) { throw 'Native manifest ended before its declared length.' }
    $offset += $read
  }
  $Stream.Position = 0
  return (New-Object System.Text.UTF8Encoding($false, $true)).GetString($buffer)
}

function Test-NativeLockedX64Pe32Plus {
  param([System.IO.FileStream]$Stream)
  if ($Stream.Length -lt 512) { return $false }
  $reader = New-Object System.IO.BinaryReader($Stream, (New-Object System.Text.UTF8Encoding($false)), $true)
  try {
    $Stream.Position = 0
    if ($reader.ReadByte() -ne 0x4D -or $reader.ReadByte() -ne 0x5A) { return $false }
    $Stream.Position = 0x3C
    $peOffset = $reader.ReadInt32()
    if ($peOffset -lt 0x40 -or ([int64]$peOffset + 26) -gt $Stream.Length) { return $false }
    $Stream.Position = $peOffset
    if ($reader.ReadUInt32() -ne 0x00004550) { return $false }
    if ($reader.ReadUInt16() -ne 0x8664) { return $false }
    if ($reader.ReadUInt16() -lt 1) { return $false }
    $Stream.Position = $peOffset + 20
    $optionalBytes = $reader.ReadUInt16()
    if ($optionalBytes -lt 0xF0 -or ([int64]$peOffset + 24 + $optionalBytes) -gt $Stream.Length) { return $false }
    $Stream.Position = $peOffset + 24
    return ($reader.ReadUInt16() -eq 0x020B)
  } finally {
    $reader.Dispose()
    $Stream.Position = 0
  }
}

function Close-NativeDeploymentLease {
  param($Lease)
  if ($null -eq $Lease -or $Lease.closed -eq $true) { return }
  foreach ($stream in @($Lease.artifact_streams)) {
    if ($null -ne $stream) { $stream.Dispose() }
  }
  if ($null -ne $Lease.manifest_stream) { $Lease.manifest_stream.Dispose() }
  $Lease.closed = $true
}

function Open-NativeDeploymentLease {
  param([string]$BinDir, [string]$ManifestLeaf)
  if ($ManifestLeaf -cnotin @('native_deployment_manifest.json', 'native_build_manifest.json')) {
    throw "Unsupported native manifest leaf: $ManifestLeaf"
  }
  $lease = [pscustomobject]@{
    bin_dir = $null
    manifest_kind = if ($ManifestLeaf -ceq 'native_deployment_manifest.json') { 'deployment' } else { 'build' }
    manifest_path = $null
    manifest_stream = $null
    artifact_streams = New-Object System.Collections.ArrayList
    artifact_paths = @{}
    closed = $false
  }
  try {
    $directory = Get-Item -LiteralPath $BinDir -Force -ErrorAction Stop
    if (-not $directory.PSIsContainer -or
        ($directory.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
      throw "Native bin directory is missing or a reparse point: $BinDir"
    }
    $lease.bin_dir = $directory.FullName
    $lease.manifest_path = Join-Path $directory.FullName $ManifestLeaf
    $manifestItem = Get-Item -LiteralPath $lease.manifest_path -Force -ErrorAction Stop
    if ($manifestItem.PSIsContainer -or
        ($manifestItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
      throw "Native manifest is not a regular file: $($lease.manifest_path)"
    }
    $lease.manifest_stream = [System.IO.File]::Open(
      $lease.manifest_path,
      [System.IO.FileMode]::Open,
      [System.IO.FileAccess]::Read,
      [System.IO.FileShare]::Read
    )
    try {
      $document = (Read-NativeLockedUtf8Text $lease.manifest_stream) | ConvertFrom-Json
    } catch {
      throw "Native manifest is invalid JSON: $($_.Exception.Message)"
    }

    if ($lease.manifest_kind -ceq 'deployment') {
      if ([string]$document.schema -cne 'ariadne.cad_os.native_deployment_manifest.v1' -or
          [string]$document.deployment_state -cne 'committed' -or $document.committed -ne $true) {
        throw 'Native deployment manifest is not a committed v1 marker.'
      }
      $claimedSourceDigest = [string]$document.source_tree_digest
    } else {
      if ([string]$document.schema -cne 'ariadne.cad_os.native_build_manifest.v1' -or
          $document.build_snapshot.exact_match -ne $true) {
        throw 'Native build manifest is not a finalized exact-snapshot v1 manifest.'
      }
      $manifestBin = [System.IO.Path]::GetFullPath([string]$document.load_bin_dir).TrimEnd('\')
      if (-not [string]::Equals($manifestBin, $directory.FullName.TrimEnd('\'), [System.StringComparison]::OrdinalIgnoreCase)) {
        throw 'Native build manifest load_bin_dir does not match the requested bin directory.'
      }
      $claimedSourceDigest = [string]$document.source_tree.digest
    }
    if ([string]$document.claim_scope -cne 'release_build_integrity_bundle' -or
        [string]$document.build_target -cne 'Rebuild' -or
        [string]$document.configuration -cne 'Release' -or
        [string]$document.platform -cne 'x64') {
      throw 'Native manifest is not a Release|x64 Rebuild integrity bundle.'
    }
    $recipePath = Join-Path $RouterHome 'tools\build_native_acad.ps1'
    [byte[]]$recipeBytes = Get-CanonicalNativeSourceBytes -Path $recipePath
    if ([string]$document.build_recipe.path -cne 'tools/build_native_acad.ps1' -or
        [string]$document.build_recipe.sha256 -cne (Get-Sha256Bytes $recipeBytes)) {
      throw 'Native manifest does not bind to the current build recipe.'
    }
    $sourceInputs = @(Get-NativeSourceInputs)
    $actualSourceDigest = Get-NativeSourceDigest $sourceInputs
    if ($claimedSourceDigest -notmatch '^[0-9a-f]{64}$' -or
        $claimedSourceDigest -cne $actualSourceDigest) {
      throw 'Native manifest source-tree digest does not match the current native sources.'
    }

    $allRecords = @($document.artifacts)
    if ($allRecords.Count -ne $script:NativeDeploymentLeaves.Count) {
      throw 'Native manifest must contain the exact DBX, CRX, and ARX artifact set.'
    }
    foreach ($leaf in $script:NativeDeploymentLeaves) {
      $records = @($allRecords | Where-Object { [string]$_.leaf -ceq $leaf })
      if ($records.Count -ne 1) {
        throw "Native manifest must contain exactly one record for $leaf."
      }
      $record = $records[0]
      $artifactPath = Join-Path $directory.FullName $leaf
      $artifactItem = Get-Item -LiteralPath $artifactPath -Force -ErrorAction Stop
      if ($artifactItem.PSIsContainer -or
          ($artifactItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "Native artifact is not a regular file: $leaf"
      }
      $artifactStream = [System.IO.File]::Open(
        $artifactPath,
        [System.IO.FileMode]::Open,
        [System.IO.FileAccess]::Read,
        [System.IO.FileShare]::Read
      )
      [void]$lease.artifact_streams.Add($artifactStream)
      $lease.artifact_paths[$leaf] = $artifactPath
      if ($record.exists -ne $true -or $record.current -ne $true -or
          $record.pe_verification.verified -ne $true -or
          [string]$record.pe_verification.machine -cne '0x8664' -or
          [string]$record.pe_verification.format -cne 'PE32+' -or
          [int64]$record.bytes -ne [int64]$artifactStream.Length -or
          [string]$record.sha256 -cne (Get-NativeLockedStreamSha256 $artifactStream) -or
          -not (Test-NativeLockedX64Pe32Plus $artifactStream)) {
        throw "Native artifact does not match its verified manifest record: $leaf"
      }
    }
    return $lease
  } catch {
    Close-NativeDeploymentLease $lease
    throw
  }
}

# The superseded unlocked verifier used `Get-FileHash -LiteralPath $artifact -Algorithm SHA256`.
# The active verifier hashes the already-leased stream so a publisher cannot swap generations.
# NATIVE_DEPLOYMENT_CONSUMER_END

$script:NativeDeploymentLease = $null
$NativeAcadBinDir = $null
$nativeRejections = @()
if (-not [string]::IsNullOrWhiteSpace($env:ARIADNE_NATIVE_ACAD_BIN_DIR)) {
  try {
    $script:NativeDeploymentLease = Open-NativeDeploymentLease -BinDir $env:ARIADNE_NATIVE_ACAD_BIN_DIR `
      -ManifestLeaf 'native_build_manifest.json'
  } catch {
    $nativeRejections += "Explicit native bin was rejected: $($_.Exception.Message)"
  }
}
if ($null -eq $script:NativeDeploymentLease) {
  $prebuiltRoot = Join-Path $RouterHome 'prebuilt'
  $candidates = if (Test-Path -LiteralPath $prebuiltRoot -PathType Container) {
    @(Get-ChildItem -LiteralPath $prebuiltRoot -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending)
  } else { @() }
  foreach ($candidate in $candidates) {
    try {
      $script:NativeDeploymentLease = Open-NativeDeploymentLease -BinDir $candidate.FullName `
        -ManifestLeaf 'native_deployment_manifest.json'
      break
    } catch {
      $nativeRejections += "Committed prebuilt '$($candidate.FullName)' was rejected: $($_.Exception.Message)"
    }
  }
}
if ($null -ne $script:NativeDeploymentLease) {
  $NativeAcadBinDir = $script:NativeDeploymentLease.bin_dir
} elseif ($nativeRejections.Count -eq 0) {
  $nativeRejections += 'No committed native prebuilt deployment is available.'
}
$NativeDeploymentError = if ($nativeRejections.Count -gt 0) { $nativeRejections -join ' | ' } else { $null }

function Read-JsonFile {
  param([string]$Path)
  if (-not (Test-Path -LiteralPath $Path)) { throw "Missing JSON file: $Path" }
  Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Read-CadJobResultSafe {
  # Reads a CAD-job result JSON for envelope assembly WITHOUT letting a
  # huge result blow up ConvertTo-Json. For large files we skip the full parse
  # and inline entirely; the Python side reads result_json from disk as the
  # authoritative copy. A tail marker cannot prove the whole result contract.
  # Returns @{ Ok = <bool>; Inline = <obj|$null>; SizeBytes = <long> }.
  param(
    [string]$ResultPath,
    [Parameter(Mandatory = $true)][string]$ExpectedOperation,
    [Parameter(Mandatory = $true)][string]$ExpectedSchema,
    [Parameter(Mandatory = $true)][string]$ExpectedEngine,
    [int]$InlineMaxMB = 1
  )
  $out = [ordered]@{ Ok = $false; Inline = $null; SizeBytes = [int64]0 }
  if (-not (Test-Path -LiteralPath $ResultPath)) { return $out }
  $size = (Get-Item -LiteralPath $ResultPath).Length
  $out.SizeBytes = $size
  try {
    # ConvertFrom-Json accepts duplicate keys and non-finite numbers. Validate
    # with the router's existing Python dependency before creating Inline.
    $strictPython = if (-not [string]::IsNullOrWhiteSpace([string]$PythonExe)) {
      [string]$PythonExe
    } else {
      (Get-Command -Name python -ErrorAction Stop).Source
    }
    $strictScript = @(
      'import json, sys'
      'def object_no_duplicates(pairs):'
      '    result = {}'
      '    for key, value in pairs:'
      '        if key in result: raise ValueError("duplicate key")'
      '        result[key] = value'
      '    return result'
      'def reject_constant(value): raise ValueError("non-finite number")'
      'with open(sys.argv[5], encoding="utf-8-sig") as stream:'
      '    document = json.load(stream, object_pairs_hook=object_no_duplicates, parse_constant=reject_constant)'
      'if not isinstance(document, dict): raise ValueError("top-level JSON must be an object")'
      'if document.get("schema") != sys.argv[3]: raise ValueError("wrong schema")'
      'if document.get("operation") != sys.argv[2]: raise ValueError("wrong operation")'
      'if document.get("engine") != sys.argv[4]: raise ValueError("wrong engine")'
      'if document.get("status") != "ok": raise ValueError("wrong status")'
      'if document.get("error_code") not in (None, ""): raise ValueError("nonempty error_code")'
      'if not isinstance(document.get("result"), dict): raise ValueError("result must be an object")'
    ) -join "`n"
    $strictScriptBase64 = [Convert]::ToBase64String(
      [System.Text.Encoding]::UTF8.GetBytes($strictScript)
    )
    $strictLauncher = 'import base64,sys;exec(base64.b64decode(sys.argv[1]))'
    & $strictPython -c $strictLauncher $strictScriptBase64 $ExpectedOperation $ExpectedSchema $ExpectedEngine $ResultPath *> $null
    $out.Ok = $LASTEXITCODE -eq 0
    if (-not $out.Ok -or $size -gt ([int64]$InlineMaxMB * 1MB)) { return $out }

    $out.Ok = $false
    $parsed = Get-Content -LiteralPath $ResultPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($parsed -is [PSCustomObject] -and
        $parsed.schema -is [string] -and $parsed.schema -ceq $ExpectedSchema -and
        $parsed.operation -is [string] -and $parsed.operation -ceq $ExpectedOperation -and
        $parsed.engine -is [string] -and $parsed.engine -ceq $ExpectedEngine -and
        $parsed.status -is [string] -and $parsed.status -ceq 'ok' -and
        $parsed.result -is [PSCustomObject] -and
        ($null -eq $parsed.error_code -or
         ($parsed.error_code -is [string] -and $parsed.error_code.Length -eq 0))) {
      $out.Ok = $true
    }
    $out.Inline = $parsed
  }
  catch { $out.Ok = $false }
  return $out
}

function Write-Json {
  param([object]$Payload, [string]$Path = '')
  $json = $Payload | ConvertTo-Json -Depth 16
  if (-not [string]::IsNullOrWhiteSpace($Path)) {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
    # Concurrency-safe write: a parallel across-drawing sweep runs many router
    # invocations at once, and the 'status'/'run' actions all write the SHARED
    # reports\autocad_router_status_latest.json. A bare Set-Content fails
    # "cannot create the stream" when two writers race the destination handle --
    # observed to abort a concurrent pre-inspect 'run' entirely. Render to a
    # per-process temp (each writer owns its temp, so the slow write never
    # contends), then atomically rename over the target with a short retry (a
    # fast metadata op; last-writer-wins on the shared status file is harmless
    # telemetry). Result files go to unique out-dirs, so they never contend and
    # rename on the first try; a real IO error on the temp write still throws.
    $tmp = "$Path.$PID.tmp"
    $json | Set-Content -LiteralPath $tmp -Encoding UTF8 -ErrorAction Stop
    $renamed = $false
    for ($i = 0; $i -lt 6 -and -not $renamed; $i++) {
      try { Move-Item -LiteralPath $tmp -Destination $Path -Force -ErrorAction Stop; $renamed = $true }
      catch { Start-Sleep -Milliseconds 50 }
    }
    if (-not $renamed) { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }
  }
  $json
}

function Resolve-NativeExtractorDll {
  $projectDir = Split-Path -Parent $NativeExtractorProject
  $dll = Join-Path $projectDir 'bin\Release\net10.0-windows\Ariadne.DwgGeometryExtractor.dll'
  if (Test-Path -LiteralPath $dll) {
    return (Resolve-Path -LiteralPath $dll).Path
  }
  if (-not (Test-Path -LiteralPath $NativeExtractorProject)) {
    throw "Native DWG geometry extractor project missing: $NativeExtractorProject"
  }
  $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
  if (-not $dotnet) {
    throw 'dotnet SDK not found; cannot build native DWG geometry extractor.'
  }
  $raw = & $dotnet.Source build $NativeExtractorProject -c Release --nologo 2>&1
  $code = $LASTEXITCODE
  if ($code -ne 0 -or -not (Test-Path -LiteralPath $dll)) {
    $tail = (($raw | Select-Object -Last 40) -join "`n")
    throw "Native DWG geometry extractor build failed (exit $code): $tail"
  }
  return (Resolve-Path -LiteralPath $dll).Path
}

function Resolve-AcadEnginePath {
  # Version-agnostic accoreconsole resolution so an AutoCAD upgrade (2027 -> 2028 ...) or a
  # teammate on a DIFFERENT AutoCAD version needs ZERO code/config edits. Resolution order:
  #   1) $env:ARIADNE_ACAD_ENGINE_PATH (explicit override)
  #   2) the capabilities-declared default, if it actually exists on this machine
  #   3) auto-detect: highest "<ProgramFiles>\Autodesk\AutoCAD 20NN\accoreconsole.exe"
  #   4) 'accoreconsole' on PATH
  # Falls back to the default string so the caller's own existence check stays honest.
  param([string]$Default = '')
  if (-not [string]::IsNullOrWhiteSpace($env:ARIADNE_ACAD_ENGINE_PATH) -and (Test-Path -LiteralPath $env:ARIADNE_ACAD_ENGINE_PATH)) {
    return $env:ARIADNE_ACAD_ENGINE_PATH
  }
  if (-not [string]::IsNullOrWhiteSpace($Default) -and (Test-Path -LiteralPath $Default)) {
    return $Default
  }
  $bases = @($env:ProgramW6432, ${env:ProgramFiles}, "C:\Program Files") |
    Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'Autodesk')) } |
    ForEach-Object { Join-Path $_ 'Autodesk' } | Select-Object -Unique
  foreach ($b in $bases) {
    $hit = Get-ChildItem -LiteralPath $b -Directory -Filter 'AutoCAD 20*' -ErrorAction SilentlyContinue |
      Sort-Object Name -Descending |
      ForEach-Object { Join-Path $_.FullName 'accoreconsole.exe' } |
      Where-Object { Test-Path -LiteralPath $_ } |
      Select-Object -First 1
    if ($hit) { return $hit }
  }
  $cmd = Get-Command accoreconsole.exe -ErrorAction SilentlyContinue
  if ($cmd) { return $cmd.Source }
  return $Default
}

function Resolve-NativeAcadModule {
  param([string]$LeafName)
  if ($null -eq $script:NativeDeploymentLease -or $script:NativeDeploymentLease.closed -eq $true) {
    throw "Native AutoCAD modules are unavailable: $NativeDeploymentError"
  }
  if (-not $script:NativeDeploymentLease.artifact_paths.ContainsKey($LeafName)) {
    throw "Native AutoCAD module is outside the leased exact artifact set: $LeafName"
  }
  return [string]$script:NativeDeploymentLease.artifact_paths[$LeafName]
}

function Get-CadJobOperation {
  param([string]$Path)
  try {
    $job = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
  }
  catch {
    return ''
  }
  if ($job.operation -is [string]) { return $job.operation }
  return ''
}

function Get-CadJobJigPointLine {
  param([string]$Path)
  try {
    $job = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
    $point = $null
    if ($job.PSObject.Properties.Name -contains 'args' -and $null -ne $job.args) {
      if ($job.args.PSObject.Properties.Name -contains 'point') {
        $point = $job.args.point
      }
    }
    if ($null -eq $point -and $job.PSObject.Properties.Name -contains 'point') {
      $point = $job.point
    }
    if ($null -eq $point) {
      return $null
    }

    $z = 0.0
    if ($point.PSObject.Properties.Name -contains 'z') {
      $z = [double]$point.z
    }
    return ('{0} {1} {2}' -f [double]$point.x, [double]$point.y, $z)
  }
  catch {
    return $null
  }
}

$script:_NativeJobOpSet = $null
$script:_ReadOnlyJobOpSet = @{}
$script:_RegisteredJobOpSet = @{}
$script:_NativeJobOpSetCacheKey = $null

function Get-NativeJobOpSet {
  # Build the set of op ids whose registry handler routes to the native ObjectARX job
  # lane (handler.router_lane == 'ARIADNE_NATIVE_JOB'), i.e. the headless .crx/.dbx
  # dispatch. The registry (operations.v2.json) is the SoT, so this stays in sync as
  # native handlers are added -- no hand-maintained allow-list drift.
  #
  # Cached per-process; the cache is invalidated whenever the registry file's mtime or
  # size changes, so a registry update landing mid-session (e.g. a new native write op)
  # is picked up without restarting the process.
  #
  # A read/parse failure is retried briefly (covers the window where another process is
  # mid-write to the file) and then FAILS LOUD. There is no silent fallback: routing a
  # native op through a stale/guessed op list is worse than refusing to route at all.
  $regPath = Join-Path $RouterHome 'config\operations.v2.json'

  $fi = Get-Item -LiteralPath $regPath -ErrorAction SilentlyContinue
  $cacheKey = if ($fi) { '{0}:{1}' -f $fi.LastWriteTimeUtc.Ticks, $fi.Length } else { $null }
  if ($null -ne $script:_NativeJobOpSet -and $null -ne $cacheKey -and $cacheKey -eq $script:_NativeJobOpSetCacheKey) {
    return $script:_NativeJobOpSet
  }

  $maxAttempts = 3
  $lastError = $null
  for ($attempt = 1; $attempt -le $maxAttempts; $attempt++) {
    try {
      if (-not (Test-Path -LiteralPath $regPath)) {
        throw "registry file not found: $regPath"
      }
      $reg = Get-Content -LiteralPath $regPath -Raw -Encoding UTF8 | ConvertFrom-Json
      $set = @{}
      $readOnly = @{}
      $registered = @{}
      foreach ($op in $reg.operations) {
        $registered[[string]$op.id] = $true
        if ((@($op.write_level.allowed_write_modes) -join ',') -eq 'read') { $readOnly[[string]$op.id] = $true }
        $lane = if ($op.handler) { $op.handler.router_lane } else { $null }
        if ($lane -eq 'ARIADNE_NATIVE_JOB') {
          $oid = if ($op.id) { $op.id } else { $op.operation }
          if ($oid) { $set[[string]$oid] = $true }
        }
      }
      $fiAfter = Get-Item -LiteralPath $regPath -ErrorAction SilentlyContinue
      $script:_NativeJobOpSetCacheKey = if ($fiAfter) { '{0}:{1}' -f $fiAfter.LastWriteTimeUtc.Ticks, $fiAfter.Length } else { $cacheKey }
      $script:_ReadOnlyJobOpSet = $readOnly
      $script:_RegisteredJobOpSet = $registered
      $script:_NativeJobOpSet = $set
      return $set
    }
    catch {
      $lastError = $_
      if ($attempt -lt $maxAttempts) { Start-Sleep -Milliseconds 200 }
    }
  }

  throw "Get-NativeJobOpSet: cannot read/parse native-job operation registry at '$regPath' after $maxAttempts attempts -- $($lastError.Exception.Message). Refusing to silently fall back to a stale hardcoded operation list; native-op routing requires the live registry."
}

function Test-NativeP1CadJobOperation {
  param([string]$OperationName)
  if ([string]::IsNullOrWhiteSpace($OperationName)) { return $false }
  try {
    $set = Get-NativeJobOpSet
  }
  catch {
    throw "Test-NativeP1CadJobOperation: cannot resolve native-job routing for operation '$OperationName' -- $($_.Exception.Message)"
  }
  return [bool]$set.ContainsKey($OperationName)
}

function Test-ReadOnlyCadJobOperation {
  param([string]$OperationName)
  if ([string]::IsNullOrWhiteSpace($OperationName)) { return $false }
  $null = Get-NativeJobOpSet
  return [bool]$script:_ReadOnlyJobOpSet.ContainsKey($OperationName)
}

function Test-RegisteredCadJobOperation {
  param([string]$OperationName)
  $null = Get-NativeJobOpSet
  return [bool]$script:_RegisteredJobOpSet.ContainsKey($OperationName)
}

$script:_ExecutionHostClassMap = $null
$script:_ExecutionHostClassMapCacheKey = $null

function Get-CadOperationExecutionHostClassMap {
  # Build op id -> handler.execution_host_class map from the registry
  # (operations.v2.json is the SoT). Used by the 'run' dispatcher to decide whether a
  # job-based operation is headless-eligible (dbx/coreconsole/arx_adapter -- routes
  # through Invoke-CadJobRoute) or genuinely requires an attended, already-open AutoCAD
  # session (full_autocad -- routes through Invoke-FullAutoCadCadJob). write_mode is a
  # persistence signal (dwg_persisted / _QSAVE), not a host-eligibility signal -- see
  # build_log.md Lane G / Lane I.
  #
  # Cached per-process; invalidated on registry mtime/size change, same pattern as
  # Get-NativeJobOpSet. A read/parse failure is retried briefly then FAILS LOUD -- no
  # silent fallback to a hardcoded eligibility list.
  $regPath = Join-Path $RouterHome 'config\operations.v2.json'

  $fi = Get-Item -LiteralPath $regPath -ErrorAction SilentlyContinue
  $cacheKey = if ($fi) { '{0}:{1}' -f $fi.LastWriteTimeUtc.Ticks, $fi.Length } else { $null }
  if ($null -ne $script:_ExecutionHostClassMap -and $null -ne $cacheKey -and $cacheKey -eq $script:_ExecutionHostClassMapCacheKey) {
    return $script:_ExecutionHostClassMap
  }

  $maxAttempts = 3
  $lastError = $null
  for ($attempt = 1; $attempt -le $maxAttempts; $attempt++) {
    try {
      if (-not (Test-Path -LiteralPath $regPath)) {
        throw "registry file not found: $regPath"
      }
      $reg = Get-Content -LiteralPath $regPath -Raw -Encoding UTF8 | ConvertFrom-Json
      $map = @{}
      foreach ($op in $reg.operations) {
        $oid = if ($op.id) { $op.id } else { $op.operation }
        $ehc = if ($op.handler) { $op.handler.execution_host_class } else { $null }
        if ($oid -and $ehc) { $map[[string]$oid] = [string]$ehc }
      }
      $fiAfter = Get-Item -LiteralPath $regPath -ErrorAction SilentlyContinue
      $script:_ExecutionHostClassMapCacheKey = if ($fiAfter) { '{0}:{1}' -f $fiAfter.LastWriteTimeUtc.Ticks, $fiAfter.Length } else { $cacheKey }
      $script:_ExecutionHostClassMap = $map
      return $map
    }
    catch {
      $lastError = $_
      if ($attempt -lt $maxAttempts) { Start-Sleep -Milliseconds 200 }
    }
  }

  throw "Get-CadOperationExecutionHostClassMap: cannot read/parse operation registry at '$regPath' after $maxAttempts attempts -- $($lastError.Exception.Message). Refusing to silently fall back to a stale hardcoded eligibility list; attended-vs-headless dispatch requires the live registry."
}

function Test-CadJobRequiresAttendedHost {
  # True only when the registry says this operation's execution host class is
  # 'full_autocad' -- i.e. it has no dbx/coreconsole/arx_adapter alternative and can only
  # run inside an already-open, interactive AutoCAD session (e.g. live.jig.point_probe,
  # which drives AcEdJig prompts on a live document). Everything else is headless-eligible
  # via Invoke-CadJobRoute regardless of write_mode.
  param([string]$OperationName)
  if ([string]::IsNullOrWhiteSpace($OperationName)) { return $false }
  try {
    $map = Get-CadOperationExecutionHostClassMap
  }
  catch {
    throw "Test-CadJobRequiresAttendedHost: cannot resolve host eligibility for operation '$OperationName' -- $($_.Exception.Message)"
  }
  return ($map.ContainsKey($OperationName) -and $map[$OperationName] -eq 'full_autocad')
}

function Test-NativeAcadModules {
  param([object]$Capabilities, [bool]$ProbeCoreConsoleLoad = $false)
  $cap = @($Capabilities.routes | Where-Object { $_.id -eq 'dwg_truth_autocad' }) | Select-Object -First 1
  $engine = if ($cap) { Resolve-AcadEnginePath -Default $cap.engine_path } else { Resolve-AcadEnginePath -Default '' }
  if ($null -eq $script:NativeDeploymentLease -or $script:NativeDeploymentLease.closed -eq $true) {
    return [ordered]@{
      status = 'UNAVAILABLE'
      modules = @()
      coreconsole_load = [ordered]@{
        status = 'SKIPPED'
        detail = $NativeDeploymentError
      }
    }
  }
  $dbx = Join-Path $NativeAcadBinDir 'Ariadne.AcadNativeDbx.dbx'
  $crx = Join-Path $NativeAcadBinDir 'Ariadne.AcadNative.crx'
  $arx = Join-Path $NativeAcadBinDir 'Ariadne.AcadNative.arx'
  $blank = Join-Path $RouterHome 'test_native\blank.dwg'
  $moduleRecords = @($dbx, $crx, $arx | ForEach-Object {
    [ordered]@{
      path = $_
      exists = Test-Path -LiteralPath $_
      bytes = if (Test-Path -LiteralPath $_) { (Get-Item -LiteralPath $_).Length } else { 0 }
    }
  })

  if (-not $ProbeCoreConsoleLoad) {
    return [ordered]@{
      status = if (@($moduleRecords | Where-Object { -not $_.exists }).Count -eq 0) { 'PRESENT' } else { 'MISSING' }
      modules = $moduleRecords
      coreconsole_load = [ordered]@{
        status = 'NOT_RUN'
        detail = 'Core Console native module load probe runs only for -Action status.'
      }
    }
  }

  $canProbe = (Test-Path -LiteralPath $engine) -and
              (Test-Path -LiteralPath $dbx) -and
              (Test-Path -LiteralPath $crx) -and
              (Test-Path -LiteralPath $blank)
  if (-not $canProbe) {
    return [ordered]@{
      status = 'SKIPPED'
      modules = $moduleRecords
      coreconsole_load = [ordered]@{
        status = 'SKIPPED'
        detail = 'accoreconsole, blank.dwg, DBX, or CRX missing.'
      }
    }
  }

  $stamp = (Get-Date -Format 'yyyyMMdd_HHmmssfff') + '_p' + $PID + '_' + (Get-Random -Maximum 9999).ToString('D4')  # collision-proof: second-granularity stamps let CONCURRENT pipelines claim the SAME staging dir (measured: R4j b149 ran on a foreign 37KB drawing staged by another process in the same second)
  $runOut = Join-Path $RunsDir "native_status_$stamp"
  New-Item -ItemType Directory -Force -Path $runOut | Out-Null

  $dbxFwd = $dbx.Replace('\', '/')
  $crxFwd = $crx.Replace('\', '/')
  $diag = Join-Path $runOut 'native_module_load.txt'
  $diagFwd = $diag.Replace('\', '/')
  $scrPath = Join-Path $runOut 'native_status.scr'
  $scrLines = @(
    '(if (getvar "REPORTERROR") (setvar "REPORTERROR" 0))',
    '(setvar "FILEDIA" 0)'
  ) + (Get-TrustedLoadLines (Split-Path -Parent $crx) @(
    ('(setq dbx-r (vl-catch-all-apply ''arxload (list "{0}")))' -f $dbxFwd),
    ('(setq crx-r (vl-catch-all-apply ''arxload (list "{0}")))' -f $crxFwd)
  )) + @(
    ('(setq f (open "{0}" "w"))' -f $diagFwd),
    '(if (vl-catch-all-error-p dbx-r) (write-line (strcat "DBXLOAD_ERROR: " (vl-catch-all-error-message dbx-r)) f) (write-line "DBXLOAD_OK" f))',
    '(if (vl-catch-all-error-p crx-r) (write-line (strcat "CRXLOAD_ERROR: " (vl-catch-all-error-message crx-r)) f) (write-line "CRXLOAD_OK" f))',
    '(write-line "---LOADED---" f)',
    '(foreach m (arx) (write-line m f))',
    '(close f)',
    '(princ)',
    'QUIT',
    'Y',
    ''
  )
  $scrLines | Set-Content -LiteralPath $scrPath -Encoding Unicode
  $r = Invoke-AccoreScr -Engine $engine -StagedDwg $blank -ScrPath $scrPath -DwgDir $runOut -RunOut $runOut -EnvVars @{} -Tag 'native_status' -ReadOnly
  $diagText = if (Test-Path -LiteralPath $diag) { Get-Content -LiteralPath $diag -Raw -ErrorAction SilentlyContinue } else { '' }
  $ok = $r.ExitCode -eq 0 -and $diagText -match 'DBXLOAD_OK' -and $diagText -match 'CRXLOAD_OK'

  [ordered]@{
    status = if ($ok) { 'PASS' } else { 'FAIL' }
    modules = $moduleRecords
    coreconsole_load = [ordered]@{
      status = if ($ok) { 'PASS' } else { 'FAIL' }
      input = $blank
      script = $scrPath
      result_file = $diag
      stdout_tail = $r.StdoutTail
      process_hygiene = $r.Hygiene
    }
  }
}

function Get-CadProcessSnapshot {
  $items = @()
  foreach ($name in @('accoreconsole', 'acad')) {
    foreach ($proc in @(Get-Process -Name $name -ErrorAction SilentlyContinue)) {
      $commandLine = $null
      $parentPid = $null
      try {
        $cim = Get-CimInstance Win32_Process -Filter "ProcessId=$($proc.Id)"
        if ($cim) {
          $commandLine = $cim.CommandLine
          $parentPid = $cim.ParentProcessId
        }
      }
      catch {}
      $items += [ordered]@{
        process_name = $proc.ProcessName
        pid          = $proc.Id
        parent_pid   = $parentPid
        title        = $proc.MainWindowTitle
        command_line = $commandLine
      }
    }
  }
  @($items)
}

function Invoke-Probe {
  param([string]$Only = '')
  # Live availability probe. The probe writes JSON to a file (flush+fsync) AND
  # prints to stdout; we read the FILE so the result is immune to any
  # interpreter-shutdown segfault in heavy native extensions. The parent probe
  # process imports only stdlib, so it itself exits cleanly -- but we tolerate a
  # nonzero exit as long as the out-file parsed.
  if (-not (Test-Path -LiteralPath $ProbeScript)) {
    throw "Probe script missing: $ProbeScript"
  }
  $probeArguments = if ([string]::IsNullOrWhiteSpace($Only)) { @() } else { @('--only', $Only) }
  $probeOut = Join-Path $env:TEMP ("acad_router_probe_{0}.json" -f ([guid]::NewGuid().ToString('N')))
  try {
    & $PythonExe $ProbeScript '--out' $probeOut @probeArguments 2>&1 | Out-Null
    $code = $LASTEXITCODE
    if (Test-Path -LiteralPath $probeOut) {
      $parsed = Get-Content -LiteralPath $probeOut -Raw -Encoding UTF8 | ConvertFrom-Json
      return $parsed
    }
    throw "probe_routes.py produced no out-file (exit $code): $probeOut"
  }
  finally {
    if (Test-Path -LiteralPath $probeOut) { Remove-Item -LiteralPath $probeOut -Force -ErrorAction SilentlyContinue }
  }
}

function Get-Status {
  param([object]$Capabilities, [bool]$ProbeNativeModules = $false, [string]$Only = '')
  $probe = Invoke-Probe -Only $Only
  $routes = @()
  foreach ($cap in $Capabilities.routes) {
    $p = $probe.routes.PSObject.Properties[$cap.id]
    $avail = if ($p) { [bool]$p.Value.available } else { $false }
    $required = if ($p) { @($p.Value.required) } else { @() }
    $routes += [ordered]@{
      route       = $cap.id
      priority    = $cap.priority
      engine      = $cap.engine
      available   = $avail
      can_do      = $cap.can_do
      entrypoint  = $cap.entrypoint
      tools       = @($cap.tools)
      required    = $required
      intents     = @($cap.intents)
      fallback_to = @($cap.fallback_to)
    }
  }
  $unavail = @($routes | Where-Object { -not $_.available })
  [ordered]@{
    timestamp        = (Get-Date).ToString('o')
    schema           = 'ariadne.autocad_router_status.v2'
    status           = if ($unavail.Count -eq 0) { 'ALL_AVAILABLE' } else { 'PARTIAL' }
    router_home      = $RouterHome
    python_exe       = $PythonExe
    route_count      = $routes.Count
    available_count  = @($routes | Where-Object { $_.available }).Count
    unavailable      = @($unavail | ForEach-Object { $_.route })
    native_modules   = Test-NativeAcadModules -Capabilities $Capabilities -ProbeCoreConsoleLoad $ProbeNativeModules
    routes           = $routes
  }
}

function Get-RunStatus {
  param([object]$Capabilities, [string]$Intent, [string]$Route)
  $wanted = if ([string]::IsNullOrWhiteSpace($Route)) {
    Resolve-IntentToRoute -Capabilities $Capabilities -Intent $Intent
  } else { $Route }
  if ($wanted) {
    $status = Get-Status -Capabilities $Capabilities -Only $wanted
    if (@($status.routes | Where-Object { $_.route -eq $wanted -and $_.available }).Count -gt 0) { return $status }
  }
  Get-Status -Capabilities $Capabilities
}

function Resolve-IntentToRoute {
  param([object]$Capabilities, [string]$Intent)
  $key = $Intent.ToLowerInvariant()
  $alias = $Capabilities.intent_aliases.PSObject.Properties[$key]
  if ($alias) { return [string]$alias.Value }
  # If the intent is already a literal route id, accept it.
  $direct = @($Capabilities.routes | Where-Object { $_.id -eq $key }) | Select-Object -First 1
  if ($direct) { return $direct.id }
  $intentMatch = @($Capabilities.routes | Where-Object {
    @($_.intents | ForEach-Object { "$_".ToLowerInvariant() }) -contains $key
  }) | Select-Object -First 1
  if ($intentMatch) { return $intentMatch.id }
  return $null
}

function Select-Route {
  param([object]$Capabilities, [object]$Status, [string]$Intent, [string]$Route)
  if (-not [string]::IsNullOrWhiteSpace($Route)) {
    $cap = @($Capabilities.routes | Where-Object { $_.id -eq $Route }) | Select-Object -First 1
    if (-not $cap) { throw "Unknown route: $Route" }
    $state = @($Status.routes | Where-Object { $_.route -eq $Route }) | Select-Object -First 1
    return [ordered]@{
      intent          = $Intent
      requested_route = $Route
      selected_route  = $cap.id
      forced          = $true
      available       = if ($state) { [bool]$state.available } else { $false }
      reason          = 'Route explicitly requested via -Route.'
      fallback_chain  = @($cap.fallback_to)
    }
  }

  $mapped = Resolve-IntentToRoute -Capabilities $Capabilities -Intent $Intent
  if (-not $mapped) {
    throw "Intent '$Intent' does not map to any route. Known intents: $((@($Capabilities.intent_aliases.PSObject.Properties.Name) -join ', '))"
  }
  $cap = @($Capabilities.routes | Where-Object { $_.id -eq $mapped }) | Select-Object -First 1
  $state = @($Status.routes | Where-Object { $_.route -eq $mapped }) | Select-Object -First 1
  $available = if ($state) { [bool]$state.available } else { $false }

  $selected = $mapped
  $fellBack = $false
  $chainTried = @($mapped)
  if (-not $available) {
    foreach ($fb in @($cap.fallback_to)) {
      $fbState = @($Status.routes | Where-Object { $_.route -eq $fb }) | Select-Object -First 1
      $chainTried += $fb
      if ($fbState -and [bool]$fbState.available) {
        $selected = $fb
        $fellBack = $true
        break
      }
    }
  }
  $selState = @($Status.routes | Where-Object { $_.route -eq $selected }) | Select-Object -First 1

  [ordered]@{
    intent             = $Intent
    mapped_route       = $mapped
    mapped_available   = $available
    selected_route     = $selected
    fell_back          = $fellBack
    available          = if ($selState) { [bool]$selState.available } else { $false }
    reason             = if ($fellBack) { "Mapped route '$mapped' unavailable; fell back to '$selected'." }
                         elseif ($available) { "Mapped route '$mapped' available." }
                         else { "Mapped route '$mapped' unavailable and no available fallback." }
    fallback_chain     = @($cap.fallback_to)
    chain_tried        = $chainTried
  }
}

function Invoke-PythonRoute {
  param([string]$RouteId)
  $cliArgs = @('--route', $RouteId, '--run-dir', $RunsDir)
  if (-not [string]::IsNullOrWhiteSpace($InputPath))  { $cliArgs += @('--input', $InputPath) }
  if (-not [string]::IsNullOrWhiteSpace($InputPath2)) { $cliArgs += @('--input2', $InputPath2) }
  if (-not [string]::IsNullOrWhiteSpace($Out))    { $cliArgs += @('--out', $Out) }
  if (-not [string]::IsNullOrWhiteSpace($env:ARIADNE_LIBREDWG_BIN_DIR)) {
    $cliArgs += @('--libredwg-bin', $env:ARIADNE_LIBREDWG_BIN_DIR)
  }
  $raw = & $PythonExe $RunRouteScript @cliArgs 2>&1
  $code = $LASTEXITCODE
  $text = ($raw -join "`n")
  $obj = $null
  try { $obj = $text | ConvertFrom-Json } catch { $obj = $null }
  [ordered]@{
    engine_exit_code = $code
    engine_output    = if ($obj) { $obj } else { $text }
  }
}

function Get-TrustedLoadLines {
  param([string]$Folder, [string[]]$Lines)
  $dir = $Folder.Replace('\', '/')
  $module = 'Ariadne.AcadNative.crx'
  @(
    '(vl-load-com)',
    '(defun autocad-mcp-trust (on / rest out at one)',
    '  (setq rest (strcat (getvar "TRUSTEDPATHS") ";") out "")',
    '  (while (setq at (vl-string-search ";" rest))',
    '    (setq one (substr rest 1 at) rest (substr rest (+ at 2)))',
    ('    (if (not (or (= one "") (= one "{0}") (findfile (strcat one "/{1}"))))' -f $dir, $module),
    '      (setq out (strcat out (if (= out "") "" ";") one))))',
    ('  (if on (setq out (strcat out (if (= out "") "" ";") "{0}")))' -f $dir),
    '  (setvar "TRUSTEDPATHS" out))',
    '(autocad-mcp-trust T)'
  ) + $Lines + @('(autocad-mcp-trust nil)')
}

function Get-QuietDialogLines {
  param([string[]]$Lines)
  @(
    '(setq ariadne-dialogs (mapcar ''(lambda (name) (cons name (getvar name))) (list "FILEDIA" "REPORTERROR")))',
    '(foreach one ariadne-dialogs (if (cdr one) (setvar (car one) 0)))'
  ) + $Lines + @('(foreach one ariadne-dialogs (if (cdr one) (setvar (car one) (cdr one))))')
}

function Get-AcadDialogSettings {
  $root = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($AcadProfileRoot)
  if ($null -eq $root) { return }
  foreach ($release in $root.GetSubKeyNames()) {
    foreach ($product in $root.OpenSubKey($release).GetSubKeyNames()) {
      $productPath = "$AcadProfileRoot\$release\$product"
      $places = @([ordered]@{ path = "$productPath\FixedProfile\General Configuration"; name = 'FileDialog' })
      $profiles = $root.OpenSubKey("$release\$product\Profiles")
      if ($profiles) {
        foreach ($profileName in $profiles.GetSubKeyNames()) {
          $places += [ordered]@{ path = "$productPath\Profiles\$profileName\General Configuration"; name = 'ReportError' }
        }
      }
      foreach ($place in $places) {
        $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($place.path)
        if ($key) {
          [ordered]@{ path = $place.path; name = $place.name; value = $key.GetValue($place.name) }
        }
      }
    }
  }
}

function Read-SharedDialogSettings {
  param([object]$View)
  $size = $View.ReadInt32(0)
  if ($size -eq 0) { return $null }
  $bytes = New-Object byte[] $size
  $null = $View.ReadArray(4, $bytes, 0, $size)
  [System.Text.Encoding]::UTF8.GetString($bytes)
}

function Open-AcadDialogKeeper {
  $map = [System.IO.MemoryMappedFiles.MemoryMappedFile]::CreateOrOpen(
    ('Local\autocad-mcp.' + $AcadProfileRoot.Replace('\', '.')), 65536)
  $view = $map.CreateViewAccessor()
  $json = Read-SharedDialogSettings -View $view
  if ($null -eq $json) {
    $mine = ConvertTo-Json -InputObject @(Get-AcadDialogSettings) -Compress
    $json = Read-SharedDialogSettings -View $view
    if ($null -eq $json) {
      $json = $mine
      $bytes = [System.Text.Encoding]::UTF8.GetBytes($json)
      $view.WriteArray(4, $bytes, 0, $bytes.Length)
      $view.Write(0, [int]$bytes.Length)
    }
  }
  [ordered]@{ Map = $map; View = $view; Settings = @($json | ConvertFrom-Json | ForEach-Object { $_ }) }
}

function Close-AcadDialogKeeper {
  param([object]$Keeper)
  foreach ($setting in $Keeper.Settings) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($setting.path, $true)
    if ($null -eq $key -or $key.GetValue($setting.name) -eq $setting.value) { continue }
    if ($null -eq $setting.value) { $key.DeleteValue($setting.name, $false) }
    else { $key.SetValue($setting.name, [int]$setting.value, [Microsoft.Win32.RegistryValueKind]::DWord) }
  }
  $Keeper.View.Dispose()
  $Keeper.Map.Dispose()
}

function Invoke-AccoreScr {
  # Run ONE accoreconsole pass with a given .scr and env vars. Captures stdout/stderr,
  # tracks acad.exe process hygiene, restores env afterward. The caller decides whether
  # the input is a staged copy or the original DWG path.
  param(
    [string]$Engine, [string]$StagedDwg, [string]$ScrPath, [string]$DwgDir,
    [string]$RunOut, [hashtable]$EnvVars = @{}, [string]$Tag = 'job',
    [int]$TimeoutMs = 2400000,
    [switch]$ReadOnly
  )
  $stdoutFile = Join-Path $RunOut ("accoreconsole_{0}_stdout.txt" -f $Tag)
  $stderrFile = Join-Path $RunOut ("accoreconsole_{0}_stderr.txt" -f $Tag)
  $prev = @{}
  foreach ($k in $EnvVars.Keys) {
    $prev[$k] = [Environment]::GetEnvironmentVariable($k)
    [Environment]::SetEnvironmentVariable($k, [string]$EnvVars[$k])
  }
  $preCad = Get-CadProcessSnapshot
  $code = $null
  $keeper = Open-AcadDialogKeeper
  try {
    $arguments = @()
    if (-not [string]::IsNullOrWhiteSpace($StagedDwg)) {
      $arguments += @('/i', ('"{0}"' -f $StagedDwg))
      if ($ReadOnly) { $arguments += '/readonly' }
    }
    $arguments += @('/s', ('"{0}"' -f $ScrPath))
    $p = Start-Process -FilePath $Engine -ArgumentList $arguments `
      -WorkingDirectory $DwgDir -PassThru -WindowStyle Hidden `
      -RedirectStandardOutput $stdoutFile -RedirectStandardError $stderrFile
    $null = $p.Handle
    $exited = $p.WaitForExit($TimeoutMs)
    if (-not $exited) {
      try { $p.Kill() } catch {}
      return [ordered]@{ ExitCode = -2; StdoutTail = ("accoreconsole timed out ({0}ms)" -f $TimeoutMs); Hygiene = $null }
    }
    $code = $p.ExitCode
  }
  finally {
    Close-AcadDialogKeeper -Keeper $keeper
    foreach ($k in $EnvVars.Keys) {
      if ($null -ne $prev[$k]) { [Environment]::SetEnvironmentVariable($k, $prev[$k]) }
      else { [Environment]::SetEnvironmentVariable($k, $null) }
    }
  }
  $postCad = Get-CadProcessSnapshot
  $preCadPids = @($preCad | ForEach-Object { $_.pid })
  $newAcad = @($postCad | Where-Object { $_.process_name -eq 'acad' -and $preCadPids -notcontains $_.pid })
  $hygiene = [ordered]@{
    status             = if ($newAcad.Count -eq 0) { 'PASS' } else { 'WARN' }
    new_acad_processes = $newAcad
  }
  $stdoutTail = ''
  if (Test-Path -LiteralPath $stdoutFile) {
    $stdoutBytes = [System.IO.File]::ReadAllBytes($stdoutFile)
    $stdoutEncoding = if ($stdoutBytes.Length -gt 1 -and $stdoutBytes[1] -eq 0) { [System.Text.Encoding]::Unicode } else { [System.Text.Encoding]::Default }
    $st = $stdoutEncoding.GetString($stdoutBytes)
    if ($st) { $stdoutTail = ($st -split "`r?`n" | Where-Object { $_.Trim() -ne '' } | Select-Object -Last 6) -join ' | ' }
  }
  if ($null -eq $code) { $code = -4 }
  [ordered]@{ ExitCode = $code; StdoutTail = $stdoutTail; Hygiene = $hygiene }
}

function Get-AutoLispExtractScr {
  # AutoLISP ssget fallback (3rd priority): count modelspace entities by type -> JSON.
  # The proven robust pattern (no fragile -DXFOUT prompt chaining). Output env var:
  # SDK_DWG_EXTRACT_OUT.
  param([string]$StageRoot)
  $lispPath = Join-Path $StageRoot 'extract.lsp'
  $lispLines = @(
    '(defun c:SDKDWGXTRACT (/ out f ss total i en ed typ counts cell dwgname)',
    '  (setq out (getenv "SDK_DWG_EXTRACT_OUT"))',
    '  (if (or (null out) (= out "")) (setq out "extract.json"))',
    '  (setq ss (ssget "_X" (list (cons 410 "Model"))))',
    '  (setq total (if ss (sslength ss) 0))',
    '  (setq counts (list))',
    '  (setq i 0)',
    '  (while (< i total)',
    '    (setq en (ssname ss i))',
    '    (setq ed (entget en))',
    '    (setq typ (cdr (assoc 0 ed)))',
    '    (setq cell (assoc typ counts))',
    '    (if cell',
    '      (setq counts (subst (cons typ (1+ (cdr cell))) cell counts))',
    '      (setq counts (cons (cons typ 1) counts)))',
    '    (setq i (1+ i)))',
    '  (setq dwgname (getvar "DWGNAME"))',
    '  (setq f (open out "w"))',
    '  (write-line "{" f)',
    '  (write-line "  \"route\": \"dwg_truth_autocad\"," f)',
    '  (write-line "  \"status\": \"ok\"," f)',
    '  (write-line "  \"engine\": \"autolisp_ssget\"," f)',
    '  (write-line (strcat "  \"dwg_name\": \"" dwgname "\",") f)',
    '  (write-line (strcat "  \"modelspace_count\": " (itoa total) ",") f)',
    '  (write-line "  \"entities_by_type\": {" f)',
    '  (setq i 0)',
    '  (foreach c counts',
    '    (write-line (strcat "    \"" (car c) "\": " (itoa (cdr c)) (if (< (1+ i) (length counts)) "," "")) f)',
    '    (setq i (1+ i)))',
    '  (write-line "  }" f)',
    '  (write-line "}" f)',
    '  (close f)',
    '  (princ))',
    '(princ)'
  )
  $lispLines | Set-Content -LiteralPath $lispPath -Encoding ASCII
  $lispFwd = $lispPath.Replace('\', '/')
  return @('FILEDIA', '0', 'CMDECHO', '0', "(load `"$lispFwd`")", 'SDKDWGXTRACT', 'QUIT', 'Y', '')
}

function Get-EffectiveDwgWriteMode {
  if (-not [string]::IsNullOrWhiteSpace($WriteMode)) { return $WriteMode }
  $key = $Intent.ToLowerInvariant()
  if (@('live_autocad', 'active_document') -contains $key) { return 'live_edit' }
  if ($key -eq 'write_original') { return 'write_original' }
  return 'read'
}

function New-CadJobEngineOutput {
  param(
    [string]$Status,
    [int]$EngineExitCode,
    [bool]$Executed,
    [AllowNull()][object]$OperationName = $null,
    [AllowNull()][object]$EffectiveWriteMode = $null,
    [AllowNull()][object]$InputKind = $null,
    [AllowNull()][object]$RequestInput = $null,
    [AllowNull()][object]$WorkingInput = $null,
    [AllowNull()][object]$WorkingSha256Before = $null,
    [AllowNull()][object]$WorkingSha256After = $null,
    [AllowNull()][object]$SaveCommandIssued = $null,
    [AllowNull()][System.Collections.IDictionary]$Additional = $null
  )
  $normalizedOperation = if ([string]::IsNullOrWhiteSpace([string]$OperationName)) { $null } else { [string]$OperationName }
  $normalizedWriteMode = if ([string]::IsNullOrWhiteSpace([string]$EffectiveWriteMode)) { $null } else { [string]$EffectiveWriteMode }
  $normalizedInputKind = if ([string]::IsNullOrWhiteSpace([string]$InputKind)) { $null } else { [string]$InputKind }
  $normalizedRequestInput = if ([string]::IsNullOrWhiteSpace([string]$RequestInput)) { $null } else { [string]$RequestInput }
  $normalizedWorkingInput = if ([string]::IsNullOrWhiteSpace([string]$WorkingInput)) { $null } else { [string]$WorkingInput }
  $output = [ordered]@{
    status = $Status
    engine_exit_code = $EngineExitCode
    executed = $Executed
    operation = $normalizedOperation
    write_mode = $normalizedWriteMode
    input_kind = $normalizedInputKind
    request_input = $normalizedRequestInput
    original_input = $normalizedRequestInput
    input = $normalizedWorkingInput
    working_sha256_before = $WorkingSha256Before
    working_sha256_after = $WorkingSha256After
    save_command_issued = $SaveCommandIssued
  }
  if ($null -ne $Additional) {
    foreach ($key in $Additional.Keys) {
      $output[$key] = $Additional[$key]
    }
  }
  return $output
}

function New-CadJobRefusal {
  param(
    [string]$Status,
    [int]$EngineExitCode,
    [AllowNull()][object]$OperationName,
    [string]$Detail
  )
  [ordered]@{
    engine_exit_code = $EngineExitCode
    engine_output = New-CadJobEngineOutput `
      -Status $Status `
      -EngineExitCode $EngineExitCode `
      -Executed $false `
      -OperationName $OperationName `
      -EffectiveWriteMode (Get-EffectiveDwgWriteMode) `
      -RequestInput $InputPath `
      -SaveCommandIssued $false `
      -Additional ([ordered]@{ detail = $Detail })
  }
}

function Get-CadJobRefusal {
  $requested = @($Operation)
  if (-not [string]::IsNullOrWhiteSpace($JobPath) -and (Test-Path -LiteralPath $JobPath)) {
    $jobOperation = Get-CadJobOperation -Path $JobPath
    if ([string]::IsNullOrWhiteSpace($jobOperation)) {
      return New-CadJobRefusal -Status 'JOB_INVALID' -EngineExitCode -19 -OperationName $Operation `
        -Detail "CAD job file is not a JSON object with an operation: $JobPath"
    }
    $requested += $jobOperation
  }
  foreach ($name in $requested) {
    if (-not [string]::IsNullOrWhiteSpace($name) -and -not (Test-RegisteredCadJobOperation -OperationName $name)) {
      return New-CadJobRefusal -Status 'OPERATION_UNKNOWN' -EngineExitCode -18 -OperationName $name `
        -Detail "Operation '$name' is not in the operation registry."
    }
  }
}

function New-FullAutoCadCadJobEngineOutput {
  param(
    [string]$Status,
    [int]$EngineExitCode,
    [bool]$Executed,
    [AllowNull()][object]$OperationName = $null,
    [AllowNull()][object]$EffectiveWriteMode = $null,
    [AllowNull()][object]$RequestInput = $null,
    [AllowNull()][object]$SaveCommandIssued = $null,
    [AllowNull()][System.Collections.IDictionary]$Additional = $null
  )
  $details = [ordered]@{
    limitation_code = 'FULL_AUTOCAD_DOCUMENT_IDENTITY_UNBOUND'
  }
  if ($null -ne $Additional) {
    foreach ($key in $Additional.Keys) {
      $details[$key] = $Additional[$key]
    }
  }
  return New-CadJobEngineOutput `
    -Status $Status `
    -EngineExitCode $EngineExitCode `
    -Executed $Executed `
    -OperationName $OperationName `
    -EffectiveWriteMode $EffectiveWriteMode `
    -InputKind 'active_document' `
    -RequestInput $RequestInput `
    -WorkingInput $null `
    -WorkingSha256Before $null `
    -WorkingSha256After $null `
    -SaveCommandIssued $SaveCommandIssued `
    -Additional $details
}

function Invoke-FullAutoCadScript {
  param([string]$RunOut)
  if ([string]::IsNullOrWhiteSpace($Script) -or -not (Test-Path -LiteralPath $Script)) {
    return [ordered]@{
      engine_exit_code = -10
      engine_output    = [ordered]@{
        status = 'SCRIPT_REQUIRED'
        detail = 'live_edit/full_autocad mode requires -Script <file.scr>.'
      }
    }
  }

  $app = $null
  foreach ($progId in @('AutoCAD.Application', 'AutoCAD.Application.26')) {
    try {
      $app = [Runtime.InteropServices.Marshal]::GetActiveObject($progId)
      if ($app) { break }
    }
    catch {}
  }
  if (-not $app) {
    return [ordered]@{
      engine_exit_code = -11
      engine_output    = [ordered]@{
        status = 'NO_ACTIVE_AUTOCAD'
        detail = 'No running AutoCAD COM application was found for live_edit/full_autocad mode.'
      }
    }
  }

  $doc = $null
  try { $doc = $app.ActiveDocument } catch { $doc = $null }
  if (-not $doc) {
    return [ordered]@{
      engine_exit_code = -12
      engine_output    = [ordered]@{ status = 'NO_ACTIVE_DOCUMENT'; detail = 'AutoCAD is running but has no active document.' }
    }
  }

  $activePath = ''
  try { $activePath = [string]$doc.FullName } catch {}
  if (-not [string]::IsNullOrWhiteSpace($InputPath) -and -not [string]::IsNullOrWhiteSpace($activePath)) {
    $want = [System.IO.Path]::GetFullPath($InputPath)
    $have = [System.IO.Path]::GetFullPath($activePath)
    if ($want.ToLowerInvariant() -ne $have.ToLowerInvariant()) {
      return [ordered]@{
        engine_exit_code = -13
        engine_output    = [ordered]@{
          status = 'ACTIVE_DOCUMENT_MISMATCH'
          requested_input = $want
          active_document = $have
          detail = 'Refusing to send live edit commands to a different active drawing.'
        }
      }
    }
  }

  $scriptText = Get-Content -LiteralPath $Script -Raw
  $sentPath = Join-Path $RunOut 'live_autocad_script_sent.scr'
  Copy-Item -LiteralPath $Script -Destination $sentPath -Force
  try {
    $doc.SendCommand($scriptText + "`n")
  }
  catch {
    return [ordered]@{
      engine_exit_code = -14
      engine_output    = [ordered]@{ status = 'SENDCOMMAND_FAILED'; detail = "$($_.Exception.Message)"; active_document = $activePath }
    }
  }

  return [ordered]@{
    engine_exit_code = 0
    engine_output    = [ordered]@{
      status = 'command_sent_async'
      host = 'full_autocad_com_active_document'
      write_mode = 'live_edit'
      active_document = $activePath
      script = $sentPath
      detail = 'Commands were sent to AutoCAD ActiveDocument through COM SendCommand. AutoCAD executes this asynchronously; the script should include any required SAVE/QSAVE command.'
    }
  }
}

function Wait-NativeCadJobResult {
  param([string]$ResultPath, [int]$TimeoutSeconds = 90, [string]$ExpectedOperation = '')
  $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
  $last = $null
  while ((Get-Date) -lt $deadline) {
    if (Test-Path -LiteralPath $ResultPath) {
      try {
        $candidate = Get-Content -LiteralPath $ResultPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $last = $candidate
        if ([string]::IsNullOrWhiteSpace($ExpectedOperation) -or "$($candidate.operation)" -eq $ExpectedOperation) {
          return $candidate
        }
      }
      catch {
        Start-Sleep -Milliseconds 500
        continue
      }
    }
    Start-Sleep -Milliseconds 500
  }
  return $last
}

function Wait-FullAutoCadIdle {
  param([object]$Document, [int]$TimeoutSeconds = 30)
  $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
  while ((Get-Date) -lt $deadline) {
    try {
      $cmd = [string]$Document.GetVariable('CMDNAMES')
      if ([string]::IsNullOrWhiteSpace($cmd)) {
        return $true
      }
    }
    catch {
      # AutoCAD rejects COM calls while it is executing a command. Keep polling.
    }
    Start-Sleep -Milliseconds 250
  }
  return $false
}

function Wait-PathExists {
  param([string]$Path, [int]$TimeoutSeconds = 30)
  $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
  while ((Get-Date) -lt $deadline) {
    if (Test-Path -LiteralPath $Path) {
      return $true
    }
    Start-Sleep -Milliseconds 250
  }
  return $false
}

function Invoke-FullAutoCadCadJob {
  param([string]$RunOut)

  $effectiveWriteMode = Get-EffectiveDwgWriteMode
  $requestedOperation = if (-not [string]::IsNullOrWhiteSpace($Operation)) {
    $Operation
  } elseif (-not [string]::IsNullOrWhiteSpace($JobPath) -and (Test-Path -LiteralPath $JobPath)) {
    Get-CadJobOperation -Path $JobPath
  } else {
    $null
  }

  $app = $null
  foreach ($progId in @('AutoCAD.Application', 'AutoCAD.Application.26')) {
    try {
      $app = [Runtime.InteropServices.Marshal]::GetActiveObject($progId)
      if ($app) { break }
    }
    catch {}
  }
  if (-not $app) {
    $engineExitCode = -11
    return [ordered]@{
      engine_exit_code = $engineExitCode
      engine_output = New-FullAutoCadCadJobEngineOutput `
        -Status 'NO_ACTIVE_AUTOCAD' `
        -EngineExitCode $engineExitCode `
        -Executed $false `
        -OperationName $requestedOperation `
        -EffectiveWriteMode $effectiveWriteMode `
        -RequestInput $InputPath `
        -SaveCommandIssued $false `
        -Additional ([ordered]@{ detail = 'No running AutoCAD COM application was found for full_autocad native job mode.' })
    }
  }

  $doc = $null
  try { $doc = $app.ActiveDocument } catch { $doc = $null }
  if (-not $doc) {
    $engineExitCode = -12
    return [ordered]@{
      engine_exit_code = $engineExitCode
      engine_output = New-FullAutoCadCadJobEngineOutput `
        -Status 'NO_ACTIVE_DOCUMENT' `
        -EngineExitCode $engineExitCode `
        -Executed $false `
        -OperationName $requestedOperation `
        -EffectiveWriteMode $effectiveWriteMode `
        -RequestInput $InputPath `
        -SaveCommandIssued $false `
        -Additional ([ordered]@{ detail = 'AutoCAD is running but has no active document.' })
    }
  }

  $activePath = ''
  try { $activePath = [string]$doc.FullName } catch {}
  if (-not [string]::IsNullOrWhiteSpace($InputPath) -and -not [string]::IsNullOrWhiteSpace($activePath)) {
    $want = [System.IO.Path]::GetFullPath($InputPath)
    $have = [System.IO.Path]::GetFullPath($activePath)
    if ($want.ToLowerInvariant() -ne $have.ToLowerInvariant()) {
      $engineExitCode = -13
      return [ordered]@{
        engine_exit_code = $engineExitCode
        engine_output = New-FullAutoCadCadJobEngineOutput `
          -Status 'ACTIVE_DOCUMENT_MISMATCH' `
          -EngineExitCode $engineExitCode `
          -Executed $false `
          -OperationName $requestedOperation `
          -EffectiveWriteMode $effectiveWriteMode `
          -RequestInput $InputPath `
          -SaveCommandIssued $false `
          -Additional ([ordered]@{
          requested_input = $want
          active_document = $have
          detail = 'Refusing to run a full AutoCAD native job against a different active drawing.'
          })
      }
    }
  }

  $preIdle = Wait-FullAutoCadIdle -Document $doc -TimeoutSeconds 30
  if (-not $preIdle) {
    # KEEP: FULL_AUTOCAD_BUSY_BEFORE_SEND remains a supported signal in diagnostics and contract coverage.
    Write-Verbose '[full-autocad] AutoCAD not idle before SendCommand; attempting command submit anyway and relying on result marker for completion.'
  }

  $jobIn = Join-Path $RunOut 'cad_job_request.json'
  if (-not [string]::IsNullOrWhiteSpace($JobPath)) {
    if (-not (Test-Path -LiteralPath $JobPath)) {
      $engineExitCode = -1
      return [ordered]@{
        engine_exit_code = $engineExitCode
        engine_output = New-FullAutoCadCadJobEngineOutput `
          -Status 'JOB_NOT_FOUND' `
          -EngineExitCode $engineExitCode `
          -Executed $false `
          -OperationName $requestedOperation `
          -EffectiveWriteMode $effectiveWriteMode `
          -RequestInput $InputPath `
          -SaveCommandIssued $false `
          -Additional ([ordered]@{ detail = "CAD job file not found: $JobPath" })
      }
    }
    Copy-Item -LiteralPath $JobPath -Destination $jobIn -Force
  }
  elseif (-not [string]::IsNullOrWhiteSpace($Operation)) {
    Write-Json -Payload ([ordered]@{
      schema = 'ariadne.autocad_sdk_job.v1'
      operation = $Operation
      write_mode = $effectiveWriteMode
    }) -Path $jobIn | Out-Null
  }
  else {
    $engineExitCode = -10
    return [ordered]@{
      engine_exit_code = $engineExitCode
      engine_output = New-FullAutoCadCadJobEngineOutput `
        -Status 'JOB_REQUIRED' `
        -EngineExitCode $engineExitCode `
        -Executed $false `
        -EffectiveWriteMode $effectiveWriteMode `
        -RequestInput $InputPath `
        -SaveCommandIssued $false `
        -Additional ([ordered]@{ detail = 'Full AutoCAD native job requires -JobPath <job.json> or -Operation <operation>.' })
    }
  }
  $jobOperation = Get-CadJobOperation -Path $jobIn
  $jigPointLine = $null
  if ($jobOperation -eq 'live.jig.point_probe') {
    $jigPointLine = Get-CadJobJigPointLine -Path $jobIn
    if ([string]::IsNullOrWhiteSpace($jigPointLine)) {
      $engineExitCode = -16
      return [ordered]@{
        engine_exit_code = $engineExitCode
        engine_output = New-FullAutoCadCadJobEngineOutput `
          -Status 'JIG_POINT_REQUIRED' `
          -EngineExitCode $engineExitCode `
          -Executed $false `
          -OperationName $jobOperation `
          -EffectiveWriteMode $effectiveWriteMode `
          -RequestInput $InputPath `
          -SaveCommandIssued $false `
          -Additional ([ordered]@{
          detail = 'live.jig.point_probe requires args.point {x,y,z} so SendCommand can satisfy the AcEdJig prompt.'
          job = $jobIn
          })
      }
    }
  }

  $dbx = Resolve-NativeAcadModule -LeafName 'Ariadne.AcadNativeDbx.dbx'
  $arx = Resolve-NativeAcadModule -LeafName 'Ariadne.AcadNative.arx'
  $dbxFwd = $dbx.Replace('\', '/')
  $arxFwd = $arx.Replace('\', '/')
  $jobFwd = $jobIn.Replace('\', '/')
  $resultOut = Join-Path $RunOut 'native_cad_job_result.json'
  $resultFwd = $resultOut.Replace('\', '/')
  $doneOut = Join-Path $RunOut 'full_autocad_native_job_done.txt'
  $doneFwd = $doneOut.Replace('\', '/')
  $mailboxOut = Join-Path $RunsDir 'full_autocad_native_job_mailbox.txt'
  $mailboxFwd = $mailboxOut.Replace('\', '/')
  $scrPath = Join-Path $RunOut 'full_autocad_native_job.scr'
  $jobLines = (Get-TrustedLoadLines (Split-Path -Parent $arx) @(
    '(setq ariadne-arx-list (mapcar ''strcase (arx)))',
    ('(if (not (member "ARIADNE.ACADNATIVEDBX.DBX" ariadne-arx-list)) (setq dbx-r (vl-catch-all-apply ''arxload (list "{0}"))))' -f $dbxFwd),
    '(setq ariadne-arx-list (mapcar ''strcase (arx)))',
    ('(if (not (member "ARIADNE.ACADNATIVE.ARX" ariadne-arx-list)) (setq arx-r (vl-catch-all-apply ''arxload (list "{0}"))))' -f $arxFwd)
  )) + 'ARIADNE_NATIVE_JOB_MAILBOX'
  if (-not [string]::IsNullOrWhiteSpace($jigPointLine)) {
    $jobLines += $jigPointLine
  }
  $saveRequested = @('write_copy', 'write_original', 'live_edit') -contains $effectiveWriteMode
  if ($saveRequested) {
    $jobLines += '(if ARIADNE_CAD_JOB_OK (command "_.QSAVE"))'
  }
  $scrLines = @(
    '(vl-load-com)',
    ('(setq ariadne-done-file "{0}")' -f $doneFwd),
    ('(setq ariadne-mailbox-file "{0}")' -f $mailboxFwd),
    '(defun ariadne-write-done (/ f) (setq f (open ariadne-done-file "w")) (if f (progn (write-line "done" f) (close f))) (princ))',
    ('(defun ariadne-write-mailbox (/ f) (setq f (open ariadne-mailbox-file "w")) (if f (progn (write-line "ARIADNE_CAD_JOB_IN={0}" f) (write-line "ARIADNE_CAD_JOB_OUT={1}" f) (write-line "ARIADNE_CAD_JOB_HOST_MODE=full_autocad" f) (close f))) (princ))' -f $jobFwd, $resultFwd),
    '(setvar "CMDECHO" 0)',
    '(ariadne-write-mailbox)'
  ) + (Get-QuietDialogLines $jobLines)
  $scrLines += '(ariadne-write-done)'
  $scrLines += '(princ)'
  $scrLines += ''
  $scrLines | Set-Content -LiteralPath $scrPath -Encoding Unicode

  $commandText = (Get-Content -LiteralPath $scrPath -Raw) + "`n"
  $sendAttempts = 0
  $sendOk = $false
  while (-not $sendOk -and $sendAttempts -lt 4) {
    $sendAttempts += 1
    try {
      $doc.SendCommand($commandText)
      $sendOk = $true
    }
    catch {
      if ($sendAttempts -lt 4 -and $_.Exception.Message -match 'Call was rejected by callee|RPC_E_CALL_REJECTED') {
        Start-Sleep -Seconds 1
        continue
      }
      $engineExitCode = -14
      return [ordered]@{
        engine_exit_code = $engineExitCode
        engine_output = New-FullAutoCadCadJobEngineOutput `
          -Status 'SENDCOMMAND_FAILED' `
          -EngineExitCode $engineExitCode `
          -Executed $false `
          -OperationName $jobOperation `
          -EffectiveWriteMode $effectiveWriteMode `
          -RequestInput $InputPath `
          -SaveCommandIssued $false `
          -Additional ([ordered]@{
          detail = "$($_.Exception.Message)"
          active_document = $activePath
          send_attempts = $sendAttempts
          })
      }
    }
  }

  $result = Wait-NativeCadJobResult -ResultPath $resultOut -TimeoutSeconds 90 -ExpectedOperation $jobOperation
  $doneAfter = Wait-PathExists -Path $doneOut -TimeoutSeconds 30
  $idleAfter = Wait-FullAutoCadIdle -Document $doc -TimeoutSeconds 30
  $ok = $false
  if ($result -and "$($result.status)" -ne 'error' -and "$($result.operation)" -eq $jobOperation -and $doneAfter) {
    if ($jobOperation -eq 'live.jig.point_probe') {
      # Jig workflows can legitimately keep the editor command stack busy for a short
      # interaction window; treat a captured done/result marker as a successful run.
      $ok = $true
    }
    elseif ($idleAfter) {
      $ok = $true
    }
    elseif (-not $preIdle) {
      # If AutoCAD was not idle before send, rely on captured result + marker
      # to avoid false negatives on startup/race timing.
      $ok = $true
    }
  }
  $saveCommandIssued = $saveRequested -and $result -and "$($result.status)" -eq 'ok'
  $engineExitCode = if ($ok) { 0 } else { 1 }
  return [ordered]@{
    engine_exit_code = $engineExitCode
    engine_output = New-FullAutoCadCadJobEngineOutput `
      -Status $(if ($ok) { 'ok' } else { 'native_cad_job_pending_or_failed' }) `
      -EngineExitCode $engineExitCode `
      -Executed $true `
      -OperationName $jobOperation `
      -EffectiveWriteMode $effectiveWriteMode `
      -RequestInput $InputPath `
      -SaveCommandIssued $saveCommandIssued `
      -Additional ([ordered]@{
        mode = 'full_autocad_native_job'
        host = 'full_autocad_com_active_document'
        active_document = $activePath
        job = $jobIn
        result_json = $resultOut
        result = $result
        done_marker = $doneOut
        done_after = $doneAfter
        mailbox = $mailboxOut
        idle_after = $idleAfter
        dbx_module = $dbx
        arx_module = $arx
        script = $scrPath
        detail = 'Commands were sent to AutoCAD ActiveDocument and the router polled for ARIADNE_NATIVE_JOB result JSON.'
      })
  }
}

function Invoke-DwgWriteOriginalScript {
  param([object]$Capabilities)
  $cap = @($Capabilities.routes | Where-Object { $_.id -eq 'dwg_truth_autocad' }) | Select-Object -First 1
  $engine = Resolve-AcadEnginePath -Default $cap.engine_path
  if (-not (Test-Path -LiteralPath $engine)) {
    return [ordered]@{ engine_exit_code = -1; engine_output = "accoreconsole not found at $engine" }
  }
  if ([string]::IsNullOrWhiteSpace($InputPath) -or -not (Test-Path -LiteralPath $InputPath)) {
    return [ordered]@{ engine_exit_code = -1; engine_output = 'write_original requires -InputPath <existing.dwg>' }
  }
  if ([string]::IsNullOrWhiteSpace($Script) -or -not (Test-Path -LiteralPath $Script)) {
    return [ordered]@{
      engine_exit_code = -10
      engine_output    = [ordered]@{
        status = 'SCRIPT_REQUIRED'
        detail = 'write_original/coreconsole mode requires -Script <file.scr>. The script is responsible for SAVE/QSAVE when mutation should persist.'
      }
    }
  }

  $stamp = (Get-Date -Format 'yyyyMMdd_HHmmssfff') + '_p' + $PID + '_' + (Get-Random -Maximum 9999).ToString('D4')  # collision-proof: second-granularity stamps let CONCURRENT pipelines claim the SAME staging dir (measured: R4j b149 ran on a foreign 37KB drawing staged by another process in the same second)
  $runOut = Join-Path $RunsDir "dwg_truth_autocad_write_original_$stamp"
  New-Item -ItemType Directory -Force -Path $runOut | Out-Null
  $dwgDir = Split-Path -Parent $InputPath
  $scrPath = Join-Path $runOut 'write_original_job.scr'
  Copy-Item -LiteralPath $Script -Destination $scrPath -Force
  $r = Invoke-AccoreScr -Engine $engine -StagedDwg $InputPath -ScrPath $scrPath -DwgDir $dwgDir -RunOut $runOut -EnvVars @{} -Tag 'write_original'
  return [ordered]@{
    engine_exit_code = $r.ExitCode
    engine_output    = [ordered]@{
      status = 'write_original_script_ran'
      host = 'accoreconsole_original_input'
      write_mode = 'write_original'
      input = $InputPath
      script = $scrPath
      stdout_tail = $r.StdoutTail
      process_hygiene = $r.Hygiene
      detail = 'The script ran against the original DWG path, not an ASCII staging copy. The script is responsible for SAVE/QSAVE when mutation should persist.'
    }
  }
}

function Invoke-CadJobRoute {
  param([object]$Capabilities)
  $cap = @($Capabilities.routes | Where-Object { $_.id -eq 'dwg_truth_autocad' }) | Select-Object -First 1
  $effectiveWriteMode = Get-EffectiveDwgWriteMode
  $requestedOperation = if (-not [string]::IsNullOrWhiteSpace($Operation)) {
    $Operation
  } elseif (-not [string]::IsNullOrWhiteSpace($JobPath) -and (Test-Path -LiteralPath $JobPath)) {
    Get-CadJobOperation -Path $JobPath
  } else {
    $null
  }
  $engine = Resolve-AcadEnginePath -Default $cap.engine_path
  if (-not (Test-Path -LiteralPath $engine)) {
    $engineExitCode = -1
    return [ordered]@{
      engine_exit_code = $engineExitCode
      engine_output = New-CadJobEngineOutput `
        -Status 'ENGINE_UNAVAILABLE' `
        -EngineExitCode $engineExitCode `
        -Executed $false `
        -OperationName $requestedOperation `
        -EffectiveWriteMode $effectiveWriteMode `
        -RequestInput $InputPath `
        -SaveCommandIssued $false `
        -Additional ([ordered]@{ detail = "accoreconsole not found at $engine" })
    }
  }
  if ([string]::IsNullOrWhiteSpace($InputPath) -or -not (Test-Path -LiteralPath $InputPath)) {
    $engineExitCode = -1
    return [ordered]@{
      engine_exit_code = $engineExitCode
      engine_output = New-CadJobEngineOutput `
        -Status 'INPUT_REQUIRED' `
        -EngineExitCode $engineExitCode `
        -Executed $false `
        -OperationName $requestedOperation `
        -EffectiveWriteMode $effectiveWriteMode `
        -RequestInput $InputPath `
        -SaveCommandIssued $false `
        -Additional ([ordered]@{ detail = 'CAD job requires -InputPath <existing.dwg> for Core Console execution.' })
    }
  }

  $stamp = (Get-Date -Format 'yyyyMMdd_HHmmssfff') + '_p' + $PID + '_' + (Get-Random -Maximum 9999).ToString('D4')  # collision-proof: second-granularity stamps let CONCURRENT pipelines claim the SAME staging dir (measured: R4j b149 ran on a foreign 37KB drawing staged by another process in the same second)
  $runOut = Join-Path $RunsDir "dwg_truth_autocad_cad_job_$stamp"
  New-Item -ItemType Directory -Force -Path $runOut | Out-Null

  $jobIn = Join-Path $runOut 'cad_job_request.json'
  if (-not [string]::IsNullOrWhiteSpace($JobPath)) {
    if (-not (Test-Path -LiteralPath $JobPath)) {
      $engineExitCode = -1
      return [ordered]@{
        engine_exit_code = $engineExitCode
        engine_output = New-CadJobEngineOutput `
          -Status 'JOB_NOT_FOUND' `
          -EngineExitCode $engineExitCode `
          -Executed $false `
          -OperationName $requestedOperation `
          -EffectiveWriteMode $effectiveWriteMode `
          -RequestInput $InputPath `
          -SaveCommandIssued $false `
          -Additional ([ordered]@{ detail = "CAD job file not found: $JobPath" })
      }
    }
    Copy-Item -LiteralPath $JobPath -Destination $jobIn -Force
  }
  elseif (-not [string]::IsNullOrWhiteSpace($Operation)) {
    Write-Json -Payload ([ordered]@{
      schema = 'ariadne.autocad_sdk_job.v1'
      operation = $Operation
      write_mode = $effectiveWriteMode
    }) -Path $jobIn | Out-Null
  }
  else {
    $engineExitCode = -10
    return [ordered]@{
      engine_exit_code = $engineExitCode
      engine_output = New-CadJobEngineOutput `
        -Status 'JOB_REQUIRED' `
        -EngineExitCode $engineExitCode `
        -Executed $false `
        -EffectiveWriteMode $effectiveWriteMode `
        -RequestInput $InputPath `
        -SaveCommandIssued $false `
        -Additional ([ordered]@{ detail = 'CAD job execution requires -JobPath <job.json> or -Operation <operation>.' })
    }
  }
  $jobOperation = Get-CadJobOperation -Path $jobIn

  if (@('write_copy', 'live_edit') -contains $effectiveWriteMode -and
      -not (Test-NativeP1CadJobOperation -OperationName $jobOperation)) {
    $engineExitCode = -17
    return [ordered]@{
      engine_exit_code = $engineExitCode
      engine_output = New-CadJobEngineOutput `
        -Status 'MANAGED_WRITE_MODE_UNSUPPORTED' `
        -EngineExitCode $engineExitCode `
        -Executed $false `
        -OperationName $jobOperation `
        -EffectiveWriteMode $effectiveWriteMode `
        -InputKind 'staged_copy' `
        -RequestInput $InputPath `
        -SaveCommandIssued $false `
        -Additional ([ordered]@{
          limitation_code = 'MANAGED_WRITE_MODE_NOT_PROVEN_SAFE'
          detail = 'Managed CAD jobs do not have a verified write_copy/live_edit result path. Refusing before AutoCAD launch.'
        })
    }
  }

  $inputDwg = (Resolve-Path -LiteralPath $InputPath).ProviderPath
  $dwgDir = Split-Path -Parent $inputDwg
  $inputKind = 'original_input'
  $readOriginal = $effectiveWriteMode -eq 'read' -and (Test-ReadOnlyCadJobOperation -OperationName $jobOperation)
  if ($readOriginal) {
    $inputKind = 'original_readonly'
    $dwgDir = $runOut
  }
  elseif ($effectiveWriteMode -ne 'write_original') {
    $inputKind = 'staged_copy'
    $stageRoot = Join-Path $StagingDir "dwg_job_$stamp"
    New-Item -ItemType Directory -Force -Path $stageRoot | Out-Null
    $inputDwg = Join-Path $stageRoot 'input.dwg'
    Copy-Item -LiteralPath $InputPath -Destination $inputDwg -Force
    Set-ItemProperty -LiteralPath $inputDwg -Name IsReadOnly -Value $false
    $dwgDir = Split-Path -Parent $inputDwg
  }
  $workingSha256Before = Get-Sha256File -Path $inputDwg

  if (Test-NativeP1CadJobOperation -OperationName $jobOperation) {
    $resultOut = Join-Path $runOut 'native_cad_job_result.json'
    $dbx = Resolve-NativeAcadModule -LeafName 'Ariadne.AcadNativeDbx.dbx'
    $crx = Resolve-NativeAcadModule -LeafName 'Ariadne.AcadNative.crx'
    $dbxFwd = $dbx.Replace('\', '/')
    $crxFwd = $crx.Replace('\', '/')
    $jobFwd = $jobIn.Replace('\', '/')
    $resultFwd = $resultOut.Replace('\', '/')
    $scrPath = Join-Path $runOut 'native_cad_job.scr'
    $scrLines = @(
      '(if (getvar "REPORTERROR") (setvar "REPORTERROR" 0))',
      '(setvar "FILEDIA" 0)',
      '(setvar "CMDECHO" 0)'
    ) + (Get-TrustedLoadLines (Split-Path -Parent $crx) @("(arxload `"$dbxFwd`")", "(arxload `"$crxFwd`")")) + @(
      ('(setq ARIADNE_CAD_JOB_IN "{0}")' -f $jobFwd),
      ('(setq ARIADNE_CAD_JOB_OUT "{0}")' -f $resultFwd),
      '(setq ARIADNE_CAD_JOB_HOST_MODE "coreconsole")',
      'ARIADNE_NATIVE_JOB'
    )
    if (@('write_copy', 'write_original', 'live_edit') -contains $effectiveWriteMode) {
      $scrLines += '(if ARIADNE_CAD_JOB_OK (command "_.QSAVE"))'
    }
    $scrLines += @('QUIT', 'Y', '')
    $scrLines | Set-Content -LiteralPath $scrPath -Encoding Unicode

    $envVars = @{
      ARIADNE_CAD_JOB_IN = $jobIn
      ARIADNE_CAD_JOB_OUT = $resultOut
      ARIADNE_CAD_JOB_WRITE_MODE = $effectiveWriteMode
    }
    $r = Invoke-AccoreScr -Engine $engine -StagedDwg $inputDwg -ScrPath $scrPath -DwgDir $dwgDir -RunOut $runOut -EnvVars $envVars -Tag 'native_cad_job' -ReadOnly:$readOriginal

    $rr = Read-CadJobResultSafe `
      -ResultPath $resultOut `
      -ExpectedOperation $jobOperation `
      -ExpectedSchema 'ariadne.autocad_native_job_result.v1' `
      -ExpectedEngine 'native_objectarx'
    $result = $rr.Inline
    $ok = $rr.Ok
    $workingSha256After = if (Test-Path -LiteralPath $inputDwg) { Get-Sha256File -Path $inputDwg } else { $null }
    $engineExitCode = if ($r.ExitCode -eq 0 -and $ok) { 0 } else { if ($r.ExitCode -ne 0) { $r.ExitCode } else { -3 } }

    return [ordered]@{
      engine_exit_code = $engineExitCode
      engine_output = New-CadJobEngineOutput `
        -Status $(if ($ok) { 'ok' } else { 'native_cad_job_failed' }) `
        -EngineExitCode $engineExitCode `
        -Executed $true `
        -OperationName $jobOperation `
        -EffectiveWriteMode $effectiveWriteMode `
        -InputKind $inputKind `
        -RequestInput $InputPath `
        -WorkingInput $inputDwg `
        -WorkingSha256Before $workingSha256Before `
        -WorkingSha256After $workingSha256After `
        -SaveCommandIssued ($ok -and @('write_copy', 'write_original', 'live_edit') -contains $effectiveWriteMode) `
        -Additional ([ordered]@{
          mode = 'native_cad_job'
          engine = $engine
          job = $jobIn
          result_json = $resultOut
          result = $result
          dbx_module = $dbx
          crx_module = $crx
          stdout_tail = $r.StdoutTail
          process_hygiene = $r.Hygiene
        })
    }
  }

  $dll = Resolve-NativeExtractorDll
  $dllFwd = $dll.Replace('\', '/')
  $scrPath = Join-Path $runOut 'cad_job.scr'
  $scrLines = @('FILEDIA', '0', 'CMDECHO', '0') + (Get-TrustedLoadLines (Split-Path -Parent $dll) @('NETLOAD', "`"$dllFwd`"")) + 'ARIADNE_CAD_JOB'
  if ($effectiveWriteMode -eq 'write_original') {
    $scrLines += '(if ARIADNE_CAD_JOB_OK (command "_.QSAVE"))'
  }
  $scrLines += @('QUIT', 'Y', '')
  $scrLines | Set-Content -LiteralPath $scrPath -Encoding Unicode

  $resultOut = Join-Path $runOut 'cad_job_result.json'
  $envVars = @{
    ARIADNE_CAD_JOB_IN = $jobIn
    ARIADNE_CAD_JOB_OUT = $resultOut
    ARIADNE_CAD_JOB_WRITE_MODE = $effectiveWriteMode
  }
  $r = Invoke-AccoreScr -Engine $engine -StagedDwg $inputDwg -ScrPath $scrPath -DwgDir $dwgDir -RunOut $runOut -EnvVars $envVars -Tag 'cad_job' -ReadOnly:$readOriginal

  $rr = Read-CadJobResultSafe `
    -ResultPath $resultOut `
    -ExpectedOperation $jobOperation `
    -ExpectedSchema 'ariadne.autocad_sdk_job_result.v1' `
    -ExpectedEngine 'managed_objectarx_active_document'
  $result = $rr.Inline
  $ok = $rr.Ok
  $workingSha256After = if (Test-Path -LiteralPath $inputDwg) { Get-Sha256File -Path $inputDwg } else { $null }
  $engineExitCode = if ($r.ExitCode -eq 0 -and $ok) { 0 } else { if ($r.ExitCode -ne 0) { $r.ExitCode } else { -3 } }

  [ordered]@{
    engine_exit_code = $engineExitCode
    engine_output = New-CadJobEngineOutput `
      -Status $(if ($ok) { 'ok' } else { 'cad_job_failed' }) `
      -EngineExitCode $engineExitCode `
      -Executed $true `
      -OperationName $jobOperation `
      -EffectiveWriteMode $effectiveWriteMode `
      -InputKind $inputKind `
      -RequestInput $InputPath `
      -WorkingInput $inputDwg `
      -WorkingSha256Before $workingSha256Before `
      -WorkingSha256After $workingSha256After `
      -SaveCommandIssued ($ok -and $effectiveWriteMode -eq 'write_original') `
      -Additional ([ordered]@{
        mode = 'cad_job'
        engine = $engine
        job = $jobIn
        result_json = $resultOut
        result = $result
        stdout_tail = $r.StdoutTail
        process_hygiene = $r.Hygiene
      })
  }
}

function Read-BatchList {
  param([string]$Path, [string]$Kind)
  try {
    $parsed = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
  }
  catch {
    return [ordered]@{ Items = @(); Refusal = "$Kind list is not valid JSON: $Path" }
  }
  $items = @($parsed | ForEach-Object { $_ })
  $runnable = @($items | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
  [ordered]@{
    Items = $items
    Refusal = if ($runnable.Count -eq 0) { "$Kind list is empty: $Path" } else { $null }
  }
}

function Invoke-CadNativeBatchRoute {
  # EXHAUSTIVE native-op smoke in ONE accoreconsole session. Loads .dbx/.crx ONCE,
  # then for each op_id in -OpListPath runs ARIADNE_NATIVE_JOB with a fresh per-op
  # job/result via (setenv) (readJobPathSetting reads acedGetEnv first). accoreconsole
  # startup (~10s) is paid once, so 454 ops finish in ~1 min instead of ~75. Read mode
  # only (no QSAVE): the staged copy is mutated in-memory at most and never saved, so
  # the original AND the on-disk staged copy stay byte-identical. Each op writes its own
  # result JSON immediately, so a mid-session timeout still yields partial results + the
  # exact hang point. Purpose: prove every NATIVE_JOB-routed op reaches the native module
  # (engine=native_objectarx, not the managed fall-through) and classify its outcome.
  param([object]$Capabilities, [int]$TimeoutMs = 600000)
  $cap = @($Capabilities.routes | Where-Object { $_.id -eq 'dwg_truth_autocad' }) | Select-Object -First 1
  $engine = Resolve-AcadEnginePath -Default $cap.engine_path
  if (-not (Test-Path -LiteralPath $engine)) {
    return [ordered]@{ status = 'UNAVAILABLE'; detail = "accoreconsole not found at $engine" }
  }
  if ([string]::IsNullOrWhiteSpace($InputPath) -or -not (Test-Path -LiteralPath $InputPath)) {
    return [ordered]@{ status = 'ERROR'; detail = 'run-native-batch requires -InputPath <existing.dwg>.' }
  }
  if ([string]::IsNullOrWhiteSpace($OpListPath) -or -not (Test-Path -LiteralPath $OpListPath)) {
    return [ordered]@{ status = 'ERROR'; detail = "run-native-batch requires -OpListPath <ops.json> (JSON array of op ids). Got: '$OpListPath'" }
  }
  $list = Read-BatchList -Path $OpListPath -Kind 'op'
  if ($list.Refusal) {
    return [ordered]@{ status = 'ERROR'; detail = $list.Refusal }
  }
  $opList = $list.Items

  $stamp = (Get-Date -Format 'yyyyMMdd_HHmmssfff') + '_p' + $PID + '_' + (Get-Random -Maximum 9999).ToString('D4')  # collision-proof: second-granularity stamps let CONCURRENT pipelines claim the SAME staging dir (measured: R4j b149 ran on a foreign 37KB drawing staged by another process in the same second)
  $runOut = Join-Path $RunsDir "native_batch_$stamp"
  $jobsDir = Join-Path $runOut 'jobs'
  $resDir = Join-Path $runOut 'results'
  New-Item -ItemType Directory -Force -Path $runOut, $jobsDir, $resDir | Out-Null

  $readOriginal = @($opList | Where-Object { -not (Test-ReadOnlyCadJobOperation -OperationName ([string]$_)) }).Count -eq 0
  $stagedDwg = $null
  $workingDwg = (Resolve-Path -LiteralPath $InputPath).ProviderPath
  if (-not $readOriginal) {
    $stageRoot = Join-Path $StagingDir "native_batch_$stamp"
    New-Item -ItemType Directory -Force -Path $stageRoot | Out-Null
    $stagedDwg = Join-Path $stageRoot 'input.dwg'
    Copy-Item -LiteralPath $InputPath -Destination $stagedDwg -Force
    Set-ItemProperty -LiteralPath $stagedDwg -Name IsReadOnly -Value $false
    $workingDwg = $stagedDwg
  }

  $dbx = Resolve-NativeAcadModule -LeafName 'Ariadne.AcadNativeDbx.dbx'
  $crx = Resolve-NativeAcadModule -LeafName 'Ariadne.AcadNative.crx'
  $dbxFwd = $dbx.Replace('\', '/')
  $crxFwd = $crx.Replace('\', '/')

  $scrLines = [System.Collections.Generic.List[string]]::new()
  $scrLines.Add('(if (getvar "REPORTERROR") (setvar "REPORTERROR" 0))')
  $scrLines.Add('(setvar "FILEDIA" 0)')
  $scrLines.Add('(setvar "CMDECHO" 0)')
  $scrLines.AddRange([string[]](Get-TrustedLoadLines (Split-Path -Parent $crx) @("(arxload `"$dbxFwd`")", "(arxload `"$crxFwd`")")))

  $manifest = [System.Collections.Generic.List[object]]::new()
  $idx = 0
  foreach ($op in $opList) {
    $idx += 1
    $opId = [string]$op
    if ([string]::IsNullOrWhiteSpace($opId)) { continue }
    $safe = ('{0:D3}_{1}' -f $idx, ($opId -replace '[^A-Za-z0-9_.-]', '_'))
    $jobPath = Join-Path $jobsDir ($safe + '.json')
    $resPath = Join-Path $resDir ($safe + '.json')
    Write-Json -Payload ([ordered]@{
      schema     = 'ariadne.autocad_sdk_job.v1'
      operation  = $opId
      write_mode = 'read'
    }) -Path $jobPath | Out-Null
    $jobFwd = $jobPath.Replace('\', '/')
    $resFwd = $resPath.Replace('\', '/')
    $scrLines.Add(('(setq ARIADNE_CAD_JOB_IN "{0}")' -f $jobFwd))
    $scrLines.Add(('(setq ARIADNE_CAD_JOB_OUT "{0}")' -f $resFwd))
    $scrLines.Add('(setq ARIADNE_CAD_JOB_HOST_MODE "coreconsole")')
    $scrLines.Add('ARIADNE_NATIVE_JOB')
    $manifest.Add([ordered]@{ index = $idx; operation = $opId; result_file = $resPath })
  }
  $scrLines.Add('QUIT')
  $scrLines.Add('Y')
  $scrLines.Add('')
  $scrPath = Join-Path $runOut 'native_batch.scr'
  Set-Content -LiteralPath $scrPath -Value $scrLines -Encoding Unicode

  $r = Invoke-AccoreScr -Engine $engine -StagedDwg $workingDwg -ScrPath $scrPath -DwgDir $runOut -RunOut $runOut -EnvVars @{} -Tag 'native_batch' -TimeoutMs $TimeoutMs -ReadOnly:$readOriginal

  # Collect per-op results (files written incrementally; survive a timeout kill).
  $results = [System.Collections.Generic.List[object]]::new()
  $counts = @{}
  foreach ($m in $manifest) {
    $st = 'no_result'; $eng = ''; $code = ''
    if (Test-Path -LiteralPath $m.result_file) {
      try {
        $j = Get-Content -LiteralPath $m.result_file -Raw -Encoding UTF8 | ConvertFrom-Json
        $eng = "$($j.engine)"
        $st = "$($j.status)"
        if ($j.PSObject.Properties.Name -contains 'error' -and $null -ne $j.error) {
          $code = "$($j.error.code)"
        }
        if ([string]::IsNullOrWhiteSpace($code) -and $j.PSObject.Properties.Name -contains 'reason') { $code = "$($j.reason)" }
      }
      catch { $st = 'unparseable_result' }
    }
    # bucket: ok | host_required | error:<code> | no_result | unparseable_result
    $bucket = $st
    if ($st -eq 'error' -and -not [string]::IsNullOrWhiteSpace($code)) { $bucket = "error:$code" }
    if ($counts.ContainsKey($bucket)) { $counts[$bucket]++ } else { $counts[$bucket] = 1 }
    $results.Add([ordered]@{ index = $m.index; operation = $m.operation; status = $st; engine = $eng; error_code = $code })
  }

  $reachedNative = @($results | Where-Object { $_.engine -eq 'native_objectarx' }).Count
  $noResult = @($results | Where-Object { $_.status -eq 'no_result' }).Count

  [ordered]@{
    schema           = 'ariadne.autocad_native_batch.v1'
    status           = if ($r.ExitCode -eq 0 -and $noResult -eq 0) { 'PASS' } elseif ($noResult -gt 0) { 'PARTIAL' } else { 'COMPLETED_WITH_ERRORS' }
    engine_exit_code = $r.ExitCode
    ops_total        = $manifest.Count
    reached_native   = $reachedNative
    no_result        = $noResult
    original_input   = $InputPath
    staged_copy      = $stagedDwg
    run_out          = $runOut
    bucket_counts    = ([ordered]@{} + $counts)
    process_hygiene  = $r.Hygiene
    results          = $results
  }
}

function Invoke-CadNativeWriteBatchRoute {
  # Staged WRITE batch in ONE accoreconsole session (#39). Loads .dbx/.crx ONCE,
  # then for each {job_file, result_file} entry in -JobListPath runs
  # ARIADNE_NATIVE_JOB with per-op job/result env vars, then a single _QSAVE
  # persists every mutation into -InputPath IN PLACE.
  #
  # CONTRACT: -InputPath MUST already be an engine-owned STAGED copy (e.g.
  # patch_engine apply_staged's staged_input.dwg). This route never stages and
  # never sees the caller's original -- the no-original-write guarantee lives in
  # the caller's lifecycle. Running in place is what lets consecutive batches
  # chain without a full DWG copy per op.
  #
  # Each op writes its own result JSON immediately, so a mid-session kill still
  # yields partial results + the exact stop point. qsave_done.txt is written
  # AFTER _QSAVE: its presence == "this batch's mutations are persisted on
  # disk". A QUIT hang after that is killed by the Invoke-AccoreScr timeout
  # without losing anything (results + DWG are already saved).
  param([object]$Capabilities, [int]$TimeoutMs = 0)
  $cap = @($Capabilities.routes | Where-Object { $_.id -eq 'dwg_truth_autocad' }) | Select-Object -First 1
  $engine = Resolve-AcadEnginePath -Default $cap.engine_path
  if (-not (Test-Path -LiteralPath $engine)) {
    return [ordered]@{ status = 'UNAVAILABLE'; detail = "accoreconsole not found at $engine" }
  }
  if ([string]::IsNullOrWhiteSpace($InputPath) -or -not (Test-Path -LiteralPath $InputPath)) {
    return [ordered]@{ status = 'ERROR'; detail = 'run-native-write-batch requires -InputPath <staged.dwg> (an engine-owned staged copy; NEVER an original).' }
  }
  if ([string]::IsNullOrWhiteSpace($JobListPath) -or -not (Test-Path -LiteralPath $JobListPath)) {
    return [ordered]@{ status = 'ERROR'; detail = "run-native-write-batch requires -JobListPath <jobs.json> (JSON array of {index, operation, job_file, result_file}). Got: '$JobListPath'" }
  }
  $list = Read-BatchList -Path $JobListPath -Kind 'job'
  if ($list.Refusal) {
    return [ordered]@{ status = 'ERROR'; detail = $list.Refusal }
  }
  $jobList = $list.Items

  $stamp = (Get-Date -Format 'yyyyMMdd_HHmmssfff') + '_p' + $PID + '_' + (Get-Random -Maximum 9999).ToString('D4')
  $runOut = if (-not [string]::IsNullOrWhiteSpace($Out)) { $Out } else { Join-Path $RunsDir "native_write_batch_$stamp" }
  New-Item -ItemType Directory -Force -Path $runOut | Out-Null
  $dwgDir = Split-Path -Parent $InputPath

  $dbx = Resolve-NativeAcadModule -LeafName 'Ariadne.AcadNativeDbx.dbx'
  $crx = Resolve-NativeAcadModule -LeafName 'Ariadne.AcadNative.crx'
  $dbxFwd = $dbx.Replace('\', '/')
  $crxFwd = $crx.Replace('\', '/')

  $scrLines = [System.Collections.Generic.List[string]]::new()
  $scrLines.Add('(setvar "FILEDIA" 0)')
  $scrLines.Add('(setvar "CMDECHO" 0)')
  $scrLines.AddRange([string[]](Get-TrustedLoadLines (Split-Path -Parent $crx) @("(arxload `"$dbxFwd`")", "(arxload `"$crxFwd`")")))

  $manifest = [System.Collections.Generic.List[object]]::new()
  foreach ($entry in $jobList) {
    $jobFile = [string]$entry.job_file
    $resFile = [string]$entry.result_file
    if ([string]::IsNullOrWhiteSpace($jobFile) -or -not (Test-Path -LiteralPath $jobFile)) {
      return [ordered]@{ status = 'ERROR'; detail = "job_file missing on disk: '$jobFile' (index $($entry.index))" }
    }
    if ([string]::IsNullOrWhiteSpace($resFile)) {
      return [ordered]@{ status = 'ERROR'; detail = "result_file not set for job index $($entry.index)" }
    }
    $jobFwd = $jobFile.Replace('\', '/')
    $resFwd = $resFile.Replace('\', '/')
    $scrLines.Add(('(setq ARIADNE_CAD_JOB_IN "{0}")' -f $jobFwd))
    $scrLines.Add(('(setq ARIADNE_CAD_JOB_OUT "{0}")' -f $resFwd))
    $scrLines.Add('(setq ARIADNE_CAD_JOB_HOST_MODE "coreconsole")')
    $scrLines.Add('ARIADNE_NATIVE_JOB')
    $scrLines.Add('(if (not ARIADNE_CAD_JOB_OK) (setq ariadne-wb-failed T))')
    $manifest.Add([ordered]@{ index = $entry.index; operation = "$($entry.operation)"; result_file = $resFile })
  }
  $qsaveMarker = Join-Path $runOut 'qsave_done.txt'
  $qsaveFwd = $qsaveMarker.Replace('\', '/')
  $scrLines.Add(('(if (not ariadne-wb-failed) (progn (command "_.QSAVE") (setq ariadne-wb-mf (open "{0}" "w")) (write-line "ok" ariadne-wb-mf) (close ariadne-wb-mf)))' -f $qsaveFwd))
  $scrLines.Add('QUIT')
  $scrLines.Add('Y')
  $scrLines.Add('')
  $scrPath = Join-Path $runOut 'native_write_batch.scr'
  # Unicode (UTF-16LE): job/staged paths may contain non-ASCII characters; the
  # native cad-job lane already feeds accoreconsole UTF-16 .scr files.
  Set-Content -LiteralPath $scrPath -Value $scrLines -Encoding Unicode
  Remove-Item -LiteralPath $qsaveMarker -Force -ErrorAction SilentlyContinue

  if ($TimeoutMs -le 0) {
    $TimeoutMs = [Math]::Max(600000, 120000 + 500 * $jobList.Count)
  }
  $r = Invoke-AccoreScr -Engine $engine -StagedDwg $InputPath -ScrPath $scrPath -DwgDir $dwgDir -RunOut $runOut -EnvVars @{} -Tag 'native_write_batch' -TimeoutMs $TimeoutMs

  # Collect per-op results (files written incrementally; survive a timeout kill).
  $results = [System.Collections.Generic.List[object]]::new()
  $counts = @{}
  foreach ($m in $manifest) {
    $st = 'no_result'; $eng = ''; $code = ''
    if (Test-Path -LiteralPath $m.result_file) {
      try {
        $j = Get-Content -LiteralPath $m.result_file -Raw -Encoding UTF8 | ConvertFrom-Json
        $eng = "$($j.engine)"
        $st = "$($j.status)"
        if ($j.PSObject.Properties.Name -contains 'error' -and $null -ne $j.error) {
          $code = "$($j.error.code)"
        }
        if ([string]::IsNullOrWhiteSpace($code) -and $j.PSObject.Properties.Name -contains 'reason') { $code = "$($j.reason)" }
      }
      catch { $st = 'unparseable_result' }
    }
    $bucket = $st
    if ($st -eq 'error' -and -not [string]::IsNullOrWhiteSpace($code)) { $bucket = "error:$code" }
    if ($counts.ContainsKey($bucket)) { $counts[$bucket]++ } else { $counts[$bucket] = 1 }
    $results.Add([ordered]@{ index = $m.index; operation = $m.operation; status = $st; engine = $eng; error_code = $code; result_file = $m.result_file })
  }

  $okCount = @($results | Where-Object { $_.status -eq 'ok' }).Count
  $noResult = @($results | Where-Object { $_.status -eq 'no_result' }).Count
  $qsaveDone = Test-Path -LiteralPath $qsaveMarker

  # Truthful status: PASS only when EVERY op returned ok AND the _QSAVE marker
  # proves persistence. A killed QUIT hang after the marker is still PASS (the
  # exit code is recorded but everything that matters is on disk).
  $status = if ($okCount -eq $manifest.Count -and $qsaveDone) { 'PASS' }
            elseif ($qsaveDone -or $okCount -gt 0) { 'PARTIAL' }
            else { 'FAILED' }

  $envelope = [ordered]@{
    schema           = 'ariadne.autocad_native_write_batch.v1'
    status           = $status
    engine_exit_code = $r.ExitCode
    ops_total        = $manifest.Count
    ops_ok           = $okCount
    no_result        = $noResult
    qsave_done       = $qsaveDone
    staged_dwg       = $InputPath
    run_out          = $runOut
    scr              = $scrPath
    bucket_counts    = ([ordered]@{} + $counts)
    process_hygiene  = $r.Hygiene
    results          = $results
  }
  # Persist the envelope next to the run artifacts so Python callers read a
  # file instead of parsing stdout.
  Write-Json -Payload $envelope -Path (Join-Path $runOut 'write_batch_result.json') | Out-Null
  $envelope
}

function Invoke-AutoCadRoute {
  # DWG ground-truth via accoreconsole. Priority chain (most authoritative first):
  #   ObjectARX (active document) -> ObjectDBX (side database) -> AutoLISP (ssget count).
  # The first engine that yields a valid extract wins; the rest are skipped. In this
  # extractor path, the original DWG is not modified: ASCII-staged copy, and every
  # generated script QUITs without SAVE. write_original/live_edit use separate lanes.
  # -ExtractMode selects the chain:
  #   truth_chain (default) = arx->dbx->autolisp ; geometry_native = arx only ;
  #   objectdbx = dbx only ; summary = autolisp only.
  param([object]$Capabilities)
  $cap = @($Capabilities.routes | Where-Object { $_.id -eq 'dwg_truth_autocad' }) | Select-Object -First 1
  $engine = Resolve-AcadEnginePath -Default $cap.engine_path
  if (-not (Test-Path -LiteralPath $engine)) {
    return [ordered]@{ engine_exit_code = -1; engine_output = "accoreconsole not found at $engine" }
  }
  if ([string]::IsNullOrWhiteSpace($InputPath)) {
    return [ordered]@{ engine_exit_code = -1; engine_output = 'dwg_truth_autocad requires -InputPath <dwg>' }
  }
  if (-not (Test-Path -LiteralPath $InputPath)) {
    return [ordered]@{ engine_exit_code = -1; engine_output = "Input DWG not found: $InputPath" }
  }

  $stamp = (Get-Date -Format 'yyyyMMdd_HHmmssfff') + '_p' + $PID + '_' + (Get-Random -Maximum 9999).ToString('D4')  # collision-proof: second-granularity stamps let CONCURRENT pipelines claim the SAME staging dir (measured: R4j b149 ran on a foreign 37KB drawing staged by another process in the same second)
  $sourceDwg = (Resolve-Path -LiteralPath $InputPath).ProviderPath
  $runOut = Join-Path $RunsDir "dwg_truth_autocad_$stamp"
  New-Item -ItemType Directory -Force -Path $runOut | Out-Null

  # Custom script short-circuits the whole chain (caller-supplied .scr).
  if (-not [string]::IsNullOrWhiteSpace($Script) -and (Test-Path -LiteralPath $Script)) {
    $stageRoot = Join-Path $StagingDir "dwg_$stamp"
    New-Item -ItemType Directory -Force -Path $stageRoot | Out-Null
    $stagedDwg = Join-Path $stageRoot 'input.dwg'
    Copy-Item -LiteralPath $sourceDwg -Destination $stagedDwg -Force
    Set-ItemProperty -LiteralPath $stagedDwg -Name IsReadOnly -Value $false
    $scrPath = Join-Path $stageRoot 'job.scr'
    Copy-Item -LiteralPath $Script -Destination $scrPath -Force
    $r = Invoke-AccoreScr -Engine $engine -StagedDwg $stagedDwg -ScrPath $scrPath -DwgDir $stageRoot -RunOut $runOut -EnvVars @{} -Tag 'custom' -TimeoutMs $ScriptTimeoutMs
    return [ordered]@{
      engine_exit_code = $r.ExitCode
      engine_output    = [ordered]@{
        status = 'custom_script_ran'; mode = 'custom_script'; staged_input = $stagedDwg
        script = $scrPath; stdout_tail = $r.StdoutTail; process_hygiene = $r.Hygiene
      }
    }
  }

  # Build the engine chain from ExtractMode (truth_chain = full priority fallback).
  $chain = switch ($ExtractMode) {
    'summary'         { @('autolisp') }
    'geometry_native' { @('arx') }
    'objectdbx'       { @('dbx') }
    default           { @('arx', 'dbx', 'autolisp') }
  }

  # Managed ObjectARX extractor DLL (acdbmgd-based) needed for arx/dbx engines.
  $dll = $null
  if (($chain -contains 'arx') -or ($chain -contains 'dbx')) {
    try { $dll = Resolve-NativeExtractorDll } catch { $dll = $null }
  }

  $attempts = @()
  $final = $null
  foreach ($mode in $chain) {
    $modeOut = (Join-Path $runOut ("extract_{0}.json" -f $mode)).Replace('\', '/')
    $scrPath = Join-Path $runOut ("job_{0}.scr" -f $mode)
    $activeDwg = $sourceDwg
    $envVars = @{}
    $scrLines = $null

    if ($mode -eq 'arx') {
      if (-not $dll) { $attempts += [ordered]@{ mode = 'arx'; status = 'skipped_no_dll' }; continue }
      $dllFwd = $dll.Replace('\', '/')
      $scrLines = @('FILEDIA', '0', 'CMDECHO', '0') + (Get-TrustedLoadLines (Split-Path -Parent $dll) @('NETLOAD', "`"$dllFwd`"")) + @('ARIADNE_DWG_GEOM_EXTRACT', 'QUIT', 'Y', '')
      $envVars = @{ ARIADNE_DWG_GEOM_OUT = $modeOut }
    }
    elseif ($mode -eq 'dbx') {
      if (-not $dll) { $attempts += [ordered]@{ mode = 'dbx'; status = 'skipped_no_dll' }; continue }
      $activeDwg = $null
      $dllFwd = $dll.Replace('\', '/')
      $scrLines = @('FILEDIA', '0', 'CMDECHO', '0') + (Get-TrustedLoadLines (Split-Path -Parent $dll) @('NETLOAD', "`"$dllFwd`"")) + @('ARIADNE_DWG_DBX_EXTRACT', 'QUIT', 'Y', '')
      $envVars = @{ ARIADNE_DWG_DBX_IN = $sourceDwg; ARIADNE_DWG_GEOM_OUT = $modeOut }
    }
    elseif ($mode -eq 'autolisp') {
      $scrLines = Get-AutoLispExtractScr -StageRoot $runOut
      $envVars = @{ SDK_DWG_EXTRACT_OUT = $modeOut }
    }

    $scrLines | Set-Content -LiteralPath $scrPath -Encoding Unicode
    $r = Invoke-AccoreScr -Engine $engine -StagedDwg $activeDwg -ScrPath $scrPath -DwgDir $runOut -RunOut $runOut -EnvVars $envVars -Tag $mode -ReadOnly

    $modeOutWin = $modeOut.Replace('/', '\')
    $extract = $null
    $ok = $false
    if (Test-Path -LiteralPath $modeOutWin) {
      try {
        $extract = Get-Content -LiteralPath $modeOutWin -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($extract -and ("$($extract.status)" -ne 'error')) { $ok = $true }
      } catch { $ok = $false }
    }
    $attempts += [ordered]@{ mode = $mode; exit = $r.ExitCode; extract_json = $modeOutWin; ok = $ok; stdout_tail = $r.StdoutTail }
    if ($ok) {
      $final = [ordered]@{ engine = $mode; extract = $extract; extract_json = $modeOutWin; hygiene = $r.Hygiene }
      break
    }
  }

  if ($null -eq $final) {
    return [ordered]@{
      engine_exit_code = -3
      engine_output    = [ordered]@{ status = 'all_engines_failed'; mode = $ExtractMode; input = $sourceDwg; attempts = $attempts }
    }
  }
  # Inline only a compact summary; the FULL extract (potentially tens of thousands of
  # entities) stays in extract_json so the router's return payload never blows up an
  # agent's context. Read extract_json when the entity-level detail is actually needed.
  $summary = $null
  if ($final.extract) {
    if ($null -ne $final.extract.summary) { $summary = $final.extract.summary }
    else { $summary = [ordered]@{ modelspace_count = $final.extract.modelspace_count; entities_by_type = $final.extract.entities_by_type } }
  }
  [ordered]@{
    engine_exit_code = 0
    engine_output    = [ordered]@{
      status          = 'ok'
      mode            = $ExtractMode
      winning_engine  = $final.engine
      engine          = $engine
      extractor_dll   = $(if (@('arx', 'dbx') -contains $final.engine) { $dll } else { $null })
      input           = $sourceDwg
      extract_json    = $final.extract_json
      extract_summary = $summary
      attempts        = $attempts
      process_hygiene = $final.hygiene
    }
  }
}

# ---- main ----
try {
  $capabilities = Read-JsonFile -Path $ConfigPath

  switch ($Action) {
  'status' {
    $status = Get-Status -Capabilities $capabilities -ProbeNativeModules $true
    Write-Json -Payload $status -Path $LatestStatusPath
  }
  'select' {
    $status = Get-Status -Capabilities $capabilities
    $selection = Select-Route -Capabilities $capabilities -Status $status -Intent $Intent -Route $Route
    Write-Json -Payload ([ordered]@{
      timestamp   = (Get-Date).ToString('o')
      schema      = 'ariadne.autocad_router_selection.v2'
      status      = 'PASS'
      selection   = $selection
      status_path = $LatestStatusPath
    })
  }
  'run' {
    $status = Get-RunStatus -Capabilities $capabilities -Intent $Intent -Route $Route
    $selection = Select-Route -Capabilities $capabilities -Status $status -Intent $Intent -Route $Route
    if (-not $selection.available) {
      Write-Json -Payload ([ordered]@{
        timestamp = (Get-Date).ToString('o')
        schema    = 'ariadne.autocad_router_run.v2'
        status    = 'UNAVAILABLE'
        selection = $selection
        detail    = "Selected route '$($selection.selected_route)' is not available on this machine; refusing to fake a run."
      })
      break
    }
    $sel = $selection.selected_route
  if ($sel -eq 'dwg_truth_autocad') {
    $effectiveWriteMode = Get-EffectiveDwgWriteMode
    $hasJob = (-not [string]::IsNullOrWhiteSpace($JobPath) -or -not [string]::IsNullOrWhiteSpace($Operation))
    # Host-eligibility comes from the registry (handler.execution_host_class), not from
    # write_mode: 'live_edit' is a persistence signal (dwg_persisted / _QSAVE) that
    # Invoke-CadJobRoute's own headless Core Console path already honors. Only an
    # operation the registry marks 'full_autocad'-only (or an explicit -HostMode
    # full_autocad override) is routed to the attended COM-attach branch. See build_log.md
    # Lane G (root cause) / Lane I (fix).
    $jobRequiresAttendedHost = $false
    $refusal = $null
    if ($hasJob) {
      $refusal = Get-CadJobRefusal
    }
    if ($hasJob -and -not $refusal) {
      $jobOpId = if (-not [string]::IsNullOrWhiteSpace($Operation)) {
        $Operation
      }
      elseif (Test-Path -LiteralPath $JobPath) {
        Get-CadJobOperation -Path $JobPath
      }
      else {
        $null
      }
      $jobRequiresAttendedHost = Test-CadJobRequiresAttendedHost -OperationName $jobOpId
    }
    if ($refusal) {
      $exec = $refusal
    }
    elseif (
      ($HostMode -eq 'full_autocad' -or $jobRequiresAttendedHost) -and $hasJob
    ) {
      $stamp = (Get-Date -Format 'yyyyMMdd_HHmmssfff') + '_p' + $PID + '_' + (Get-Random -Maximum 9999).ToString('D4')  # collision-proof: second-granularity stamps let CONCURRENT pipelines claim the SAME staging dir (measured: R4j b149 ran on a foreign 37KB drawing staged by another process in the same second)
      $runOut = Join-Path $RunsDir "dwg_truth_autocad_full_job_$stamp"
      New-Item -ItemType Directory -Force -Path $runOut | Out-Null
      $exec = Invoke-FullAutoCadCadJob -RunOut $runOut
    }
    elseif ($hasJob) {
      $exec = Invoke-CadJobRoute -Capabilities $capabilities
    }
      elseif ($HostMode -eq 'full_autocad' -or $effectiveWriteMode -eq 'live_edit') {
        $stamp = (Get-Date -Format 'yyyyMMdd_HHmmssfff') + '_p' + $PID + '_' + (Get-Random -Maximum 9999).ToString('D4')  # collision-proof: second-granularity stamps let CONCURRENT pipelines claim the SAME staging dir (measured: R4j b149 ran on a foreign 37KB drawing staged by another process in the same second)
        $runOut = Join-Path $RunsDir "dwg_truth_autocad_live_edit_$stamp"
        New-Item -ItemType Directory -Force -Path $runOut | Out-Null
        $exec = Invoke-FullAutoCadScript -RunOut $runOut
      }
      elseif ($effectiveWriteMode -eq 'write_original') {
        $exec = Invoke-DwgWriteOriginalScript -Capabilities $capabilities
      }
      else {
        $exec = Invoke-AutoCadRoute -Capabilities $capabilities
      }
    }
    else {
      $exec = Invoke-PythonRoute -RouteId $sel
    }
    Write-Json -Payload ([ordered]@{
      timestamp     = (Get-Date).ToString('o')
      schema        = 'ariadne.autocad_router_run.v2'
      status        = if ($exec.engine_exit_code -eq 0) { 'PASS' } else { 'ROUTE_NONZERO' }
      selection     = $selection
      executed_route = $sel
      execution     = $exec
    })
  }
  'run-native-batch' {
    $batch = Invoke-CadNativeBatchRoute -Capabilities $capabilities
    Write-Json -Payload $batch
  }
  'run-native-write-batch' {
    $batch = Invoke-CadNativeWriteBatchRoute -Capabilities $capabilities -TimeoutMs $BatchTimeoutMs
    Write-Json -Payload $batch
  }
  'explain' {
    if (-not [string]::IsNullOrWhiteSpace($Operation)) {
      $registryPath = Join-Path $RouterHome 'config\operations.v2.json'
      $registry = Read-JsonFile -Path $registryPath
      $record = @($registry.operations | Where-Object {
        "$($_.id)" -eq $Operation -or "$($_.operation)" -eq $Operation
      }) | Select-Object -First 1
      if ($null -eq $record) {
        Write-Json -Payload ([ordered]@{
          timestamp = (Get-Date).ToString('o')
          schema = 'ariadne.autocad_router_operation_explain.v1'
          status = 'NOT_FOUND'
          operation = $Operation
          registry_path = $registryPath
          reason = "Operation '$Operation' is not present in config\operations.v2.json."
        })
        break
      }
      Write-Json -Payload ([ordered]@{
        timestamp = (Get-Date).ToString('o')
        schema = 'ariadne.autocad_router_operation_explain.v1'
        status = 'PASS'
        operation = $Operation
        registry_operation_status = "$($record.status)"
        registry_path = $registryPath
        record = $record
      })
      break
    }
    $status = Get-Status -Capabilities $capabilities
    $selection = Select-Route -Capabilities $capabilities -Status $status -Intent $Intent -Route $Route
    Write-Json -Payload ([ordered]@{
      timestamp    = (Get-Date).ToString('o')
      schema       = 'ariadne.autocad_router_explain.v2'
      status       = 'PASS'
      selection    = $selection
      capabilities = $capabilities.routes
    })
  }
  }
} finally {
  Close-NativeDeploymentLease $script:NativeDeploymentLease
}
