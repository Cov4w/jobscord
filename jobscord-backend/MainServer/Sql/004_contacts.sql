-- WBS 4.4 연락처 (FN-005~007): 친구 요청·상호 연락처·차단·연락처 팀 초대
-- API: docs/API_SPEC.md §3 /api/me/contact-requests, /api/me/contacts, /api/me/blocks, /api/me/invitations, W/contact-invitations
BEGIN;

-- 받는 사람은 이메일로만 기록한다. 가입 여부를 보낸 사람에게 드러내지 않기 위해서다(가입 전 요청도 가입하면 보인다).
CREATE TABLE IF NOT EXISTS contact_requests (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    sender_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    recipient_email text NOT NULL,
    message text CHECK (char_length(message) <= 200),
    status text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'accepted', 'rejected', 'cancelled')),
    created_at timestamptz NOT NULL DEFAULT now(),
    responded_at timestamptz
);
CREATE UNIQUE INDEX IF NOT EXISTS contact_requests_one_pending
    ON contact_requests (sender_id, lower(recipient_email)) WHERE status = 'pending';
CREATE INDEX IF NOT EXISTS contact_requests_recipient ON contact_requests (lower(recipient_email)) WHERE status = 'pending';

-- 상호 연락처는 양방향 두 줄로 저장한다.
CREATE TABLE IF NOT EXISTS contacts (
    user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    contact_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (user_id, contact_id),
    CHECK (user_id <> contact_id)
);

CREATE TABLE IF NOT EXISTS user_blocks (
    blocker_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    blocked_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (blocker_id, blocked_id),
    CHECK (blocker_id <> blocked_id)
);

-- PM이 상호 연락처를 팀에 초대. 보낼 때 내부용 초대(workspace_invites)를 하나 만들고,
-- 받은 사람이 수락하면 그 초대로 가입 요청(workspace_join_requests)을 만들어 기존 PM 최종 승인 흐름에 태운다.
CREATE TABLE IF NOT EXISTS workspace_contact_invitations (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    invite_id uuid NOT NULL REFERENCES workspace_invites(id) ON DELETE CASCADE,
    inviter_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    invitee_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    status text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'accepted', 'rejected', 'cancelled')),
    join_request_id uuid REFERENCES workspace_join_requests(id) ON DELETE SET NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    responded_at timestamptz
);
CREATE UNIQUE INDEX IF NOT EXISTS workspace_contact_invitations_one_pending
    ON workspace_contact_invitations (workspace_id, invitee_id) WHERE status = 'pending';
CREATE INDEX IF NOT EXISTS workspace_contact_invitations_invitee
    ON workspace_contact_invitations (invitee_id) WHERE status = 'pending';

COMMIT;
