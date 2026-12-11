#Requires -Version 5.1
<#
  单文件发布（CI 与本地共用）。
  - Release 配置下不产 PDB：DebugType=None + DebugSymbols=false（与 Directory.Build.props 一致，这里再钉一次）
  - ReadyToRun 偶尔会因为 crossgen2 写 obj\...\R2R 失败（文件被占）而报 NETSDK1096；
    这里做最多 N 次重试：先 shutdown 构建服务器、清掉 R2R 目录再重来。
  用法：pwsh -NoProfile -File scripts/publish.ps1 [-Version 0.1.8] [-Output Gui\publish]
#>
param(
  [string]$Configuration = 'Release',
  [string]$Runtime = 'win-x64',
  [string]$Version = '',
  [string]$Output = 'Gui/publish',
  [int]$Attempts = 3
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$proj = 'Gui/FolderArchiver.Gui.csproj'
$outAbs = Join-Path $root $Output
$exe = Join-Path $outAbs 'FolderArchiver.exe'

$argsList = @(
  'publish', $proj, '-c', $Configuration, '-r', $Runtime, '--self-contained', 'true', '--nologo',
  '-p:PublishSingleFile=true',
  '-p:IncludeNativeLibrariesForSelfExtract=true',
  '-p:EnableCompressionInSingleFile=true',
  '-p:DebugType=None',
  '-p:DebugSymbols=false',
  '-p:AllowedReferenceRelatedFileExtensions=none',
  '-o', $Output
)
if ($Version) { $argsList += ('-p:Version=' + $Version) }

$ok = $false
for ($i = 1; $i -le $Attempts; $i++) {
  Write-Host ('== publish 第 ' + $i + ' 次') -ForegroundColor Cyan
  Remove-Item $outAbs -Recurse -Force -ErrorAction SilentlyContinue
  if ($i -gt 1) {
    # 上一轮可能是 crossgen2 占着 R2R 中间产物：清构建服务器 + 删中间目录
    dotnet build-server shutdown 2>&1 | Out-Null
    Remove-Item (Join-Path $root 'Gui/obj') -Recurse -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
  }
  $log = Join-Path ([IO.Path]::GetTempPath()) ('fa-publish-' + $i + '.log')
  & dotnet @argsList 2>&1 | Tee-Object -FilePath $log | Out-Host
  if ($LASTEXITCODE -eq 0 -and (Test-Path $exe)) { $ok = $true; break }
  Write-Host '   发布失败，尾部日志：' -ForegroundColor Yellow
  Get-Content $log -Tail 8 | ForEach-Object { Write-Host ('     ' + $_) }
}

if (-not $ok) { Write-Host 'PUBLISH FAILED' -ForegroundColor Red; exit 1 }

# CLI 单独发布一个控制台程序（GUI 不再承载任何命令行入口，永不会弹窗）
$cliArgs = @(
  'publish', (Join-Path $root 'Cli/FolderArchiver.Cli.csproj'), '-c', $Configuration, '-r', $Runtime,
  '--self-contained', 'true', '--nologo',
  '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true',
  '-p:DebugType=None', '-p:DebugSymbols=false', '-p:AllowedReferenceRelatedFileExtensions=none',
  '-o', $Output
)
if ($Version) { $cliArgs += ('-p:Version=' + $Version) }
Write-Host '== publish CLI' -ForegroundColor Cyan
& dotnet @cliArgs 2>&1 | Out-Host
if ($LASTEXITCODE -ne 0 -or -not (Test-Path (Join-Path $Output 'FolderArchiver.Cli.exe'))) {
  Write-Host 'PUBLISH FAILED（CLI）' -ForegroundColor Red; exit 1
}

# 产物体检：必须有 exe、必须有 bin\tar.exe / bin\zstd.exe、不能有 pdb
$fail = 0
if (-not (Test-Path $exe)) { Write-Host '  缺 FolderArchiver.exe' -ForegroundColor Red; $fail++ }
foreach ($f in @('tar.exe', 'zstd.exe')) {
  $p = Join-Path (Join-Path $outAbs 'bin') $f
  if (-not (Test-Path $p)) { Write-Host ('  缺 bin\' + $f) -ForegroundColor Red; $fail++ }
  elseif ((Get-Item $p).Length -lt 20000) { Write-Host ('  bin\' + $f + ' 体积异常') -ForegroundColor Red; $fail++ }
}
$pdbs = @(Get-ChildItem $outAbs -Recurse -Filter '*.pdb' -ErrorAction SilentlyContinue)
if ($pdbs.Count -gt 0) {
  Write-Host ('  发布目录里还有 ' + $pdbs.Count + ' 个 pdb') -ForegroundColor Red
  $pdbs | ForEach-Object { Write-Host ('    ' + $_.Name) }
  $fail++
}
if ($fail -gt 0) { Write-Host 'PUBLISH CHECK FAILED' -ForegroundColor Red; exit 1 }

$info = Get-Item $exe
Write-Host ''
Write-Host ('PUBLISH OK  ' + [math]::Round($info.Length / 1MB, 2) + ' MB  v' + $info.VersionInfo.FileVersion + '  ->  ' + $outAbs) -ForegroundColor Green
Get-ChildItem $outAbs -Recurse -File | ForEach-Object { Write-Host ('  ' + $_.FullName.Replace($outAbs, '.') + '  ' + [math]::Round($_.Length / 1KB, 1) + ' KB') }
exit 0
