# GameShot

콘솔 게임 쇼핑몰 연습 프로젝트. 2018년 Classic ASP 목업(`G:\iis_gameshot\gameshot`, DB 로직 없음)을
ASP.NET Core로 새로 만들었다. 운영: https://gameshot.pennatic.info

모든 설명·커밋 메시지·코드 주석·화면 문구는 한국어로 쓴다.

## 스택

- .NET 10 (SDK `C:\Program Files\dotnet`), ASP.NET Core MVC + Razor Pages(회원 화면)
- EF Core 10 + SQL Server 2019 Express (192.168.0.27, `UseCompatibilityLevel(150)`)
- ASP.NET Core Identity (직접 만든 한국어 페이지, Admin 역할), MailKit(네이버 SMTP)
- Bootstrap 5 + 바닐라 JS, Pretendard·Bootstrap Icons(CDN)
- xUnit (서비스 단위 테스트 + `WebApplicationFactory` 통합 테스트, DB는 SQLite 메모리)

## 구조

```
src/GameShot.Web/
  Controllers/        쇼핑몰 (Products, Cart, Checkout, Orders, My, Wishlist, Home)
  Areas/Admin/        관리자 (대시보드·주문·상품·쿠폰·회원·리뷰), Admin 역할만
  Areas/Identity/     로그인·가입·비밀번호 찾기·내 정보 (기본 Identity UI를 덮어씀)
  Services/           업무 로직 (Catalog, Cart, Order, Benefit, Review, Wishlist, DetailImage, GameImport, Igdb/…, Mail/…, Identity/…)
  Models/             엔티티 (Catalog, Shopping, Ordering, Benefits, Community, Mail)
  Data/               ApplicationDbContext, Migrations, CatalogSeeder(개발용 샘플), AdminBootstrap
tests/GameShot.Tests/ 서비스 테스트, Web/ 통합 테스트, TestServices(서비스 조립)·TestClock(시간 이동)
tools/                DB 준비 스크립트 (setup-db.ps1은 DB 서버에서, import-connection.ps1·set-igdb.ps1은 개발 PC에서)
deploy/               운영 배포 스크립트와 README
```

컨트롤러는 얇게, 규칙은 Services에 둔다. 금액 계산은 `PriceCalculator` 한 곳에서만 한다.

## 명령

```bash
dotnet build
dotnet test                                                   # 165개, 실제 DB를 건드리지 않음
dotnet run --project src/GameShot.Web --launch-profile http   # http://localhost:5120
dotnet ef migrations add 이름 --project src/GameShot.Web --output-dir Data/Migrations
dotnet ef database update --project src/GameShot.Web
```

개발 환경은 시작할 때 플랫폼·장르·샘플 상품을 넣는다(`CatalogSeeder`).

## 설정과 비밀값

- 개발: user-secrets (`ConnectionStrings:DefaultConnection`, `Mail:*`, `Admin:Emails:0`, `Igdb:*`). git에 넣지 않는다.
- 운영: `G:\gameshot_app\data\config.json` (서비스 환경 변수 `GAMESHOT_CONFIG`로 읽음).
- `appsettings.json`의 `Shop`: 결제 기한 30분, 비회원 장바구니 보관 30일, 포인트 적립 1%, 정리 주기 1분.
- 관리자 역할은 `Admin:Emails`에 적힌 회원에게 앱 시작 때 부여된다. 지금 관리자는 mr_kururu@naver.com.
- `.local/`은 git 제외 메모 폴더. 비밀번호를 채팅에 쓰지 말고 이런 파일을 가리킨다.

## 운영 구성

```
Cloudflare(Flexible) → Nginx Proxy Manager 192.168.0.33 → 이 PC(192.168.0.24) :9876 → Windows 서비스 gameshot(NSSM)
```

- 앱 `G:\gameshot_app\app`, 데이터 `G:\gameshot_app\data` (config.json, keys, uploads, mail, logs)
- 업데이트: `git pull` 후 `deploy\update.ps1` (테스트→발행→재시작→/healthz 확인). `deploy\allow-deploy.ps1`을
  적용해 두어(2026-12-25) 일반 창과 Claude 세션에서도 된다. 서비스를 새로 등록하면 관리자 창에서 다시 실행한다. **배포는 사용자가 요청할 때만 한다.**
