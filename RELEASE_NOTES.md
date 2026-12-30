# Rating Backend — Release Notes & Branching Workflow

## Branching & Cost-Saving Release Process
- **Auto-deploy on push to `main` is disabled** to avoid unnecessary GitHub Actions minutes and Docker/VM rebuilds.
- **Every change goes on a new branch**: `feat/<short-name>` or `fix/<short-name>`.
- **Deploy only when ready**, either:
  1. Push a release tag (`git tag v1.0.x && git push origin v1.0.x`), or
  2. Run **Actions → Build & Deploy Rating Backend to VM → Run workflow** manually in GitHub.
- After every push/release, append a short entry below.

---

## Latest Shipped Changes (2026-12-30)
- **`2a70faa`** — Add creator-only delete endpoints and activity-based Trusted User scoring.
- **`19c5b77`** — Add `/api/app-version` endpoints and FCM `app_updates` broadcast.
- **`88671ee`** — Add `Gender` field to `UserProfile` and guard `anime://` photo URIs in web preview.
- **`cd481bb`** — Store `entityId` and listing name in review notifications.
- **`d509a56`** — Persist `ProductUrl`, `SuggestedAction`, and `SourcePlatform` on Issues.
- **`6613438`** — Persist review helpful votes to disk and sync verified reviews & upvotes counts on `GET /api/users/{userId}`.
