BEGIN;

CREATE TABLE IF NOT EXISTS external_sync_jobs (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    approval_card_id uuid NOT NULL REFERENCES approval_cards(id) ON DELETE CASCADE,
    tool_name text NOT NULL,
    idempotency_key text NOT NULL UNIQUE,
    status text NOT NULL DEFAULT 'queued',
    retry_count integer NOT NULL DEFAULT 0,
    result_id text,
    last_error text,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);

COMMIT;
