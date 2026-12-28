# WBS 6.8 L3 인계 · 나성원 (@Seongwon04)

`memory.py`의 `PgVectorMemoryStore(MemoryStore)` 구현체를 `AmbientServer(address, store=...)`에 주입합니다.
요청한 5개 기능은 L2 저장과 조회를 나누므로 필수 메서드는 6개입니다.

1. `save_utterance`는 DM을 거부하고 (workspace_id, uttr_id)로 UPSERT합니다.
   최초 확정만 True를 반환합니다. 임시본 회귀를 막고 충돌은 Conflict, 후착 번역은 번역만 갱신합니다.
2. `get_l1`은 확정본 최근 25건을 seq 오름차순으로 반환합니다.
3. `save_l2_summary`와 `get_l2_originals`는 회의별 start_seq와 end_seq 양 끝을 포함합니다.
   질의 조립용 `l2_ranges`도 재정의해 저장된 (start_seq, end_seq) 목록을 반환합니다.
4. `search_l3`는 키워드와 코사인 순위를 Σ 1/(60+rank)로 합산하고 uttr_id별 top_k를 반환합니다.
5. `get_range_until`은 회의별 seq ≤ last_uttr_seq 확정 원문을 Drop 포함 오름차순으로 읽습니다.

PostgreSQL 17 + pgvector에서 1228_Puzzle_ERD.pdf의 `workspace_messages.embedding`과
`meeting_utterances.embedding`을 중앙 CPU로 비동기 갱신합니다. 질의와 원문은 같은 모델을 씁니다.
두 검색 분기 모두 `WHERE workspace_id = $1`과 활성 멤버십 EXISTS, 원문 권한을 순위 계산 전에 적용합니다.
L1·L2·인용도 요청별 검증된 viewer와 ACL 문맥을 사용하고 DM을 제외합니다. 공유 인스턴스에 viewer를 저장하지 않습니다.
현재 PoC는 MainServer가 검증한 헤더를 신뢰합니다. 실연동 시 요청별 DB 권한 검증과 작업 재개 기록을 연결하세요.

저장소 루트에서 `python3 -m unittest discover -s ambient-service -v`를 실행합니다.
현재 테스트는 인메모리 기준입니다. DB 구현에도 동일 워크스페이스 격리 및 권한 회수 사례를 추가하세요.
