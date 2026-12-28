BEGIN;

ALTER TABLE users
    ALTER COLUMN email DROP NOT NULL,
    ALTER COLUMN google_id DROP NOT NULL,
    ALTER COLUMN github_id DROP NOT NULL,
    ALTER COLUMN github_username DROP NOT NULL,
    ADD COLUMN IF NOT EXISTS github_access_token text,
    ADD COLUMN IF NOT EXISTS google_vault_token text,
    ADD COLUMN IF NOT EXISTS deleted_at timestamptz,
    ADD COLUMN IF NOT EXISTS language text NOT NULL DEFAULT 'ko',
    ADD COLUMN IF NOT EXISTS llm text NOT NULL DEFAULT 'qwen4';

ALTER TABLE workspaces
    ADD COLUMN IF NOT EXISTS archived_at timestamptz,
    ADD COLUMN IF NOT EXISTS category text,
    ADD COLUMN IF NOT EXISTS ai_provider text,
    ADD COLUMN IF NOT EXISTS ai_model text;

ALTER TABLE workspace_members ADD COLUMN IF NOT EXISTS is_pm boolean NOT NULL DEFAULT false;
UPDATE workspace_members m SET is_pm = true
FROM workspaces w
WHERE w.id = m.workspace_id AND w.owner_id = m.user_id AND w.archived_at IS NULL
  AND NOT EXISTS (SELECT FROM workspace_members p WHERE p.workspace_id = w.id AND p.is_pm);

CREATE TABLE IF NOT EXISTS workspace_invites (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    expires_at timestamptz NOT NULL,
    cancelled_at timestamptz
);

CREATE TABLE IF NOT EXISTS workspace_invite_reissue_requests (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    invite_id uuid NOT NULL REFERENCES workspace_invites(id) ON DELETE CASCADE,
    user_id uuid NOT NULL REFERENCES users(id),
    approved_at timestamptz,
    UNIQUE (invite_id, user_id)
);

CREATE TABLE IF NOT EXISTS workspace_join_requests (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    invite_id uuid NOT NULL REFERENCES workspace_invites(id) ON DELETE CASCADE,
    user_id uuid NOT NULL REFERENCES users(id),
    approved_at timestamptz,
    UNIQUE (invite_id, user_id)
);

CREATE TABLE IF NOT EXISTS api_mutations (
    user_id uuid NOT NULL REFERENCES users(id),
    operation text NOT NULL,
    request_key text NOT NULL,
    body_hash bytea NOT NULL,
    status integer NOT NULL,
    response text,
    PRIMARY KEY (user_id, operation, request_key)
);
COMMIT;
