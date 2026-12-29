-- Puzzle ERD v1.5.6 (004/005 반영 · 28테이블) 전체 스키마 마이그레이션
-- 기준: Google Drive ERD v1.5.6 (TASK-0045·TASK-0048)
-- 기존 001~005 SQL 계약(users, workspaces, workspace_members, workspace_invites,
-- workspace_join_requests, approval_cards, external_sync_jobs, contact_requests,
-- contacts, user_blocks, workspace_contact_invitations, api_mutations)을 100% 보존하며
-- 누락된 ERD 테이블·컬럼·제약조건·인덱스를 멱등하게 추가한다.

BEGIN;

CREATE EXTENSION IF NOT EXISTS pgcrypto;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_available_extensions WHERE name = 'vector') THEN
        CREATE EXTENSION IF NOT EXISTS vector;
    END IF;
END $$;

-- ============================================================================
-- 1. 사람 (Users & Social)
-- ============================================================================

-- 1.1 users (기존 테이블 확장)
ALTER TABLE users
    ADD COLUMN IF NOT EXISTS preferred_lang varchar(10) NOT NULL DEFAULT 'ko',
    ADD COLUMN IF NOT EXISTS bio text,
    ADD COLUMN IF NOT EXISTS skills jsonb NOT NULL DEFAULT '[]'::jsonb,
    ADD COLUMN IF NOT EXISTS status varchar(20) NOT NULL DEFAULT 'ACTIVE';

UPDATE users
SET preferred_lang = language
WHERE language IS NOT NULL AND preferred_lang <> language;

UPDATE users
SET status = 'WITHDRAWN'
WHERE deleted_at IS NOT NULL AND status = 'ACTIVE';

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'users_status_check'
    ) THEN
        ALTER TABLE users
            ADD CONSTRAINT users_status_check CHECK (status IN ('ACTIVE', 'WITHDRAWN'));
    END IF;
END $$;

CREATE UNIQUE INDEX IF NOT EXISTS users_email_unique
    ON users (lower(email)) WHERE email IS NOT NULL;

-- 1.2 contact_requests, 1.3 contacts, 1.4 user_blocks: 004·005에서 이미 생성됨

-- 1.5 direct_messages (1:1 메시지 — AI 참조·임베딩 엄격 제외)
CREATE TABLE IF NOT EXISTS direct_messages (
    id bigserial PRIMARY KEY,
    sender_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    receiver_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    content text NOT NULL,
    source_lang varchar(10),
    attachment_url text,
    is_read boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL DEFAULT now()
);

ALTER TABLE direct_messages
    ADD COLUMN IF NOT EXISTS source_lang varchar(10),
    ADD COLUMN IF NOT EXISTS attachment_url text,
    ADD COLUMN IF NOT EXISTS is_read boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS created_at timestamptz NOT NULL DEFAULT now();

CREATE INDEX IF NOT EXISTS direct_messages_pair_created_idx
    ON direct_messages (sender_id, receiver_id, created_at DESC);
CREATE INDEX IF NOT EXISTS direct_messages_receiver_unread_idx
    ON direct_messages (receiver_id) WHERE is_read = false;

-- 1.6 user_oauth_accounts (외부 계정)
CREATE TABLE IF NOT EXISTS user_oauth_accounts (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    provider varchar(20) NOT NULL CHECK (provider IN ('GOOGLE', 'GITHUB')),
    account_name varchar(255),
    access_token_enc text,
    refresh_token_enc text,
    scopes text,
    status varchar(20) NOT NULL DEFAULT 'CONNECTED' CHECK (status IN ('CONNECTED', 'EXPIRED', 'REVOKED')),
    expires_at timestamptz,
    UNIQUE (user_id, provider)
);

