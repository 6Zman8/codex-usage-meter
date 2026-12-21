# 폰 리모컨 앱 (Android)

같은 와이파이의 Android 폰에서 PC 여러 대(데스크톱·노트북)의 화면 끄기·절전을 꾹 눌러 실행하는 앱입니다.
화면 기준은 승인된 시안 `design/mockups/phone-app/index.html`입니다. Chrome 페이지는 없앴습니다
(최신 Android Chrome은 '근처 기기' 권한 없이 같은 와이파이 주소에 접속하지 못해 `ERR_TOO_MANY_RETRIES`가 납니다).

## 미터기와 앱 사이 규격 (v1)

### PC 등록 QR

```
codexmeter://pair?v=1&id=<pcId>&host=<IPv4>&port=<포트>&token=<토큰>
```

- 미터기의 QR 인코더는 버전 6(약 106바이트)까지라 이름은 QR에 넣지 않습니다.
- `id`: PC마다 고정된 무작위 11자(base64url, 레지스트리 `HKCU\Software\CodexUsageMeter\PhoneRemoteId`). 같은 `id`를 다시 찍으면 앱은 새로 추가하지 않고 주소·포트·토큰만 고칩니다(앱에서 바꾼 이름은 유지).
- 이름: 앱은 등록 직후 `/status`의 `name`(미터기 설정의 '앱에 보일 이름', 기본값은 Windows 컴퓨터 이름, `PhoneRemoteName`)을 받아 씁니다. 그때 연결되지 않으면 임시로 'PC'로 두고, 처음 연결될 때 미터기 이름으로 채웁니다. 사용자가 앱에서 이름을 바꾼 뒤에는 미터기 이름으로 덮어쓰지 않습니다.
- `token`: `PhoneRemoteToken`. '새 등록 QR 만들기'로 바꾸면 기존 폰 등록은 '연결 정보가 바뀌었습니다'가 되고 QR을 다시 찍어야 합니다.
- `host`: 미터기는 사설 주소(10/8, 172.16/12, 192.168/16)만 QR에 넣고, 앱도 이 범위(시험용 127/8 포함)가 아니면 등록하지 않습니다. 앱은 이 주소에만 암호화하지 않은 HTTP를 씁니다.
- 값은 모두 퍼센트 인코딩합니다. 앱은 `v`가 1이 아니면 '미터기를 업데이트하세요'로 안내합니다.

### HTTP API

모든 요청에 헤더 `X-Codex-Remote: 1`이 필요합니다. 요청 본문은 없습니다. 미터기는 다음 순서로 거절합니다.

1. 머리글이 8KB를 넘으면 400, `Transfer-Encoding`이나 0이 아닌 `Content-Length`가 있으면 413
2. 경로나 토큰이 틀리면 404
3. 메서드가 틀리면 405(`status`는 GET, 동작은 POST만)
4. 헤더가 없거나 값이 `1`이 아니면 403

| 요청 | 응답 |
|---|---|
| `GET /r/<token>/status` | 200 `{"status":"ok","id":"<pcId>","name":"<이름>","version":"<미터기 버전>"}` (UTF-8 JSON) |
| `POST /r/<token>/screen-off` | 200 `{"status":"ok"}` 후 PC 화면을 끕니다 |
| `POST /r/<token>/sleep` | 200 `{"status":"ok"}` 후 PC가 절전에 들어갑니다 |

기본 포트는 TCP 43130이며 방화벽 규칙은 미터기 프로그램·이 포트·개인 네트워크로만 열립니다.
`/r/<token>/...`는 토큰이 주소에 그대로 실리므로 사설·루프백 주소에서 온 요청만 받습니다. 공인 주소에서 오면 404입니다.

## 서명 API와 밖에서 쓰기 (v2, 앱 1.1.0부터)

밖(LTE·다른 와이파이)에서는 암호화하지 않은 HTTP가 엿보일 수 있으므로, 앱은 등록 뒤 모든 요청을 서명해서 보냅니다(같은 와이파이에서도 같음). 토큰은 주소에 싣지 않습니다.

