# Puzzle API 명세서 · WBS 2.4 · v1.6.0

## 1. 개요 · 서버 토폴로지 · 공통 규약

[AI 파이프라인 동결본](AI_PIPELINE_SPEC.md) §2의 JSON, §3의 감지·실행 범위, §4의 종료 순서를 따른다. [구현 완료]는 현재 코드 기준이며 [v1.5.1 구현 예정], [v1.5.2 구현 예정], [v1.5.3 구현 예정], [v1.6.0 구현 예정]은 신규 경로·전송 규약을 포함한 구현 기준이다. 저장소와 코드 식별자에는 이전 이름 Jobscord가 남아 있다.

**v1.6.0 (2026-12-30)** 요구사항 정의서·기능 명세서 v1.6.1과 WBS v1.4.8 기준이다. [v1.6.0 폐기 예정]은 정리 대상이며 신규 연동에서 제외한다.

**기능의 기준**은 요구사항 정의서, 기능 명세서, WBS다. 세 문서에 근거가 없는 API는 넣지 않는다. 이미 구현했거나 이전 판에 있던 것 중 근거를 확인해야 하는 항목은 §3 끝의 「세 문서에서 근거를 확인할 항목」에 모았다. 화면 규칙은 [UI 설계서](UI_SPEC.md)를 따른다.

|서비스|주소·포트|책임|
|---|---|---|
|MainServer|`<main-server>:5088`|로그인, 업무 REST, 권한·승인, 유일한 MCP Client|
|RtcServer|`<rtc-server>:5130`|채팅·전사 저장, SignalR, 회의 경계|
|Ambient Service|`<ambient-service>`|중앙 Docker FastAPI, CPU 임베딩·M5, 큐|
|PC1|`<pc1-host>`|STT와 비동기 번역|
|PC2|`<pc2-host>`|로컬 단일 GPU, Stateless 추론·제안 전용|
|Docker MCP Server|`<mcp-server>`|승인된 작업 실행, OAuth 최소 권한 주입|

내부 포트는 배포 설정으로 결정한다. PC2의 DB 쓰기, MCP 직접 호출, 외부 LLM 자동 폴백을 금지한다.

- MainServer는 OAuth 로그인 쿠키를 사용한다. 보호된 API는 미인증 시 401이다. RtcServer REST는 `Authorization: Bearer <jwt>`, SignalR은 같은 헤더 또는 `?access_token=<jwt>`를 사용한다. 현재 쿼리 추출은 `/hubs/chat` 경로에 한정한다. 사용자 GUID는 `jobscord:user_id` 우선, 없으면 `ClaimTypes.NameIdentifier`에서 읽는다.
- 비로그인 워크스페이스 초대 방문 시 “워크스페이스의 참여를 위해서는 로그인이 필요합니다.”를 표시하고 로그인 후 초대를 재검증한다.
- 워크스페이스 데이터는 서버가 검증한 `WHERE workspace_id = $1`과 활성 멤버십·원문 ACL로 먼저 제한한다. 신규 변경 요청은 `Idempotency-Key`, 실행 기록은 `event_id`로 중복을 막는다(§7).
- UTF-8 JSON, 시각은 UTC RFC 3339, `?`는 현행 DTO에서 nullable, 예정 API에서는 생략 가능이다. AI 계약의 ID는 불투명 문자열, 정수는 양의 안전 정수다. 추가 속성·null·타입/열거값 오류를 거부한다.

`GlobalExceptionHandler.cs`의 RFC 7807 ProblemDetails 예시. `instance`는 요청 경로이며 `message`는 프론트 호환용으로 `detail`을 복제한다.

```json
{"status":500,"title":"Internal Server Error","detail":"서버 내부 오류가 발생했습니다.","instance":"/api/me","message":"서버 내부 오류가 발생했습니다."}
```

|HTTP|발생 조건|
|---|---|
|400 Bad Request|ArgumentException, 요청 검증 실패|
|401 Unauthorized|UnauthorizedAccessException, 인증 실패|
|403 Forbidden|권한·멤버십 거부|
|404 Not Found|KeyNotFoundException, 대상·경로 없음|
|409 Conflict|버전, 상태, 동일 키 내용 충돌|
|429 Too Many Requests|예정 · 요청 한도 초과|
|500 Internal Server Error|그 밖의 미처리 예외, 상세 원인 비공개|
|503 Service Unavailable|예정 · PC2 혼잡·장애|

예외 핸들러 매핑은 400/401/404/500이다. 컨트롤러 직접 반환은 `{message}`, 모델 검증은 검증 오류 객체, 인증·인가 실패는 빈 본문도 허용한다.

## 2. MainServer REST API (`:5088`) — 구현 완료

본문이 없는 요청은 —로 표시한다. 경로의 `:guid`는 라우팅 제약이다. 쿠키 필수 행은 공통 401, 잘못된 본문은 400이다.

|상태|HTTP 경로|인증|입력 → 결과|
|---|---|---|---|
|[구현 완료]|GET /Account/Login|공개|쿼리 returnUrl? → 302 Google|
|[구현 완료]|GET /Account/Login/GitHub|공개|410 Gone GITHUB_LOGIN_DISABLED. FN-001에 따라 Google 계정으로만 로그인 가능|
|[구현 완료]|GET /Account/Link/GitHub|쿠키|쿼리 returnUrl? → 302 GitHub 연동, 미로그인 시 로그인 이동|
|[구현 완료]|GET /signin-google|OAuth 미들웨어|code, state → 사용자 등록·갱신, 쿠키 설정 후 302|
|[구현 완료]|GET /signin-github|OAuth 미들웨어|code, state → 기존 사용자 연동 후 302|
|[구현 완료]|POST /Account/Logout|공개|— → 쿠키 삭제 후 302 /, 공급자 세션 유지|
|[구현 완료]|GET /api/me|쿠키|— → 200 MeResponse, 클레임·사용자 없으면 401|
|[구현 완료]|DELETE /api/me/github|쿠키|— → 204, Google 연결 조건 미충족 등 해제 실패 400|
|[구현 완료]|POST /api/me/rtc-token|쿠키|— → 200 RtcTokenResponse|
|[구현 완료]|GET /api/users|쿠키|— → 200 UserDto[] 본인과 같은 워크스페이스 멤버(Google 계정), 그리고 1:1 대화 기록이 있는 과거 상대(FN-008 읽기 전용 조회용). [전환 예정/폐기 대상] login에 이메일이 들어 있어 응답에서 제거 필요, §3 멤버 목록으로 전환|
|[구현 완료]|GET /api/workspaces|쿠키|— → 200 WorkspaceDto[] 본인 소속|
|[구현 완료]|POST /api/workspaces|쿠키|CreateWorkspaceRequest {name, repositoryUrl?} → 200 WorkspaceDto, 생성자 자동 가입, 검증 실패 400|
|[구현 완료]|PUT /api/workspaces/{workspaceId:guid}/repository|쿠키·멤버|UpdateWorkspaceRepositoryRequest {repositoryUrl?} → 200 WorkspaceDto, 403 비멤버, 400 URL 오류, 404 갱신 대상 없음|
|[구현 완료]|POST /api/workspaces/{workspaceId:guid}/join|쿠키|— → UUID로 즉시 가입, 200 WorkspaceDto 또는 404. 운영 환경은 410 DIRECT_JOIN_DISABLED. [전환 예정/폐기 대상] §3 초대·승인으로 전환|
|[구현 완료]|GET /api/workspaces/{workspaceId:guid}/members|쿠키·멤버|— → 200 UserDto[] 또는 403. [v1.5.3 구현 예정] role(pm 또는 member) 추가, login 제거|
|[구현 완료]|GET /api/github/repos|쿠키|— → 200 GitHubReposViewModel, 미연동·공급자 401은 400과 연동 안내|
|[구현 완료]|GET /health|공개|— → 200 {status:"ok", service:"main_server"}|

로그인 returnUrl은 로컬 경로만 허용하며 기본값은 `/`다. 연동 콜백은 `/?linked=github` 또는 `/?error=github_already_linked`로 이동한다. 이름은 trim 후 1~50자, 저장소는 trim 후 최대 500자의 절대 HTTP(S) URL이다. null·공백은 연결 해제다.

|DTO|응답 필드|
|---|---|
|UserDto|id(Guid), login, name?, avatarUrl?|
|WorkspaceDto|id(Guid), name, ownerId(Guid), createdAt, repositoryUrl?|
|MeResponse|user(UserDto), rtcServerUrl, gitHub(GitHubLinkStatus)|
|GitHubLinkStatus|connected(bool), username?, avatarUrl?|
|RtcTokenResponse|token, expiresAt|
|GitHubReposViewModel|user(GitHubUser), repos(GitHubRepo[])|
|GitHubUser|id(long), login, name?, html_url, avatar_url?, public_repos(int), total_private_repos(int?)|
|GitHubRepo|id(long), name, full_name, html_url, description?, language?, private(bool), fork(bool), stargazers_count(int), updated_at(DateTimeOffset)|

