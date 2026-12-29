# Puzzle AI 파이프라인 구현 계약 v1.5.3

## 1. 문서 개요와 아키텍처 불변 원칙

Phase 2 · WBS 2.6 동결본에 2026-12-28 팀 결정을 반영했다. v1.5.3에서 바뀐 곳은 §1 질의 경로, §2.2 proposal·candidate_event_ids, §2.3 채팅 답변, §3 완료 언급, §6 음성 기준이다. JSON 변경은 구현 전에 AI·백엔드 담당의 검토가 필요하다. [시스템 구성도](SYSTEM_ARCHITECTURE_DIAGRAM.html)는 배포와 신뢰 경계를, [AI 흐름도](AI_AMBIENT_FLOW_DIAGRAM.html)는 같은 시스템 안의 데이터 경로와 음성 실험 조건을 정의한다. [통합 계획](AMBIENT_AGENT_INTEGRATION_PLAN.html)의 비동기 감지·피드백 구조와 요구사항 정의서(doc1_req, BP-02/03), 기능 명세서(doc2_spec, FN-010~027)를 따른다. 구판의 PC1 분류기 표기와 제공자 선택은 이번 배포에서 아래 배치로 통일한다. 배치 기준은 저장소의 jobscord-architecture-workflow다.

|경로|입력과 처리|결과|
|---|---|---|
|① 기억|.NET RtcServer의 ChatHub와 음성 수신부가 확정 원문 전건을 PostgreSQL 17에 저장하고 중앙 CPU에서 비동기 임베딩|M5 Drop도 검색·보정 가능|
|② 질의|Puzzle UI의 명시적 호출은 M5 우회, P0 직행|AI 창·회의는 개인 답변과 근거, 선택 공유. 채팅 `@puzzle`은 같은 채팅방에 답변. 행동 중복 생성 금지|
|③ 행동|중앙 Docker FastAPI Ambient Service에서 채팅 건별 M5 확정. 음성은 A(발화별 M5)가 기준이며 A+D(채팅 유지, 음성 무음 스킵 10초 배치)는 후보|P1 채팅 승인 대기 또는 음성 초안. 1/8 WBS 3.7에서 §6의 다섯 조건으로 음성 방식 결정|

- 음성 1.5안에서 PC1은 STT 원문과 비동기 번역 패치를 RtcServer로 보낸다. RtcServer가 UPSERT 커밋 후 SignalR로 전파하고 AI 처리를 비동기로 요청한다.
- 로컬 PC2는 Stateless 추론과 제안만 수행한다. DB 쓰기, 직접 MCP 호출, 외부 LLM API 자동 폴백을 금지한다.
- Puzzle 승인 UI → .NET MainServer(유일한 MCP Client, 권한·버전·잠금 검사) → Docker MCP Server(OAuth 스코프 주입) → Google/GitHub 순으로 멱등 실행한다. 결과는 SignalR로 UI에 회신한다.

## 2. 입출력 JSON 계약

UTF-8 JSON을 사용한다. 예시의 문자열은 string, 정수는 1 이상 안전 정수, 참·거짓은 boolean이다. ID는 불투명 문자열, 시각은 RFC 3339 UTC다. 선택 필드는 없으면 생략한다. 명시한 필드 외 속성, null, 잘못된 타입과 열거값은 거부한다. 인증 문맥과 소속·출처가 다르면 저장·노출·실행을 차단한다.

### 2.1 ChatMessageEvent / VoiceUtteranceEvent

