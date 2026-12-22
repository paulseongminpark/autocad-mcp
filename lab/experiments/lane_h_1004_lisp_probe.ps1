param(
  [string]$RouterHome = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
)

$ErrorActionPreference = 'Stop'
$env:PYTHONUTF8 = '1'

$Fixture = Join-Path $RouterHome 'tests\fixtures\native_sample.dwg'
$ExpectedSha = 'eac5d4b13d67d89106e503321412539df7b39b8a7f4e44c033448e9295fe3f76'
$Stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
$RunOut = Join-Path $RouterHome ("runs\lane_h_1004_lisp_probe_{0}" -f $Stamp)
New-Item -ItemType Directory -Force -Path $RunOut | Out-Null

function Get-Sha256Hex {
  param([string]$Path)
  (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLower()
}

if (-not (Test-Path -LiteralPath $Fixture)) {
  throw "Fixture missing: $Fixture"
}
$shaBefore = Get-Sha256Hex -Path $Fixture
if ($shaBefore -ne $ExpectedSha) {
  throw "Fixture sha256 mismatch BEFORE any work: got $shaBefore expected $ExpectedSha -- refusing to proceed."
}

function Resolve-AcadEngine {
  if ($env:AUTOCAD_MCP_AUTOCAD) {
    $given = Join-Path $env:AUTOCAD_MCP_AUTOCAD 'accoreconsole.exe'
    if (Test-Path -LiteralPath $given) { return $given }
  }
  $bases = @($env:ProgramW6432, ${env:ProgramFiles}, 'C:\Program Files') |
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
  throw 'accoreconsole.exe not found on this machine.'
}

$Engine = Resolve-AcadEngine
Write-Host "engine: $Engine"

function Invoke-Accore {
  param([string]$StagedDwg, [string]$ScrPath, [string]$Tag, [string]$RunDir, [int]$TimeoutMs = 90000)
  $stdoutFile = Join-Path $RunDir ("{0}_stdout.txt" -f $Tag)
  $stderrFile = Join-Path $RunDir ("{0}_stderr.txt" -f $Tag)
  $dwgDir = Split-Path -Parent $StagedDwg
  $p = Start-Process -FilePath $Engine -ArgumentList @('/i', $StagedDwg, '/s', $ScrPath) `
    -WorkingDirectory $dwgDir -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput $stdoutFile -RedirectStandardError $stderrFile
  $exited = $p.WaitForExit($TimeoutMs)
  if (-not $exited) {
    try { $p.Kill() } catch {}
    return [ordered]@{ ExitCode = -2; Stdout = 'TIMEOUT'; Stderr = '' }
  }
  $stdout = if (Test-Path -LiteralPath $stdoutFile) { Get-Content -LiteralPath $stdoutFile -Raw -ErrorAction SilentlyContinue } else { '' }
  $stderr = if (Test-Path -LiteralPath $stderrFile) { Get-Content -LiteralPath $stderrFile -Raw -ErrorAction SilentlyContinue } else { '' }
  [ordered]@{ ExitCode = $p.ExitCode; Stdout = $stdout; Stderr = $stderr }
}

function Get-Tail {
  param([string]$Text, [int]$N = 10)
  if (-not $Text) { return '' }
  ($Text -split "`r?`n" | Where-Object { $_.Trim() -ne '' } | Select-Object -Last $N) -join ' | '
}

function Invoke-Stage {
  param([string]$StageName, [string]$Xdata1004LispForm, [string]$RunDir)

  $stageDir = Join-Path $RunDir $StageName
  New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
  $stagedDwg = Join-Path $stageDir 'input.dwg'
  Copy-Item -LiteralPath $Fixture -Destination $stagedDwg -Force
  Set-ItemProperty -LiteralPath $stagedDwg -Name IsReadOnly -Value $false

  $markerValue = "${StageName}_marker"
  $xdataTailForm = if ($Xdata1004LispForm) { " $Xdata1004LispForm" } else { '' }

  $writeResultTxt = (Join-Path $stageDir 'write_result.txt').Replace('\', '/')
  $writeLsp = Join-Path $stageDir 'write_probe.lsp'
  $lispLines = @(
    '(defun c:LANEHWRITE (/ outfile e ed xdata res rb)',
    "  (setq outfile (open `"$writeResultTxt`" `"w`"))",
    '  (regapp "AUTOCAD_MCPLANEH")',
    '  (entmake (list (cons 0 "LINE") (cons 10 (list 0.0 0.0 0.0)) (cons 11 (list 10.0 0.0 0.0))))',
    '  (setq e (entlast))',
    '  (write-line (strcat "TARGET_HANDLE=" (cdr (assoc 5 (entget e)))) outfile)',
    '  (setq ed (entget e))',
    "  (setq xdata (list -3 (list `"AUTOCAD_MCPLANEH`" (cons 1000 `"$markerValue`")$xdataTailForm)))",
    '  (setq res (vl-catch-all-apply (function entmod) (list (append ed (list xdata)))))',
    '  (if (vl-catch-all-error-p res)',
    '    (write-line (strcat "ENTMOD_ERROR=" (vl-catch-all-error-message res)) outfile)',
    '    (write-line (strcat "ENTMOD_RESULT=" (if res "SUCCESS" "NIL_REJECTED")) outfile)',
    '  )',
    '  (setq rb (vl-catch-all-apply (function entget) (list e (list "AUTOCAD_MCPLANEH"))))',
    '  (if (vl-catch-all-error-p rb)',
    '    (write-line (strcat "INSESSION_READBACK_ERROR=" (vl-catch-all-error-message rb)) outfile)',
    '    (write-line (strcat "INSESSION_READBACK=" (vl-prin1-to-string rb)) outfile)',
    '  )',
    '  (close outfile)',
    '  (princ)',
    ')',
    '(princ)'
  )
  $lispLines | Set-Content -LiteralPath $writeLsp -Encoding ASCII
  $writeLspFwd = $writeLsp.Replace('\', '/')
  $writeScr = Join-Path $stageDir 'write.scr'
  @(
    '(vl-load-com)', '(setvar "SECURELOAD" 0)', '(setvar "FILEDIA" 0)', '(setvar "CMDECHO" 0)',
    "(load `"$writeLspFwd`")", 'LANEHWRITE', '_QSAVE', 'QUIT', ''
  ) | Set-Content -LiteralPath $writeScr -Encoding ASCII

  $writeRun = Invoke-Accore -StagedDwg $stagedDwg -ScrPath $writeScr -Tag 'write' -RunDir $stageDir
  $writeResultPath = Join-Path $stageDir 'write_result.txt'
  $writeResultParsed = if (Test-Path -LiteralPath $writeResultPath) { Get-Content -LiteralPath $writeResultPath -Raw -ErrorAction SilentlyContinue } else { $null }

  $handleMatch = if ($writeResultParsed) { [regex]::Match($writeResultParsed, 'TARGET_HANDLE=(\S+)') } else { $null }
  $targetHandle = if ($handleMatch -and $handleMatch.Success) { $handleMatch.Groups[1].Value } else { $null }

  $reopenRun = $null
  $reopenResultParsed = $null
  if ($targetHandle) {
    $reopenResultTxt = (Join-Path $stageDir 'reopen_result.txt').Replace('\', '/')
    $reopenLsp = Join-Path $stageDir 'reopen_probe.lsp'
    $reopenLines = @(
      '(defun c:LANEHREOPEN (/ outfile e rb)',
      "  (setq outfile (open `"$reopenResultTxt`" `"w`"))",
      "  (setq e (handent `"$targetHandle`"))",
      '  (if (null e)',
      '    (write-line "HANDENT_FAILED=entity not found by handle" outfile)',
      '    (progn',
      '      (setq rb (vl-catch-all-apply (function entget) (list e (list "AUTOCAD_MCPLANEH"))))',
      '      (if (vl-catch-all-error-p rb)',
      '        (write-line (strcat "REOPEN_READBACK_ERROR=" (vl-catch-all-error-message rb)) outfile)',
      '        (write-line (strcat "REOPEN_READBACK=" (vl-prin1-to-string rb)) outfile)',
      '      )',
      '    )',
      '  )',
      '  (close outfile)',
      '  (princ)',
      ')',
      '(princ)'
    )
    $reopenLines | Set-Content -LiteralPath $reopenLsp -Encoding ASCII
    $reopenLspFwd = $reopenLsp.Replace('\', '/')
    $reopenScr = Join-Path $stageDir 'reopen.scr'
    @(
      '(vl-load-com)', '(setvar "SECURELOAD" 0)', '(setvar "FILEDIA" 0)', '(setvar "CMDECHO" 0)',
      "(load `"$reopenLspFwd`")", 'LANEHREOPEN', 'QUIT', ''
    ) | Set-Content -LiteralPath $reopenScr -Encoding ASCII

    $reopenRun = Invoke-Accore -StagedDwg $stagedDwg -ScrPath $reopenScr -Tag 'reopen' -RunDir $stageDir
    $reopenResultPath = Join-Path $stageDir 'reopen_result.txt'
    $reopenResultParsed = if (Test-Path -LiteralPath $reopenResultPath) { Get-Content -LiteralPath $reopenResultPath -Raw -ErrorAction SilentlyContinue } else { $null }
  }

  [ordered]@{
    stage              = $StageName
    target_handle      = $targetHandle
    write_exit_code    = $writeRun.ExitCode
    write_stdout_tail  = Get-Tail -Text $writeRun.Stdout
    write_stderr_tail  = Get-Tail -Text $writeRun.Stderr
    write_result       = $writeResultParsed
    reopen_exit_code   = if ($reopenRun) { $reopenRun.ExitCode } else { $null }
    reopen_stdout_tail = if ($reopenRun) { Get-Tail -Text $reopenRun.Stdout } else { $null }
    reopen_stderr_tail = if ($reopenRun) { Get-Tail -Text $reopenRun.Stderr } else { $null }
    reopen_result      = $reopenResultParsed
  }
}

$results = @()
$results += Invoke-Stage -StageName 'stageA_string1004' -Xdata1004LispForm '(cons 1004 "Hello")' -RunDir $RunOut
$results += Invoke-Stage -StageName 'stageB_listint1004' -Xdata1004LispForm '(cons 1004 (list 72 101 108 108 111))' -RunDir $RunOut
$results += Invoke-Stage -StageName 'stageC_control_1000' -Xdata1004LispForm '' -RunDir $RunOut

$shaAfter = Get-Sha256Hex -Path $Fixture
$summary = [ordered]@{
  schema                = 'autocad_mcp.lane_h_1004_lisp_probe.v1'
  fixture               = $Fixture
  fixture_sha256_before = $shaBefore
  fixture_sha256_after  = $shaAfter
  fixture_unchanged     = ($shaBefore -eq $shaAfter)
  engine                = $Engine
  run_dir               = $RunOut
  stages                = $results
}
$summaryPath = Join-Path $RunOut 'summary.json'
$summary | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $summaryPath -Encoding UTF8
Write-Host "=== SUMMARY ($summaryPath) ==="
$summary | ConvertTo-Json -Depth 10 | Write-Host
