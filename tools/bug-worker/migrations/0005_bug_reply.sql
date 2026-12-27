-- 버그 리포트에 「답」을 단다 — 보낸 사람이 게임의 「내 리포트」에서 보는 글이다(메모 note 는 관리자끼리만 본다). 한 번만 돌린다.
--   npx wrangler d1 execute fd2-remake --remote --file=migrations/0005_bug_reply.sql
ALTER TABLE bug_reports ADD COLUMN reply TEXT;
