# Chrome / Tampermonkey 구독 연결

## 목적과 사용 경로

내장 WebView 로그인 대신 평소 Chrome의 세션과 저장된 비밀번호를 이용합니다. 초기화권 아래 구독 날짜 → 스크립트 설치 → Tampermonkey 설치 → 미터기 날짜 다시 클릭 → 크롬 열기 순서입니다. 최초 연결 후 같은 Chrome 프로필의 ChatGPT 구독 페이지를 열면 반영합니다. 크롬을 닫은 동안 지속 조회하는 기능은 아닙니다.

프로그램은 GitHub Release → 내장 업데이트로 전달합니다. 스크립트 설치 URL은 이 저장소 `browser/codex-meter-subscription.user.js`의 raw URL이며 `@updateURL`/`@downloadURL`도 동일합니다. 별도 다운로드 폴더 전달본은 만들지 않습니다.

## 데이터와 연결

- Tampermonkey는 정상 ChatGPT 계정 조회 응답을 관찰합니다. HTTPS의 정확한 accounts/check 경로만 인정하며, 크롬 요청 헤더나 인증 토큰을 읽지 않습니다.
- 미터기에 전달하는 필드는 계정 ID, 현재 플랜, 갱신/종료/전환 날짜, 자동 갱신 여부, 관측 시각입니다. 비밀번호, 쿠키, 대화, 결제 주소, 결제수단은 제외합니다.
- 미터기는 `127.0.0.1:43129`에서 제한된 POST 하나만 받습니다. 임의 사이트의 CORS 요청은 허용하지 않으며 정확한 Host와 256-bit 연결 키를 확인합니다. 헤더/본문 크기, 동시 연결 수, 읽기 시간을 제한합니다.
- 연결 키는 Windows 사용자 DPAPI로 암호화한 `%LOCALAPPDATA%/CodexUsageMeter/chrome-bridge/connection.bin`과 해당 userscript의 전용 저장소에 유지합니다. 미터기 버튼이 여는 URL의 fragment로 첫 연결을 하고 스크립트가 즉시 fragment를 제거합니다. 키를 로그에 남기지 않습니다.
- 수신 시 현재 미터기 계정 ID/이메일/플랜을 다시 검증합니다. 10분 넘은 응답·미래 시각·더 오래된 응답은 거부합니다. 날짜 저장과 최신 시각 검사를 같은 잠금에서 처리합니다.
- Chrome 연결 이후 지연된 내장 WebView 응답은 날짜나 연결 방식을 덮어쓸 수 없습니다. 기존 웹 프로필 파일은 삭제하지 않습니다.
- Chrome 날짜가 24시간을 넘거나 기한이 지나면 저장된 값이라는 설명과 `재확인 필요`를 표시하며 다음 달로 임의 계산하지 않습니다. 최신 응답에 날짜가 없으면 이전 날짜를 유지하지 않습니다.

## claude.ai: 구독 날짜와 초기화권

