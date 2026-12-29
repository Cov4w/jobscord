-- WBS 4.2: 워크스페이스 PM 1명(FN-003, 12/28 팀 결정 D-8)과 생성 시 기본 채널(FN-004)
-- 006(ERD v1.5.6) 다음에 적용한다. 여러 번 실행해도 결과가 같다(멱등).
-- 코드는 is_pm·archived_at(001)을 기준으로 쓰고, 006이 추가한 role·status·completed_at도 같은 값으로 맞춘다.

-- 1) PM은 워크스페이스마다 1명.
--    이전 규칙(PM 수 x 2 < 전체 인원)으로 PM이 여러 명인 워크스페이스는
--    만든 사람이 PM이면 그 사람을, 아니면 user_id가 가장 앞선 PM 1명만 남긴다.
WITH ranked AS (
    SELECT m.workspace_id, m.user_id,
           row_number() OVER (PARTITION BY m.workspace_id
                              ORDER BY (m.user_id = w.owner_id) DESC, m.user_id) AS rn
    FROM workspace_members m
    JOIN workspaces w ON w.id = m.workspace_id
    WHERE m.is_pm
)
UPDATE workspace_members m SET is_pm = false
FROM ranked r
WHERE r.workspace_id = m.workspace_id AND r.user_id = m.user_id AND r.rn > 1;

CREATE UNIQUE INDEX IF NOT EXISTS workspace_members_single_pm
    ON workspace_members (workspace_id) WHERE is_pm;

-- 006의 role을 is_pm에 맞춘다. role도 PM 1명 유일 인덱스가 있어 내리는 쪽을 먼저 한다.
UPDATE workspace_members SET role = 'MEMBER' WHERE NOT is_pm AND role <> 'MEMBER';
UPDATE workspace_members SET role = 'PM' WHERE is_pm AND role <> 'PM';

-- 006의 status·completed_at을 archived_at(완료 시각)에 맞춘다.
UPDATE workspaces
SET status = CASE WHEN archived_at IS NULL THEN 'ACTIVE' ELSE 'COMPLETED' END,
    completed_at = archived_at
WHERE status IS DISTINCT FROM CASE WHEN archived_at IS NULL THEN 'ACTIVE' ELSE 'COMPLETED' END
   OR completed_at IS DISTINCT FROM archived_at;

-- 2) 기본 채널. 006에서 만든 channels 테이블을 쓴다(없을 때를 대비해 같은 정의로 만든다).
CREATE TABLE IF NOT EXISTS channels (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    type varchar(20) NOT NULL CHECK (type IN ('CHAT', 'VOICE')),
    name varchar(255) NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE UNIQUE INDEX IF NOT EXISTS channels_one_chat_per_workspace
    ON channels (workspace_id) WHERE type = 'CHAT';

-- 이미 있는 워크스페이스에도 채팅 채널과 회의(음성) 채널을 하나씩 채운다.
INSERT INTO channels (workspace_id, type, name)
SELECT w.id, 'CHAT', '팀 대화' FROM workspaces w
WHERE NOT EXISTS (SELECT FROM channels c WHERE c.workspace_id = w.id AND c.type = 'CHAT');

INSERT INTO channels (workspace_id, type, name)
SELECT w.id, 'VOICE', '회의' FROM workspaces w
WHERE NOT EXISTS (SELECT FROM channels c WHERE c.workspace_id = w.id AND c.type = 'VOICE');
