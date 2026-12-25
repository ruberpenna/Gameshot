<#
  IGDB(게임 정보 가져오기) 접속 키를 user-secrets(개발)와 운영 설정(config.json)에 넣는다. 관리자 권한 필요 없음.

  키는 https://dev.twitch.tv/console/apps/create 에서 앱을 등록하면 받는다.
  (Twitch 계정에 2단계 인증 필요, 리디렉션 URL은 https://localhost, 클라이언트 유형은 기밀)
  저장하기 전에 IGDB에 실제로 접속해 확인하고, 키는 화면에 출력하지 않는다.

  실행: powershell -ExecutionPolicy Bypass -File G:\gameshot\tools\set-igdb.ps1
  운영에는 서비스를 재시작해야 반영된다 (관리자: Restart-Service gameshot)
#>
param([string]$ConfigPath = 'G:\gameshot_app\data\config.json')

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$project = Join-Path $PSScriptRoot '..\src\GameShot.Web'
$dotnet  = 'C:\Program Files\dotnet\dotnet.exe'

$clientId = (Read-Host 'Client ID').Trim()
$secure = Read-Host 'Client Secret (입력해도 화면에는 별표로 보입니다)' -AsSecureString
$clientSecret = (New-Object Net.NetworkCredential('', $secure)).Password.Trim()
if (-not $clientId -or -not $clientSecret) { throw 'Client ID와 Secret을 모두 입력하세요.' }

# 저장하기 전에 키와 플랫폼 번호가 맞는지 확인한다
try {
    $token = Invoke-RestMethod 'https://id.twitch.tv/oauth2/token' -Method Post -Body @{
        client_id = $clientId; client_secret = $clientSecret; grant_type = 'client_credentials'
    }
} catch {
    throw "Twitch가 키를 받아 주지 않았습니다. 다시 확인하세요. ($($_.Exception.Message))"
}
$platforms = Invoke-RestMethod 'https://api.igdb.com/v4/platforms' -Method Post -ContentType 'text/plain' `
    -Headers @{ 'Client-ID' = $clientId; Authorization = "Bearer $($token.access_token)" } `
    -Body 'fields name; where id = (167,48,508,130,169); limit 10;'
Write-Host 'IGDB 접속 확인. 가져올 플랫폼:' -ForegroundColor Green
$platforms | ForEach-Object { Write-Host "  $($_.id)  $($_.name)" }

# 명령줄에 비밀값이 남지 않게 표준 입력으로 넘긴다
@{ 'Igdb:ClientId' = $clientId; 'Igdb:ClientSecret' = $clientSecret } | ConvertTo-Json |
    & $dotnet user-secrets set --project $project | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'user-secrets 저장 실패' }
Write-Host '개발 설정(user-secrets)에 저장했습니다.' -ForegroundColor Green

if (Test-Path $ConfigPath) {
    $config = [IO.File]::ReadAllText($ConfigPath) | ConvertFrom-Json
    $igdb = [pscustomobject]@{ ClientId = $clientId; ClientSecret = $clientSecret }
    $config | Add-Member -NotePropertyName Igdb -NotePropertyValue $igdb -Force
    [IO.File]::WriteAllText($ConfigPath, ($config | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding($false)))
    Write-Host "운영 설정($ConfigPath)에 저장했습니다. 서비스를 재시작하면 반영됩니다." -ForegroundColor Green
} else {
    Write-Host "운영 설정($ConfigPath)이 없어 개발 설정에만 저장했습니다." -ForegroundColor Yellow
}