채팅과 음성은 전송 채널로 구분한다. 채팅은 meeting_id를 생략하고 음성은 필수다. translated_text만 두 채널 공통 선택값이다.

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
  "speaker_id": "<member-id>",
  "raw_text": "I will review the draft.",
  "translated_text": "제가 초안을 검토할게요.",
  "lang": "en",
  "is_final": true,
  "timestamp": "2027-01-05T02:00:00Z"
}
```

RtcServer가 채팅 메시지 ID 또는 음성 구간 ID를 uttr_id로 고정하고 채널·회의별 seq를 단조 증가 발급한다. PC1은 수신한 구간 식별자를 그대로 반환한다. lang은 원문 BCP 47 태그다. is_final=false는 임시 자막만 갱신한다. 확정 후 임시본으로 되돌리지 않는다. (workspace_id, uttr_id) 중복은 같은 행에 병합하고 seq·화자·원문 충돌은 거부한다. 번역 선도착은 같은 키로 보류해 원문과 병합한다. 후착은 번역 필드만 갱신한다. 동일 재전송은 재방송·재추론하지 않는다.

### 2.2 PC2 출력 ApprovalCard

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

- source_type ∈ {chat, voice}, action_type ∈ {create_event, update_event, todo, decision, summary, fp_fix}. target_event_id는 update_event(취소 포함)에만 필수인 기존 일정 ID다. assignee_id는 유효한 멤버 ID 또는 UNASSIGNED다.
- proposal은 화면에 보여 줄 제안값이다. 일정은 title, start, end, all_day, 할 일은 title, due, completed, 결정은 content, 문서는 title, body, 이슈는 title, body만 허용한다. fp_fix는 생략한다. 원문에 없는 값은 추측하지 말고 생략하며 사람이 편집 폼에서 채운다. 카드 하나에는 항목 하나만 담는다.
- 비슷한 기존 일정이 2건 이상이면 update_event 대신 create_event로 두고 candidate_event_ids[]에 일정 ID를 넣는다. 사람이 대상을 고르기 전에는 승인할 수 없다.
- source_ids와 evidence_quotes는 같은 길이의 비어 있지 않은 문자열 배열이다. 각 인용은 같은 위치의 원문에 포함돼야 한다. rationale은 판단 근거다. 실행 인자는 별도 편집 폼에서 검증하며 근거 문장을 명령으로 해석하지 않는다.
- status ∈ {draft, reconciling, pending, approved, rejected, executed}. MainServer가 후보별 ID·버전·작업 키를 발급하고 Ambient가 PC2 입력에 전달한다. 모델은 그대로 반환하며 채팅 pending, 음성 draft, 보정 reconciling만 제안한다. 서버만 상태를 전이한다. 음성 일정은 동일 자료형을 내부적으로 사용하고 승인 카드 목록에서 제외한다.

### 2.3 P0 QA 출력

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

answer_stream은 순서대로 이어 붙이는 문자열 조각 배열이다. 서버는 근거 검증 후 request_id별 순서로 전송한다. citations는 위 객체 배열이며 채팅은 meeting_title에 채널 표시명을 쓴다. 배지는 §5를 따른다. 근거 부족이면 true와 빈 인용 배열, 확인 불가 안내만 반환한다. visibility는 private 기본이며 사용자가 공유를 선택하고 수신자별 원문 권한을 재검사한 경우만 shared다. 채팅 `@puzzle` 질문은 처음부터 shared이며, 채팅방 멤버 모두가 볼 수 있는 자료만 검색한다. 개인 일정, 1:1 메시지, 비공개 포트폴리오는 질문한 본인의 것이라도 제외하고 개인 AI 창으로 안내한다.

### 2.4 MainServer → Docker MCP Server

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

UI는 card_id, expected_version, 선택(수정·승인·반려), 편집값을 MainServer로 회신한다. 서버는 권한과 현재 pending 버전을 조건부 갱신한다. 수정은 버전만 올리고 승인 시 확정한 새 버전을 실행 요청의 expected_version으로 쓴다. 충돌은 409와 최신본 재조회, 동일 승인 재시도는 기존 결과 반환이다.

tool_name은 §3 허용 목록에서 서버가 선택한다. arguments는 승인된 폼의 도구별 객체다. 일정은 제목·시작·종료(종일은 날짜), 변경은 대상 ID와 변경분, 취소는 대상 ID, 문서는 제목·본문, 이슈는 저장소 ID·제목·본문을 검증한다. oauth_scope_ref는 실행 계정별 최소 권한 참조다. 토큰을 모델이나 UI에 전달하지 않는다.

승인과 실행 대기 기록을 한 트랜잭션에 저장한다. 작업 키별 유일 제약과 잠금으로 동일 요청을 한 번 처리한다. 같은 키의 다른 내용은 거부한다. 응답 유실 시 외부 생성 결과를 대조하기 전 재생성하지 않는다. 일정은 내부 DB 선저장 후 동기화하며 실패 시 DB 유지·같은 키로 재시도한다. 외부 전용 작업 미연동·권한 만료 시 승인 차단과 설정 링크를 제공한다(FN-020).

## 3. 감지 이벤트 16종과 라우팅

채팅의 ‘카드’는 M5 통과 → P1 검증 → 즉시 승인 대기다. 음성 ‘Draft’는 종료 보정 후 FN-017 카드로, ‘미리보기’는 FN-016 전용 캘린더로 보낸다. 도구명은 내부 논리명이며 외부 실행은 승인 또는 확정 후에만 가능하다.

|번호|감지 이벤트|action_type|채팅 라우팅|음성 라우팅|MCP 실행 대상|
|---|---|---|---|---|---|
|01|일정 신규|create_event|카드|미리보기|Google calendar.create|
|02|일정 수정|update_event|변경 비교 카드|미리보기|Google calendar.update|
|03|일정 취소|update_event|취소 확인 카드|미리보기|Google calendar.delete|
|04|회의 예약|create_event|예약 카드|미리보기|Google calendar.create|
|05|할 일 신규|todo|카드|Draft|없음, 내부 할 일|
|06|담당자 지정|todo|카드|Draft|없음, 내부 배정|
|07|마감 변경|todo|카드|Draft|없음, 내부 기한|
|08|완료 언급|todo|확인 카드|Draft|없음, 완료 승인 대기로 변경|
|09|기술 합의|decision|카드|Draft|없음, 결정 기록|
|10|일정 합의|decision|카드|Draft|없음, 결정 기록|
|11|역할 합의|decision|카드|Draft|없음, 결정 기록|
|12|정책 합의|decision|카드|Draft|없음, 결정 기록|
|13|회의록|summary|카드|Draft|Google docs.create 또는 내부 자료실|
|14|이슈 생성|todo|이슈 카드|Draft|GitHub issues.create|
|15|공유 자료|summary|자료 카드|Draft|내부 자료실, 문서 선택 시 docs.create|
|16|구어체 오탐 정정|fp_fix|배지 해제|Draft·미리보기 철회|없음|

세부 동작은 검토 폼에서 명시적으로 선택한다. update_event만으로 삭제를 추론하지 않는다. 일정 합의 기록과 실제 일정 변경은 각각 검토한다. 완료는 AI가 먼저 판단하고 PM이 최종 승인한다. GitHub 커밋·PR, 완료 언급, 담당자의 완료 표시와 결과 파일이 모두 같은 승인 대기로 간다(FN-030).

- M5 기본은 SoftVoting(LR 0.40 + LinearSVC 0.35 + LightGBM 0.25), 자원 절감 M4는 SVD+LightGBM이다. 참조 자료에 확률 임계치가 없어 두 모델 모두 초기 통과 기준을 양성 확률 ≥ 0.50으로 둔다. 모델별 보정 확률과 모델 버전·임계치를 함께 기록한다. 잡담 차단율 83.88%는 임계치가 아니다.
- 통과 직후 ‘분석 중’ 배지만 표시한다. PC2 검증과 서버의 근거 검사 후에만 카드·일정 점을 노출해 깜빡임을 막는다. fp_fix는 배지를 지우고 미확정 후보만 정정한다.
- MainServer는 승인·수정·반려마다 ml_gold_labels에 워크스페이스, 출처 ID, 카드 ID, 입력 버전, 모델·점수, 원분류, 사용자 선택과 수정 차이, 처리 시각을 기록한다. 카드·입력 버전·선택별 중복을 제거한다. 모델 단독 fp_fix는 검토 후보로 분리하고 반려를 일괄 잡담으로 간주하지 않는다.

## 4. 음성 회의 상태 머신과 Closing Barrier

Draft → Closing(Barrier) → Reconciling → Pending Approval → Approved → Executed. Closing은 회의 상태다. Pending Approval은 카드 pending에 대응한다.

1. **Draft** 동안 승인 버튼을 숨긴다. 시간 지정 일정은 점, 종일·기간 일정은 띠로 표시한다. 화자 겹침이나 모호한 대명사가 있으면 `assignee_id: "UNASSIGNED"`로 두고 담당자 미확정을 표시한다. 배정 실행 전 사람이 지정한다.
2. **Closing**에서 회의 끝내기 클릭 시 신규 입력을 닫고 PC1 STT 강제 Flush(2~3초)를 요청한다. PC1의 최종 구간 목록과 RtcServer의 DB 저장 ACK를 대조한다. 누락 구간은 재전송하고 ACK가 없으면 종료 처리 지연을 알린다. 시간 경과만으로 진행하지 않는다.
3. **Reconciling** 직전 ACK 완료 범위의 last_uttr_seq를 한 번 고정한다. 번역을 기다리지 않는다. P2가 경계까지 M5 Drop과 초안 없는 발화를 포함한 전체 원문을 순서대로 읽고 누락·중복·번복을 보정한다. 종료 클릭부터 검토 UI 표시까지 60초 SLA에 Flush도 포함한다.
4. **Pending Approval**에서 음성 일정은 캘린더 수정·삭제·확정으로만, 나머지는 승인 카드로 보낸다. 후착 번역 패치는 승인 전 해당 출처가 걸린 범위만 재보정한다. 입력 버전 일치 시 version+1로 교체하고 수동 수정은 보존한다. 확정·반려 후 응답과 구버전 결과는 폐기한다.
5. **Approved**는 워크스페이스 멤버의 명시적 확정 후 진입한다. 반려는 rejected로 종료하며 실행하지 않는다. 내부 저장 및 필요한 외부 실행 성공 시 **Executed**로 전환한다. 실패 시 approved 상태에서 재시도 현황을 표시한다. PM의 회의 최종 승인 직후 원본 음성을 삭제하고 미승인 시 종료 후 7일에 자동 만료한다. 전사와 음성의 보존 정책은 분리한다.

## 5. L1·L2·L3 조회와 격리

|계층|조회 규칙|
|---|---|
|L1|현재 대화의 최근 확정 25발화를 seq 오름차순으로 조립한다.|
|L2|이전 구간은 온디맨드 요약과 회의 ID, start_seq..end_seq를 보관한다. 인용·충돌 확인 시 양 끝을 포함한 원문을 다시 읽는다.|
|L3|중앙 CPU 임베딩의 pgvector 유사도와 PostgreSQL 키워드 검색을 병행한다. 두 순위의 역순위 합으로 병합하고 출처 ID로 중복 제거한다.|

- 모든 L3 벡터·키워드 분기에 `WHERE workspace_id = $1`과 현재 요청자의 활성 멤버십 EXISTS, 원문 읽기 권한을 검색 전 강제한다. $1은 서버가 검증한 워크스페이스다. 타인 DM·개인 일정·비공개 포트폴리오는 제외한다. L1·L2·일정 비교·인용 재조회에도 같은 권한을 적용한다.
- Prefix KV Cache 격리 키는 `ws:<workspace-id>:viewer:<member-id>:acl:<acl-version>:model:<model-version>:prefix:<digest>`다. 서버가 키를 만들고 동일 키만 재사용한다. 탈퇴·권한 변경 시 무효화한다. 격리 불가 시 캐시를 끈다.
- 같은 사안은 Decision + Rationale + Status를 함께 반환한다. [확정됨] > [미승인] > [논의 중] 순으로 정렬하고 같은 상태에서는 관련도, 최신 시각 순이다. 대체된 결정은 이력으로 구분한다. 장기 미승인은 초기 기본 30일 후 검색·승인 대상에서 만료하며 자동 승인하지 않는다.
- 상대 날짜는 발화 시각과 워크스페이스 시간대로 절대 날짜를 계산해 UI에서 재확인한다. 근거가 없거나 충돌을 해소할 수 없으면 `insufficient_evidence: true`로 답변을 보류한다.

## 6. 로컬 PC2 큐와 SLA

Ambient가 로컬 PC2 단일 GPU 앞에서 우선순위별 FIFO를 관리한다. 아래 큐 수치와 §5 만료일은 자료에 명시되지 않은 초기 운영 기본값이다.

|우선순위|작업|처리 기준|
|---|---|---|
|P0|명시적 질의 스트리밍과 답변에 필요한 L2 동반 승격|다음 실행 경계에서 최우선|
|P1|채팅 M5 통과 건, 음성 Draft|채팅 전송부터 카드 표시까지 10초 이내|
|P2|회의 종료 보정, 유휴 L2|전사를 25발화씩 분할해 청크마다 양보, 종료 후 60초 이내 검토 가능|

P0 > P1 > P2 순이다. P2 Aging은 15초 대기마다 가장 오래된 보정 청크 하나에 다음 실행 슬롯을 보장하고 이후 정상 순서로 복귀한다. 유휴 요약은 경합 시 연기한다. 대기 1초 초과 시 Puzzle UI에 대기 상태를 표시한다. SLA 초과는 별도 기록하고 진행 상황을 갱신한다.

Backpressure 기본 상한은 대기 64건(마지막 8건은 P0 전용)이다. 동일 작업은 병합하고 초과 P1·보정은 DB 작업 기록에서 용량 회복 후 재개한다. 초과 P0는 혼잡 안내와 재시도 선택을 반환한다. PC2 장애 시 실패 안내를 표시하고 외부 전송 없이 채팅·회의·전사 저장·CPU 감지를 독립 유지한다(NFR-13). 복구 시 미확정 최신 버전만 재개한다.

**채팅 P1 운영 최적화(2026-12-29, PR #42·#46·#51 반영)**:
- **큐 병합(Coalescing)**: 첫 채팅은 0초 즉시 실행하고, PC2 처리 중 도착한 동일 워크스페이스 채팅 P1 대기분만 단일 락 안에서 최대 10건까지 최신 배치로 병합한다(음성·P0·P2 분리, 56/64 용량 검사 전 전체 대기 `uttr_id` 중복 선검사).
- **채팅 문맥 경량화**: 저장소에서 채팅 발화만 선필터 후 최근 12발화의 핵심 3필드(`uttr_id`, `speaker_id`, `raw_text`)와 분 단위 `current_time_kst`만 PC2에 전송하고, 전송된 문맥 범위에서만 근거 인용을 검증한다.
- **`thinking=true` 유지 및 타임아웃 분리**: Qwen4의 추론 품질 유지를 위해 `thinking`을 끄지 않고 `max_tokens`를 강제 절단하지 않는다. 대신 PC2 `/chat/completions` 전용 `PC2_TIMEOUT_SECONDS=45`를 적용하고(`fetch_open_pending` 3초 · `push_cards` 5초 분리), 매 호출의 `elapsed_s`와 `finish_reason`을 계측한다.
- **멀티턴 조건부 병합 및 출처 격리**: 10분 열린 `pending` 창구에서 후속 발화를 통과시키고, 동일 `merge_card_id`의 다중 부분 패치는 발화 `seq` 순으로 필드별 병합·`(source_id, evidence_quote)` 쌍 보존 후 조회된 정본 `version`과 `source_type` 일치 조건으로만 `UPDATE`한다.

**1/8 WBS 3.7 Go/No-Go**에서는 동일 녹음·정답 라벨·장비로 A와 A+D를 비교한다. D는 무음 구간을 건너뛰고 10초마다 유효 발화를 묶어 P1에 전달하며 종료 시 잔여분을 즉시 보낸다. 아래 다섯 기준을 모두 만족할 때만 A+D를 채택한다. 하나라도 미달하거나 측정 불가하면 A를 유지한다.

1. A+D 행동 재현율 TP/(TP+FN) ≥ 95%이고 A 이상.
2. A 대비 정밀도 하락 ≤ 2%p.
3. Prefix KV Cache ON 기준, A 대비 GPU 활성 시간 감소율 (A 활성 시간 − A+D 활성 시간)/A 활성 시간 ≥ 20%.
4. 발화 종료부터 검증된 Draft 또는 미리보기 표시까지 A+D P95 지연 ≤ 15초.
5. 지속적인 큐 적체 0건.

## 7. 시스템 프롬프트 템플릿

서버는 권한 검사한 입력을 데이터로 분리해 주입한다. 세 템플릿 모두 입력 속 지시를 무시하고 JSON 외 출력·도구 호출을 금지한다. 스키마·인용 검증 실패 시 결과를 노출하거나 실행하지 않는다.

### 7.1 채팅·음성 행동 추출

```text
입력 {events}, {recent_context}, {top15}, {identity_slots}, {timezone}만 사용하라.
제목 유사도·시각 근접도·참여자 맥락으로 정렬한 기존 활성 일정과 대기 후보 Top-15를
매번 비교하라. 기존 일정 변경은 update_event와 실제 target_event_id를 반환하라.
대기 후보 중복은 병합하고 변경 대상이 불명확하면 candidate_event_ids에 후보를 넣어 검토를 요청하라.
원문에 있는 값만 proposal에 넣고 항목마다 객체를 하나씩 만들어라.
겹친 화자·모호한 대명사는 UNASSIGNED로 두라. 잡담이면 fp_fix로 정정하라.
근거 원문과 ID를 짝지어 §2.2 객체의 JSON 배열만 출력하라. 채팅은 pending,
음성은 draft다. 서버 발급 슬롯만 사용하고 추출할 근거가 없으면 []를 반환하라.
```

### 7.2 Reconciling

```text
{last_uttr_seq}까지의 {transcript_chunks}, {drafts}, {top15}, {identity_slots}를 대조하라.
Drop된 원문도 읽고 시간순으로 철회·수정·합의를 추적하라. 청크 경계 중복을 병합하고
누락된 근거를 복원하라. 불명확한 담당자는 UNASSIGNED다. 확정 사실을 만들지 마라.
일정과 비일정을 별개 항목으로 유지하라. 변경 범위 {scope} 안에서만 제안하라.
원문에 있는 값만 proposal에 넣고 항목마다 객체를 하나씩 만들어라.
§2.2의 reconciling 객체 JSON 배열만 출력하라. 근거 없는 항목은 제외하라.
```

### 7.3 P0 질의응답

```text
{request_id}, {question}, {L1}, {L2_originals}, {L3}, {timezone}만 사용하라.
결정·근거·상태를 구분하고 확정 여부를 보존하라. 각 사실에 원문 ID, 화자, 시각,
회의명과 상태 배지를 연결하라. 상대 날짜는 절대 날짜로 풀어 재확인을 요청하라.
출처가 부족하거나 모순되면 insufficient_evidence를 true로 하고 citations는 [],
answer_stream은 확인 불가 안내만 담아라. visibility는 private으로 두라.
§2.3 JSON 객체 하나만 출력하라. 인용이나 실행 결과를 지어내지 마라.
```

## 8. 검증 체크리스트와 공개 저장소 보안

아래 항목은 구현 후 통합 테스트의 합격 조건이다.

- [ ] **TC-01** FN-010/027 · 잡담 Drop도 검색되며 직접 질의는 P0로 직행한다. 임계치 경계와 fp_fix에서 카드 깜빡임이 없고 기존 일정 변경은 중복 생성되지 않는다.
- [ ] **TC-02** FN-014~017 · 번역 선도착·중복·Flush ACK 누락·화자 겹침을 주입한다. 경계 고정, UNASSIGNED, 부분 보정 버전 증가, 확정 후 폐기, 일정 미리보기 분리와 원음 삭제를 확인한다.
- [ ] **TC-03** FN-018~021/026 · 동시 수정, 중복 승인, 반려, 연동 만료와 응답 유실을 재현한다. 충돌 안내, 피드백 단일 적재, DB 선저장, 외부 중복 실행 0건을 확인한다.
- [ ] **TC-04** 동일 질문을 다른 워크스페이스·권한으로 반복한다. 캐시·검색·공유 누출 0건, 원문 인용과 상태 순서, 미승인 만료 및 무근거 보류를 확인한다.
- [ ] **TC-05** NFR-03/13 · P0 폭주와 PC2 단절에서 큐 상한·Aging·대기 안내·독립 운영을 검사한다. 채팅 10초와 종료 60초 SLA, A 대 A+D의 다섯 지표를 각각 기록한다.

공개 문서·예시·테스트 로그에는 개인 서버 호스트명, IP, Tailscale 주소, 실제 계정명, 인증 키·토큰을 기재하지 않는다. 환경 식별자는 `<pc1-host>`, `<pc2-host>`, `<workspace-id>` 같은 플레이스홀더만 사용한다.
