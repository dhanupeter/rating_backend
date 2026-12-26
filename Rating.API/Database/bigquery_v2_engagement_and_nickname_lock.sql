-- =============================================================================
-- Rate Anything (rating-495c2) — BigQuery v2 Upgrade Schema
-- Adds: Nickname Lock, Likes, Comments, Issue Fixed/Not-Fixed Verifications,
--       Notification Preferences, and Engagement/Issue-Fix Analytics Views.
-- Safe to re-run (uses IF NOT EXISTS / ADD COLUMN IF NOT EXISTS).
-- =============================================================================

-- 1. Upgrade user_profiles with Server-Side Nickname Lock columns
ALTER TABLE `rating-495c2.rating_raw.user_profiles`
  ADD COLUMN IF NOT EXISTS nickname STRING,
  ADD COLUMN IF NOT EXISTS nickname_locked_at TIMESTAMP,
  ADD COLUMN IF NOT EXISTS nickname_is_locked BOOL;

-- 2. Upgrade notifications with link target + actor metadata
ALTER TABLE `rating-495c2.rating_raw.notifications`
  ADD COLUMN IF NOT EXISTS actor_user_id STRING,
  ADD COLUMN IF NOT EXISTS actor_name STRING,
  ADD COLUMN IF NOT EXISTS target_type STRING, -- REVIEW, ISSUE, ENTITY, COMMENT
  ADD COLUMN IF NOT EXISTS target_id STRING,
  ADD COLUMN IF NOT EXISTS read_at TIMESTAMP;

-- 3. Likes (for reviews, entities, issues, comments)
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.likes` (
  like_id STRING NOT NULL,
  target_type STRING NOT NULL,         -- REVIEW, ISSUE, ENTITY, COMMENT
  target_id STRING NOT NULL,
  user_id STRING NOT NULL,
  user_name STRING,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY target_type, target_id, user_id
OPTIONS (description = "Likes on reviews, issues, entities, and comments");

-- 4. Comments (for reviews, issues, entities + nested replies)
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.comments` (
  comment_id STRING NOT NULL,
  target_type STRING NOT NULL,         -- REVIEW, ISSUE, ENTITY
  target_id STRING NOT NULL,
  parent_comment_id STRING,            -- NULL for top-level comment
  user_id STRING NOT NULL,
  user_name STRING,
  user_nickname STRING,
  comment_text STRING NOT NULL,
  likes_count INT64 DEFAULT 0,
  is_deleted BOOL DEFAULT FALSE,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY target_type, target_id, user_id
OPTIONS (description = "Comments and replies on reviews, issues, and entities");

-- 5. Issue Verifications (Community review: Fixed or Not Fixed)
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.issue_verifications` (
  verification_id STRING NOT NULL,
  issue_id STRING NOT NULL,
  user_id STRING NOT NULL,
  user_name STRING,
  verdict STRING NOT NULL,             -- FIXED, NOT_FIXED, PARTIALLY_FIXED
  notes STRING,
  proof_photo_url STRING,
  latitude FLOAT64,
  longitude FLOAT64,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY issue_id, verdict, user_id
OPTIONS (description = "Community verifications confirming whether a reported issue is fixed or not");

-- 6. Notification Preferences (per-user push/in-app alert toggles)
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.notification_preferences` (
  user_id STRING NOT NULL,
  notify_on_rating BOOL DEFAULT TRUE,
  notify_on_report BOOL DEFAULT TRUE,
  notify_on_like BOOL DEFAULT TRUE,
  notify_on_comment BOOL DEFAULT TRUE,
  notify_on_issue_verification BOOL DEFAULT TRUE,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
CLUSTER BY user_id
OPTIONS (description = "Per-user notification preferences");

-- 7. Analytics View: Issue Fixed vs Not-Fixed Summary
CREATE OR REPLACE VIEW `rating-495c2.rating_analytics.v_issue_fix_status` AS
SELECT
  i.issue_id,
  i.title,
  i.category,
  i.status AS current_status,
  COUNT(v.verification_id) AS total_verifications,
  COUNTIF(v.verdict = 'FIXED') AS fixed_votes,
  COUNTIF(v.verdict = 'NOT_FIXED') AS not_fixed_votes,
  COUNTIF(v.verdict = 'PARTIALLY_FIXED') AS partial_votes,
  ROUND(
    SAFE_DIVIDE(COUNTIF(v.verdict = 'FIXED') * 100.0, COUNT(v.verification_id)),
    1
  ) AS fixed_percent,
  MAX(v.created_at) AS last_verified_at
FROM `rating-495c2.rating_raw.issues` i
LEFT JOIN `rating-495c2.rating_raw.issue_verifications` v
  ON i.issue_id = v.issue_id
GROUP BY i.issue_id, i.title, i.category, i.status;

-- 8. Analytics View: User Engagement & Unread Notification Summary
CREATE OR REPLACE VIEW `rating-495c2.rating_analytics.v_user_engagement` AS
SELECT
  u.user_id,
  u.full_name,
  u.nickname,
  COALESCE(u.nickname_is_locked, FALSE) AS nickname_is_locked,
  u.reputation_score,
  (SELECT COUNT(*) FROM `rating-495c2.rating_raw.reviews` r WHERE r.user_id = u.user_id) AS reviews_count,
  (SELECT COUNT(*) FROM `rating-495c2.rating_raw.issues` i WHERE i.user_id = u.user_id) AS issues_count,
  (SELECT COUNT(*) FROM `rating-495c2.rating_raw.likes` l WHERE l.user_id = u.user_id) AS likes_given,
  (SELECT COUNT(*) FROM `rating-495c2.rating_raw.comments` c WHERE c.user_id = u.user_id AND c.is_deleted = FALSE) AS comments_count,
  (SELECT COUNT(*) FROM `rating-495c2.rating_raw.issue_verifications` v WHERE v.user_id = u.user_id) AS issue_verifications_count,
  (SELECT COUNT(*) FROM `rating-495c2.rating_raw.notifications` n WHERE n.user_id = u.user_id AND n.is_read = FALSE) AS unread_notifications
FROM `rating-495c2.rating_raw.user_profiles` u;