| 요청 | 응답 |
|---|---|
| `GET /s/<pcId>/status` | 200 상태 JSON(아래) |
| `POST /s/<pcId>/screen-off` | 200 `{"status":"ok"}` 후 화면 끄기 |
| `POST /s/<pcId>/screen-on` | 200 `{"status":"ok"}` 후 꺼진 화면 켜기(미터기 1.10.1부터) |
| `POST /s/<pcId>/sleep` | 200 `{"status":"ok"}` 후 절전 |
| `POST /s/<pcId>/wake` | 200 `{"status":"ok"}` 후 깨어난 PC가 Windows의 무인 깨어남 2분 절전 시한에 다시 잠들지 않게 붙잡음. 화면은 켜지 않으며, 입력이 생기거나 전원 설정의 절전 시간 동안 입력이 없으면 놓음 |
| `POST /s/<pcId>/restart` | 200 `{"status":"ok"}` 후 시작 메뉴의 다시 시작과 같은 강제 없는 다시 시작(저장하지 않은 앱이 있으면 PC 화면에서 막힐 수 있음). 서명 경로만 |
| `POST /s/<pcId>/shutdown` | 200 `{"status":"ok"}` 후 같은 방식의 종료(빠른 시작용 하이브리드 종료가 아닌 전체 종료). 서명 경로만 |

- 헤더: `X-Codex-Remote: 1`, `X-Codex-Time: <유닉스 초>`, `X-Codex-Nonce: <16~64자 base64url, 요청마다 새 무작위 값>`, `X-Codex-Signature: <base64url(패딩 없음) HMAC-SHA256>`.
- 서명: 키는 토큰 문자열의 UTF-8 바이트, 메시지는 `메서드\n경로\n시각\n논스`(예: `POST\n/s/AbC_12-xYz/sleep\n1760000000\nq1w2e3...`). 경로는 쿼리 없이 요청 줄의 경로 그대로입니다. 시험값: 토큰 `AbCdEfGhIjKlMnOpQrStUv`, 메시지 `POST\n/s/Ab_9-xYz012/sleep\n1760000000\nq1w2e3r4t5y6u7i8` → `HxqTnkblh2EyT5-f7FBMvGsXUrWkx5iuMasd3h3PO3g`.
- 거절 순서: 400·413(v1과 같음) → `pcId`가 다르거나 없는 동작이면 404 → 메서드가 틀리면 405 → `X-Codex-Remote`가 없으면 403 → 서명 헤더가 없거나 틀리면 404(토큰이 바뀐 것과 같게 취급) → 시각이 PC 시계와 300초 넘게 다르면 409 `{"status":"clock","time":<PC 유닉스 초>}` → 같은 논스를 다시 쓰면 409 `{"status":"replay"}`.
- `/s/<pcId>/`의 `pcId`가 맞고 서명만 틀린 404는 미터기 1.10.1부터 본문 `{"status":"link","id":"<이 미터기의 pcId>"}`(JSON)로 답합니다. `pcId`가 틀리면 아무것도 알려 주지 않는 `not found`입니다. 앱은 v2 PC에서 이 본문의 `id`가 그 PC의 id와 같을 때만 '연결 정보가 바뀜(QR 다시 찍기)'으로 봅니다. 그 밖의 응답(다른 기기의 404·HTML·다른 id·알 수 없는 코드)은 그 주소에서 응답이 없는 것으로 보고 다음 주소를 시도합니다. 밖에서 쓸 때 같은 사설 주소를 쓰는 남의 기기나 통신사 장비가 답해도 'QR 다시 찍기'가 뜨지 않게 하기 위해서입니다.
- 상태 JSON(v1 `/r/<token>/status`도 같은 내용): `{"status":"ok","id":"<pcId>","name":"<이름>","version":"<미터기 버전>","api":2,"mac":"AA:BB:CC:DD:EE:FF","publicHost":"<밖에서 쓸 주소>","publicPort":43130,"wakePort":43130}`.
  - `mac`: QR 주소를 가진 유선·무선 랜카드의 MAC. 모르면 `""`.
  - `screen`(미터기 1.10.1부터): Windows가 알려 준 화면 상태 `"on"`·`"off"`, 모르면 `""`. 어두워짐(dimmed)은 `"on"`입니다.
  - `wake`(미터기 1.10.2부터): 이 PC를 매직 패킷으로 깨울 수 있는지. `"ready"`(유선 랜, Windows 깨우기 장치로 등록, 매직 패킷 켜짐·패턴 일치 꺼짐), `"wireless"`(와이파이 연결: 절전 중에는 무선이 끊겨 깨울 수 없음), `"unarmed"`(유선이지만 위 조건이 아님: 미터기 설정의 '랜카드 깨우기 허용' 필요), 모르면 `""`.
  - `publicHost`: 미터기 설정에서 '밖에서도 쓰기'를 켜고 공유기 포트를 연 경우에만 값이 있습니다. 사용자가 적은 주소(예: `xxx.iptime.org`)가 있으면 그 값, 없으면 공유기가 알려 준 공인 IPv4. 꺼져 있으면 `""`이고 `publicPort`·`wakePort`는 0입니다.