-- 1.7 portfolios (포트폴리오)
CREATE TABLE IF NOT EXISTS portfolios (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    languages jsonb NOT NULL DEFAULT '[]'::jsonb,
    tech_stack jsonb NOT NULL DEFAULT '[]'::jsonb,
    contribution text,
    is_in_profile boolean NOT NULL DEFAULT false,
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (workspace_id, user_id)
);

-- ============================================================================
-- 2. 워크스페이스 (Workspace & Settings)
-- ============================================================================

-- 2.1 workspaces (기존 테이블 확장)
ALTER TABLE workspaces
    ADD COLUMN IF NOT EXISTS shared_calendar_id varchar(255),
    ADD COLUMN IF NOT EXISTS status varchar(20) NOT NULL DEFAULT 'ACTIVE',
    ADD COLUMN IF NOT EXISTS completed_at timestamptz;

UPDATE workspaces
SET status = 'COMPLETED',
    completed_at = COALESCE(completed_at, archived_at)
WHERE archived_at IS NOT NULL AND status = 'ACTIVE';

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'workspaces_status_check'
    ) THEN
        ALTER TABLE workspaces
            ADD CONSTRAINT workspaces_status_check CHECK (status IN ('ACTIVE', 'COMPLETED'));
    END IF;
END $$;

-- 2.2 workspace_members (기존 테이블 확장 — 워크스페이스당 PM 1명 정책)
ALTER TABLE workspace_members
    ADD COLUMN IF NOT EXISTS role varchar(20) NOT NULL DEFAULT 'MEMBER';

UPDATE workspace_members
SET role = 'PM'
WHERE is_pm = true AND role <> 'PM';

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'workspace_members_role_check'
    ) THEN
        ALTER TABLE workspace_members
            ADD CONSTRAINT workspace_members_role_check CHECK (role IN ('PM', 'MEMBER'));
    END IF;
END $$;

CREATE UNIQUE INDEX IF NOT EXISTS workspace_members_one_pm
    ON workspace_members (workspace_id) WHERE role = 'PM';

-- 2.3 workspace_invites (기존 테이블 확장)
ALTER TABLE workspace_invites
    ADD COLUMN IF NOT EXISTS inviter_id uuid REFERENCES users(id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS parent_invitation_id uuid REFERENCES workspace_invites(id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS token_hash varchar(255),
    ADD COLUMN IF NOT EXISTS is_one_time boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS status varchar(20) NOT NULL DEFAULT 'ACTIVE',
    ADD COLUMN IF NOT EXISTS created_at timestamptz NOT NULL DEFAULT now();

UPDATE workspace_invites
SET status = 'CANCELLED'
WHERE cancelled_at IS NOT NULL AND status = 'ACTIVE';

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'workspace_invites_status_check'
    ) THEN
        ALTER TABLE workspace_invites
            ADD CONSTRAINT workspace_invites_status_check CHECK (status IN ('ACTIVE', 'EXPIRED', 'CANCELLED'));
    END IF;
END $$;

CREATE UNIQUE INDEX IF NOT EXISTS workspace_invites_token_hash_unique
    ON workspace_invites (token_hash) WHERE token_hash IS NOT NULL;

-- 2.4 workspace_contact_invitations: 004에서 이미 생성됨

-- 2.5 workspace_join_requests (기존 테이블 확장)
ALTER TABLE workspace_join_requests
    ADD COLUMN IF NOT EXISTS workspace_id uuid REFERENCES workspaces(id) ON DELETE CASCADE,
    ADD COLUMN IF NOT EXISTS invitation_id uuid REFERENCES workspace_invites(id) ON DELETE CASCADE,
    ADD COLUMN IF NOT EXISTS request_type varchar(20) NOT NULL DEFAULT 'JOIN',
    ADD COLUMN IF NOT EXISTS status varchar(20) NOT NULL DEFAULT 'PENDING',
    ADD COLUMN IF NOT EXISTS approved_by uuid REFERENCES users(id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS decided_at timestamptz,
    ADD COLUMN IF NOT EXISTS created_at timestamptz NOT NULL DEFAULT now();

UPDATE workspace_join_requests r
SET workspace_id = COALESCE(r.workspace_id, i.workspace_id),
    invitation_id = COALESCE(r.invitation_id, r.invite_id),
    status = CASE
        WHEN r.approved_at IS NOT NULL THEN 'APPROVED'
        WHEN r.rejected_at IS NOT NULL THEN 'REJECTED'
        ELSE r.status
    END,
    decided_at = COALESCE(r.decided_at, r.approved_at, r.rejected_at)
FROM workspace_invites i
WHERE i.id = r.invite_id
  AND (r.workspace_id IS NULL OR r.invitation_id IS NULL OR r.decided_at IS NULL);

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'workspace_join_requests_type_check'
    ) THEN
        ALTER TABLE workspace_join_requests
            ADD CONSTRAINT workspace_join_requests_type_check CHECK (request_type IN ('JOIN', 'REISSUE_24H'));
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'workspace_join_requests_status_check'
    ) THEN
        ALTER TABLE workspace_join_requests
            ADD CONSTRAINT workspace_join_requests_status_check CHECK (status IN ('PENDING', 'APPROVED', 'REJECTED'));
    END IF;
