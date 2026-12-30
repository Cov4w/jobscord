-- Puzzle ERD v1.6.0 (9대 제품 개편안) 스키마 추가 마이그레이션
-- 폐기 대상 5테이블(contact_requests, contacts, user_blocks, workspace_contact_invitations, portfolios) DROP은
-- 프론트(TASK-0077) 및 기존 연락처 코드 정리 후 010 마이그레이션으로 분리한다.

BEGIN;

-- ============================================================================
-- 1. 통합 알림 및 세부 설정 (FN-047)
-- ============================================================================

CREATE TABLE IF NOT EXISTS user_notification_settings (
    user_id uuid PRIMARY KEY REFERENCES users(id) ON DELETE CASCADE,
    enabled boolean NOT NULL DEFAULT true,
    chat_dm boolean NOT NULL DEFAULT true,
    approval_consent boolean NOT NULL DEFAULT true,
    meeting boolean NOT NULL DEFAULT true,
    schedule_deadline boolean NOT NULL DEFAULT true,
    todo boolean NOT NULL DEFAULT true,
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS notifications (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    workspace_id uuid REFERENCES workspaces(id) ON DELETE CASCADE,
    category varchar(30) NOT NULL
        CHECK (category IN ('chat_dm', 'approval_consent', 'meeting', 'schedule_deadline', 'todo')),
    dedup_key varchar(160) NOT NULL,
    payload jsonb NOT NULL DEFAULT '{}'::jsonb,
    read_at timestamptz,
    cancelled_at timestamptz,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (user_id, dedup_key)
);

CREATE INDEX IF NOT EXISTS notifications_user_created_idx
    ON notifications (user_id, created_at DESC);

CREATE INDEX IF NOT EXISTS notifications_user_unread_idx
    ON notifications (user_id)
    WHERE read_at IS NULL AND cancelled_at IS NULL;

-- ============================================================================
-- 2. 팀 공유 파일 · 채팅 파일 첨부 (FN-009, FN-036)
-- ============================================================================

ALTER TABLE shared_files
    ADD COLUMN IF NOT EXISTS deleted_at timestamptz;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'shared_files_workspace_id_id_key'
    ) THEN
        ALTER TABLE shared_files
            ADD CONSTRAINT shared_files_workspace_id_id_key
            UNIQUE (workspace_id, id);
    END IF;
END $$;

ALTER TABLE workspace_messages
    ALTER COLUMN content DROP NOT NULL,
    ADD COLUMN IF NOT EXISTS file_id uuid;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'workspace_messages_workspace_file_fkey'
    ) THEN
        ALTER TABLE workspace_messages
            ADD CONSTRAINT workspace_messages_workspace_file_fkey
            FOREIGN KEY (workspace_id, file_id)
            REFERENCES shared_files (workspace_id, id);
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'workspace_messages_content_or_file_check'
    ) THEN
        ALTER TABLE workspace_messages
            ADD CONSTRAINT workspace_messages_content_or_file_check
            CHECK (content IS NOT NULL OR file_id IS NOT NULL);
    END IF;
END $$;

CREATE INDEX IF NOT EXISTS workspace_messages_workspace_file_idx
    ON workspace_messages (workspace_id, file_id)
    WHERE file_id IS NOT NULL;

-- ============================================================================
-- 3. 음성 자막 버전 & 외부 게스트 1회용 회의 초대 (FN-015, FN-046)
-- ============================================================================

ALTER TABLE meeting_utterances
    ADD COLUMN IF NOT EXISTS source_version integer NOT NULL DEFAULT 1;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'meeting_utterances_source_version_check'
    ) THEN
        ALTER TABLE meeting_utterances
            ADD CONSTRAINT meeting_utterances_source_version_check
            CHECK (source_version >= 1);
    END IF;
END $$;

CREATE TABLE IF NOT EXISTS meeting_guest_invites (
    invite_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    meeting_id uuid NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    token_hash varchar(255) NOT NULL UNIQUE,
    created_by uuid REFERENCES users(id) ON DELETE SET NULL,
    expires_at timestamptz NOT NULL,
    used_at timestamptz,
    revoked_at timestamptz,
    guest_nickname varchar(80),
    subtitle_lang varchar(10)
        CHECK (subtitle_lang IS NULL OR subtitle_lang IN ('ko', 'en')),
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS meeting_guest_invites_meeting_idx
    ON meeting_guest_invites (meeting_id, created_at DESC);

CREATE INDEX IF NOT EXISTS meeting_guest_invites_active_idx
    ON meeting_guest_invites (meeting_id)
    WHERE used_at IS NULL AND revoked_at IS NULL;

-- ============================================================================
-- 4. 승인 카드 2단계 전원 동의 (FN-011, FN-018, FN-019)
-- ============================================================================

ALTER TABLE approval_cards
    ADD COLUMN IF NOT EXISTS proposer_id uuid REFERENCES users(id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS consent_round integer NOT NULL DEFAULT 1;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'approval_cards_consent_round_check'
    ) THEN
        ALTER TABLE approval_cards
            ADD CONSTRAINT approval_cards_consent_round_check
            CHECK (consent_round >= 1);
    END IF;
END $$;

CREATE INDEX IF NOT EXISTS approval_cards_workspace_proposer_idx
    ON approval_cards (workspace_id, proposer_id);

CREATE TABLE IF NOT EXISTS approval_card_consents (
    card_id uuid NOT NULL REFERENCES approval_cards(id) ON DELETE CASCADE,
    consent_round integer NOT NULL CHECK (consent_round >= 1),
    user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    decision varchar(20) NOT NULL DEFAULT 'pending'
        CHECK (decision IN ('pending', 'agree', 'reject')),
    decided_at timestamptz,
    PRIMARY KEY (card_id, consent_round, user_id)
);

CREATE INDEX IF NOT EXISTS approval_card_consents_user_pending_idx
    ON approval_card_consents (user_id)
    WHERE decision = 'pending';

-- ============================================================================
-- 5. ML 피드백 원장 (WBS 4.5, ERD §6.3)
-- ============================================================================

CREATE TABLE IF NOT EXISTS ml_gold_labels (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    approval_card_id uuid NOT NULL REFERENCES approval_cards(id) ON DELETE CASCADE,
    source_ids jsonb NOT NULL DEFAULT '[]'::jsonb,
    input_version integer NOT NULL CHECK (input_version >= 1),
    model_name varchar(80) NOT NULL,
    model_score real,
    original_label varchar(40) NOT NULL,
    user_decision varchar(30) NOT NULL
        CHECK (user_decision IN ('approve', 'edit', 'reject', 'fp_fix')),
    edit_diff jsonb,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (approval_card_id, input_version, user_decision)
);

CREATE INDEX IF NOT EXISTS ml_gold_labels_workspace_created_idx
    ON ml_gold_labels (workspace_id, created_at DESC);

COMMIT;
