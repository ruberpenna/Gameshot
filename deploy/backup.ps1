<#
  GameShot 백업: DB + 운영 데이터(업로드 이미지·로그인 키·설정). 작업 스케줄러가 매일 실행한다 (register-backup-task.ps1).

  직접 실행: powershell -ExecutionPolicy Bypass -File G:\gameshot\deploy\backup.ps1
  복원: deploy\restore.ps1, 자세한 순서는 deploy\README.md
  회원 정보와 비밀값이 들어 있으니 백업 폴더를 공유하거나 클라우드에 올리지 않는다.
#>
param(
    [string]$Root = 'G:\gameshot_app',
    [string]$BackupDir = 'G:\gameshot_backups',
    # 두 번째 사본 (다른 디스크). 비우면 생략
    [string]$MirrorDir = 'D:\gameshot_backups',
    # 이보다 오래된 DB 백업은 지운다 (최신 7개는 항상 남김)
    [int]$KeepDays = 30
)

$ErrorActionPreference = 'Stop'
$appDir = Join-Path $Root 'app'
$dataDir = Join-Path $Root 'data'
$logFile = Join-Path $dataDir 'logs\backup.log'

function Write-Log([string]$msg) {
    $line = '{0} {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $msg
    Add-Content -Path $logFile -Value $line -Encoding UTF8
    Write-Output $line
}

function Initialize-Folder([string]$dir) {
    if (Test-Path $dir) { return }
    New-Item -ItemType Directory -Force $dir | Out-Null
    # 지금 사용자·SYSTEM·관리자만 읽게 한다 (S-1-5-18 = SYSTEM, S-1-5-32-544 = Administrators)
    $me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    icacls $dir /inheritance:r /grant:r "*${me}:(OI)(CI)F" '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "폴더 권한 설정 실패: $dir" }
}

function Copy-Folder([string]$from, [string]$to) {
    # 바뀐 파일만 복사하고, 원본에서 지운 파일도 백업에는 남긴다
    robocopy $from $to /E /XO /R:2 /W:5 /NP /NFL /NDL /NJH /NJS | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "복사 실패 (robocopy $LASTEXITCODE): $from" }
}

function Remove-OldBackup([string]$dir) {
    Get-ChildItem $dir -Filter 'gameshot_*.zip' | Sort-Object Name -Descending | Select-Object -Skip 7 |
        Where-Object { $_.LastWriteTime -lt (Get-Date).AddDays(-$KeepDays) } |
        ForEach-Object { Remove-Item $_.FullName -Force; Write-Log "오래된 백업 삭제: $($_.FullName)" }
}

try {
    Initialize-Folder $BackupDir
    $dbDir = Join-Path $BackupDir 'db'
    $filesDir = Join-Path $BackupDir 'data'
    New-Item -ItemType Directory -Force $dbDir, $filesDir | Out-Null

    # 1. DB (앱이 읽어서 zip으로 저장하고, 다시 열어 행 수까지 검사한다)
    $dump = Join-Path $dbDir ('gameshot_{0}.zip' -f (Get-Date -Format 'yyyyMMdd_HHmmss'))
    $env:GAMESHOT_CONFIG = Join-Path $dataDir 'config.json'
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    # 옛 버전 앱은 backup-db를 몰라서 웹 서버로 떠 버린다
    $dll = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes((Join-Path $appDir 'GameShot.Web.dll')))
    if (-not $dll.Contains('DatabaseBackup')) { throw '운영 앱에 백업 기능이 없습니다. deploy\update.ps1을 먼저 실행하세요.' }
    Push-Location $appDir
    try {
        $output = & (Join-Path $appDir 'GameShot.Web.exe') backup-db $dump
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path $dump)) { throw "(exit $LASTEXITCODE) $($output | Select-Object -Last 1)" }
    } finally {
        Pop-Location
    }
    Write-Log "DB $($output | Select-Object -Last 1) -> $dump ($([math]::Ceiling((Get-Item $dump).Length / 1KB)) KB)"

    # 2. 운영 데이터 (로그·메일 파일은 빼고)
    foreach ($part in 'uploads', 'keys') {
        $source = Join-Path $dataDir $part
        if (Test-Path $source) { Copy-Folder $source (Join-Path $filesDir $part) }
    }
    Copy-Item (Join-Path $dataDir 'config.json') $filesDir -Force
    Write-Log "운영 데이터 복사: $filesDir"

    # 3. 오래된 백업 정리 (새 백업이 성공했을 때만 여기까지 온다)
    Remove-OldBackup $dbDir
}
catch {
    Write-Log "백업 실패: $_"
    exit 1
}

# 4. 두 번째 사본
if ($MirrorDir) {
    try {
        Initialize-Folder $MirrorDir
        Copy-Folder $BackupDir $MirrorDir
        Remove-OldBackup (Join-Path $MirrorDir 'db')
        Write-Log "두 번째 사본: $MirrorDir"
    }
    catch {
        Write-Log "두 번째 사본 실패 (첫 번째 백업은 정상): $_"
        exit 2
    }
}
exit 0