- 서비스 등록·방화벽·예약 작업은 관리자 권한이 필요하다. Claude 세션에는 관리자 권한이 없으니 사용자에게 명령을 안내한다.
- 운영과 개발이 **같은 GameShot DB**를 쓴다. 운영 DB 마이그레이션은 앱 시작 때 자동(`Database:MigrateOnStartup`).
- 자세한 내용은 `deploy/README.md`.

## 작업할 때 주의 (실제로 겪은 것)

- **운영 프로세스를 죽이지 말 것**: 운영 서비스도 `GameShot.Web.exe`다. 개발 서버를 끌 때는 이름으로 일괄 종료하지 말고
  실행 경로가 `G:\gameshot\src\`인 프로세스만 끈다.
- **브라우저 확인용 개발 서버는 메일 끄고**: user-secrets에 실제 SMTP가 있어서 그대로 띄우면 진짜 메일이 나간다.
  `Mail__SmtpHost=""` 환경 변수를 주고 띄운다(메일은 `App_Data/mail`에 .eml로 남음).
- **Razor에서 한글 바로 앞 식**: `@v.Stock개`는 한글까지 식별자로 읽혀 빌드가 깨진다. `@(v.Stock)개`처럼 괄호로 감싼다.
  반복 변수 이름을 `page`로 쓰면 `@page` 지시문으로 읽힌다. `data-*` 속성은 값이 null이어도 빈 값으로 출력된다(다른 속성은 빠짐).
- **SQLite 테스트와 쿼리 모양**: SQLite는 `APPLY`가 없어서 "하위 컬렉션에서 FirstOrDefault로 여러 열 고르기" 같은
  프로젝션은 테스트에서 실패한다. 스칼라 서브쿼리로 쓰거나 2단계로 조회한다.
- **ExecuteUpdate/ExecuteDelete와 변경 추적**: 같은 DbContext에 추적 중인 객체가 낡는다. 재고처럼 일괄 수정되는 값은
  `AsNoTracking`으로 읽고, 추적 중인 컬렉션을 지울 때는 `RemoveRange`를 쓴다.
- **동시성**: 재고·쿠폰·포인트·주문 상태는 "조건부 UPDATE(affected == 1 확인)"로 바꾼다. 새 기능도 같은 방식을 쓴다.
- **시간**: 저장은 UTC, 화면·날짜 판단은 `KoreanTime`(Asia/Seoul). 테스트는 `TestClock`으로 시간을 움직인다.
- **PowerShell 스크립트**: 대상은 Windows PowerShell 5.1이다. `??` 같은 7.x 문법을 쓰지 말고,
  한글이 들어간 .ps1은 UTF-8 **BOM**으로 저장한다.
- **메일 본문 인코딩**: 사용자 입력은 `HtmlEncoder.Create(UnicodeRanges.All)`로 인코딩한다(한글은 그대로).
- **Identity 기본 페이지**: 직접 만들지 않은 페이지는 `UnsupportedIdentityPages`에서 404로 막는다.
  기본 "개인정보 삭제"는 주문 FK 때문에 오류가 나므로 막힌 상태를 유지한다.
- **DB 장애** (2026-10-17~12-14, 원인은 DB 서버 PC의 Windows 재설치): 예전에는 DB가 안 되면 앱이 시작하다 죽고 재시작을
  반복했다. 지금은 앱이 떠 있는 채로 점검 화면(503, `MaintenancePage`)을 보여 주고, 시작 작업(`StartupTasks`)이 재시도하다가
  DB가 돌아오면 저절로 정상이 된다. 개발 환경에서는 점검 화면 대신 개발자 예외 화면이 나온다. 확인은 `/healthz`와 `data\logs`.
  DB 로그인 실패(18456)면 아래 "DB 비밀번호를 바꾸면" 순서로 복구한다(앱이 떠 있으므로 서비스 재시작 필요).
- **트랜잭션은 `db.InTransactionAsync` + `tx.CommitOnceAsync`로** (`Data/RetryableTransaction.cs`): 연결이 끊기면 자동으로 다시
  실행하므로(`EnableRetryOnFailure`) `BeginTransactionAsync`를 직접 부르면 예외가 난다. 재시도 때 변경 추적을 비워 주문이 두 번
  저장되는 것을 막고, 커밋 도중 끊기면 재시도하지 않는다.
- **DB 백업은 앱 명령이다** (`GameShot.Web.exe backup-db|restore-db`, `Data/DatabaseBackup.cs`): EF 모델의 표만 읽으므로
  마이그레이션 SQL로 모델 밖의 표를 만들면 백업에서 빠진다. 새 열 형식을 쓰면 `Read`가 지원하는지 확인한다.
- **게임 가져오기** (`GameImportService`, `Services/Igdb/`): 관리자가 IGDB에서 골라 비공개 상품으로 등록한다. IGDB에는 가격·재고가
  없어서 옵션은 0원·판매중지로 만들고, 판매가 0원이면 판매중으로 켤 수 없다. IGDB는 비상업 용도만 무료다(실제 판매를 하면 제휴 필요).
  한국어 제목은 유명한 게임 위주로만 있어 한글로 안 나오면 영문으로 검색하고, 영어 소개 글은 손으로 고친다.
  키는 `tools\set-igdb.ps1`로 user-secrets와 운영 config.json에 넣는다. 네이버 쇼핑 API는 2026-07-31에 종료돼 쓸 수 없다.
- **게임 케이스 틀** (`_GameCase`, `Product.ShowCaseFrame`): 평평한 표지에 CSS로 플랫폼별 케이스를 씌운다. 가져온 게임은 켜져 있고,
  이미 패키지 사진인 상품(샘플 5개 등)은 꺼 둬야 이중으로 보이지 않는다. 장바구니·주문의 작은 이미지에는 씌우지 않는다.
- **상세 이미지** (`DetailImageService`, `wwwroot/js/admin-product.js`): 상품 저장 폼이 추가·삭제·순서(`Images.Added/Removed/Order`)를
  함께 보낸다. 순서에 없는 이미지는 지우지 않고 뒤에 둔다(그사이 다른 창에서 추가한 것일 수 있다). 파일은 DB에 저장된 뒤에만 지운다.
  대표 이미지는 바꿔도 예전 파일을 지우지 않는다. 지난 주문(`OrderItem.ThumbnailPath`)이 그 파일을 보여 준다.
- **업로드 한도**: 파일 하나는 `Program.cs`의 `FormOptions`(6MB), 요청 전체는 `ProductsController`의 `RequestSizeLimit`(60MB)로 정한다.
  운영 접속 경로(Cloudflare 한도 100MB, 프록시)는 58MB까지 통과하는 것을 확인했다(2026-12-25).
- **업로드 폴더는 앱 파일이 아니다**: 개발 PC의 `wwwroot/uploads`가 발행본의 정적 파일 목록(`*.staticwebassets.endpoints.json`)에
  들어가면 `MapStaticAssets`가 먼저 응답하는데, 운영 앱 폴더에는 그 파일이 없어서 오류도 기록도 없이 **빈 200**이 나간다. 그래서 csproj의
  `Content Remove`로 뺐다. 이미지가 나오는지는 파일이 있는지만 보지 말고 실제로 받은 크기로 확인한다.
- **바깥 주소의 캐시**: 이미지·css·js는 앱 앞단(프록시·Cloudflare)이 매일 00:30까지 저장해 둔다. 같은 주소의 내용을 고치면 그때까지
  예전 것이 보일 수 있다(업로드 이미지는 올릴 때마다 새 이름이라 괜찮다).
- **새 마이그레이션과 공용 DB**: 운영과 DB가 같아서, 열을 추가한 코드는 운영에 배포(또는 `database update`)하기 전까지
  개발 서버에서 "열 이름이 잘못되었습니다" 오류가 난다. 반대로 열을 지우는 마이그레이션은 먼저 적용하면 운영이 깨진다.
- **이 PC는 수·토 03:22에 재부팅된다** (사용자가 스케줄러로 예약). 이때 2~3분 끊기는 것은 정상이다.
- **공유 폴더 위치**: `X:`는 이제 `\\192.168.0.12\Passport_5T`(DB 서버가 아닌 PC)다. DB 서버에서 `setup-db.ps1`을
  돌릴 때는 `\\192.168.0.12\Passport_5T\gameshot_setup\setup-db.ps1`로 실행한다.
- **DB 비밀번호를 바꾸면**: DB 서버에서 `setup-db.ps1` → 이 PC에서 `tools\import-connection.ps1` →
  `deploy\new-config.ps1 -PublicBaseUrl https://gameshot.pennatic.info -Force` 순서. 운영 설정까지 바꿔야 한다.

