-- =============================================================================
-- Rate Anything (rating-495c2) — BigQuery v3 Social, Moderation & Chat Schema
-- Tables: saved_posts, follows, hidden_items, content_reports,
--         chat_conversations, chat_messages
-- Safe to re-run (IF NOT EXISTS).
-- =============================================================================

CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.saved_posts` (
  save_id STRING NOT NULL,
  user_id STRING NOT NULL,
  target_type STRING NOT NULL,
  target_id STRING NOT NULL,
  collection_name STRING,
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY user_id, target_type;

CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.follows` (
  follow_id STRING NOT NULL,
  follower_user_id STRING NOT NULL,
  target_type STRING NOT NULL,
  target_id STRING NOT NULL,
  status STRING DEFAULT 'ACCEPTED',  -- PENDING, ACCEPTED, DECLINED, BLOCKED
  notify_enabled BOOL DEFAULT TRUE,
  responded_at TIMESTAMP,
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY target_type, target_id, follower_user_id;

CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.hidden_items` (
  hide_id STRING NOT NULL,
  user_id STRING NOT NULL,
  target_type STRING NOT NULL,
  target_id STRING NOT NULL,
  reason STRING,
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY user_id, target_type;

CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.content_reports` (
  report_id STRING NOT NULL,
  reporter_user_id STRING NOT NULL,
  target_type STRING NOT NULL,
  target_id STRING NOT NULL,
  target_owner_user_id STRING,
  violation_type STRING NOT NULL,    -- FAKE, SPAM, ABUSE, SCAM, PRIVACY, NSFW, OTHER
  details STRING,
  proof_photo_url STRING,
  status STRING DEFAULT 'OPEN',      -- OPEN, UNDER_REVIEW, DISMISSED, ACTION_TAKEN
  reviewed_by STRING,
  reviewed_at TIMESTAMP,
  resolution_note STRING,
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY status, violation_type, target_type;

CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.chat_conversations` (
  conversation_id STRING NOT NULL,
  participant_a_id STRING NOT NULL,
  participant_b_id STRING NOT NULL,
  status STRING DEFAULT 'ACTIVE',
  last_message_text STRING,
  last_message_at TIMESTAMP,
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY participant_a_id, participant_b_id;

CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.chat_messages` (
  message_id STRING NOT NULL,
  conversation_id STRING NOT NULL,
  sender_user_id STRING NOT NULL,
  receiver_user_id STRING NOT NULL,
  message_type STRING DEFAULT 'TEXT', -- TEXT, IMAGE, SHARED_POST
  message_text STRING,
  media_url STRING,
  shared_target_id STRING,
  is_read BOOL DEFAULT FALSE,
  read_at TIMESTAMP,
  is_deleted BOOL DEFAULT FALSE,
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY conversation_id, sender_user_id;