- 앱의 연결 순서: 등록한 사설 주소(QR의 `host`)로 먼저 짧게 시도하고, 연결되지 않으면 마지막으로 받은 `publicHost:publicPort`로 시도합니다. '근처 기기' 권한이 없으면 사설 주소는 건너뜁니다. `api`가 없는(2 미만) 미터기에는 v1 요청을 쓰지만, 한 번 2 이상을 받은 PC는 낮추지 않습니다(같은 대역의 남의 네트워크가 v1으로 속여 토큰을 받아 가지 못하게).
- 미터기는 시작 직후·공유기 갱신 실패 때 `publicHost`를 비우거나 마지막 주소를 유지할 수 있으므로, 앱은 밖 주소로 받은 응답의 빈 값으로는 저장한 밖 주소를 지우지 않습니다. 집 주소로 받은 응답이 비어 있을 때만 지웁니다.

### 깨우기 (Wake-on-LAN)

절전 중에는 미터기도 멈추므로 PC 대신 랜카드가 '매직 패킷'(0xFF 6바이트 + MAC 6바이트 16번, 102바이트 UDP)을 받아 깨어납니다.

- 같은 와이파이: 앱이 `255.255.255.255:9`로 보냅니다.
- 밖: 앱이 `publicHost:wakePort`(UDP)로 보냅니다. 미터기가 공유기에 UPnP로 `wakePort`(UDP) → 이 PC의 UDP 9 전달을 열어 두며, 절전 중에도 랜카드가 ARP 응답을 대신해 공유기가 패킷을 넘길 수 있습니다.
- 앱은 두 곳에 1초 간격으로 3번 보내고, 상태를 2초마다 최대 90초 확인합니다. 응답이 오면 `POST /s/<pcId>/wake`를 보냅니다.
- 깨우기는 유선 랜에서만 확실합니다. 미터기는 랜카드가 Windows의 깨우기 장치 목록(`powercfg /devicequery wake_armed`)에 있는지로 '깨우기 준비됨'을 판단합니다(장치 관리자의 '이 장치로 컴퓨터의 대기 모드를 해제할 수 있음' 값만으로는 Realtek 2.5GbE 드라이버에서 실제와 달랐습니다). 준비되지 않았거나 '패턴 일치 웨이크'가 켜져 있으면 관리자 승인 1회로 매직 패킷 웨이크를 켜고 패턴 일치 웨이크를 끈 뒤(랜카드가 몇 초 다시 연결됨) 깨우기 장치로 등록합니다. 패턴 일치 웨이크가 켜져 있으면 폰의 상태 확인 같은 일반 접속에도 PC가 깨어납니다.

### 앱 버튼 (앱 1.1.1부터)

PC마다 큰 버튼은 두 개뿐이며, 상태에 따라 같은 자리에서 바뀝니다. 새 버튼을 띄우지 않습니다.

| 자리 | 연결됨 | 연결됨 + `screen`이 `"off"` | 연결 안 됨 + MAC을 앎 | 연결 안 됨 + MAC 모름 |
|---|---|---|---|---|
| 왼쪽 | 화면 끄기 | 화면 켜기(`screen-on`) | 화면 끄기(누를 수 없음) | 화면 끄기(누를 수 없음) |
| 오른쪽 | 절전 | 절전 | 절전 해제(깨우기) | 절전(누를 수 없음) |

