# Rating Backend — Release Notes & Branching Workflow

## Branching & Cost-Saving Release Process
- **`stage` branch (work here):** All daily changes and pushes go to `stage` (or feature branches merged into `stage`). Pushing to `stage` does **NOT** trigger any Docker build or VM deploy (zero CI cost).
- **`main` branch (production auto-deploy):** Merging `stage` into `main` automatically builds & deploys to the `connectnexa-india` VM.
- Manual trigger (**Actions → Run workflow**) and `v*` release tags also work anytime.
- After every push/merge, append a short entry below.

---

## Latest Changes on `stage` (Ready to Merge → `main`)
- **Clean app update push notifications**: `/api/app-version` now sends a clean generic update message (`"Rating App Updated"` / `"The latest version of Rating is now available on Google Play. Tap to update!"`) instead of raw release details.

## Latest Shipped Changes (2026-12-30)
- **`2a70faa`** — Add creator-only delete endpoints and activity-based Trusted User scoring.
- **`19c5b77`** — Add `/api/app-version` endpoints and FCM `app_updates` broadcast.
- **`88671ee`** — Add `Gender` field to `UserProfile` and guard `anime://` photo URIs in web preview.
- **`cd481bb`** — Store `entityId` and listing name in review notifications.
- **`d509a56`** — Persist `ProductUrl`, `SuggestedAction`, and `SourcePlatform` on Issues.
- **`6613438`** — Persist review helpful votes to disk and sync verified reviews & upvotes counts on `GET /api/users/{userId}`.
