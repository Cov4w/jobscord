BEGIN;

ALTER TABLE workspace_join_requests ADD COLUMN IF NOT EXISTS rejected_at timestamptz;

CREATE TABLE IF NOT EXISTS approval_cards (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    source_type text NOT NULL,
    source_ids jsonb NOT NULL DEFAULT '[]',
    action_type text NOT NULL,
    status text NOT NULL DEFAULT 'pending',
    assignee_id text,
    rationale text,
    evidence_quotes jsonb NOT NULL DEFAULT '[]',
    form_json jsonb NOT NULL DEFAULT '{}',
    execution_status text,
    version integer NOT NULL DEFAULT 1,
    idempotency_key text NOT NULL UNIQUE,
    reject_reason text,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);

COMMIT;
