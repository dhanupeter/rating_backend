-- BigQuery Schema for Firebase / GCP Project: rating-495c2
-- Run in Google Cloud BigQuery Console once billing/Blaze is enabled.

CREATE SCHEMA IF NOT EXISTS `rating-495c2.rating_analytics`
OPTIONS (
  location = "US",
  description = "Analytics events and category ratios for Rate Anything app"
);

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
  occurred_at TIMESTAMP NOT NULL
)
PARTITION BY DATE(occurred_at)
CLUSTER BY entity_type, location
OPTIONS (
  description = "Append-only rating & issue events streamed from Rating.API"
);

CREATE OR REPLACE VIEW `rating-495c2.rating_analytics.v_category_ratio` AS
SELECT
  entity_type,
  COUNT(*) AS total_events,
  ROUND(AVG(rating), 2) AS avg_rating,
  ROUND(COUNT(*) * 100.0 / SUM(COUNT(*)) OVER (), 1) AS share_percent
FROM `rating-495c2.rating_analytics.rating_events`
GROUP BY entity_type;
