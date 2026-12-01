# V1 requirements

The build specification calls for a private friends and games web app with Main, games-only Demo, Normal Admin, and elevated Super Admin access. The grouped acceptance requirements below preserve the requested V1 scope. Completion and evidence are recorded in the feature traceability matrix.

- **BUILD-01** (Operator) Use the designated public monorepo and work directly on main after inspecting the remote. Run verification and secret scanning before pushing, and confirm the remote hash.
- **BUILD-02** (Operator) Keep Angular 21, .NET 10, SignalR and PostgreSQL deployable on Vercel Hobby, Render Free and Neon Free. Verify current free quotas and avoid paid resources and artificial keepalives.
- **BUILD-03** (Operator) Supply Docker, Compose, manual hosting configuration, migrations, environment placeholders, continuous integration, and an encrypted, verified backup and restore procedure.
- **BUILD-04** (Operator) Record a requirement-to-test matrix, actual measured verification, known gaps and any continuation steps. Do not claim an unverified deployment or feature.
- **PUB-01** (Guest) Offer landing, help, privacy, a single player sign-in and registration, and legacy verified-email recovery.
- **IAM-01** (Main) Register with name, unique username, password, phone, email and disclosure acknowledgment. Collect contact details for manual Admin review and allow immediate sign-in and app access.
- **IAM-02** (Main / Demo) Resolve credentials on the server. Keep independently credentialed Main and Demo profiles under one owner. Demo reveals a minimal nickname and game-only views.
- **IAM-03** (All) Use salted Argon2id hashes, secure single-use expiring token hashes, enumeration-safe responses, rate limiting and account lockout.
- **IAM-04** (All) Use secure HttpOnly revocable sessions, HTTPS, origin protections, fixation protection, and bounded login and extension durations. Use a server-authoritative expiry and show a two-minute warning.
- **IAM-05** (Main) List sessions and trusted devices, enroll and revoke devices, alert on new devices, and support an explicitly enabled history gate with a one-time device transfer code.
- **IAM-06** (Main / Super Admin) Support user MFA or passkeys where available. Require distinct Super Admin credentials and MFA with short-lived elevation, then return to the valid normal admin session. Sign-out revokes both.
- **IAM-07** (All) Encrypt sensitive stored values, maintain stable server-side key material across restarts, and implement authorization, security events and consent versioning.
- **IAM-08** (Normal Admin) Verify, approve, reject, request reverification and allow suspending or revoking sessions only with explicit grants.
- **SOC-01** (Main) Search discoverable users, send, accept, decline and cancel requests, remove friends, block users and submit reports.
- **SOC-02** (Main) Start direct text conversations with friends and create groups. Invite, join, leave, moderate and administer groups according to membership and role.
- **SOC-03** (Main) Send, reply, edit, delete, react, track typing, presence and read receipts. Provide unread state, pinning, search, drafts, keyboard command search and notification badges.
- **SOC-04** (Main) Scope history to eligible membership and enforce saved or temporary message retention. Show expiry and deletion behavior and audit exceptions.
- **SOC-05** (Main) Commit a message and durable event before acknowledging. Deduplicate retries with client operation IDs and sync missed events using cursors.
- **SOC-06** (Main) Offer notifications, activity, privacy, devices, appearance, blocked users, help and feedback with authorized and bounded reads.
- **GAME-01** (Main / Demo) Implement Tic-Tac-Toe, Connect Four, Memory Match, Friends Quiz, Word Puzzle, Snakes and Ladders, and Ludo with accessible documented rules and solo play where applicable.
- **GAME-02** (Main / Demo) Create and join rooms by code or link, invite from Main chats or groups, cross-play, ready and start, enforce timers, report scores, history, forfeit and rematch.
- **GAME-03** (Main / Demo) Use server-authoritative validation and durable participants, moves, snapshots and results. One version accepts one move, and retry preserves the original move ID.
- **GAME-04** (Main / Demo) Resume the same valid slot with a one-time short-lived server ticket after re-sign-in on either mode. Respect privilege boundaries and completed/expired rooms.
- **RT-01** (Main / Demo) Expose connecting, connected, degraded, reconnecting, syncing, offline and expired statuses. Back off with jitter, stop after sign-out or expiry, and handle visibility and network changes.
- **RT-02** (Main / Demo) After reconnect, validate the session and authorization, reconcile missed events and pending sends, and restore the authoritative game version before declaring online.
- **RT-03** (Main / Demo) Handle cold starts, failed transports, restart and concurrent operation races, revoked sessions, stale membership and deadlines. Use bounded durable retries without indefinite keepalive or in-memory delivery guarantees.
- **PWA-01** (All) Use responsive, accessible, installable UI with light, dark and compact themes and graceful browser fallback.
- **PWA-02** (Main) Persist account tab labels and neutral icons. Clear private local state and restore generic branding after sign-out. Keep API data out of service-worker caches.
- **PWA-03** (Main) Offer opt-in VAPID Web Push, subscription and category controls, generic previews and an unsupported-browser state.
- **ADM-01** (Normal Admin) Use separate sign-in and a dashboard with aggregate verification, activities, visitors, chat and game statistics, reports, security, consent and health. Prevent message-body access.
- **ADM-02** (Super Admin) Offer the user investigation tabs, live activity and historical data. Require elevated authorization and a reason for content review. Record every sensitive review in a tamper-evident audit.
- **ADM-03** (Super Admin) Manage users, groups, devices, sessions, game rooms, security, retention, platform settings, admins and support with explicit, audited privileges.
- **AN-01** (Guest / Main) Collect only necessary and disclosed first-party data. Ask for analytics consent first. Guest detail expires in seven days and registered detail in 30 days. Use coarse device/browser classifications and no GPS or fingerprinting.
- **AN-02** (Normal Admin) Report usage and funnel metrics, device mix, delivery and reconnect observations, latency, system and quota health using bounded summaries.
- **DATA-01** (Operator) Use normalized PostgreSQL tables, UUID keys, UTC timestamps, relationships, indexes, dedupe constraints, cursor pagination and EF migration histories.
- **DATA-02** (Main / Operator) Apply per-conversation retention and shared-participant privacy, including data export/deletion and documented legal exceptions.
- **API-01** (Developer) Expose typed versioned endpoints, validation, Problem Details, OpenAPI and explicit authorization. Use versioned SignalR messages and durable event IDs where needed.
- **TEST-01** (Operator) Verify isolation, elevation, revoked and expired sessions, duplicate retries, actual restart and reconnect, concurrent moves, cross-mode resume, retention and backup restore.
- **TEST-02** (Operator) Run accessible responsive and PWA smoke tests and measure a controlled 100-client load test with p50/p95, errors, resource use and WebSocket recovery.

The deployment target is INR 0 for eligible personal use, with fewer than 50 typical concurrent users and a local acceptance target of 100 simulated clients. Hosting depends on the provider limits at deployment. Qualified limits and unresolved implementation items are tracked in [Feature traceability](feature-traceability.md) and [Known limitations](known-limitations.md).