- 화면 끄기·켜기가 성공하면 다음 상태 확인을 기다리지 않고 바로 반대 버튼으로 바뀝니다. 절전이 성공하면 바로 '절전 해제'로 바뀝니다(MAC을 알 때).
- 깨우는 중에는 오른쪽 버튼 자리에서 진행(초)과 '눌러서 취소'를 보여 줍니다. 앱 1.1.2부터 이때 한 번 누르면(꾹 누를 필요 없음) 매직 패킷 보내기와 상태 확인을 바로 멈추고 '깨우기를 취소했습니다'를 알리며, 버튼은 다시 '절전 해제'가 됩니다. 취소는 PC에 아무것도 보내지 않습니다.
- 연결 안 됨 + MAC을 알 때의 안내는 'PC가 절전 중이거나 꺼져 있습니다'이며 QR 다시 찍기는 권하지 않습니다. 'QR 다시 찍기'는 위의 `link` 404를 받았을 때만 보입니다.
- 미터기가 `screen`을 주지 않으면(1.10.0 이하) 왼쪽은 늘 '화면 끄기'입니다.
- 앱 1.1.2부터 위 표의 'MAC을 앎'은 '마지막으로 받은 `wake`가 `"ready"`'로 바뀝니다(`wake`를 주지 않는 1.10.1 이하 미터기는 MAC으로 판단). 연결 안 됨인데 `wake`가 `"wireless"`나 `"unarmed"`이면 오른쪽은 '절전'(누를 수 없음)이고, 안내는 각각 '와이파이로 연결된 PC는 폰으로 깨울 수 없습니다. PC에서 키보드나 전원 버튼을 눌러 깨워 주세요.'와 '폰으로 깨우려면 PC 미터기의 ⚙ 설정 → 폰 리모컨에서 랜카드 깨우기 허용을 눌러 주세요.'입니다. 절전 성공 메시지도 깨울 수 없는 PC에서는 'PC에서 키보드나 전원 버튼을 눌러 깨우세요'로 안내합니다. `wake`는 PC가 연결돼 있을 때 받은 값을 저장해 두고 절전 중에 씁니다.
- 두 버튼 줄을 옆으로 넘기면 둘째 쪽에 '다시 시작'(왼쪽 자리)과 '컴 종료'(오른쪽 자리)가 같은 크기·위치로 있습니다. 꾹 누르기·누를 수 있는 조건은 절전과 같고, 요청을 보낸 뒤와 앱이 다시 화면에 나올 때마다 첫째 쪽으로 돌아갑니다. 서명 API 이전(`api` 2 미만) 미터기에는 보내지 않고, 서명 경로에서 `not found` 404를 받으면 같은 주소의 상태가 이 PC일 때만 '미터기를 최신 버전으로 업데이트' 안내를 띄웁니다.

### 공유기 포트 (UPnP)

'밖에서도 쓰기'를 켜면 미터기가 공유기에 TCP `publicPort` → 이 PC의 43130, UDP `wakePort` → 이 PC의 UDP 9 전달을 기한 없이 등록하고, 주소가 바뀌거나 10분마다 다시 등록합니다. 끄면 두 전달을 지웁니다(미터기를 종료해도 깨우기 전달은 남겨 둡니다).

## 배포

- 앱 버전: `android/version.properties`의 `versionCode`(정수, 올릴 때마다 +1)와 `versionName`.
- 미터기 Release(`v*` 태그)마다 같은 Release에 두 파일을 함께 올립니다.
  - `CodexMeterRemote.apk`: 서명된 설치 파일
  - `CodexMeterRemote.json`: `{"versionCode":N,"versionName":"x.y.z","sha256":"<apk SHA-256 소문자 hex>"}`
