-- 기본 핵심 테이블 (users, workspaces, workspace_members)
-- 신규 빈 DB(Docker initdb / 로컬 초기 세팅)에서 001~006 마이그레이션이 순서대로 실행될 수 있도록 보장한다.
-- 기존 DB에 이미 테이블이 있으면 건너뛴다.

BEGIN;

CREATE EXTENSION IF NOT EXISTS pgcrypto;

CREATE TABLE IF NOT EXISTS users (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    email text,
    google_id text UNIQUE,
    github_id bigint UNIQUE,
    github_username text,
    display_name text,
    avatar_url text,
    github_avatar_url text,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS workspaces (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name text NOT NULL,
    owner_id uuid NOT NULL REFERENCES users(id),
    repository_url text,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS workspace_members (
    workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
    user_id uuid NOT NULL REFERENCES users(id),
    joined_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (workspace_id, user_id)
);

COMMIT;
