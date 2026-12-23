<#
  백업한 DB를 빈 DB에 되살린다. 이미 쓰고 있는 DB면 앱이 거부한다. 준비 순서는 deploy\README.md.

  복원 연습 (운영은 그대로):
    powershell -ExecutionPolicy Bypass -File deploy\restore.ps1 -Database GameShot_Restore
  실제 복구 (서비스를 멈춘 뒤):
    powershell -ExecutionPolicy Bypass -File deploy\restore.ps1 -Database GameShot
#>
param(
    [Parameter(Mandatory)][string]$Database,
    # 비우면 가장 최근 백업
    [string]$File,
    [string]$Root = 'G:\gameshot_app',
    [string]$BackupDir = 'G:\gameshot_backups',
    [string]$ServiceName = 'gameshot'
)

$ErrorActionPreference = 'Stop'
if (-not $File) {
    $File = Get-ChildItem (Join-Path $BackupDir 'db') -Filter 'gameshot_*.zip' | Sort-Object Name -Descending |
        Select-Object -First 1 -ExpandProperty FullName
}
if (-not $File -or -not (Test-Path $File)) { throw '백업 파일을 찾을 수 없습니다.' }
$File = (Resolve-Path $File).Path

$config = [IO.File]::ReadAllText((Join-Path $Root 'data\config.json')) | ConvertFrom-Json
$cs = New-Object System.Data.Common.DbConnectionStringBuilder
$cs.set_ConnectionString($config.ConnectionStrings.DefaultConnection)
if ($cs['Database'] -eq $Database -and (Get-Service $ServiceName -ErrorAction SilentlyContinue).Status -eq 'Running') {
    throw "운영 DB에 복원하려면 먼저 서비스를 멈추세요 (관리자: Stop-Service $ServiceName)."
}
$cs['Database'] = $Database

Write-Host "$File`n  -> DB [$Database]" -ForegroundColor Cyan
$appDir = Join-Path $Root 'app'
$env:GAMESHOT_CONFIG = ''
$env:ASPNETCORE_ENVIRONMENT = 'Production'
$env:ConnectionStrings__DefaultConnection = $cs.ConnectionString
Push-Location $appDir
try {
    & (Join-Path $appDir 'GameShot.Web.exe') restore-db $File
    if ($LASTEXITCODE -ne 0) { throw "복원하지 못했습니다 (exit $LASTEXITCODE)." }
} finally {
    Pop-Location
    Remove-Item Env:ConnectionStrings__DefaultConnection, Env:GAMESHOT_CONFIG -ErrorAction SilentlyContinue
}