- 설치 링크(미터기 설정의 '앱 설치 QR'): `https://github.com/6Zman8/codex-usage-meter/releases/latest/download/CodexMeterRemote.apk`
- 앱은 열릴 때 `.../releases/latest/download/CodexMeterRemote.json`을 읽어 `versionCode`가 더 크면 업데이트를 알리고, 받은 APK의 SHA-256을 확인한 뒤 Android 설치 화면을 띄웁니다.
- 서명 키는 GitHub 비밀값(`ANDROID_KEYSTORE_BASE64`, `ANDROID_KEYSTORE_PASSWORD`, `ANDROID_KEY_ALIAS`, `ANDROID_KEY_PASSWORD`)과 프로젝트의 Git 제외 폴더 `secrets/android/`(키 파일 `codexremote-release.jks`, 별칭·비밀번호 `signing.properties`)에 보관합니다. GitHub 비밀값은 다시 읽을 수 없으므로 로컬 사본이 원본입니다. 키가 바뀌면 기존 앱 위에 업데이트할 수 없습니다.
- 인증서 SHA-256: `B0:12:B8:C8:90:E2:6A:EC:30:DA:51:AE:A8:1E:73:29:DB:59:2A:5D:90:67:14:7C:7A:5F:C8:77:36:3D:27:FD`. 배포 워크플로는 APK 서명이 이 인증서가 아니면 게시를 멈춥니다.
- 이 PC에서 정식 서명 APK를 직접 빌드하려면 `ANDROID_KEYSTORE_PATH`를 `secrets/android/codexremote-release.jks`로, `ANDROID_KEYSTORE_PASSWORD`·`ANDROID_KEY_PASSWORD`를 `signing.properties`의 `password`로, `ANDROID_KEY_ALIAS`를 `alias`로 두고 프로젝트 폴더에서 `android\gradlew.bat -p android releaseAssets`를 실행합니다(결과는 `android/app/build/release-assets/`). CI는 `ANDROID_KEYSTORE_BASE64`를 임시 파일로 풀어 같은 변수를 채웁니다. 디버그 빌드(`assembleDebug`)는 키가 필요 없습니다.
- 앱 코드를 바꿔 배포할 때는 `android/version.properties`의 `versionCode`를 1 올리고 `versionName`을 바꿉니다. 그대로 두면 폰 앱은 새 버전으로 알리지 않습니다.
- CI(windows-latest)는 기본 제공 JDK 17(`JAVA_HOME_17_X64`)과 Android SDK에 `platforms;android-37.2`, `build-tools;36.0.0`을 설치해 `android` 폴더 안에서 `.\gradlew.bat --no-daemon testDebugUnitTest releaseAssets`를 실행합니다.
- Google은 Play 밖에서 받은 앱의 개발자 인증을 2027년 1월부터 전 세계로 넓힌다고 발표했습니다(2026년 9월 브라질·인도네시아·싱가포르·태국 먼저 적용). 한국에 적용되면 설치·업데이트에 폰의 고급 설정(24시간 대기)이나 Android 개발자 인증 등록(소수 기기용 무료 제한 배포 계정 등)이 필요할 수 있습니다.

## QR 스캐너

- 'QR 찍어서 PC 추가'는 Google Play 서비스의 코드 스캐너(`play-services-code-scanner`)를 씁니다. 카메라 권한이 필요 없지만, 링크로 설치한 앱은 처음 누를 때 Play 서비스가 스캐너 부품을 내려받습니다. 앱은 `ModuleInstallClient`로 내려받기를 요청하고(3분 안에 끝나지 않으면 기다림을 멈춤), 스캐너가 `CODE_SCANNER_UNAVAILABLE`(200)로 답하면 내려받기가 실패로 보고된 뒤를 포함해 2초 간격으로 최대 1분 다시 시도합니다. 끝내 열리지 않으면 폰 기본 카메라로 찍는 방법(`codexmeter://pair` 링크)을 안내합니다.
- 정식 빌드는 R8로 축소합니다. ML Kit는 병합된 매니페스트에 적힌 `ComponentRegistrar`를 인자 없는 생성자로 만들기 때문에 `android/app/proguard-rules.pro`가 그 생성자를 지킵니다. `releaseAssets`는 매니페스트의 등록기마다 축소 기록(mapping)에 생성자가 남았는지 확인하고, 없으면 빌드를 멈춥니다(앱 1.0.0은 이 때문에 스캐너를 여는 순간 꺼졌습니다).
- 에뮬레이터 확인에는 Play 스토어 이미지가 필요합니다(`google_apis` 이미지에는 Play 스토어가 없어 스캐너 부품을 받지 못합니다). 작업 PC에는 `codexremote-play37`(Android 17), `codexremote-play36`(Android 16) 가상 기기가 있습니다.

## 로컬 검사 (작업 PC)

- 도구는 저장소 밖 `C:\Users\lizra\.android-tools\`에 있습니다(약 14GB): `jdk-17`(JAVA_HOME), `sdk`(ANDROID_HOME, 에뮬레이터·Android 17 이미지 포함), `android-home`(ANDROID_USER_HOME, 가상 기기 `codexremote-api37`은 `android-home\avd`), `gradle-home`(GRADLE_USER_HOME).
- 위 환경 변수와 `ANDROID_AVD_HOME`을 지정한 뒤 `py -3.13 android\tools\emulator_check.py`를 실행하면, 시험용 앱을 빌드하고 창 없는 에뮬레이터에서 시험 미터기 대상 전체 시나리오(등록·화면 끄기·절전·연결 안 됨·이름·순서·삭제·업데이트)를 확인합니다. 결과와 화면은 `work/phone-app/`에 남고, 에뮬레이터·시험 서버는 스스로 끕니다.
