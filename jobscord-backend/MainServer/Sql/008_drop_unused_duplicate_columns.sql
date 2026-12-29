-- 006에서 추가한 중복 컬럼만 제거한다. 해당 컬럼의 로컬 인덱스는 PostgreSQL이 함께 제거한다.
BEGIN;

ALTER TABLE users
    DROP CONSTRAINT IF EXISTS users_status_check,
    DROP COLUMN IF EXISTS preferred_lang,
    DROP COLUMN IF EXISTS status;

ALTER TABLE workspace_invites
    DROP CONSTRAINT IF EXISTS workspace_invites_status_check,
    DROP COLUMN IF EXISTS status;

ALTER TABLE workspace_join_requests
    DROP CONSTRAINT IF EXISTS workspace_join_requests_invitation_id_fkey,
    DROP CONSTRAINT IF EXISTS workspace_join_requests_status_check,
    DROP COLUMN IF EXISTS invitation_id,
    DROP COLUMN IF EXISTS status,
    DROP COLUMN IF EXISTS decided_at;

ALTER TABLE approval_cards
    DROP CONSTRAINT IF EXISTS approval_cards_card_type_check,
    DROP CONSTRAINT IF EXISTS approval_cards_source_message_id_fkey,
    DROP CONSTRAINT IF EXISTS approval_cards_source_meeting_id_fkey,
    DROP COLUMN IF EXISTS card_type,
    DROP COLUMN IF EXISTS payload,
    DROP COLUMN IF EXISTS source_message_id,
    DROP COLUMN IF EXISTS source_meeting_id;

ALTER TABLE external_sync_jobs
    DROP CONSTRAINT IF EXISTS external_sync_jobs_provider_check,
    DROP CONSTRAINT IF EXISTS external_sync_jobs_action_check,
    DROP COLUMN IF EXISTS provider,
    DROP COLUMN IF EXISTS action;

COMMIT;
