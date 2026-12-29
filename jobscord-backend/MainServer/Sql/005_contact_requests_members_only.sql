-- 기능 명세서 FN-005: 친구 요청은 보낼 때 가입한 회원에게만 발송한다.
-- recipient_id가 있는 요청만 받은 사람에게 보인다. 미가입 주소나 차단 관계로 보낸 요청은
-- 보낸 사람의 "보낸 요청" 목록에만 남고(가입 여부를 드러내지 않기 위해), 나중에 가입해도 전달되지 않는다.
BEGIN;

ALTER TABLE contact_requests ADD COLUMN IF NOT EXISTS recipient_id uuid REFERENCES users(id) ON DELETE CASCADE;

-- 004로 이미 쌓인 대기 요청은 지금 가입한 회원에게 연결한다.
UPDATE contact_requests r SET recipient_id = u.id
FROM users u
WHERE r.recipient_id IS NULL AND r.status = 'pending'
  AND u.deleted_at IS NULL AND lower(u.email) = lower(r.recipient_email) AND u.id <> r.sender_id;

DROP INDEX IF EXISTS contact_requests_recipient;
CREATE INDEX IF NOT EXISTS contact_requests_recipient_id ON contact_requests (recipient_id) WHERE status = 'pending';

COMMIT;