## 진행 상황 (2026-12-25 기준)

| 기능 | 상태 |
|---|---|
| 상품 카탈로그 (플랫폼·장르·SKU, 검색·정렬·필터, 예약판매·할인 필터) | 완료 |
| 장바구니 (비회원 쿠키 → 로그인 시 병합, 재고·최대 10개 검증, 배송비) | 완료 |
| 주문 (주문서 제출 시 재고 확보, **가상 결제** 성공/실패, 취소, 30분 결제 기한 자동 만료) | 완료 |
| 관리자 (대시보드, 주문 처리·송장, 상품·SKU·이미지, 쿠폰, 회원 포인트, 리뷰 숨김) | 완료 |
| 쿠폰·포인트 (정액/정률, 쿠폰함, 배송 완료 1% 적립, 취소 시 반환) | 완료 |
| 회원 화면 한국어화 (닉네임, 비밀번호 규칙, 5회 실패 잠금) | 완료 |
| 이메일 (아웃박스+재시도, 비밀번호 찾기, 가입 인증, 주문 메일) | 완료 |
| 찜·리뷰 (배송 완료 구매자만 리뷰, 별점 분포) | 완료 |
| 배포 (Windows 서비스 :9876, 도메인 연결) | 완료 |
| DB 장애에 버티기 (점검 화면, 자동 재시도·복구) | 완료, 운영 반영됨 |
| 자동 백업 (DB+운영 데이터, 매일 04:45, 복원 명령) | 완료, 운영 반영됨 (2026-12-23 예약 작업 등록) |
| 게임 가져오기 (IGDB 검색·발매 예정·최근 90일 → 비공개 상품) | 완료, 운영 반영됨 (2026-12-25) |
| 게임 케이스 틀·한국판 표지 | 완료, 운영 반영됨 (2026-12-25) |
| 상세 이미지 관리 (여러 장 추가·삭제·순서 바꾸기) | 완료, 운영 반영됨 (2026-12-25) |
| 개발 PC에서 올린 이미지가 운영에서 비어 나오던 문제 | 고침, 운영 반영됨 (2026-12-25) |
| UI 개편 (모던 게임 스토어 디자인, 모바일 대응) | 완료, 운영 반영됨 |

