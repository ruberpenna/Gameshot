<#
  관리자 창 없이 배포할 수 있게 권한을 정리한다. 관리자 PowerShell에서 한 번만 실행한다.

  1) 지금 사용자에게 서비스 gameshot의 시작·중지 권한만 준다 (다른 서비스와 설정 변경 권한은 그대로)
  2) 운영 폴더(G:\gameshot_app)를 지금 사용자·SYSTEM·관리자만 고칠 수 있게 한다 (읽기는 그대로)

  서비스가 LocalSystem으로 돌기 때문에, 이 사용자로 실행되는 프로그램은 앱을 바꾸고 재시작해
  시스템 권한으로 코드를 돌릴 수 있게 된다. 그래도 되는 PC에서만 쓴다.

  예) powershell -ExecutionPolicy Bypass -File deploy\allow-deploy.ps1
      -Preview : 바꾸지 않고 무엇이 바뀌는지만 보여준다 (관리자 권한 필요 없음)
      -Undo    : 되돌린다
#>
param(
    [string]$Root = 'G:\gameshot_app',
    [string]$ServiceName = 'gameshot',
    [switch]$Preview,
    [switch]$Undo
)

$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$me = $identity.User
if (-not $Preview -and
    -not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw '권한을 바꾸는 작업이라 관리자 PowerShell에서 실행해야 합니다.'
}
if (-not (Test-Path (Join-Path $Root 'app'))) { throw "$Root 에 앱 폴더가 없습니다." }

# 서비스 권한: 지금 목록을 읽어 이 사용자의 항목만 바꾼다
$before = ((sc.exe sdshow $ServiceName) -join '').Trim()
if ($LASTEXITCODE -ne 0) { throw "서비스 $ServiceName 의 권한을 읽지 못했습니다." }
$sd = New-Object Security.AccessControl.RawSecurityDescriptor $before
$acl = $sd.DiscretionaryAcl
for ($i = $acl.Count - 1; $i -ge 0; $i--) {
    if ($acl[$i].SecurityIdentifier -eq $me) { $acl.RemoveAce($i) }
}
if (-not $Undo) {
    # 상태 보기(0x1, 0x4, 0x8, 0x80, 0x20000) + 시작(0x10) + 중지(0x20)
    $ace = New-Object Security.AccessControl.CommonAce 'None', 'AccessAllowed', 0x200BD, $me, $false, $null
    $acl.InsertAce($acl.Count, $ace)
}
$after = $sd.GetSddlForm('Access')

# 폴더 권한: 위 폴더(G:\)에서 물려받던 "모든 사용자 수정"을 끊는다. 하위 폴더에는 자동으로 퍼진다
if ($Undo) {
    $icacls = @($Root, '/reset')
} else {
    $icacls = @($Root, '/inheritance:r', '/grant:r',
        "*$($me.Value):(OI)(CI)M", '*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F', '*S-1-5-32-545:(OI)(CI)RX')
}

Write-Host "사용자      : $($identity.Name)"
Write-Host "서비스 권한 : $before"
Write-Host "         → : $after"
Write-Host "폴더 권한   : icacls $($icacls -join ' ')"
if ($Preview) { Write-Host '미리 보기라서 바꾸지 않았습니다.' -ForegroundColor Yellow; return }

sc.exe sdset $ServiceName $after | Out-Null
if ($LASTEXITCODE -ne 0) { throw "서비스 권한을 바꾸지 못했습니다 (sc $LASTEXITCODE)." }
icacls @icacls | Out-Null
if ($LASTEXITCODE -ne 0) { throw "폴더 권한을 바꾸지 못했습니다 (icacls $LASTEXITCODE). 서비스 권한은 바뀐 상태입니다." }

if ($Undo) {
    Write-Host '되돌렸습니다. 이제 배포는 관리자 PowerShell에서 합니다.' -ForegroundColor Green
} else {
    Write-Host '완료. 이제 관리자 창이 아니어도 deploy\update.ps1을 실행할 수 있습니다.' -ForegroundColor Green
}
