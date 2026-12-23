<#
  매일 04:45에 deploy\backup.ps1을 돌리는 예약 작업을 등록한다. 등록 전후로 한 번씩 실행해 결과를 확인한다.
  관리자 PowerShell에서 실행한다. 다시 실행하면 기존 작업을 바꾼다.
  (수·토 03:22 PC 재부팅과 04:30 penna 백업을 피한 시각. PC가 꺼져 있었으면 켜진 뒤에 실행한다.)
#>
param([string]$TaskName = 'gameshot-backup', [string]$At = '04:45')

$ErrorActionPreference = 'Stop'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw '관리자 PowerShell에서 실행해야 합니다.'
}
$script = Join-Path $PSScriptRoot 'backup.ps1'

# 처음에는 직접 실행한다. 이때 백업 폴더가 만들어지면서 지금 사용자에게도 읽기 권한이 생긴다
Write-Host '백업 한 번 실행하는 중...' -ForegroundColor Cyan
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script
if ($LASTEXITCODE -ne 0) { throw '백업이 실패해서 예약 작업을 등록하지 않았습니다. 위 메시지를 확인하세요.' }

# 로그인한 사람이 없어도 돌도록 SYSTEM으로 실행한다
$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$script`""
$trigger = New-ScheduledTaskTrigger -Daily -At $At
$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Hours 1)
$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Force | Out-Null
Write-Host "예약 작업 $TaskName 등록 (매일 $At)" -ForegroundColor Green

Write-Host '예약 작업으로도 되는지 확인하는 중...' -ForegroundColor Cyan
$started = Get-Date
Start-ScheduledTask -TaskName $TaskName
$info = $null
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Seconds 2
    $info = Get-ScheduledTaskInfo -TaskName $TaskName
    # 267009 = 실행 중, 267011 = 아직 실행 안 함
    if ($info.LastTaskResult -notin 267009, 267011 -and $info.LastRunTime -ge $started.AddSeconds(-5)) { break }
}
Get-Content 'G:\gameshot_app\data\logs\backup.log' -Encoding UTF8 -Tail 4 -ErrorAction SilentlyContinue
if ($info.LastTaskResult -ne 0) { throw "백업이 정상으로 끝나지 않았습니다 (결과 $($info.LastTaskResult)). 위 로그를 확인하세요." }
Write-Host '백업 성공' -ForegroundColor Green