- 스크립트 1.4.0부터 Claude 칸의 구독 날짜를, 1.5.0부터 초기화권 목록을 같은 연결로 받습니다. 미터기 자체 조회(`api.anthropic.com/api/oauth/usage?cedar_ember=1`)에는 서버가 `eligible: false`, `ineligible_reason: "surface"`와 빈 목록을 보내 실제 초기화권을 알 수 없습니다. 이 빈 목록을 "없음"으로 표시하던 것이 오류였습니다. 미터기를 다른 앱으로 위장하지 않으며 사용량 조회 횟수도 늘리지 않습니다.
- 스크립트는 claude.ai 페이지가 스스로 보낸 `/api/organizations/{조직}/usage` 응답 본문의 복사본만 관찰합니다. 요청 헤더·쿠키는 읽지 않고 페이지가 받는 응답도 바꾸지 않습니다. 30분에 한 번 이하(그리고 결제·사용량 페이지에 들어갈 때) `/api/account`, `subscription_details`와 함께 `usage?cedar_ember=1`을 한 번 읽습니다. 최근 1분 안에 페이지 응답이 있었으면 이 요청은 생략합니다. 1.4.x에서 업데이트한 뒤 처음 여는(새로고침하는) claude.ai 페이지에서는 30분을 기다리지 않고 한 번 읽습니다. 페이지가 같은 목록을 반복 조회해도 다시 읽거나 보내지 않고, 목록이 달라졌을 때만 계정을 한 번 확인해 보냅니다.
- 읽기 전용입니다. `/reset_rate_limits`를 비롯한 POST를 claude.ai에 보내지 않고 페이지를 클릭하지 않습니다.
- 보내는 값은 이메일, 조직 uuid, 구독 상태·날짜와 최상위 `resets` 목록입니다. `resets`의 각 항목은 `uuid`, `observedAt`, `eligible`, `ineligible_reason`과 초기화권별 `resets_left`, `starts_at`, `ends_at`, `paused`, `clears`(알려진 한도 이름, 그 외는 `other`), `label`(120자 이하)만 담습니다. 이전 미터기는 `resets`를 무시하고, 이전 스크립트의 `resets` 없는 payload도 새 미터기가 그대로 받습니다.
- 구독 날짜와 초기화권은 서로 독립입니다. 한쪽을 읽지 못하거나 저장하지 못해도 다른 쪽은 반영하고 기존 값은 유지합니다. 초기화권만 바뀌면 `organizations`가 빈 payload를 보냅니다. 미터기는 하나라도 반영하면 200, 아무것도 반영하지 못하면 409로 답합니다.
- 미터기는 칸의 확인된 OAuth 소유자(이메일·계정·조직)와 일치하고 관측 시각이 유효할 때만 칸 폴더의 `resets-claude.json`에 저장합니다. 구독 날짜 파일 `subscription-claude.json`과 분리되어 있고 로그아웃·계정 변경 때는 같은 방식으로 다룹니다. 더 오래된 관측은 새 값을 바꾸지 못하며, 읽지 못했거나 알 수 없는 응답은 마지막 값과 확인 시각을 그대로 둡니다.
- 빈 목록이 "없음"인 경우는 `eligible`이 `true`이거나, 이유가 `no_grant`이거나, 읽을 수 있는 초기화권이 모두 사용·만료된 경우뿐입니다. 그 밖의 빈 목록, 목록 누락, 일부를 읽지 못해 남은 것이 없는 경우는 "확인 필요"입니다. 이전 버전이 저장한 0개도 "확인 필요"로 바꿉니다.
- 이름은 `clears`로 구분합니다. `seven_day`가 있으면 전체 초기화, 없고 `seven_day_overage_included`가 있으면 Fable 초기화, `five_hour`만 있으면 5시간 초기화, 그 외에는 `label`입니다.
- 미터기 자체 조회와 Chrome이 모두 확실한 목록을 주면 더 늦게 확인한 쪽을 표시합니다. 만료된 초기화권은 새 관측 없이도 빠지고, 모두 만료되면 "없음"이 아니라 "확인 필요"입니다.
- claude.ai의 이 응답은 공개 문서가 없는 형식입니다. 모르는 값이나 잘못된 형식은 초기화권만 "확인 필요"로 만들고 사용량·구독 날짜에는 영향을 주지 않습니다.

## 검사와 실제 사용 경계

- `--chrome-subscription-self-test 결과파일`: 가짜 계정으로 identity/plan, 관측 순서, legacy 덮어쓰기, 날짜 유효성, DPAPI 재사용, 실제 TCP POST와 잘못된 key/host/CORS/oversize 거부, auth 보존을 검사합니다. `--layout-self-test`와 전체 검사에도 포함됩니다.
- `node browser/subscription.test.cjs`: 별도 VM에서 fetch/XHR 관찰, 일반 페이지에서 구독 페이지로 이동, 최초 연결과 fragment 제거, 최소 필드만 전송, 중복 억제를 검사합니다. 이어서 `browser/claude.test.cjs`로 claude.ai 쪽(초기화권 관찰·전송 필드·중복 억제·읽기 전용·부분 실패)을 검사합니다. `browser/claude-resets.fixture.json`은 이 검사와 EXE 자체 검사가 함께 쓰는 가짜 응답과 payload입니다.
- `--update-ui-self-test 결과파일 미리보기폴더`: 숨김 WPF에서 Chrome 연결 안내의 버튼과 작은 창을 검사하고 PNG를 저장합니다.
- 실제 Chrome 확장 설정 페이지는 브라우저 자동화 보안 정책이 접근을 차단했습니다. 우회하거나 확장 저장소를 직접 수정하지 않았습니다. 실제 Tampermonkey 설치·실계정 응답 후킹·미터기까지의 최종 연결은 사용자 최초 설치 후 확인해야 합니다. 위의 격리 검사 성공과 구분합니다.
- 다른 PC는 Chrome/Tampermonkey 연결을 따로 진행합니다. 계정·키·웹 세션을 Git이나 PC 사이에 복사하지 않습니다.

## 작업 체크포인트 (2026-10-06)

- 구현 및 가짜 계정 TCP/스크립트 테스트 완료. 최초 24시간 경과 날짜 시험 실패 후 stale 표시 구현으로 통과.
- 별도 리뷰에서 소유권 및 동시 요청 순서 문제를 찾아 저장소 잠금으로 수정, 재검토에서 추가 확정 중요 문제 없음.
- 최종 버전/배포/해시 및 설치 경계는 `releases/v1.3.0.md`에 기록합니다.
