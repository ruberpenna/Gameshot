# GameShot 배포

이 PC(192.168.0.24)에서 Windows 서비스로 돌린다. Penna와 같은 구성이다.

```
인터넷 → (Cloudflare) → Nginx Proxy Manager 192.168.0.33 → 이 PC :9876 (Kestrel, 서비스 gameshot)
```

## 폴더

```
G:\gameshot_app\
  app\      발행된 앱. update.ps1이 매번 통째로 바꾼다
  data\
    config.json  운영 설정 (연결 문자열·SMTP·관리자·포트). 비밀값이 있어 git에 넣지 않는다
    keys\        로그인 쿠키·재설정 링크 암호화 키 (지우면 모두 로그아웃)
    uploads\     관리자가 올린 상품 이미지 (/uploads/...)
    mail\        SMTP가 없을 때 메일 파일
    logs\        서비스 로그 (10MB마다 교체)
```

DB와 `data\` 폴더는 매일 백업한다(아래 "백업").

## 처음 한 번

```
powershell -ExecutionPolicy Bypass -File deploy\new-config.ps1 -PublicBaseUrl https://도메인
powershell -ExecutionPolicy Bypass -File deploy\update.ps1 -NoService
# 관리자 PowerShell에서
powershell -ExecutionPolicy Bypass -File deploy\install-service.ps1
```

- `new-config.ps1`은 개발 PC의 user-secrets에서 연결 문자열·SMTP·관리자 이메일을 가져와 `data\config.json`을 만든다.
  `-PublicBaseUrl`은 메일 속 링크 주소다. 도메인을 정하면 `-Force`로 다시 만든다.
- `install-service.ps1`은 서비스 `gameshot`을 등록하고 방화벽에서 9876을 연다.
  기본은 Nginx Proxy Manager(192.168.0.33)만 허용하고, `-AllowLan`을 붙이면 내부망 전체에서 직접 접속할 수 있다.

## 업데이트

```
git pull
powershell -ExecutionPolicy Bypass -File deploy\update.ps1
```

일반 창에서 배포하려면 관리자 PowerShell에서 아래를 한 번만 실행해 둔다. 하지 않았으면 배포도 관리자 창에서 한다.

```
powershell -ExecutionPolicy Bypass -File deploy\allow-deploy.ps1
```

이 사용자에게 서비스 `gameshot`의 시작·중지 권한만 주고, `G:\gameshot_app`은 이 사용자·SYSTEM·관리자만 고칠 수 있게 한다.
`-Preview`로 미리 볼 수 있고 `-Undo`로 되돌린다. `install-service.ps1`로 서비스를 새로 만들면 다시 실행한다.

테스트 → 발행 → 서비스 멈춤 → 앱 교체 → 서비스 시작 → `/healthz` 확인 순서로 진행한다.
DB 마이그레이션은 앱이 시작하면서 적용한다(`Database:MigrateOnStartup`).

## 게임 가져오기(IGDB) 키

관리자 화면 "상품 > 게임 가져오기"에 필요하다. [Twitch 개발자 콘솔](https://dev.twitch.tv/console/apps/create)에서 앱을 등록해
(2단계 인증 필요, 리디렉션 URL `https://localhost`, 클라이언트 유형 기밀) 받은 키를 넣는다.

```
powershell -ExecutionPolicy Bypass -File tools\set-igdb.ps1
```

접속을 확인한 뒤 user-secrets와 `data\config.json`에 저장한다. 운영에는 서비스를 재시작해야 반영된다.

## 백업

매일 04:45에 예약 작업 `gameshot-backup`이 `deploy\backup.ps1`을 돌린다. 등록은 관리자 PowerShell에서 한 번만 한다.

```
powershell -ExecutionPolicy Bypass -File deploy\register-backup-task.ps1
```

```
G:\gameshot_backups\           두 번째 사본: D:\gameshot_backups (다른 디스크)
  db\gameshot_날짜_시각.zip    DB 전체 (30일 보관, 최신 7개는 항상 남김)
  data\                        업로드 이미지·로그인 키·config.json (최신 상태 하나)
```

- 결과는 `G:\gameshot_app\data\logs\backup.log`에 남는다.
- 회원 정보와 비밀값이 들어 있다. 폴더는 등록한 사용자·SYSTEM·관리자만 읽을 수 있고, 클라우드에는 올리지 않는다.
- SQL Server의 `.bak`이 아니라 앱이 내용을 읽어 만든 파일이다. `.bak`은 DB 서버 디스크에만 쓸 수 있어서
  DB 서버를 다시 설치하면 함께 사라진다.

### 복원 연습 (운영은 그대로)

DB 서버의 SSMS에서 빈 DB를 만들고, 이 PC에서 복원한 뒤, 확인이 끝나면 SSMS에서 `GameShot_Restore`를 지운다.

```sql
CREATE DATABASE GameShot_Restore;
ALTER AUTHORIZATION ON DATABASE::GameShot_Restore TO gameshot_app;
```

```
powershell -ExecutionPolicy Bypass -File deploy\restore.ps1 -Database GameShot_Restore
```

### DB를 잃었을 때

1. 관리자 PowerShell에서 `Stop-Service gameshot` (켜져 있으면 빈 DB에 먼저 표를 만들어 복원이 거부된다)
2. DB 서버에서 `setup-db.ps1` → 이 PC에서 `tools\import-connection.ps1` → `deploy\new-config.ps1 ... -Force`
3. `powershell -ExecutionPolicy Bypass -File deploy\restore.ps1 -Database GameShot`
   (가장 최근 백업을 쓴다. 다른 것은 `-File`로 지정)
4. 관리자 PowerShell에서 `Start-Service gameshot`, `/healthz` 확인

`data\`를 잃었으면 `G:\gameshot_backups\data`의 내용을 `G:\gameshot_app\data`에 복사한다.

## Nginx Proxy Manager

Proxy Host를 하나 추가한다.

- Domain: 쓸 도메인
- Forward: `http` / `192.168.0.24` / `9876`
- Cloudflare Flexible을 쓰면 Penna처럼 Force SSL은 끈다 (앱도 HTTPS 리다이렉트를 하지 않는다)

## 확인

- `http://127.0.0.1:9876/healthz` → `Healthy` (DB 연결까지 확인)
- 로그: `G:\gameshot_app\data\logs\gameshot.log`
- 서비스: `Get-Service gameshot`, 재시작 `Restart-Service gameshot`(관리자)
