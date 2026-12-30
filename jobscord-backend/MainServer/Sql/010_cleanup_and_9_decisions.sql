-- Puzzle v1.6.0 폐기 테이블 정리 + 팀 결정 9건 스키마 반영 (TASK-0084 · TASK-0098)
-- 1) 연락처·차단(FN-005~007) 및 포트폴리오(FN-044~045) 폐기 5테이블 DROP (PR #68 화면 제거 완료)
-- 2) users.bio / users.skills 제거 (포트폴리오·개인 프로필 제외)
-- 3) workspace_invites.used_at 추가 (1회용 초대 링크 소진 시각)
-- 4) documents.google_docs_url 제거 및 content_format 추가 (Google Docs 제외 → 회의록 HTML 서버 저장)
-- 5) ai_queries.channel_id 제거 (채팅 @puzzle 폐기 · 오버레이 AI 창 일원화)

BEGIN;

-- ============================================================================
-- 1. 폐기 5개 테이블 DROP (FN-005~007, FN-044~045 제외)
-- ============================================================================

DROP TABLE IF EXISTS workspace_contact_invitations CASCADE;
DROP TABLE IF EXISTS user_blocks CASCADE;
DROP TABLE IF EXISTS contacts CASCADE;
DROP TABLE IF EXISTS contact_requests CASCADE;
DROP TABLE IF EXISTS portfolios CASCADE;

-- ============================================================================
-- 2. users: 포트폴리오·개인 프로필 미사용 컬럼 제거
-- ============================================================================

ALTER TABLE users
    DROP COLUMN IF EXISTS bio,
    DROP COLUMN IF EXISTS skills;

-- ============================================================================
-- 3. workspace_invites: 1회용 초대 링크 소진 시각(used_at) 추가
-- ============================================================================

ALTER TABLE workspace_invites
    ADD COLUMN IF NOT EXISTS used_at timestamptz;

-- ============================================================================
-- 4. documents: Google Docs 제외 → 회의록 HTML 서버 저장(FN-013)
-- ============================================================================

ALTER TABLE documents
    DROP COLUMN IF EXISTS google_docs_url,
    ADD COLUMN IF NOT EXISTS content_format varchar(20) NOT NULL DEFAULT 'html';

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'documents_content_format_check'
    ) THEN
        ALTER TABLE documents
            ADD CONSTRAINT documents_content_format_check
            CHECK (content_format IN ('html', 'markdown', 'text'));
    END IF;
END $$;

-- ============================================================================
-- 5. ai_queries: 채팅 @puzzle 폐기로 channel_id 제거
-- ============================================================================

DROP INDEX IF EXISTS ai_queries_channel_idx;

ALTER TABLE ai_queries
    DROP COLUMN IF EXISTS channel_id;

COMMIT;