결제는 실제 PG를 붙이지 않고 가상 결제로 둔다(사용자 결정).

## 남은 작업

우선순위 순.

1. **백업 복원 연습**: 실제 SQL Server에 한 번 복원해 보기
   (`deploy/README.md`의 "복원 연습"). 지금까지 실제 자료의 복원은 SQLite로만 확인했다.
2. **운영·개발 DB 분리**: 지금은 같은 DB라 개발 중 테스트 데이터가 운영에 보인다. DB 서버에서 `GameShot_Prod`와
   전용 계정을 만들어야 한다(`gameshot_app`은 DB 생성 권한 없음, DB 서버 작업은 사용자가 직접).
3. **테스트 데이터 정리**: 로컬·운영 공용 DB에 테스트 계정(`cart-test-*`, `admin-test-*`@example.test),
   테스트 상품 "테스트 신작", 취소된 테스트 주문, 쿠폰 `WELCOME10`, 리뷰 1개가 남아 있다.
4. **관리자 임시 비밀번호 정리**: mr_kururu@naver.com 로그인 후 비밀번호 변경. (`.local/dev-admin.txt`는 사용자가 남겨 두기로 함)
5. **.NET 보안 업데이트**: 이 PC의 런타임과 NuGet 패키지가 10.0.13이다. 10.0.14~10.0.16(2026-12-08)이 모두 보안 업데이트다.
   운영 앱도 이 PC의 런타임으로 돈다. 런타임 설치에는 관리자 권한이 필요하다.
6. **공지사항·Q&A 게시판** (예전 ASP 메뉴에 있던 것).
7. **회원 탈퇴** (주문 기록 보존을 위해 익명화 방식으로).
8. **이메일 변경** (인증 메일을 거쳐서).
9. **SQL Server로 도는 통합 테스트**: 동시 주문처럼 SQLite로는 검증 못 하는 부분.
10. **관리자 화면 디자인**을 쇼핑몰 새 디자인에 맞추기.
11. **Data Protection 키 암호화** (지금은 `data\keys`에 평문 XML, 폴더 권한으로만 보호).
