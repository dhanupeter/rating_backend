-- =========================================================================
-- RATE ANYTHING — COMPLETE GOOGLE BIGQUERY DB SCRIPT WITH FULL AUDIT TRAIL
-- Firebase / GCP Project: rating-495c2
--
-- EVERY table includes these 5 standard audit columns:
--   created_at    TIMESTAMP  -> When the record was created
--   created_by    STRING     -> Who created it (user_id / email / system)
--   modified_at   TIMESTAMP  -> When the record was last modified
--   modified_by   STRING     -> Who last modified it (user_id / email)
--   modify_reason STRING     -> Why it was modified (reason / note)
--
-- PLUS: `change_history` table logs EVERY change (old vs new JSON, who, when, why).
-- =========================================================================

-- -------------------------------------------------------------------------
-- 1. CREATE DATASETS
-- -------------------------------------------------------------------------
CREATE SCHEMA IF NOT EXISTS `rating-495c2.rating_raw`
OPTIONS (
  location = "US",
  description = "All Rate Anything tables with full created/modified/who/why audit columns"
);

CREATE SCHEMA IF NOT EXISTS `rating-495c2.rating_analytics`
OPTIONS (
  location = "US",
  description = "Curated KPI views, category ratios, and change/security summaries"
);

-- -------------------------------------------------------------------------
-- 2. USER PROFILES
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.user_profiles`
(
  user_id STRING NOT NULL,
  firebase_uid STRING,
  full_name STRING NOT NULL,
  email STRING,
  phone_number STRING,
  photo_url STRING,
  login_provider STRING,                 -- GOOGLE, EMAIL_OTP
  role STRING DEFAULT 'USER',            -- USER, MODERATOR, ADMIN
  reputation_score INT64 NOT NULL,
  verified_reviews_count INT64 NOT NULL,
  helpful_votes_count INT64 NOT NULL,
  badges_json JSON,
  is_verified BOOL NOT NULL,
  is_blocked BOOL DEFAULT FALSE,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY role, is_verified, user_id;

-- -------------------------------------------------------------------------
-- 3. USER DEVICES & PUSH TOKENS
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.user_devices`
(
  user_id STRING NOT NULL,
  device_id STRING NOT NULL,
  fcm_token_hash STRING,                 -- SHA-256 hash only (never raw token)
  platform STRING,                       -- Android, iOS, Web
  app_version STRING,
  is_active BOOL NOT NULL,
  last_seen_at TIMESTAMP,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY user_id, platform;

-- -------------------------------------------------------------------------
-- 4. USER REPUTATION EVENTS
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.user_reputation_events`
(
  event_id STRING NOT NULL,
  user_id STRING NOT NULL,
  event_type STRING NOT NULL,            -- REVIEW_SUBMITTED, VERIFIED_REVIEW, HELPFUL_VOTE, SPAM_DETECTED
  points_changed INT64 NOT NULL,
  reference_type STRING,                 -- REVIEW, ISSUE, VOTE, REPORT
  reference_id STRING,
  description STRING,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY user_id, event_type;

-- -------------------------------------------------------------------------
-- 5. ENTITIES (PLACE, SERVICE, PRODUCT, DIGITAL, PUBLIC)
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.entities`
(
  entity_id STRING NOT NULL,
  entity_type STRING NOT NULL,           -- PLACE, SERVICE, PRODUCT, DIGITAL, PUBLIC
  category STRING NOT NULL,
  name STRING NOT NULL,
  brand STRING,
  model STRING,
  description STRING,
  location_label STRING,
  city STRING,
  state STRING,
  postal_code STRING,
  latitude FLOAT64,
  longitude FLOAT64,
  external_provider STRING,              -- Google, Geoapify, OSM
  external_place_id STRING,
  image_url STRING,
  overall_rating FLOAT64 NOT NULL,
  total_reviews INT64 NOT NULL,
  verified_reviews INT64 NOT NULL,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY entity_type, city, category;

-- -------------------------------------------------------------------------
-- 6. RATING CRITERIA
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.rating_criteria`
(
  criteria_id STRING NOT NULL,
  entity_type STRING NOT NULL,
  name STRING NOT NULL,
  icon_name STRING,
  weight FLOAT64 NOT NULL,
  display_order INT64 NOT NULL,
  is_active BOOL DEFAULT TRUE,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
CLUSTER BY entity_type;

-- -------------------------------------------------------------------------
-- 7. EXPERIENCES
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.experiences`
(
  experience_id STRING NOT NULL,
  user_id STRING NOT NULL,
  entity_id STRING NOT NULL,
  experience_date DATE,
  latitude FLOAT64,
  longitude FLOAT64,
  location_accuracy_meters FLOAT64,
  experience_type STRING NOT NULL,       -- IN_STORE_VISIT, ONLINE_PURCHASE, AT_HOME_SERVICE, CIVIC_VISIT
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY entity_id, user_id;

-- -------------------------------------------------------------------------
-- 8. REVIEWS
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.reviews`
(
  review_id STRING NOT NULL,
  entity_id STRING NOT NULL,
  entity_name STRING,
  entity_type STRING,
  location_label STRING,
  user_id STRING NOT NULL,
  experience_id STRING,
  overall_rating FLOAT64 NOT NULL,
  title STRING,
  review_text STRING,
  criteria_ratings_json JSON,
  media_urls ARRAY<STRING>,
  verification_level INT64 NOT NULL,     -- 0=Unverified, 1=Google Login, 2=GPS/Proof Verified
  helpful_votes INT64 DEFAULT 0,
  is_flagged BOOL DEFAULT FALSE,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY entity_type, entity_id, verification_level;

-- -------------------------------------------------------------------------
-- 9. ISSUES
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.issues`
(
  issue_id STRING NOT NULL,
  entity_id STRING,
  user_id STRING NOT NULL,
  category STRING NOT NULL,
  title STRING NOT NULL,
  description STRING,
  location_label STRING,
  latitude FLOAT64,
  longitude FLOAT64,
  severity STRING DEFAULT 'MEDIUM',      -- LOW, MEDIUM, HIGH, CRITICAL
  status STRING DEFAULT 'OPEN',          -- OPEN, CONFIRMED, IN_PROGRESS, RESOLVED
  confirmations_count INT64 DEFAULT 0,
  photo_urls ARRAY<STRING>,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY status, severity, category;

-- -------------------------------------------------------------------------
-- 10. NOTIFICATIONS
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.notifications`
(
  notification_id STRING NOT NULL,
  user_id STRING NOT NULL,
  title STRING NOT NULL,
  message STRING NOT NULL,
  notification_type STRING,
  is_read BOOL DEFAULT FALSE,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY user_id, is_read;

-- -------------------------------------------------------------------------
-- 11. SECURITY ACTIVITY LOGS (matches connect_backend)
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.activity_logs`
(
  log_id STRING NOT NULL,
  user_id STRING,
  user_email STRING,
  http_method STRING NOT NULL,
  endpoint_path STRING NOT NULL,
  status_code INT64 NOT NULL,
  ip_address STRING,
  user_agent STRING,
  payload_encrypted BOOL DEFAULT FALSE,
  auth_scheme STRING,                    -- FIREBASE_BEARER, JWT, SWAGGER_OTP
  duration_ms INT64,
  error_message STRING,
  metadata_json JSON,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY status_code, auth_scheme, endpoint_path;

-- -------------------------------------------------------------------------
-- 12. SECURITY SESSIONS & OTP AUDIT TRAIL
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.security_sessions`
(
  session_id STRING NOT NULL,
  user_id STRING NOT NULL,
  email STRING,
  auth_type STRING NOT NULL,             -- GOOGLE_FIREBASE, JWT_BEARER, SWAGGER_OTP
  action STRING NOT NULL,                -- LOGIN_SUCCESS, LOGIN_FAILED, OTP_SENT, OTP_VERIFIED, LOGOUT, TOKEN_REJECTED
  ip_address STRING,
  device_info STRING,
  failure_reason STRING,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(created_at)
CLUSTER BY action, auth_type, user_id;

-- -------------------------------------------------------------------------
-- 13. FULL CHANGE HISTORY LOG (Tracks EVERY INSERT / UPDATE / DELETE)
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_raw.change_history`
(
  change_id STRING NOT NULL,
  table_name STRING NOT NULL,            -- e.g. 'entities', 'reviews', 'issues', 'user_profiles'
  record_id STRING NOT NULL,             -- Primary key of the changed row
  operation STRING NOT NULL,             -- INSERT, UPDATE, DELETE
  changed_by_user_id STRING NOT NULL,    -- Who made the change (UID)
  changed_by_email STRING,               -- Who made the change (email)
  changed_at TIMESTAMP NOT NULL,         -- Exact time of change
  change_reason STRING,                  -- Why the change was made
  old_values_json JSON,                  -- Snapshot BEFORE change
  new_values_json JSON,                  -- Snapshot AFTER change
  ip_address STRING,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(changed_at)
CLUSTER BY table_name, operation, changed_by_user_id
OPTIONS (description = "Immutable before/after audit log showing who changed what, when, and why");

-- -------------------------------------------------------------------------
-- 14. UNIFIED ANALYTICS EVENT STREAM
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `rating-495c2.rating_analytics.rating_events`
(
  event_id STRING NOT NULL,
  event_type STRING NOT NULL,
  entity_id STRING NOT NULL,
  entity_name STRING NOT NULL,
  entity_type STRING NOT NULL,
  location STRING,
  rating FLOAT64,
  user_id STRING,
  occurred_at TIMESTAMP NOT NULL,
  -- Audit columns
  created_at TIMESTAMP NOT NULL,
  created_by STRING NOT NULL,
  modified_at TIMESTAMP,
  modified_by STRING,
  modify_reason STRING
)
PARTITION BY DATE(occurred_at)
CLUSTER BY entity_type, location;

-- -------------------------------------------------------------------------
-- 15. ANALYTICS & AUDIT VIEWS
-- -------------------------------------------------------------------------
CREATE OR REPLACE VIEW `rating-495c2.rating_analytics.v_category_ratio` AS
SELECT
  entity_type,
  COUNT(*) AS total_events,
  ROUND(AVG(rating), 2) AS avg_rating,
  ROUND(COUNT(*) * 100.0 / SUM(COUNT(*)) OVER (), 1) AS share_percent
FROM `rating-495c2.rating_analytics.rating_events`
GROUP BY entity_type;

CREATE OR REPLACE VIEW `rating-495c2.rating_analytics.v_location_summary` AS
SELECT
  COALESCE(NULLIF(location_label, ''), city, 'Unknown') AS location,
  entity_type,
  COUNT(*) AS total_entities,
  SUM(total_reviews) AS total_reviews,
  ROUND(AVG(overall_rating), 2) AS avg_rating
FROM `rating-495c2.rating_raw.entities`
GROUP BY location, entity_type;

CREATE OR REPLACE VIEW `rating-495c2.rating_analytics.v_daily_activity` AS
SELECT
  DATE(created_at) AS activity_date,
  COUNT(*) AS total_requests,
  COUNTIF(status_code >= 400) AS error_requests,
  COUNTIF(status_code = 401 OR status_code = 403) AS unauthorized_attempts,
  COUNTIF(payload_encrypted = TRUE) AS encrypted_requests,
  ROUND(AVG(duration_ms), 1) AS avg_duration_ms
FROM `rating-495c2.rating_raw.activity_logs`
GROUP BY activity_date
ORDER BY activity_date DESC;

CREATE OR REPLACE VIEW `rating-495c2.rating_analytics.v_change_audit_report` AS
SELECT
  changed_at,
  table_name,
  record_id,
  operation,
  changed_by_user_id,
  changed_by_email,
  change_reason,
  old_values_json,
  new_values_json
FROM `rating-495c2.rating_raw.change_history`
ORDER BY changed_at DESC;