워크스페이스 생성 요청과 200 응답

```json
{"name":"기획팀","repositoryUrl":null}
```

```json
{"id":"<workspace-id>","name":"기획팀","ownerId":"<user-id>","createdAt":"2027-01-05T01:00:00Z","repositoryUrl":null}
```

본인 조회 200 응답

```json
{"user":{"id":"<user-id>","login":"<login>","name":null,"avatarUrl":null},"rtcServerUrl":"<rtc-server>:5130","gitHub":{"connected":false,"username":null,"avatarUrl":null}}
```

## 3. MainServer REST API (`:5088`) — 구현 현황과 예정

별도 공개 경로와 게스트 교환 외 쿠키 필수. `W`는 `/api/workspaces/{workspaceId}`, `C`는 `W/ai-cards/{cardId}`, `M`은 `W/meetings/{meetingId}`다. 기본 권한은 활성 멤버, 개인 경로는 본인, 일반 검토자는 활성 멤버다. v1.6.0 전환 후에는 아래 제안자 권한을 적용한다. 회의록 최종 승인과 Todo 완료 승인만 PM이 한다. 별도 표기 없는 성공은 200, 변경 충돌은 409다.

|상태|경로|권한·입력 → 결과|
|---|---|---|
|[v1.6.0 폐기 예정]|/api/contacts/*, /api/users/blocks/*, /api/me/contact-requests/*, /api/me/contacts/*, /api/me/blocks/*, W/contact-invitations, /api/me/invitations/*|FN-005~007 · 연락처·차단·친구 요청·연락처 초대 및 생성 시 invite_user_ids 입력 포함|
|[v1.6.0 폐기 예정]|/api/portfolios/*, /api/me/portfolio, /api/me/portfolio/merge, W/me/portfolio|FN-044~045 · 조회·수정·병합|
|[구현 완료]|POST W/invites|PM {expires_at} → 201 {invite_id, url, expires_at}|
|[구현 완료]|DELETE W/invites/{inviteId}|PM → 즉시 취소 204|
|[구현 완료]|POST /api/invites/{inviteId}/reissue-requests|로그인 사용자, 만료 링크 → 202 {request_id}|
|[구현 완료]|POST W/reissue-requests/{requestId}/approve|PM → 새 초대 발급(24시간 유효), 이전 링크 무효|
|[구현 완료]|POST /api/invites/{inviteId}/join-requests|로그인 사용자, 유효 링크 → 202 {request_id}, 멤버 권한 보류|
|[구현 완료]|POST W/join-requests/{requestId}/approve|PM 최종 승인 → {user_id}, 가입 확정|
|[구현 완료]|PUT W/pms|PM {user_ids:[한 명]} → {user_ids:[한 명]}. PM은 항상 1명이며 기존 PM은 일반 멤버가 된다. 0명·2명 이상 400 SINGLE_PM_REQUIRED. PM이 바뀌면 커밋 후 PmChanged 통지|
|[구현 완료]|POST W/archive|PM, 완료 상태 {category} → {workspace_id, category}|
|[구현 완료]|GET /api/me/archives|category? → 본인 완료 워크스페이스 목록|

[v1.6.0 구현 예정] FN-002는 초대 링크 URL → 로그인 → 가입 요청 → PM 승인 또는 거절로 통일한다. ID 직접 가입을 차단하고 단일 PM과 기본 채널을 유지한다. PM 변경은 멤버 수와 함께 잠그고 검사한다.

[v1.6.0 폐기 예정] `contact_requests`, `contacts`, `user_blocks`, `workspace_contact_invitations`, `portfolios`는 코드 정리 및 009+ SQL DROP까지만 유지한다.

### 외부 게스트 1회용 회의 URL (FN-046 · 필수)

|상태|경로|입력 → 결과|
|---|---|---|
|[v1.6.0 구현 예정]|POST M/guest-invites|시작자·PM {expires_at} → 201 {invite_id, url, expires_at}. 초대 링크 화면을 재사용한다|
|[v1.6.0 구현 예정]|DELETE /api/workspaces/{workspaceId}/meetings/{meetingId}/guest-invites/{inviteId}|시작자·PM → 미사용 링크 회수 204|
|[v1.6.0 구현 예정]|POST /api/meeting-guest-invites/{token}/exchange|로그인 없이 {nickname, subtitle_lang(ko 또는 en)} → 단기 순환 Guest JWT|

`meeting_guest_invites(invite_id, meeting_id, workspace_id, token_hash, created_by, expires_at, used_at, revoked_at, guest_nickname, subtitle_lang, created_at)`에 초대 토큰은 해시로만 저장한다. 교환 시 닉네임과 자막 언어를 기록한다. 같은 트랜잭션에서 회의 행을 잠그고 실제 진행 중인지 확인한다. 예약 시작 전에는 소비하지 않는다. 아래 갱신이 한 행을 반환하고 커밋된 경우만 발급한다.

```sql
UPDATE meeting_guest_invites SET used_at = now(), guest_nickname = $2, subtitle_lang = $3
WHERE token_hash = $1 AND used_at IS NULL AND revoked_at IS NULL AND expires_at > now()
RETURNING invite_id, meeting_id;
```

`role=guest`의 권한 범위는 `meeting_id` 하나다. 전용 회의 연결에서 해당 음성·실시간 자막만 허용하고 모든 워크스페이스 REST·SignalR은 403 Forbidden이다. 멤버 정원·승인·동의에서 제외한다. 종료 전이와 원자적으로 세션·갱신을 무효화하고 게스트 SignalR·WebRTC를 끊으며 PC1 음성 수집도 차단한다.

### 승인 카드와 AI 질의

|상태|경로|입력 → 결과|
|---|---|---|
|[구현 완료]|GET W/ai-cards|status?, source_type? → ApprovalCard[], 음성 일정 제외|
|[구현 완료]|GET C|→ {card, form, execution_status}|
|[구현 완료]|PATCH C|검토자 {expected_version, form} → 수정한 pending 카드, version+1 (현행: 활성 멤버 즉시 실행·호출자 OAuth / v1.6.0 제안자 전용·2단계 동의·제안자 OAuth 전환 예정)|
|[구현 완료]|POST /api/workspaces/{workspaceId}/ai-cards/{cardId}/approve|검토자 {expected_version, form?} → 202 {card, event_id, execution_status, result_id, error}. 담당자 미확정 400 UNASSIGNED (현행: 활성 멤버 즉시 실행·호출자 OAuth / v1.6.0 제안자 전용·2단계 동의·제안자 OAuth 전환 예정)|
|[구현 완료]|POST C/reject|검토자 {expected_version, reason?} → rejected 카드, 실행 없음 (현행: 활성 멤버 즉시 실행·호출자 OAuth / v1.6.0 제안자 전용·2단계 동의·제안자 OAuth 전환 예정)|
|[구현 완료]|POST C/retry|검토자 {expected_version, event_id} → 202 실패 단계 재개. 응답은 승인과 같음. 외부 실행 결과를 알 수 없으면 409 UNKNOWN_RESULT (현행: 활성 멤버 즉시 실행·호출자 OAuth / v1.6.0 제안자 전용·2단계 동의·제안자 OAuth 전환 예정)|
|[v1.6.0 구현 예정]|POST C/consent|현재 회차 대상자 {decision: "agree" \| "reject", version} → {card_id, consent_round, status, version, agreed_count, total_count}. 두 정수는 현재 회차의 동의 인원과 전체 대상 인원이다. 권한 없음 403, 이전 버전·회차 409|
|[구현 완료]|GET W/ai/active-jobs|→ {job_id, workspace_id, kind, phase, seq}[]. Ambient 미설정·장애 시 200 [] (NFR-13)|
|[v1.5.1 구현 예정]|GET M/minutes|→ {title, body, version, status}|
|[v1.5.1 구현 예정]|PATCH M/minutes|검토자 {expected_version, body} → 갱신 회의록|
|[v1.5.1 구현 예정]|POST M/minutes/approve|PM {expected_version} → 최종 승인 시 서버에 HTML 회의록 저장(FN-013) 후 {status, audio_deleted_at}|
|[v1.5.1 구현 예정]|POST W/ai/questions|{question, meeting_id?} → 202 {request_id}, §4 개인 스트림|
|[v1.5.1 구현 예정]|GET W/ai/questions/{requestId}|질문자 → §5 QA 결과 또는 처리 중 202|
|[v1.5.1 구현 예정]|POST W/ai/questions/{requestId}/share|질문자 {meeting_id} → 수신자별 원문 ACL 재검사 후 shared 결과, 미허용 전송 차단|

**[v1.6.0 구현 예정] 승인 카드** `pending → awaiting_consent → approved → executed`. 음성 일정 미리보기(FN-016)와 PM 전용 회의록·Todo 완료 승인은 별도 절차다.

1. MainServer가 발화자(멀티턴은 첫 발화자)를 카드의 `proposer_id`로 지정한다. 화자가 모호하거나 게스트 발화·종료 보정으로 생성된 경우 회의 시작자 또는 워크스페이스 PM을 지정한다. 활성 멤버인 제안자만 pending 카드의 수정·승인·반려가 가능하다.
2. 1차 승인 시 제안자와 게스트를 제외한 활성 멤버 중 일정은 지정 참여자(미지정 시 전원), Todo는 담당자들, 결정·요약은 전원을 `approval_card_consents(card_id, consent_round, user_id, decision, decided_at)`에 고정한다. 처음부터 대상이 없으면(1인 팀·본인 Todo) 즉시 승인·실행 절차로 간다.
3. `awaiting_consent`에서는 내용 수정·자동 병합을 금지한다. 현재 회차 대상자만 투표하며 전원 동의가 필요하다. 한 명이라도 거절하면 해당 표를 보존하고 즉시 rejected로 종료한다. 변경이 필요하면 반려 후 재생성한다.
4. 이탈로 대상이 비거나 제안자·필수 담당자가 이탈하면 자동 승인 없이 PM을 새 제안자로 지정하고 pending으로 돌린다. `consent_round`를 올려 이전 표를 무효화한다. 미승인 만료는 최초 `created_at`부터 30일이다.
5. 마지막 동의(최초 대상이 없으면 1차 승인)와 `approval_cards.status = 'approved'`, `external_sync_jobs` 대기 행을 한 트랜잭션으로 커밋한다. `(proposer_id, version, idempotency_key)`를 고정하고 커밋 후 제안자의 OAuth 토큰으로 비동기 MCP를 호출한다.

1차 승인 후 동의 대기 중에는 외부 실행을 시작하지 않는다. §4의 동의 이벤트로 진행을 갱신한다. executed는 즉시 오버레이와 재접속 기본 목록에서 제거하고 `approval_cards`·`activity_logs`에 보존한다. 결과는 해당 탭에서 확인한다([UI 설계서](UI_SPEC.md), FN-021). failed는 재시도용으로, unknown_result는 “외부 결과 확인 필요 (자동 재전송 차단)”으로 계속 표시한다.

- 화자 겹침·대명사 모호 시 `UNASSIGNED`로 표시하고 사람이 유효 멤버를 지정할 때까지 배정 승인·실행을 차단한다.
- 회의록 검토 완료 후 PM의 최종 확인에 원음 삭제 동의를 포함한다. 승인 직후 원음을 삭제하고 미승인 원음은 회의 종료 7일 후 자동 만료한다. 전사는 별도 보존한다.
- [v1.6.0 구현 예정] 명시적 L1~L3 질의는 오버레이 AI 창 ‘AI 물어보기’ 탭(FN-022, WBS 7.5)에서만 M5를 우회해 P0로 직행한다. P0와 ACL 백엔드가 준비될 때까지 진입을 막는다. 행동 후보를 중복 생성하지 않는다. 답변은 결정·근거·상태와 출처를 표시한다. UI의 ‘논의중’에 대응하는 전송값은 `[논의 중]`이다.

|상태|경로|입력 → 결과|
|---|---|---|
|[v1.5.1 구현 예정]|GET W/resources|→ {resource_id, title, file_id?}[]|
|[v1.6.0 구현 예정]|POST W/resources|FN-036 필수 · multipart file, title? → 201 {resource_id, file_id}. 스트리밍 중 100 MiB 초과 413 FILE_TOO_LARGE, 매직 바이트와 MIME 불일치·실행 확장자 또는 실행 형식 400 FILE_TYPE_BLOCKED|
|[v1.6.0 구현 예정]|GET W/resources/{resourceId}/preview|FN-033 · 서버가 생성한 승인 회의록은 정화한 HTML(text/html)로 웹 미리보기. 업로드 파일은 PNG/JPEG/WebP/GIF, 샌드박스 PDF, 정화한 Markdown/Text 미리보기 허용. SVG·HTML은 미리보기 금지, 다운로드만 허용(Content-Disposition: attachment)|
|[구현 예정]|GET W/resources/{resourceId}/pdf|FN-033 · 활성 멤버 → 승인 회의록을 PDF로 변환해 다운로드(200 application/pdf, Content-Disposition: attachment)|
|[구현 예정]|DELETE W/resources/{resourceId}|FN-033·036 · 워크스페이스 활성 멤버 누구나 확인 창을 거쳐 회의록 또는 공유 파일 삭제 → 204. 공유 파일은 `shared_files.deleted_at`으로 논리 삭제하고 채팅에 “삭제된 파일” 표시|
|[v1.5.2 구현 예정]|GET W/resources/{resourceId}?language=ko|FN-034 · 원문 버전·언어별 번역 캐시 재사용, 실패한 부분만 재시도|
|[구현 완료]|GET W/github/activities|FN-035 · 브랜치(branch?), 팀원(author?), 기간(from?, to?) → 연결 저장소의 브랜치 목록과 커밋·PR 이력. 현재 코드는 branch만 지원|
|[v1.5.2 구현 예정]|POST W/meeting-reservations|FN-012 · {title, start, end} → 201 예약, 과거 시작 400 PAST_START_TIME, 종료 ≤ 시작 400 INVALID_TIME_RANGE|
|[v1.5.2 구현 예정]|GET W/meeting-reservations|from, to → 예약 목록|
|[v1.5.2 구현 예정]|POST W/events|FN-024 · {scope, title, start, end} → 201 확정 일정|
|[v1.5.2 구현 예정]|PATCH W/events/{eventId}|{expected_version, changes} → 갱신 일정, 409 EVENT_VERSION_CONFLICT|
|[v1.5.2 구현 예정]|DELETE W/events/{eventId}|쿼리 expected_version → 204, 409 EVENT_VERSION_CONFLICT|
|[v1.5.2 구현 예정]|PUT W/calendar/shared|PM {calendar_id} → 팀 공용 캘린더 지정 204|
|[v1.5.2 구현 예정]|GET W/calendar?scope=all\|personal\|team|FN-023·025·026 · from, to → 선택 범위의 확정 일정·허용된 음성 미리보기. 일정별 출처(source)와 담당자(assignee) 포함|
|[v1.5.1 구현 예정]|PATCH W/calendar/{candidateId}|검토자 {expected_version, form} → 수정 미리보기|
|[v1.5.1 구현 예정]|DELETE W/calendar/{candidateId}|검토자 쿼리 expected_version → 후보 폐기 204, 외부 삭제 없음|
|[v1.5.1 구현 예정]|POST W/calendar/{candidateId}/confirm|검토자 {expected_version, operation, form} → 202 {event_id}, 신규·변경·취소 명시|
|[v1.5.1 구현 예정]|GET W/goals|→ {goal_id, title, description?, start?, end?, milestones[], progress, version}[]. progress는 PM이 승인한 Todo 비율로 서버가 계산하며 Todo가 없으면 0|
|[v1.5.1 구현 예정]|POST W/goals|PM {title, description?, start?, end?, milestones?} → 201 목표|
|[v1.5.1 구현 예정]|PATCH W/goals/{goalId}|PM {expected_version, title?, description?, start?, end?, milestones?} → 갱신 목표. progress 직접 수정 불가 400|
|[v1.5.2 구현 예정]|GET W/todos/{todoId}|FN-030 · 본인 Todo와 GitHub 커밋·PR 완료 판단 근거|
|[v1.5.2 구현 예정]|PATCH W/todos/{todoId}|본인 {completed:false} → 승인된 완료를 해제. true는 받지 않으며 아래 완료 요청을 사용|
|[v1.5.2 구현 예정]|POST W/role-proposals|FN-031~032 · PM {event_id, goal_id} → AI 역할 분배안 201, 일정 미확정 409 SCHEDULE_NOT_CONFIRMED, 목표 누락 409 GOAL_REQUIRED|
|[v1.5.2 구현 예정]|GET W/role-proposals|PM → 분배안 목록|
|[v1.5.2 구현 예정]|PATCH W/role-proposals/{proposalId}|PM {expected_version, assignments[]} → 수정 분배안|
|[v1.5.2 구현 예정]|POST W/role-proposals/{proposalId}/accept|PM {expected_version} → 담당자별 개인 Todo 일괄 생성 {todo_ids[]}, 재수락 409 PROPOSAL_ALREADY_ACCEPTED|
|[v1.5.2 구현 예정]|GET W/me/activities|본인 활동 이력|
|[구현 완료]|GET W/ai-config|FN-042 · 워크스페이스 활성 멤버 조회 가능 → {provider, model, configured}. 현재 코드는 PM 제한으로 수정 필요|
|[구현 완료]|PATCH W/ai-config|PM {provider, model} → 환경 정책 내 설정 갱신|
|[v1.5.1 구현 예정]|GET W/dashboard|→ {goals[], upcoming_events[], pending_count}|
|[구현 완료]|GET /api/me/settings|FN-037 · → {language, llm, connections[]}. llm은 읽기 전용. 연동 정보에는 provider, connected와 Google 계정 이름 포함(현재 코드는 이름 미반환)|
|[구현 완료]|PATCH /api/me/settings|{language?} → 설정. llm 지정 시 400 WORKSPACE_AI_CONFIG_ONLY. AI 모델은 PM이 워크스페이스 설정(PATCH W/ai-config)에서만 변경(FN-042)|
|[구현 완료]|POST /api/me/vault/{provider}/connect|google → 302 OAuth 동의, github → 302 /Account/Link/GitHub|
|[구현 완료]|GET /api/me/vault/google/callback|code, state 검증 → 금고 저장 후 302 설정 화면|
|[구현 완료]|DELETE /api/me/vault/{provider}|본인 Google 또는 GitHub 연동 해제 204|
|[구현 완료]|DELETE /api/me|본인 재확인 → 단독 PM인 팀이 있으면(완료된 팀 포함) 409 SOLE_PM. 탈퇴 시 개인정보·토큰 삭제, 세션 종료, 팀 대화 작성자 익명화 후 204 (NFR-11)|

확정 일정 DTO는 `{event_id, scope, owner_id, title, start, end, version}`이다. 서버가 personal은 본인 ID, team은 워크스페이스 ID로 owner_id를 지정한다. all은 조회 전용이다. 외부 매핑은 §6을 따른다.

**FN-042** 개발·테스트(v1.6.0)는 로컬 PC2(RTX 3070 8GB, Qwen4) 단독으로 토큰 비용 0원이며 외부 자동 폴백을 금지한다. 실제 배포에서는 Stateless 추론 계층 뒤에 팀별 외부 상용 API(BYOK)를 교체 연결할 수 있다. 개인 설정은 팀 정책을 따른다.

### v1.6.0 화면 연동 보완

화면에 필요한데 앞의 표에 없던 항목이다. 변경 요청의 버전 충돌, 멱등 키, 권한 검사는 위와 같다.

|상태|경로|권한·입력 → 결과|
|---|---|---|
|[v1.5.3 구현 예정]|GET W/ai-cards, GET C|기존 응답에 아래 `view`를 추가|
|[구현 완료]|POST C/correct|활성 멤버 {expected_version, reason?} → pending 채팅 카드를 잡담으로 정정하고 실행 없이 rejected 처리(기본 사유 FP_CORRECT). v1.6.0 제안자 전용·fp_fix 기록 예정|
|[v1.5.3 구현 예정]|GET W/meetings|state=active\|ended, cursor? → {meeting_id, title, state, started_by, started_at, ended_at?, participant_count, member_count, pending_event_count, minutes_status}[]|
|[v1.5.3 구현 예정]|GET M/participants|→ {user_id, name, avatar_url}[]|
|[v1.5.3 구현 예정]|GET M/transcript|after_seq?, limit? → 확정 자막 VoiceUtteranceEvent[], 늦게 들어온 참가자와 재연결에 사용|
|[v1.5.3 구현 예정]|GET M/minutes, PATCH M/minutes|body 대신 sections {summary, decisions[], todos[]}. 응답에 audio_expires_at 추가|
|[v1.5.3 구현 예정]|GET W/todos|assignee_id?, status? → {todo_id, title, assignee_id, due?, status, evidence[], result_files[], version}[]. status는 open, completion_pending, done|
|[v1.5.3 구현 예정]|POST W/todos/{todoId}/completion-requests|담당자 {expected_version, note?, file_ids[]?} → completion_pending. 완료 표시와 결과 파일 게시가 모두 이 경로를 사용|
|[v1.5.3 구현 예정]|POST W/todos/{todoId}/approve-completion|PM {expected_version} → done, 달성률 재계산|
|[v1.5.3 구현 예정]|POST W/todos/{todoId}/keep-open|PM {expected_version, reason?} → open|
|[v1.5.3 구현 예정]|GET /api/workspaces|각 항목에 my_role, status(active 또는 completed) 추가. 완료한 워크스페이스도 포함|
|[v1.5.3 구현 예정]|GET /api/invites/{inviteId}|로그인 불필요 → {workspace_name, status}. status는 valid, expired, revoked, used. 그 밖의 정보는 비공개|
|[v1.5.3 구현 예정]|GET W/invites|PM → {invite_id, url, expires_at, single_use, status}[]|
|[v1.5.3 구현 예정]|POST W/invites|기존 입력에 single_use? 추가|
|[구현 완료]|GET W/join-requests, GET W/reissue-requests|PM → 대기 중인 요청 {request_id, invite_id, user_id, name, avatar_url}[]|
|[구현 완료]|POST W/join-requests/{requestId}/reject|PM → 204, 이미 처리한 요청은 409 REQUEST_NOT_PENDING|
|[구현 완료]|POST W/reopen|PM → 완료한 워크스페이스를 active로 전환. 완료 상태의 변경 요청은 409 WORKSPACE_COMPLETED(재개 제외)|
|[v1.6.0 제외]|GET·PUT /api/me/profile|FN-045 제외|
|[v1.5.3 구현 예정]|GET W/resources|q?, type?, from?, to? → 기존 항목에 type, size, uploaded_by, created_at 추가. type은 minutes, file만 허용|
|[v1.5.3 구현 예정]|GET W/resources/{resourceId}/download|멤버 → 파일 스트림|
|[v1.5.3 구현 예정]|POST W/translations|{items:[{type, id}], language} → {items:[{type, id, text, status}]}. type은 FN-041의 대상(워크스페이스 채팅 메시지, 1:1 메시지, 승인 카드, AI 답변, 회의록, 알림, 일정, Todo, 목표)이다. 원문·언어별 캐시 재사용. 1:1 메시지는 화면 표시용 번역만 허용하고 Ambient 수집·AI 기억·검색·질의응답에서 제외한다|

**세 문서에서 근거를 확인할 항목** 요구사항 정의서·기능 명세서·WBS와 대조해 추가 확인이 필요한 사항이다.

|항목|상태|확인할 것|
|---|---|---|
|워크스페이스 생성의 repositoryUrl|구현 완료|FN-002의 입력에 없다. FN-038의 연결 대상 저장소(선택)와 ERD `workspaces.repository_url`에는 있다|
|GET W/dashboard의 upcoming_events, pending_count|구현 예정|FN-029의 출력은 전체 목표, 달성률, 팀원별 Todo다|
|L3 검색에서 개인 일정 전체 제외(§5)|구현 예정|FN-022는 "타인의" 개인 일정만 제외한다. 본인 개인 일정은 AI 창에서 묻는다|
|timezone과 워크스페이스 시간대(§5)|일부 구현|세 문서와 ERD에 시간대 설정이 없다. 현재 Ambient 코드는 UTC로 고정했다|
|상태와 종류 이름|일부 구현|ERD와 이름이 다르다. 아래 표에 나란히 적었다. 어느 쪽으로 맞출지 정한다|
|Todo의 note와 reason|일부 구현|FN-030과 ERD에 사유나 메모가 없다|

**ERD와 다른 상태 이름** ERD v1.6.0과 SQL 003·006·009를 기준으로 API 표현과 저장 값을 대조한다.

|대상|이 문서|ERD v1.6.0 및 SQL 구현|
|---|---|---|
|승인 카드|draft, reconciling, pending, awaiting_consent, approved, rejected, executed|`approval_cards.status` draft, reconciling, pending, awaiting_consent, approved, rejected, executed. awaiting_consent는 동의 대기 상태이며 SQL 009는 `proposer_id`와 `consent_round`(기본 1)를 추가한다|
|외부 실행|queued, executed, failed, unknown_result. 일정 동기화는 synced, pending, failed, not_connected|`external_sync_jobs.status` 기본값 queued(SQL 003), 실행 결과 executed, failed, unknown_result|
|할 일|open, completion_pending, done|`todos.status` TODO, PENDING_APPROVAL, DONE|
|초대|valid, expired, revoked, used|`workspace_invites`는 `expires_at`, `cancelled_at`으로 계산 (`status` 컬럼은 SQL 008에서 삭제됨)|
|회의|active, ended|`meetings.status` IN_PROGRESS, CLOSING, ENDED, APPROVED|
|자료 종류|minutes, file|`documents.doc_type`은 MEETING_NOTE만 사용. CHAT_SUMMARY 생성·자료실 등록 및 조회는 2/5 기능 동결 이후로 연기(FN-010·033). 파일은 `shared_files`|

**아직 API가 없는 기능** DM 첨부파일 올리기와 내려받기(FN-008, 선택), AI 제공자의 키와 접속 주소 등록(FN-042).

**카드 승인의 현재 구현** 상태 변경과 외부 실행 요청까지 구현했다. 할 일, 결정, 내부 요약의 저장(FN-021), 일정의 내부 DB 선저장(FN-026), 미연동 계정 차단(FN-020)은 아직 없다.

**카드 표시 정보** 모델이 낸 카드(§5)와 분리해 MainServer가 만든다.

```json
{
  "view": {
    "kind": "event_update",
    "title": "검토 회의",
    "summary": "시작 시간을 한 시간 늦춥니다.",
    "form": {"title": "검토 회의", "start": "2027-01-08T06:00:00Z", "end": "2027-01-08T07:00:00Z", "all_day": false, "scope": "team"},
    "changes": [{"field": "start", "before": "2027-01-08T05:00:00Z", "after": "2027-01-08T06:00:00Z"}],
    "similar_events": [],
    "source": {"label": "팀 대화", "speaker": "<speaker-label>", "at": "2027-01-05T01:00:00Z", "group_id": "<source-group-id>"},
    "targets": [{"service": "internal"}, {"service": "google_calendar", "account": "proposer", "connected": true}]
  }
}
```

- kind는 event_create, event_update, event_cancel, meeting_reservation, todo, decision, minutes, resource, github_issue다. form은 kind별 편집 항목만 가진다.
- similar_events가 2건 이상이면 사용자가 하나를 고르거나 새 일정을 선택할 때까지 승인은 409 TARGET_REQUIRED다.
- targets의 connected가 false이면 외부 전용 작업은 승인할 수 없다. 일정은 승인할 수 있고 연결한 뒤 동기화한다.

**일정** `POST W/events`, `PATCH W/events/{eventId}`, `GET W/calendar`에 all_day, attendee_ids[], description을 추가한다. 응답에는 kind(event, meeting, todo)와 sync_status(synced, pending, failed, not_connected)를 넣는다. 회의 일정 후보에는 speaker, quote, change(create, update, cancel)를 넣는다. `POST W/meeting-reservations`에는 attendee_ids[]를 추가한다.

[v1.6.0 폐기 예정] 채팅 `@puzzle` 호출, `RoomAnswerChunk`·`RoomAnswerCompleted`, `/internal/room-questions`, `puzzle_ai` 메시지 저장·전송을 폐기한다.

### 통합 알림 (FN-047 · 필수)

|상태|경로|입력 → 결과|
|---|---|---|
|[v1.6.0 구현 예정]|GET /api/notifications|본인 → {id, category, payload, created_at, read_at?}[]|
|[v1.6.0 구현 예정]|POST /api/notifications/{id}/read|본인 알림 읽음 204|
|[v1.6.0 구현 예정]|POST /api/notifications/read-all|본인 전체 읽음 204|
|[v1.6.0 구현 예정]|GET /api/me/notification-settings|본인 → 아래 설정 전체|
|[v1.6.0 구현 예정]|PATCH /api/me/notification-settings|본인 → 지정한 boolean만 변경하고 전체 설정 반환|

`notifications`는 `UNIQUE(user_id, dedup_key)`로 중복을 막는다. `user_notification_settings`에 사용자별 전체 enabled와 chat_dm, approval_consent, meeting, schedule_deadline, todo를 저장한다. 5개 항목에는 전체 OFF가 우선한다. PM 위임 시 `PmChanged`(FN-003)는 시스템 필수 알림으로 전체 OFF와 항목별 설정에 관계없이 워크스페이스 멤버 전원에게 전달한다. 일정·Todo 수정 또는 삭제 시 기존 예약 알림을 취소하고 발송 직전 활성 멤버십과 설정을 재검사한다. 알림을 꺼도 동의 대상과 전원 동의 요건은 유지한다.

## 4. RtcServer REST & SignalR Hub (`:5130`)

|상태|경로·호출|입력 → 결과|
|---|---|---|
|[구현 완료]|GET /health|공개 → 200 {status:"ok", service:"rtc_server"}|
|[구현 완료]|GET /dev/token/{userId:guid}|Development 전용, 인증 없음 → 200 {token}, 운영 비활성|
|[구현 완료]|GET /api/messages/workspace/{workspaceId:guid}|JWT, limit? → 200 WorkspaceMessageDto[], 비멤버 403|
|[구현 완료]|GET /api/messages/dm/{otherUserId:guid}|JWT, limit? → 상대가 보낸 미읽음 전체 읽음 처리 후 200 DirectMessageDto[] 양방향|
|[구현 완료]|SignalR /hubs/chat|JWT 필수, 서버 호출 성공 시 반환값 없음|
|[구현 완료]|JoinWorkspace(Guid workspaceId)|멤버 검사 후 현재 연결을 그룹에 추가|
|[구현 완료]|LeaveWorkspace(Guid workspaceId)|현재 연결을 그룹에서 제거|
|[구현 완료]|SendWorkspaceMessage(Guid workspaceId, string content)|멤버 검사·저장 후 그룹에 전송|
|[구현 완료]|SendDirectMessage(Guid receiverId, string content)|활성 공통 워크스페이스 검사·저장 후 수신자 연결들과 호출 연결에 전송. 자신에게 보내면 HubException INVALID_RECIPIENT, 활성 공통 워크스페이스가 없거나 탈퇴한 상대면 DM_NOT_ALLOWED|
|[구현 완료]|ReceiveWorkspaceMessage(WorkspaceMessageDto)|그룹 수신 {id(long), workspaceId, senderId, content, createdAt}|
|[구현 완료]|ReceiveDirectMessage(DirectMessageDto)|DM 수신 {id(long), senderId, receiverId, content, isRead(bool), createdAt}|

인증 실패 401. limit은 정수 쿼리로 기본 50, 1~100으로 보정하며 파싱 오류는 400이다. 사용자·워크스페이스는 GUID다. 전송 시 빈 값·공백은 무시한다. `MaxMessageLength = 2000`(.NET string.Length) 초과 또는 입장·단체 전송 시 비멤버이면 HubException이다.

[구현 완료] FN-008 · `direct_messages` 대화 생성·전송마다 양측의 공통 워크스페이스 활성 멤버십을 검사한다. 탈퇴로 공통 소속이 사라져도 기존 내역은 두 당사자만 읽기 전용으로 조회한다. 모든 1:1 DM은 Ambient 수집·M5·P0/P1·기억·검색에서 제외한다. 자신에게 전송하면 INVALID_RECIPIENT, 공통 소속이 없으면 DM_NOT_ALLOWED다.

[v1.6.0 구현 예정] FN-036 · 채팅에 끌어 놓은 파일은 §3 업로드 검증 후 `shared_files`에 자동 등록한다. SendWorkspaceMessage와 수신 DTO에 file_id?를 추가하고 파일만 있는 메시지도 허용한다. `workspace_messages.file_id`는 같은 워크스페이스의 `shared_files`를 복합 FK `(workspace_id, file_id)`로 참조한다. `shared_files.deleted_at`이 설정되면 메시지에 “삭제된 파일”을 표시한다.

### Voice 1.5와 SignalR 통지

|상태|방향·이름|동작|
|---|---|---|
|[v1.5.1 구현 예정]|SignalR /hubs/meeting|JWT, 쿼리 토큰 허용 경로에 명시적으로 추가|
|[v1.5.1 구현 예정]|호출 StartMeeting(workspaceId, title)|멤버 → {meeting_id, state}, 시작자 저장|
|[v1.5.1 구현 예정]|호출 JoinMeeting(meetingId)|진행 중 회의에 소속 멤버 참가, 게스트 제외 고유 참가자 수 ≤ 워크스페이스 인원|
|[2/5 기능 동결 이후로 연기]|호출 PauseMeeting(meetingId), ResumeMeeting(meetingId)|FN-013 · 시작자이면서 현재 멤버만 녹음 중단·재개, Draft 유지|
|[v1.5.1 구현 예정]|호출 EndMeeting(meetingId)|시작자 전용. 시작자 이탈·연결 장애 시 PM이 강제 종료하거나 종료 권한을 인계받는다. Closing 진입 한 번|
|[v1.5.3 구현 예정]|수신 ParticipantChanged(meeting_id, participants[])|참여자 접속 상태 통지|
|[v1.6.0 폐기 예정]|수신 RoomAnswerChunk(request_id, message_id, index, text), RoomAnswerCompleted(message)|채팅 `@puzzle` 답변. 해당 워크스페이스 채팅 그룹 전체, 채팅 허브로 전달|
|[구현 완료]|수신 PmChanged(workspace_id, user_id)|시스템 필수 알림(FN-003, FN-047 설정 무관). 워크스페이스 그룹 전체, user_id는 새 PM. 채팅 허브로 전달|
|[v1.6.0 폐기 예정]|수신 ContactRequestReceived(request_id)|친구 요청 수신자|
|[v1.6.0 폐기 예정]|수신 InvitationReceived(invitation_id)|팀 초대 수신자|
|[v1.5.2 구현 예정]|수신 TodoChanged(todo_id)|담당자에게 완료·해제 등 변경 통지|
|[v1.5.2 구현 예정]|수신 DashboardChanged(workspace_id)|팀 멤버에게 대시보드 갱신 통지|
|[v1.6.0 구현 예정]|수신 TranslationUpdated(meeting_id, uttr_id, seq, target_lang, translated_text, source_version)|§5 선호 언어 한 줄 갱신|
|[v1.5.1 구현 예정]|수신 TranscriptUpserted(VoiceUtteranceEvent)|회의 그룹에 §5 병합 결과 전파, 같은 키 자막 교체|
|[v1.5.1 구현 예정]|수신 MeetingStateChanged(meeting_id, state, last_uttr_seq?)|경계 고정 후에만 seq 제공|
|[구현 완료]|수신 AnalysisChanged({job_id, workspace_id, kind, phase, seq})|단일 JSON 객체 1개로 전송. 작업 상태 변경. qa는 질문자 본인, minutes·approval_card는 워크스페이스 그룹(채팅 허브)|
|[v1.6.0 구현 예정]|수신 ApprovalCardConsentRequested(card_id, consent_round, version)|동의 대상자에게 요청|
|[v1.6.0 구현 예정]|수신 ApprovalCardConsentUpdated(card_id, consent_round, version, status, agreed_count, total_count)|제안자·대상자에게 현재 회차 동의 인원과 전체 대상 인원(각각 정수)을 전달해 “2/3 동의”로 표시|
|[v1.6.0 구현 예정]|수신 NotificationCreated(notification)|§3 설정을 통과한 수신자 본인|
|[v1.5.1 구현 예정]|수신 CandidateChanged(card)|PC2 검증과 서버 근거 확인 후 Draft 또는 채팅 pending 표시|
|[v1.5.1 구현 예정]|수신 AnswerChunk(request_id, index, text), AnswerCompleted(result)|질문자 전용, 검증된 answer_stream을 1부터 순서대로 전송, 최종 QA 객체로 동기화|
|[v1.5.1 구현 예정]|수신 AnswerShared(result)|공유 선택 후 허용된 회의 멤버만 수신|
|[v1.5.1 구현 예정]|수신 ExecutionChanged(event_id, status, version)|MainServer 실행 결과를 권한 있는 UI에 회신|

회의 전용 이벤트는 회의 허브, 그 밖의 통지는 채팅 허브에서 전달한다. 음성은 JWT로 권한을 확인한 뒤 클라이언트가 PC1과 WebRTC로 직접 연결한다(WBS 5.4, 12/23 확정). 연결 절차의 세부 계약은 아직 없다.

확장 오버레이 AI 창은 `AnalysisChanged({job_id, workspace_id, kind, phase, seq})`의 단일 JSON 객체에서 작업별 최신 seq만 반영한다. kind는 minutes, approval_card, qa이며 started에서 “작업중이에요”와 퍼즐 조립 애니메이션을 표시한다. completed·failed는 해당 작업을 제거하고 남은 작업이 없거나 연결이 끊기면 표시를 지운다. 재접속·TTL 만료 시 `GET /api/workspaces/{workspaceId}/ai/active-jobs`로 권한 있는 진행 작업만 복구한다. QA는 질문자에게만 보인다.

`Draft → Closing → Reconciling → Pending Approval → Awaiting Consent → Approved → Executed`. Draft에서는 승인 버튼을 숨기고 시간 일정은 점, 종일·기간은 띠로 표시한다. Closing은 회의 상태다. §5 경계 보정이 끝나면 Pending Approval에서 음성 일정은 캘린더로만, 나머지는 pending 카드로 보낸다. §3 승인·동의 후 저장·필요한 동기화가 모두 성공해야 Executed다.

## 5. 내부 서비스 API (Server-to-Server)

음성은 §4의 WebRTC 직접 연결을 사용하며 RtcServer는 오디오 청크를 중계하지 않는다. 모든 내부 API 경로는 내부 서비스 인증과 발신 권한을 검사한다. 다음 표의 이벤트 본문은 [동결본 §2](AI_PIPELINE_SPEC.md)의 원형을 유지한다. 라우팅 정보는 경로·헤더로 분리한다. 내부 질의·검색에는 MainServer가 인증 정보와 현재 ACL로 생성한 `X-Viewer-Id`, `X-Acl-Version`을 전달한다. 클라이언트 제공값은 폐기하고 누락·불일치 시 거부한다.

|상태|발신 → 수신 · 경로|입력 → 응답|
|---|---|---|
|[v1.5.2 구현 예정]|Ambient → MainServer POST /internal/identity-slots|{workspace_id, source_ids[]} → 200 {identity_slots[]} 후보 ID·버전·작업 키 발급|
|[v1.5.2 구현 예정]|Ambient → MainServer POST /internal/questions/{requestId}/result|P0 QA 진행 청크 또는 동결 최종 결과 → 204, §4 질문자에 전달|
|[v1.6.0 폐기 예정]|RtcServer → MainServer POST /internal/room-questions|{workspace_id, message_id, question} → 202 {request_id}. audience=workspace로 처리|
|[v1.5.1 구현 예정]|PC1 → RtcServer POST /internal/voice/utterances|VoiceUtteranceEvent → 커밋 후 200 {uttr_id, seq}, 선도착 보류 202는 저장 ACK에서 제외|
|[v1.5.1 구현 예정]|RtcServer → PC1 POST /internal/stt/flush|{workspace_id, meeting_id} → 200 {segments:[{uttr_id, seq}]} 최종 목록|
|[구현 완료]|RtcServer → Ambient POST /internal/events/chat|ChatMessageEvent → 202 기억·행동 분기 (채팅 P1 대기 배치 최대 10건 병합)|
|[구현 완료]|RtcServer → Ambient POST /internal/events/voice|VoiceUtteranceEvent → 202 기억·행동 분기|
|[구현 완료]|MainServer → Ambient POST /internal/questions|{request_id, workspace_id, question, meeting_id?} → 202 P0 또는 503|
|[구현 완료]|RtcServer → Ambient POST /internal/reconcile|{workspace_id, meeting_id, last_uttr_seq} → 202 P2|
|[구현 완료]|Ambient → MainServer GET /internal/ai-cards/pending?workspace_id=&source_type=|최근 10분 열린 pending 카드 목록 (출처 격리·멀티턴 병합용)|
|[구현 완료]|Ambient → MainServer POST /internal/ai-cards|ApprovalCard[] → 신규 INSERT 또는 merge_card_id+expected_version+source_type 조건부 UPDATE ({inserted, merged})|
|[구현 완료]|MainServer → RtcServer POST /internal/events/ai-cards|워크스페이스 그룹에 ReceiveAiCardCreated SignalR 즉시 푸시|
|[구현 완료]|MainServer → RtcServer POST /internal/events/pm-changed|{workspace_id, user_id} → 202, 워크스페이스 그룹에 PmChanged SignalR 푸시|
|[구현 완료]|MainServer → Ambient GET /internal/ai/active-jobs?workspace_id=&viewer_id=|활성 작업 목록 조회 (qa는 viewer_id 본인 한정, TTL 만료 제외)|
|[구현 완료]|Ambient → RtcServer POST /internal/events/analysis-changed|{job_id, workspace_id, kind, phase, seq, viewer_id?} → 202, qa는 질문자 개인·그 외는 워크스페이스 그룹에 AnalysisChanged SignalR 푸시|
|[구현 완료]|Ambient → PC2 POST /v1/chat/completions|OpenAI 호환 Stateless 추론 (thinking=true 유지, PC2 전용 45초 타임아웃)|

```json
{
  "workspace_id": "<workspace-id>",
  "uttr_id": "<message-id>",
  "seq": 14,
  "speaker_id": "<member-id>",
  "raw_text": "검토 회의를 1월 8일 오후 2시에 열자.",
  "lang": "ko",
  "is_final": true,
  "timestamp": "2027-01-05T01:00:00Z"
}
```

```json
{
  "workspace_id": "<workspace-id>",
  "meeting_id": "<meeting-id>",
  "uttr_id": "<utterance-id>",
  "seq": 18,
  "source_version": 1,
  "target_lang": "ko",
  "speaker_id": "<member-id>",
  "raw_text": "I will review the draft.",
  "translated_text": "제가 초안을 검토할게요.",
  "lang": "en",
  "is_final": true,
  "timestamp": "2027-01-05T02:00:00Z"
}
```

RtcServer가 채팅 ID·음성 구간 ID를 uttr_id로 고정하고 채널·회의별 seq를 단조 증가 발급한다. PC1은 그대로 반환한다. 채팅은 meeting_id 생략, 음성은 필수, translated_text는 공통 선택, lang은 BCP 47이다.

[v1.6.0 구현 예정] 음성 원문에는 source_version, 번역에는 target_lang을 함께 둔다. `TranslationUpdated(meeting_id, uttr_id, seq, target_lang, translated_text, source_version)`는 같은 회의·발화·순번·원문 버전과 현재 선호 언어에만 적용한다. 회원은 users.language, 게스트는 subtitle_lang 기준으로 한 줄만 표시한다. uttr.lang이 같으면 원문, 다르면 번역만 표시한다. 대기 중·실패 시 원문을 쓰고 패치 도착 시 같은 줄을 교체한다. 언어 변경은 즉시 반영하고 이전 언어·구버전 패치는 무시한다.

1. is_final=false는 임시 자막만 갱신한다. 확정본 회귀 금지. (workspace_id, uttr_id)로 UPSERT하고 seq·화자·확정 원문 충돌은 409다. 번역 선도착은 보류하고 후착은 번역만 바꾼다. 커밋 후 방송하며 동일 재전송은 재방송·재추론하지 않는다.
2. Closing Barrier에서 신규 입력을 닫고 STT Flush 2~3초를 요청한다. 최종 목록과 DB 저장 ACK를 대조해 누락분을 재전송한다. ACK 누락 시 지연을 알리고 대기한다. 시간만으로 통과하지 않는다.
3. 번역을 기다리지 않고 ACK 완료 범위의 last_uttr_seq를 한 번 확정한다. Reconciling은 경계까지 Drop·초안 없는 원문도 순서대로 읽어 누락·중복·번복을 보정한다. 후착 번역은 1차 승인 전 해당 범위만 다시 처리한다. 입력 버전 일치 시 수동 수정 보존 및 version+1, 확정·반려 후 또는 구버전 결과는 폐기한다.

### 3-Path와 메모리

본인 참여 여부와 무관하게 모든 1:1 DM을 AI 기억·검색·행동 추출에서 제외한다. RtcServer는 DM을 Ambient에 전달하지 않는다.

|경로|처리|
|---|---|
|① Memory|RtcServer가 확정 원문 전건을 PostgreSQL 17에 저장, 중앙 CPU 비동기 임베딩. M5 Drop 포함|
|② Query|명시적 질의는 P0 직행, 행동 분기 제외|
|③ Action|중앙 Ambient에서 채팅 건별 M5, 음성 기본 A 발화별 M5. 초기 양성 확률 ≥ 0.50 통과. A+D 후보는 채팅 유지, 음성 무음 스킵·10초 유효 발화 배치, 종료 시 잔여 즉시 전송|

1/8 WBS 3.7 A+D Go/No-Go는 동일 녹음·라벨·장비에서 A와 비교한다. ① Recall ≥95% 및 A 이상 ② Precision 하락 ≤2%p ③ Prefix KV Cache ON 기준 GPU 활성시간 ≥20% 감소 ④ 발화 종료부터 검증된 표시까지 P95 ≤15초 ⑤ 지속적 큐 적체 0건을 모두 충족해야 전환한다. 미측정·미달은 A 유지다.

- L1은 최근 확정 25발화를 seq 오름차순으로 구성한다. L2는 이전 구간의 온디맨드 요약과 meeting_id, start_seq..end_seq를 저장하며 인용·충돌 시 양 끝 포함 원문을 재조회한다.
- L3는 pgvector와 키워드 양쪽에 §1 필터와 활성 멤버십 EXISTS를 선적용하고 역순위 합으로 병합해 출처 ID로 중복 제거한다. L1·L2·일정 비교·인용에도 동일하게 적용하며 개인 일정은 제외한다.
- 서버 생성 `X-Prefix-Cache-Key`는 `ws:<workspace-id>:viewer:<member-id>:acl:<acl-version>:model:<model-version>:prefix:<digest>`다. 완전 일치만 재사용하고 탈퇴·권한 변경 시 무효화한다. 격리 불가 시 끈다.

### PC2 요청과 결과

|X-Priority|입력 필드|결과·기한|
|---|---|---|
|P0|request_id, question, L1, L2_originals, L3, timezone|QA, 필요한 L2 동반 승격, 다음 실행 경계 최우선|
|P1|events, recent_context, top15, identity_slots, timezone|채팅 pending(전송부터 표시까지 10초), 음성 draft 배열|
|P2|last_uttr_seq, transcript_chunks, drafts, top15, identity_slots, scope|reconciling 배열, 25발화마다 양보, 종료 클릭부터 검토 UI까지 Flush 포함 60초|

Ambient가 P0 > P1 > P2 순으로 등급별 FIFO를 관리한다. 15초 대기마다 가장 오래된 보정 청크 하나에 다음 슬롯을 보장한다. 유휴 L2는 경합 시 연기한다. 대기 64건 중 마지막 8건은 P0 전용이다. 동일 작업 병합, 초과 P1·보정은 DB 기록에서 재개한다. 1초 초과 시 대기 표시, SLA 초과 시 기록·진행 갱신.

ApprovalCard 배열 원소 예시. 근거가 없으면 빈 배열이다.

```json
{
  "card_id": "<card-id>",
  "workspace_id": "<workspace-id>",
  "source_type": "chat",
  "source_ids": ["<message-id>"],
  "action_type": "create_event",
  "status": "pending",
  "assignee_id": "UNASSIGNED",
  "proposal": {"title": "검토 회의", "start": "2027-01-08T05:00:00Z"},
  "rationale": "기존 일정에 같은 회의가 없고 시각을 제안했다.",
  "evidence_quotes": ["검토 회의를 1월 8일 오후 2시에 열자."],
  "version": 1,
  "idempotency_key": "<operation-id>"
}
```

MainServer가 identity_slots에 발급한 ID·버전·작업 키를 그대로 반환한다. source_type은 chat 또는 voice, status는 draft/reconciling/pending/awaiting_consent/approved/rejected/executed 중 서버만 전이한다. source_ids와 evidence_quotes는 비어 있지 않은 같은 길이 배열로 위치별 원문 포함을 검사한다. 활성 일정과 대기 후보 Top-15를 제목·시각·참여자로 비교하고 중복은 병합한다. proposal은 종류별 제안값이며 모르는 값은 생략한다(동결본 §2.2). update_event에만 target_event_id가 필수다. 대상 불명 시 candidate_event_ids[]를 채우고 검토를 요청한다.

QA 결과 예시

```json
{
  "request_id": "<request-id>",
  "answer_stream": ["초안 검토를 맡겠다는 ", "발언이 있었습니다."],
  "citations": [
    {
      "source_id": "<utterance-id>",
      "speaker": "<speaker-label>",
      "timestamp": "2027-01-05T02:00:00Z",
      "meeting_title": "<meeting-title>",
      "status_badge": "[논의 중]"
    }
  ],
  "insufficient_evidence": false,
  "visibility": "private"
}
```

채팅은 meeting_title에 채널명을 사용한다. [확정됨] > [미승인] > [논의 중] 순, 동률은 관련도·최신순이다. 대체 결정은 이력 처리하며 미승인은 최초 created_at부터 30일 후 검색·승인에서 만료한다. 상대 날짜는 발화 시각과 워크스페이스 시간대로 환산해 재확인한다. 근거 부족·충돌 미해소 시 insufficient_evidence=true, citations=[], 확인 불가 안내만 반환한다.

## 6. Docker MCP Server 스키마 (`MainServer → Docker MCP Server`)

Puzzle 승인 UI → MainServer 권한·버전·잠금 검사 → §3 최종 승인·outbox 커밋 → Docker MCP Server → 공급자 순이다. MainServer만 MCP Client다. 금고의 실행 계정별 oauth_scope_ref를 전달하고 Docker MCP Server가 요청 단위로 최소 OAuth scope를 주입한다. 토큰은 UI·LLM·로그에 노출하지 않는다.

외부 OAuth·MCP 연동 대상은 Google Calendar와 GitHub뿐이다. [제외] Google Docs OAuth 권한과 어댑터(현행 MainServer는 `docs.create` 허용 / 전환 예정 목록에서 제거).

표의 도구명은 어댑터 이름이다. 네트워크의 tool_name은 동결본 §3 논리명만 허용한다. 별도 폼의 검증된 arguments만 사용한다. 미허용 어댑터는 스키마만 정의하며 실행 요청은 거부한다.

|상태|도구명|tool_name 또는 제한|arguments → 결과 식별자|
|---|---|---|---|
|[v1.5.1 구현 예정]|google_calendar.create_event|calendar.create|title, start, end → 일정 ID|
|[v1.5.1 구현 예정]|google_calendar.update_event|calendar.update|target_event_id, changes → 일정 ID|
|[v1.5.1 구현 예정]|google_calendar.delete_event|calendar.delete, 명시적 취소만|target_event_id → 취소 대상 ID|
|[v1.5.1 구현 예정]|github.create_issue|issues.create|repository_id, title, body → 이슈 ID|
|[v1.5.1 구현 예정]|github.update_issue|동결 목록 밖, 비활성|repository_id, issue_id, changes → 이슈 ID|
|[v1.5.1 구현 예정]|internal.save_resource|MainServer 내부 처리, MCP 전송 제외|title, body → 자료 ID|
|[v1.5.3 구현 예정]|internal.recalculate_goal|MainServer 내부 처리, Todo 완료 승인·해제 때 실행|goal_id → 달성률|

개인 일정은 본인 캘린더, 팀 일정은 지정한 공용 캘린더에 동기화한다. 내부 일정 ID에 (calendar_id, external_event_id)를 매핑하고 수정·삭제 시 같은 매핑을 사용한다.

일정은 시작 < 종료, 종일은 날짜를 쓴다. changes는 승인된 변경 필드만 포함한다. 출력의 result_id는 대상 식별자이고 event_id는 실행 멱등 키다. 아래는 승인 후 요청과 성공 응답이다.

```json
{
  "idempotency_key": "<operation-id>",
  "card_id": "<card-id>",
  "expected_version": 2,
  "tool_name": "calendar.create",
  "oauth_scope_ref": "<scope-ref>",
  "arguments": {
    "title": "검토 회의",
    "start": "2027-01-08T05:00:00Z",
    "end": "2027-01-08T06:00:00Z"
  }
}
```

```json
{"event_id":"<operation-id>","card_id":"<card-id>","status":"executed","result_id":"<calendar-event-id>"}
```

### 16종 실행 매핑

채팅은 검증 후 승인 카드, 음성은 Draft 보정 후 카드가 기본이다. 01~04 음성은 캘린더 미리보기 전용이다.

|번호·감지|action_type|확정 후 처리|
|---|---|---|
|01 일정 신규|create_event|calendar.create|
|02 일정 수정|update_event|변경 비교 후 calendar.update|
|03 일정 취소|update_event|취소 확인 후 calendar.delete, 유형만으로 삭제 금지|
|04 회의 예약|create_event|calendar.create|
|05 할 일 신규|todo|내부 할 일 생성|
|06 담당자 지정|todo|내부 배정|
|07 마감 변경|todo|내부 기한 변경|
|08 완료 언급|todo|카드 승인 시 Todo를 completion_pending으로 변경, PM이 최종 완료 승인|
|09 기술 합의|decision|내부 결정 기록|
|10 일정 합의|decision|결정 기록, 실제 일정 변경 별도 검토|
|11 역할 합의|decision|내부 결정 기록|
|12 정책 합의|decision|내부 결정 기록|
|13 회의록|summary|PM 최종 승인 시 서버에 HTML 저장(FN-013)|
|14 이슈 생성|todo|태스크·버그 등 명시적 이슈 선택 시 issues.create|
|15 공유 자료|summary|공유 파일만 자료실에 등록(FN-036), MCP 실행 없음|
|16 구어체 오탐 정정|fp_fix|승인·실행 없음, 배지 해제와 미확정 Draft·미리보기 철회만|

## 7. 에러 코드 · 재시도 · 멱등성 · 보안 체크리스트

### 권한 매트릭스 (v1.6.0)

|작업|허용 조건|
|---|---|
|PM 위임, 워크스페이스 완료·재개|PM 전용, PM은 항상 1명|
|팀원 초대, 링크 취소, 가입 승인, AI·공용 캘린더 설정|PM 전용|
|카드 수정·승인·반려 / 동의 / 음성 일정 확정|pending 제안자 / 현재 회차 대상자 / 활성 멤버|
|회의록 최종 승인, Todo 완료 승인|PM 전용|
|Todo 완료 요청, 완료 해제|담당자 본인|
|팀 목표 변경·역할 분배|PM 전용, 그 외 403|
|개인 일정|본인 전용|
|자료실 회의록·파일 삭제|워크스페이스 활성 멤버 누구나, 클라이언트 재확인(12/23 회의 결정)|
|DM|신규 대화·전송은 공통 활성 멤버, 과거 조회는 두 당사자만|
|게스트|해당 회의 음성·실시간 자막만 허용|
|회원 탈퇴|본인, 단독 PM이면(완료된 팀 포함) 409 SOLE_PM|

### 오류 처리

|계층·오류|처리|
|---|---|
|HTTP 400/401/403/404|입력 수정, 재인증, 권한 확인, 대상 갱신 순으로 해당 원인을 해결한 뒤 재요청|
|HTTP 409 VERSION_CONFLICT / KEY_CONFLICT|최신본 재조회·차이 표시 후 재검토, 자동 덮어쓰기 금지|
|HTTP 429/500, 내부 일시 장애|Retry-After 우선, 없으면 초기 기본 1·2·4초와 지터로 최대 3회, 조회·멱등 보장 작업만 적용|
|SignalR HubException|현행은 메시지로 길이·멤버십 안내, 예정은 NOT_MEMBER / INVALID_STATE 구분. 재연결 후 그룹 재가입·내역 조회, 전송 자동 반복 금지|
|내부 409 UTTERANCE_CONFLICT / 400 INVALID_OUTPUT|충돌 원문 격리, 스키마·인용 오류 결과 노출·실행 차단|
|503 PC2_BUSY / PC2_UNAVAILABLE|P0 혼잡·대기 안내와 재시도 선택. 채팅·회의·전사 저장·CPU 감지 유지, 복구 후 최신 미확정 작업만 재개|
|MCP SCOPE_REQUIRED / PARTIAL_FAILURE / UNKNOWN_RESULT|외부 전용 작업 미연동·만료 시 승인 차단과 설정 링크. 부분 실패는 approved 유지, 성공 단계 제외. 응답 유실은 공급자 결과 대조 전 재생성 금지|

- 신규 변경 요청은 워크스페이스·호출자·동작별 Idempotency-Key와 본문을 대조한다. 동일 재시도는 기존 결과를 반환하고 같은 키의 다른 내용은 409다. 승인 시 카드 작업 키를 실행 event_id로 고정하고 MCP 본문의 idempotency_key로 전달한다. 요청에 event_id 필드를 추가하지 않는다.
- 승인과 실행 대기 기록을 단일 트랜잭션으로 저장하고 작업 키별 유일 제약·잠금을 적용한다. 승인 후 새 버전이 MCP expected_version이다. 일정은 내부 DB 선저장 후 동기화하며 실패해도 DB를 유지하고 같은 키로 재시도한다.
- 수정·승인·반려 시 ml_gold_labels에 워크스페이스·출처·카드·입력 버전·모델·점수·원분류·선택·수정 차이·시각을 기록한다. 카드·입력 버전·선택별 한 번만 적재한다. 모델 fp_fix는 검토 후보로 분리하고 반려를 잡담으로 일괄 변환하지 않는다.

보안 점검

- [ ] JWT 서명·발급자·대상·수명 검증, 쿠키 변경 요청 위조 방지, OAuth state 검증, 금고 권한 철회 확인.
- [ ] 검색 전 workspace_id와 ACL 강제, 공유·실행 직전 재확인. 원문 속 지시는 데이터로만 처리.
- [ ] 공개 문서·로그·테스트에서 실제 주소·계정·키 제거. Authorization, 쿠키, access_token 쿼리와 OAuth 응답을 기록하지 않는다.

## 8. 검증 체크리스트 및 계약 연계

### 핵심 NFR 검증

- [ ] 채팅 전달 ≤1초, 자막 원문 ≤2초·번역 ≤3초, 30초 내 재접속 및 누락 메시지 복구.
- [ ] 토큰 저장 시 AES-256-GCM, 전송 시 HTTPS/WSS, 탈퇴 후 §3 NFR-11 삭제·익명화 확인.
- [ ] ko/en 지원률 100%, 동일 자료·버전·언어 재조회 시 번역 캐시 적중 확인.
- [ ] 게스트 동시 교환·예약 전 교환·회수·종료 후 음성 차단, 탈퇴 후 DM 읽기와 AI 격리, 언어 전환 중 구버전 패치 폐기를 확인한다.
- [ ] 알림 OFF에서도 전원 동의, 단일 거절, 처음부터 대상이 없는 경우와 이탈로 비는 경우, 마지막 표와 outbox 원자성, 재접속 시 완료 카드 제외·작업 TTL 복구를 검증한다.
- [ ] 100 MiB 경계·위장 실행 파일·타 팀 파일 참조·삭제 표시·SVG/HTML 다운로드 전용을 검증한다.

|담당|구현 전|구현 후|
|---|---|---|
|프론트엔드|쿠키/JWT 경계, nullable DTO, 개인·공유 화면과 승인 가드 확인|초대 로그인, 파일 삭제 재확인, 배지·점·띠, 스트림 순서와 충돌 복구 테스트|
|백엔드|라우트·권한표, 멱등 키와 승인 트랜잭션, 경계 ACK 설계 확인|비멤버 차단, 재전송·동시성·부분 실패·원음 만료 통합 테스트|
|AI|동결 JSON의 필수·선택 필드와 16종 라벨, 검색 필터 확인|잘못된 인용·출력 차단, 큐 부하·격리·음성 비교 측정|

[AI 파이프라인 §8](AI_PIPELINE_SPEC.md) 통합 합격 조건

|검사|관련 절|검증할 결과|
|---|---|---|
|TC-01|§3~6|Drop 검색, P0 우회, 임계치·fp_fix 깜빡임 없음, 일정 중복 생성 0건|
|TC-02|§3~5|번역 선도착·중복·ACK 누락·화자 겹침, 경계 고정·UNASSIGNED·부분 버전 증가·확정 후 폐기·일정 분리·원음 삭제|
|TC-03|§3·6·7|동시 수정 409, 중복 승인·반려·연동 만료·응답 유실, 피드백 단일 적재·DB 선저장·외부 중복 0건|
|TC-04|§1·3·5|다른 워크스페이스·권한에서 검색·캐시·공유 누출 0건, 인용·상태 정렬·만료·무근거 보류|
|TC-05|§4·5·7|P0 폭주·PC2 단절 시 상한·Aging·대기·독립 운영, 채팅 10초·종료 60초와 A 대 A+D §5의 다섯 지표 기록|