END $$;

-- 2.6 llm_provider_configs (LLM 제공자)
CREATE TABLE IF NOT EXISTS llm_provider_configs (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    owner_user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    provider varchar(30) NOT NULL,
    endpoint_url text,
    api_key_enc text,
    is_default boolean NOT NULL DEFAULT false
);

CREATE INDEX IF NOT EXISTS llm_provider_configs_workspace_idx
    ON llm_provider_configs (workspace_id);

-- 2.7 shared_files (팀 공유 파일 — 1개당 최대 100MB)
CREATE TABLE IF NOT EXISTS shared_files (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    uploader_id uuid REFERENCES users(id) ON DELETE SET NULL,
    file_name varchar(255) NOT NULL,
    storage_key text NOT NULL,
    mime_type varchar(255),
    size_bytes bigint NOT NULL CHECK (size_bytes >= 0 AND size_bytes <= 104857600),
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS shared_files_workspace_created_idx
    ON shared_files (workspace_id, created_at DESC);

-- ============================================================================
-- 3. 채팅 · 회의 (Chat & Meetings)
-- ============================================================================

-- 3.1 channels (채널 — 워크스페이스당 단일 채팅방 제약)
CREATE TABLE IF NOT EXISTS channels (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    type varchar(20) NOT NULL CHECK (type IN ('CHAT', 'VOICE')),
    name varchar(255) NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE UNIQUE INDEX IF NOT EXISTS channels_one_chat_per_workspace
    ON channels (workspace_id) WHERE type = 'CHAT';

-- 3.2 workspace_messages (채팅 메시지)
CREATE TABLE IF NOT EXISTS workspace_messages (
    id bigserial PRIMARY KEY,
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    channel_id uuid REFERENCES channels(id) ON DELETE SET NULL,
    sender_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    content text NOT NULL,
    source_lang varchar(10),
    is_fp_corrected boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL DEFAULT now()
);

ALTER TABLE workspace_messages
    ADD COLUMN IF NOT EXISTS channel_id uuid REFERENCES channels(id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS source_lang varchar(10),
    ADD COLUMN IF NOT EXISTS is_fp_corrected boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS created_at timestamptz NOT NULL DEFAULT now();

CREATE INDEX IF NOT EXISTS workspace_messages_workspace_created_idx
    ON workspace_messages (workspace_id, created_at DESC);
CREATE INDEX IF NOT EXISTS workspace_messages_channel_created_idx
    ON workspace_messages (channel_id, created_at DESC);

-- 3.3 meetings (회의 — schedule_id FK는 schedules 생성 후 추가)
CREATE TABLE IF NOT EXISTS meetings (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    channel_id uuid NOT NULL REFERENCES channels(id) ON DELETE CASCADE,
    schedule_id uuid,
    started_by uuid REFERENCES users(id) ON DELETE SET NULL,
    status varchar(20) NOT NULL DEFAULT 'IN_PROGRESS'
        CHECK (status IN ('IN_PROGRESS', 'CLOSING', 'ENDED', 'APPROVED')),
    last_uttr_seq integer,
    temp_audio_path text,
    started_at timestamptz NOT NULL DEFAULT now(),
    ended_at timestamptz,
    approved_by uuid REFERENCES users(id) ON DELETE SET NULL,
    approved_at timestamptz
);

CREATE INDEX IF NOT EXISTS meetings_workspace_started_idx
    ON meetings (workspace_id, started_at DESC);

-- 3.4 meeting_utterances (회의 자막)
CREATE TABLE IF NOT EXISTS meeting_utterances (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    meeting_id uuid NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
    uttr_seq integer NOT NULL,
    speaker_id uuid REFERENCES users(id) ON DELETE SET NULL,
    speaker_label varchar(50),
    content text NOT NULL,
    source_lang varchar(10),
    spoken_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (meeting_id, uttr_seq)
);

-- 3.5 ai_queries (AI 질문)
CREATE TABLE IF NOT EXISTS ai_queries (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    channel_id uuid REFERENCES channels(id) ON DELETE SET NULL,
    meeting_id uuid REFERENCES meetings(id) ON DELETE SET NULL,
    user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    question text NOT NULL,
    answer text,
    citations jsonb NOT NULL DEFAULT '[]'::jsonb,
    is_shared boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ai_queries_workspace_created_idx
    ON ai_queries (workspace_id, created_at DESC);

-- ============================================================================
-- 4. 승인 · 목표 · 자료 (HITL, Goals & Docs)
-- ============================================================================

-- 4.1 team_goals (팀 목표)
CREATE TABLE IF NOT EXISTS team_goals (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    created_by uuid REFERENCES users(id) ON DELETE SET NULL,
    title varchar(255) NOT NULL,
    description text,
    milestones jsonb NOT NULL DEFAULT '[]'::jsonb,
    start_date date,
    end_date date
);

CREATE INDEX IF NOT EXISTS team_goals_workspace_idx
    ON team_goals (workspace_id);

-- 4.2 approval_cards (기존 테이블 확장 — target_schedule_id FK는 schedules 생성 후 추가)
ALTER TABLE approval_cards
    ADD COLUMN IF NOT EXISTS card_type varchar(30),
    ADD COLUMN IF NOT EXISTS source_message_id bigint REFERENCES workspace_messages(id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS source_meeting_id uuid REFERENCES meetings(id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS team_goal_id uuid REFERENCES team_goals(id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS target_schedule_id uuid,
    ADD COLUMN IF NOT EXISTS target_services jsonb NOT NULL DEFAULT '[]'::jsonb,
    ADD COLUMN IF NOT EXISTS exec_account_id uuid REFERENCES user_oauth_accounts(id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS title varchar(255),
    ADD COLUMN IF NOT EXISTS payload jsonb NOT NULL DEFAULT '{}'::jsonb,
    ADD COLUMN IF NOT EXISTS diff jsonb,
    ADD COLUMN IF NOT EXISTS decided_by uuid REFERENCES users(id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS decided_at timestamptz;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'approval_cards_card_type_check'
    ) THEN
        ALTER TABLE approval_cards
            ADD CONSTRAINT approval_cards_card_type_check
            CHECK (card_type IS NULL OR card_type IN ('TODO', 'DECISION', 'SUMMARY', 'SCHEDULE', 'ROLE_ASSIGN'));
    END IF;
END $$;

-- 4.3 documents (자료실 문서)
CREATE TABLE IF NOT EXISTS documents (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    meeting_id uuid REFERENCES meetings(id) ON DELETE SET NULL,
    approval_card_id uuid REFERENCES approval_cards(id) ON DELETE SET NULL,
    doc_type varchar(20) NOT NULL CHECK (doc_type IN ('MEETING_NOTE', 'CHAT_SUMMARY')),
    title varchar(255) NOT NULL,
    content text NOT NULL,
    source_lang varchar(10),
    google_docs_url text,
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS documents_workspace_updated_idx
    ON documents (workspace_id, updated_at DESC);

-- 4.4 translations (번역)
CREATE TABLE IF NOT EXISTS translations (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    entity_type varchar(30) NOT NULL,
    entity_id varchar(64) NOT NULL,
    field_name varchar(30) NOT NULL,
    source_hash varchar(64) NOT NULL,
    target_lang varchar(10) NOT NULL,
    translated_text text NOT NULL,
    UNIQUE (entity_type, entity_id, field_name, target_lang)
);

-- ============================================================================
-- 5. 할 일 · 일정 · 실행 (Todos, Schedules & Sync)
-- ============================================================================

-- 5.1 github_activities (커밋 · PR)
CREATE TABLE IF NOT EXISTS github_activities (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    author_id uuid REFERENCES users(id) ON DELETE SET NULL,
    type varchar(10) NOT NULL CHECK (type IN ('COMMIT', 'PR')),
    external_ref varchar(255) NOT NULL,
    title text NOT NULL,
    branch varchar(255),
    url text,
    occurred_at timestamptz NOT NULL,
    UNIQUE (workspace_id, type, external_ref)
);

CREATE INDEX IF NOT EXISTS github_activities_workspace_occurred_idx
    ON github_activities (workspace_id, occurred_at DESC);

-- 5.2 todos (할 일)
CREATE TABLE IF NOT EXISTS todos (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    approval_card_id uuid REFERENCES approval_cards(id) ON DELETE SET NULL,
    team_goal_id uuid REFERENCES team_goals(id) ON DELETE SET NULL,
    assignee_id uuid REFERENCES users(id) ON DELETE SET NULL,
    title varchar(255) NOT NULL,
    description text,
    due_date timestamptz,
    status varchar(20) NOT NULL DEFAULT 'TODO'
        CHECK (status IN ('TODO', 'PENDING_APPROVAL', 'DONE')),
    done_by_activity_id uuid REFERENCES github_activities(id) ON DELETE SET NULL,
    file_ids jsonb NOT NULL DEFAULT '[]'::jsonb,
    approved_by uuid REFERENCES users(id) ON DELETE SET NULL,
    completed_at timestamptz
);

CREATE INDEX IF NOT EXISTS todos_workspace_status_idx
    ON todos (workspace_id, status);

-- 5.3 activity_logs (활동 기록)
CREATE TABLE IF NOT EXISTS activity_logs (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    user_id uuid REFERENCES users(id) ON DELETE SET NULL,
    approval_card_id uuid REFERENCES approval_cards(id) ON DELETE SET NULL,
    action_type varchar(40) NOT NULL,
    summary text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS activity_logs_workspace_created_idx
    ON activity_logs (workspace_id, created_at DESC);

-- 5.5 schedules (일정 — external_sync_jobs·meetings·approval_cards가 참조하므로 먼저 생성)
CREATE TABLE IF NOT EXISTS schedules (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid REFERENCES workspaces(id) ON DELETE CASCADE,
    owner_user_id uuid REFERENCES users(id) ON DELETE CASCADE,
    scope varchar(20) NOT NULL DEFAULT 'TEAM' CHECK (scope IN ('PERSONAL', 'TEAM')),
    origin varchar(20) NOT NULL DEFAULT 'MANUAL'
        CHECK (origin IN ('MEETING_BOOK', 'CHAT', 'MEETING', 'MANUAL')),
    approval_card_id uuid REFERENCES approval_cards(id) ON DELETE SET NULL,
    source_meeting_id uuid REFERENCES meetings(id) ON DELETE SET NULL,
    target_schedule_id uuid REFERENCES schedules(id) ON DELETE SET NULL,
    preview_action varchar(20)
        CHECK (preview_action IS NULL OR preview_action IN ('CREATE', 'UPDATE', 'DELETE')),
    title varchar(255) NOT NULL,
    description text,
    start_at timestamptz NOT NULL,
    end_at timestamptz NOT NULL,
    is_all_day boolean NOT NULL DEFAULT false,
    participants jsonb NOT NULL DEFAULT '[]'::jsonb,
    status varchar(20) NOT NULL DEFAULT 'CONFIRMED'
        CHECK (status IN ('PREVIEW', 'CONFIRMED', 'CANCELLED')),
    external_event_id varchar(255),
    version integer NOT NULL DEFAULT 1,
    updated_at timestamptz NOT NULL DEFAULT now(),
    CHECK (end_at >= start_at)
);

CREATE INDEX IF NOT EXISTS schedules_workspace_start_idx
    ON schedules (workspace_id, start_at);
CREATE INDEX IF NOT EXISTS schedules_owner_start_idx
    ON schedules (owner_user_id, start_at);

-- 5.4 external_sync_jobs (기존 테이블 확장)
ALTER TABLE external_sync_jobs
    ADD COLUMN IF NOT EXISTS schedule_id uuid REFERENCES schedules(id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS provider varchar(30),
    ADD COLUMN IF NOT EXISTS action varchar(20),
    ADD COLUMN IF NOT EXISTS result_url text;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'external_sync_jobs_provider_check'
    ) THEN
        ALTER TABLE external_sync_jobs
            ADD CONSTRAINT external_sync_jobs_provider_check
            CHECK (provider IS NULL OR provider IN ('GOOGLE_CALENDAR', 'GOOGLE_DOCS', 'GITHUB_ISSUE'));
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'external_sync_jobs_action_check'
    ) THEN
        ALTER TABLE external_sync_jobs
            ADD CONSTRAINT external_sync_jobs_action_check
            CHECK (action IS NULL OR action IN ('CREATE', 'UPDATE', 'DELETE'));
    END IF;
END $$;

-- 순환 참조 FK 지연 연결 (meetings.schedule_id, approval_cards.target_schedule_id -> schedules.id)
DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'meetings_schedule_id_fkey'
    ) THEN
        ALTER TABLE meetings
            ADD CONSTRAINT meetings_schedule_id_fkey
            FOREIGN KEY (schedule_id) REFERENCES schedules(id) ON DELETE SET NULL;
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'approval_cards_target_schedule_id_fkey'
    ) THEN
        ALTER TABLE approval_cards
            ADD CONSTRAINT approval_cards_target_schedule_id_fkey
            FOREIGN KEY (target_schedule_id) REFERENCES schedules(id) ON DELETE SET NULL;
    END IF;
END $$;

-- 임베딩 컬럼 (pgvector 설치 환경에서는 vector, 미설치 로컬 환경에서는 real[] fallback)
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_type WHERE typname = 'vector') THEN
        ALTER TABLE workspace_messages ADD COLUMN IF NOT EXISTS embedding vector;
        ALTER TABLE meeting_utterances ADD COLUMN IF NOT EXISTS embedding vector;
        ALTER TABLE documents ADD COLUMN IF NOT EXISTS embedding vector;
    ELSE
        RAISE NOTICE 'pgvector extension is not installed; adding embedding columns as real[] fallback.';
        ALTER TABLE workspace_messages ADD COLUMN IF NOT EXISTS embedding real[];
        ALTER TABLE meeting_utterances ADD COLUMN IF NOT EXISTS embedding real[];
        ALTER TABLE documents ADD COLUMN IF NOT EXISTS embedding real[];
    END IF;
END $$;

COMMIT;
