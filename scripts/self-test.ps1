#Requires -Version 5.1
<#
  FolderArchiver 自测：CI 与本地共用（PowerShell 5.1 与 7 都能跑）。
  覆盖：构建 -> numtest -> 单流/流水/公平/分卷 归档 -> 解包哈希比对 -> tar -tf / zstd -t -> 基准 -> showconfig
  用法：pwsh -NoProfile -File scripts/self-test.ps1 [-Configuration Release] [-SkipBuild]
#>
param(
  [string]$Configuration = 'Release',
  [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fail = 0

function Step([string]$name) { Write-Host ''; Write-Host ('== ' + $name) -ForegroundColor Cyan }
function Ok([string]$msg)   { Write-Host ('   PASS  ' + $msg) -ForegroundColor Green }
function Bad([string]$msg)  { Write-Host ('   FAIL  ' + $msg) -ForegroundColor Red; $script:fail++ }

function Run([string]$exe, [string[]]$argv) {
  $psi = New-Object System.Diagnostics.ProcessStartInfo
  $psi.FileName = $exe
  foreach ($a in $argv) { $psi.ArgumentList.Add($a) }
  $psi.UseShellExecute = $false
  $psi.RedirectStandardOutput = $true
  $psi.RedirectStandardError = $true
  $p = [System.Diagnostics.Process]::Start($psi)
  $so = $p.StandardOutput.ReadToEnd()
  $se = $p.StandardError.ReadToEnd()
  $p.WaitForExit()
  return [pscustomobject]@{ Code = $p.ExitCode; Out = $so; Err = $se }
}

function HashList([string]$dir) {
  Get-ChildItem $dir -Recurse -File | Sort-Object FullName | Get-FileHash -Algorithm SHA256 | ForEach-Object { $_.Hash }
}

# ---------- 构建 ----------
$proj = Join-Path $root 'Gui\FolderArchiver.Gui.csproj'
# 有无 RID 的构建输出目录都接受：发布（-r win-x64）会把产物放到 ...\win-x64\ 下
$outCandidates = @(
  (Join-Path $root ('Gui\bin\' + $Configuration + '\net11.0-windows\win-x64')),
  (Join-Path $root ('Gui\bin\' + $Configuration + '\net11.0-windows'))
)
$outDir = $outCandidates | Where-Object { Test-Path (Join-Path $_ 'FolderArchiver.exe') } | Select-Object -First 1
$exe = if ($outDir) { Join-Path $outDir 'FolderArchiver.exe' } else { Join-Path $outCandidates[-1] 'FolderArchiver.exe' }

if (-not $SkipBuild) {
  Step ('build (' + $Configuration + ')')
  $r = Run 'dotnet' @('build', $proj, '-c', $Configuration, '--nologo')
  if ($r.Code -ne 0) { Bad ('dotnet build 失败' + [Environment]::NewLine + $r.Out + $r.Err); exit 1 }
  Ok 'dotnet build'
}
if (-not (Test-Path $exe)) { Bad ('找不到 ' + $exe); exit 1 }
$tar  = Join-Path $outDir 'bin\tar.exe'
$zstd = Join-Path $outDir 'bin\zstd.exe'
if (-not (Test-Path $tar))  { Bad '缺少 bin\tar.exe（Gui\assets 没被复制）'; exit 1 }
if (-not (Test-Path $zstd)) { Bad '缺少 bin\zstd.exe'; exit 1 }

$work = Join-Path ([IO.Path]::GetTempPath()) ('fa-selftest-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $work -Force | Out-Null

try {
  Step 'cli numtest'
  $r = Run $exe @('--cli', 'numtest')
  if ($r.Out -match 'PASS' -and $r.Out -notmatch 'FAIL') { Ok 'numtest 全 PASS' } else { Bad ('numtest: ' + $r.Out) }

  Step 'fixtures'
  $tree = Join-Path $work 'tree'
  New-Item -ItemType Directory (Join-Path $tree 'sub\deep') -Force | Out-Null
  New-Item -ItemType Directory (Join-Path $tree 'empty-dir') -Force | Out-Null
  $rnd = New-Object System.Random 12345
  for ($i = 0; $i -lt 300; $i++) {
    $bytes = New-Object byte[] (512 + ($i % 7) * 512)
    $rnd.NextBytes($bytes)
    [IO.File]::WriteAllBytes((Join-Path $tree ('sub\f' + $i + '.bin')), $bytes)
  }
  for ($i = 0; $i -lt 40; $i++) {
    Set-Content -Path (Join-Path $tree ('sub\deep\note' + $i + '.txt')) -Value (('line ' + $i) * 20) -Encoding UTF8
  }
  Set-Content -Path (Join-Path $tree '中文名.md') -Value '中文内容测试' -Encoding UTF8
  $srcFiles = @(Get-ChildItem $tree -Recurse -File).Count
  Ok ($srcFiles.ToString() + ' 个文件（含空目录与中文名）')

  $cases = @(
    @{ Name = 'auto';   Pack = 'auto';   Extra = @('--level', '-1') },
    @{ Name = 'single'; Pack = 'single'; Extra = @('--level', '3') },
    @{ Name = 'fair';   Pack = 'fair';   Extra = @('--level', '1', '--shards', '4') },
    @{ Name = 'vol';    Pack = 'auto';   Extra = @('--level', '3', '--vol-mb', '1') }
  )

  foreach ($c in $cases) {
    Step ('archive: ' + $c.Name)
    $dest = Join-Path $work ('arc-' + $c.Name)
    $argv = @('--cli', 'archive', '--src', $tree, '--dest', $dest) + $c.Extra + @('--pack', $c.Pack)
    $r = Run $exe $argv
    if ($r.Code -ne 0 -or $r.Out -notmatch '完成') { Bad ($c.Name + ' 归档失败: ' + $r.Out + $r.Err); continue }

    # 分卷时产物叫 xxx.tar.zst.001，按后缀匹配而不是只找 *.tar.zst
    $arc = Get-ChildItem $dest -File | Where-Object { $_.Name -match '\.tar\.zst(\.\d{3})?$' } | Sort-Object Name | Select-Object -First 1
    if (-not $arc) { Bad ($c.Name + ' 没产物'); continue }

    $t = Run $zstd @('-t', $arc.FullName)
    if ($t.Code -ne 0) { Bad ($c.Name + ' zstd -t 失败') } else { Ok ($c.Name + ' zstd -t') }

    $plain = Join-Path $work ('plain-' + $c.Name + '.tar')
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $zstd; $psi.ArgumentList.Add('-dc'); $psi.ArgumentList.Add($arc.FullName)
    $psi.RedirectStandardOutput = $true; $psi.UseShellExecute = $false
    $zc = [System.Diagnostics.Process]::Start($psi)
    $fsOut = [IO.File]::Create($plain); $zc.StandardOutput.BaseStream.CopyTo($fsOut); $fsOut.Close(); $zc.WaitForExit()
    $tl = Run $tar @('-tf', $plain)
    $entries = @($tl.Out -split '[\r\n]+' | Where-Object { $_.Trim() }).Count
    if ($entries -lt $srcFiles) { Bad ($c.Name + ' 条目 ' + $entries + ' < 源 ' + $srcFiles) } else { Ok ($c.Name + ' tar 条目 ' + $entries) }

    $x = Join-Path $work ('x-' + $c.Name)
    $r2 = Run $exe @('--cli', 'extract', '--arc', $arc.FullName, '--out', $x)
    if ($r2.Code -ne 0 -or $r2.Out -notmatch '完成') { Bad ($c.Name + ' 解包失败: ' + $r2.Out); continue }
    $diff = @(Compare-Object (HashList $tree) (HashList $x))
    if ($diff.Count -eq 0) { Ok ($c.Name + ' 解包哈希一致') } else { Bad ($c.Name + ' 哈希差异 ' + $diff.Count) }
    if (-not (Test-Path (Join-Path $x 'empty-dir'))) { Bad ($c.Name + ' 空目录丢了') } else { Ok ($c.Name + ' 空目录保留') }
  }

  Step 'cli benchmark'
  $r = Run $exe @('--cli', 'benchmark', '--src', $tree)
  if ($r.Out -match '已写入') { Ok 'benchmark 写盘' } else { Bad ('benchmark: ' + $r.Out) }

  Step 'cli showconfig'
  $r = Run $exe @('--cli', 'showconfig')
  if ($r.Code -eq 0 -and $r.Out -match 'toml') { Ok 'showconfig' } else { Bad ('showconfig: ' + $r.Out + $r.Err) }
}
finally {
  Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
if ($fail -gt 0) { Write-Host ('SELFTEST FAILED (' + $fail + ' 项)') -ForegroundColor Red; exit 1 }
Write-Host 'SELFTEST PASSED' -ForegroundColor Green
exit 0
