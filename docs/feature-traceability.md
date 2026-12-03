# V1 feature traceability

Routes below use the `/api/v1` prefix except for the SignalR hub and CLI commands. Implemented-but-unverified paths remain open.

| Requirement | UI route | API or entry point | Data | Test IDs | Status |
| --- | --- | --- | --- | --- | --- |
| BUILD-01 | — | Git origin/main | — | GIT-01 | Release checks recorded. See current Git refs for publication state. |
| BUILD-02 | — | /health | Provider configuration | OPS-01 | Public quotas verified. Hosted stack still requires manual setup. |
| BUILD-03 | — | /health/ready | Eight Social migrations plus Identity and Games histories | OPS-02, OPS-03 | Local migrations and encrypted restore verified. Docker build configured in CI. |
| BUILD-04 | — | — | — | DOC-01 | This matrix and the limitations register cover the checkpoint. |
| PUB-01 | /, /help, /privacy, /login, /register, /verify, /reset-password | /auth/* | users, credentials, identity_mail_outbox | ID-HTTP, WEB-01 | Local verification and login exercised. Live email depends on configuration. |
| IAM-01 | /register, /app/profile, /admin/users | /auth/register, /auth/login, /users/me/contact-review, /admin/users | users, consent_records, security_events | ID-HTTP, SOC-01 | Users can sign in while manual contact review is pending. |
| IAM-02 | /login, /app, /demo | /auth/login, /auth/demo, /rooms | users, role_grants, sessions, game_participants | ID-HTTP, SOC-06, GAME-DB | Verified at HTTP and database boundaries. |
| IAM-03 | /login, /forgot-password, /reset-password | /auth/login, /auth/forgot, /auth/reset | credentials, password_reset_tokens, identity_mail_outbox | ID-CRYPTO, ID-HTTP | Verified locally for cryptographic and selected HTTP cases. |
| IAM-04 | Session menu | /auth/session, /auth/extend, /auth/logout, /sessions | sessions, security_events | ID-HTTP, WEB-01 | Revocation, expiry, concurrent sockets and duration verified locally. Hosted browser matrix pending. |
| IAM-05 | /app/devices | /devices/*, /sessions, /users/me | trusted_devices, device_transfer_requests, sessions | ID-HTTP | Trusted history transfer verified locally. |
| IAM-06 | /admin/elevate, /super-admin, /app/profile | /admin/elevate, /super-admin/exit, /auth/mfa/* | admin_elevations, credentials, mfa_credentials, recovery_codes | ID-HTTP, ID-CRYPTO | TOTP, recovery and signed WebAuthn flows verified. Physical authenticators and hosted origin remain. |
| IAM-07 | /privacy, /app/privacy | /privacy, /auth, /super-admin/audit | consent_records, security_events, social.data_protection_keys | ID-HTTP, OPS-02 | Application encryption and durable key repository implemented. Dedicated key rotation and restore checks pending. |
| IAM-08 | /admin/users | /admin/users/* | roles, permissions, role_grants, sessions | ID-HTTP | Approval, permission denials, timed suspension and session expiry verified. |
| SOC-01 | /app/friends, /app/requests, /app/search, /app/blocked | /users/search, /friends/* | social.friend_requests, friendships, user_blocks, support_tickets | SOC-01 | Requests and discovery verified. Additional negative paths pending. |
| SOC-02 | /app/chats, /app/groups | /conversations/direct, /groups/* | social.conversations, conversation_members, group_invitations | SOC-05 | Direct room, invitation, join history and removal verified. |
| SOC-03 | /app/chats | /conversations/*, /messages/*, /hubs/realtime | social.messages, message_edits, message_reactions, conversation_members | SOC-03, SOC-04 | Message actions verified. Stale access and multiple sockets exercised. Complete accessibility review remains. |
| SOC-04 | /app/chats, /app/groups, /app/privacy | /conversations/*/retention, --maintenance | social.conversations, messages, message_edits | SOC-05, OPS-04 | History gate verified. Retention cases summarized in Verification. |
| SOC-05 | /app/chats | /conversations/*/messages, /conversations/events | social.messages, delivery_outbox | SOC-02, SOC-03 | Concurrent duplicate-write and missed-event cursor verified locally. |
| SOC-06 | /app/notifications, /app/activity, /app/settings views | /notifications, /activity, /preferences, /support | social.notifications, activity_events, user_preferences, support_tickets | SOC-07, WEB-01 | Preferences verified. Some list views use bounded result sets. |
| GAME-01 | /app/games, /demo/games | /games, /rooms/* | games.game_definitions, game_snapshots | GAME-RULES, WEB-01 | All seven engines tested. Tic-Tac-Toe played in browser. |
| GAME-02 | /app/games, /demo/games, /app/invitations | /rooms/* | games.game_rooms, game_participants, game_results, game_invitations | GAME-DB, WEB-01 | Invitations/deadlines verified in PostgreSQL. Browser multiplayer and every game UI pending. |
| GAME-03 | /app/games/rooms, /demo/games/rooms | /rooms/{id}/moves | games.game_moves, game_snapshots, game_results | GAME-DB | Concurrent version and duplicate-move tests passed. |
| GAME-04 | Main and Demo room views and /login | /rooms/{id}/resume-ticket, /rooms/resume | games.resume_tickets, game_participants | GAME-DB | Same-slot transfer and replay rejection verified. |
| RT-01 | Workspace connection indicator | /hubs/realtime, /auth/session | sessions | WEB-01, LOAD-01 | Local restart, offline and authorization cases exercised. Full hosted state validation pending. |
| RT-02 | Chat and game views | /conversations/events, /rooms/{id}, /hubs/realtime | social.delivery_outbox, games.game_snapshots | SOC-03, GAME-DB, LOAD-01 | Tested across a real local API restart. |
| RT-03 | Chat and game views | /hubs/realtime, --maintenance | social.delivery_outbox, games.game_rooms | SOC-02, GAME-DB, LOAD-01 | Local restart and reconnect passed. Managed host limits unverified. |
| PWA-01 | All Angular routes | /manifest.webmanifest, /ngsw.json | — | WEB-01, WEB-02 | Narrow desktop Chromium and keyboard smoke passed. Device install matrix pending. |
| PWA-02 | /app/appearance | /preferences, /auth/logout | social.user_preferences | SOC-07, WEB-01, WEB-02 | Account settings and logout reset verified. |
| PWA-03 | /app/notification-settings | /notifications/push/* | social.push_subscriptions, push_outbox, notification_preferences | WEB-02, HOST-01 | Category settings verified. Live VAPID delivery needs a configured sender and physical browser. |
| ADM-01 | /admin | /admin/overview, /admin/users, /admin/support, /admin/health | users, sessions, social.support_tickets | ID-HTTP | Role isolation tested. Aggregate coverage is partial. |
| ADM-02 | /super-admin/users, /super-admin/audit | /super-admin/users/{id}/investigation, /super-admin/conversations/{id}/review | social.chat_review_audit, security_events | ID-HTTP, OPS-02 | Privileged review and scoped, audited live activity tested locally. |
| ADM-03 | /super-admin | /super-admin/* | role_grants, games.game_moderation_actions, social.support_tickets | ID-HTTP, GAME-DB, OPS-05 | Admin grants, group archive and ownership, and global settings verified through real API plus PostgreSQL. |
| AN-01 | /privacy, /app/privacy | /analytics/*, /privacy, --maintenance | social.guest_sessions, guest_activity_events, activity_events, monthly_aggregates | OPS-04 | Consent and retention implemented. Location enrichment omitted pending a privacy-preserving provider. |
| AN-02 | /admin | /admin/analytics, /admin/overview, /admin/games/overview | social.monthly_aggregates, sessions, game_results | OPS-04, LOAD-01 | Registered-device cohorts, funnel, API latency and delivery instrumentation implemented. Hosted quota meters remain operator-managed. |
| DATA-01 | — | --migrate | Identity, Social and Games schema | OPS-02, OPS-03, GAME-DB | Migrations and encrypted backup/restore verified locally. |
| DATA-02 | /app/privacy | /privacy/export, /privacy/erasure-requests, /super-admin/privacy/erasure-requests, --maintenance | social.messages, conversation_members, privacy_erasure_requests, privacy_audit | OPS-04, PRIV-01 | Export, participant-preserving erasure, hold and audit verified against PostgreSQL. |
| API-01 | — | /api/v1/openapi/v1.json, /hubs/realtime | All modules | OPS-02, SOC-01–07, GAME-DB, ID-HTTP | OpenAPI generated successfully. Validation and pagination vary by endpoint. |
| TEST-01 | — | Local acceptance and restore tooling | All modules | ID-HTTP, SOC-01–07, GAME-DB, OPS-03, OPS-04 | Core scenarios exercised. See Verification for exact outcomes. |
| TEST-02 | — | Local load and browser verification | Test fixtures only | LOAD-01, WEB-01, WEB-02 | See Verification. Full device accessibility and managed hosting validation pending. |

## Verification

- **ID-CRYPTO, ID-HTTP** cover Argon2id, TOTP, consented signup, manual contact review, legacy email verification and recovery, temporary session behavior, Demo and admin mode isolation, devices, and elevation.
- **SOC-01–07** run `deployment/smoke-social.py` against an isolated development API. They cover friendship, concurrent retry, durable event cursor, chat actions, membership privacy, Demo denials and preferences.
- **GAME-RULES, GAME-DB** run the tests in `backend/FriendsPlatform.Tests/Games`. Set `FCM_TEST_POSTGRES` for transaction and migration verification.
- **WEB-01** checks the public and authenticated surfaces in real Chromium, including the small viewport, a keyboard move, theme title persistence and logout branding. **WEB-02** covers Angular tests and its production build.
- **OPS-01** records verified official provider limits. **OPS-02** covers build, OpenAPI and migrations. **OPS-03** exercises encrypted backup, restores into a new database, compares row counts, and checks EF migration histories. **OPS-04** covers bounded retention and repeatability.
- **LOAD-01** is a laptop loopback benchmark against disposable data. It does not estimate hosted capacity. **HOST-01** remains a manual post-deployment check.
- **GIT-01** records pre-push secret scanning and comparison of local and remote commit hashes.

See the [requirements](requirements-v1.md), [verification evidence](verification.md), and [known limitations](known-limitations.md).

## V2 feature traceability

Paths use the `/api/v1` prefix unless stated. Details and acceptance gates are in [V2 requirements](v2-requirements.md) and the [migration plan](v2-migration-plan.md). Open rows are release work, including cases where V1 supplies some of the behavior.

| Requirement | UI route | API or entry point | Data | Test | Status |
| --- | --- | --- | --- | --- | --- |
| V2-IAM-01 | /register, /account/status, /admin/users | /auth/register, /auth/verify, /auth/account-status, /auth/verification-email, /admin/users/{id} | users, sessions, security_events, identity_mail_outbox, notification inbox/outbox | VerifiedApprovalChangesTheSameSessionAndRejectsPendingMainAndDemoAccess, support HTTP | Verified in the local email pickup fixture, including elevation boundaries and durable decision records. Hosted sender verification remains manual. |
| V2-IAM-02 | /app/devices | /auth/trusted-mobile, /auth/session, /devices | sessions, trusted_devices, identity_refresh_tokens | RotatesTrustedMobileTokensAndRequiresExplicitLocationConsent | Token rotation, replay detection and account restrictions verified locally. Physical installed-device matrix open. |
| V2-IAM-03 | /app/privacy, /super-admin/users/{id} | /users/me/sign-in-location, /privacy/export | users, sessions, security_events | RotatesTrustedMobileTokensAndRequiresExplicitLocationConsent | Default preference, affirmative consent, per-session cap and opt-out verified by HTTP. Browser permission/device matrix open. |
| V2-RT-01 | /app/chats, /app/friends | /hubs/realtime, /presence | Bounded in-memory leases, friendships, account status | PresenceTrackerTests | Multiple connections, idle and timeout covered. Admin interval history and lobby presence open. |
| V2-RT-02 | /app/notifications, /app/notification-settings, /admin/health | /notifications, /notifications/push, /hubs/realtime, /admin/notifications/delivery | social.notifications, social.push_outbox | BrowserPushReceiptsOnlyConfirmTheMatchingDelivery, support HTTP | Diagnostics, queue retry, provider and browser-display receipt separated. Physical push, all requested categories and hosted provider acceptance open. |
| V2-CHAT-01/02 | /app/chats | /conversations, /messages, /wallet/quote | social.messages, wallet.wallet_ledger, message pricing and daily allowance | SOC-02–05, WalletTests | Transactional text charges, edit high-water and concurrent free allowance checked. Complete IME and mobile keyboard browser matrix open. |
| V2-MEDIA-01/02 | /app/chats | Media API pending | Media tables pending | Media abuse, limits and expiry suite pending | Open. Storage headroom unmeasured. |
| V2-WAL-01/02/03 | /app/wallet, /demo/wallet, /app/shop, /super-admin/wallet | /wallet, /wallet/shop, /super-admin/wallet | Wallet schema plus prices, inventory and challenges | WalletTests | PostgreSQL verifies immutable pricing, one-time grant, claims, reserve/fee, transfer retries, text and atomic game entry, cosmetic purchase and reconciliation. Additional shop inventory, automated alerts and media coins open. |
| V2-GAME-01 | /app/games, /demo | /games, /rooms | games.* | GAME-RULES, GAME-DB, TenQuizPlayersHaveThreeUniqueQuestionsEach | Existing games retained. Friends Quiz and Word Puzzle support ten players. Game-wide polish remains open. |
| V2-GAME-02 | /app/games, /demo | /games, /rooms | games snapshots and moves | WildCardsTests | Original two-lane FCM Wild Cards. Ten seats, per-seat hidden hands and bot progression tested. Exact classic rules are outside this original variant. |
| V2-GAME-03 | /app/games, /demo | /games, /rooms | games.* | StrategyRulesTests, GamesPostgresTests, game-boards.spec | Chess and English Checkers rules, durable room play and named playable board cells verified. Advanced bot difficulty, full accessibility and exhaustive Chess dead-position detection open. |
| V2-GAME-04/05 | /app/games, /demo, /admin/games | /games, /rooms, /rooms/{id}/reaction-signal, /admin/games | games.*, games.reaction_signals | SudokuRulesTests, TypingRulesTests, ReactionRulesTests, DrawingTests, GamesPostgresTests, game-boards.spec | Sudoku, Typing, Reaction and ten-player Draw and Guess implemented. Game admin hierarchy, game-wide artwork and audio polish open. |
| V2-SOC-01 | /app, /app/explore | /explore/posts | community posts, comments, saves and reactions | FriendsCanReadExploreAndRsvpButBlockedAndUninvitedAccountsCannot | Friends-only text feed, private posts, reactions, saved posts, reports and responsive navigation. Polls, spaces, stories and photo sharing open. |
| V2-SOC-02 | /app/challenges, /app/planner | /wallet/challenges, /planner/events | wallet challenge attempts and XP, community events and guests | WalletTests, FriendsCanReadExploreAndRsvpButBlockedAndUninvitedAccountsCannot | Fixed daily rewards, invites, RSVP, countdown and event notifications. Date polls, scheduled reminders, leaderboards and achievements open. |
| V2-SOC-03 | /app/studio, /app/peace | Browser storage, Canvas/PNG and Web Audio | Account-scoped local browser state | Angular production build | Local drawing, designs, scrapbook and Peace Zone timer, breathing and journal built. Collaborative creation, richer assets, roadmap and physical-device smoke open. |
| V2-ADM-01/02 | /admin/users, /super-admin/users/{id} | /admin/users, /super-admin/users/{id}/investigation | users, sessions, social.*, wallet | V2 support/approval HTTP and Angular admin | Verified filters, archive/restore, audited reasons, revocation and real retained participant details. Export/filter breadth and observed-interval analytics open. |
| V2-ADM-03 | /account/support, /app/support, /admin/tickets, /super-admin/tickets | /support/tickets, /admin/tickets, /super-admin/tickets | social.support_threads, social.support_messages | LimitedAccountsCanOpenAndFollowAuditedSupportTicketsForFree, support-portal.spec | Verified limited-account ticket creation, staff metadata/elevated thread isolation, replies, reopening, rating, privacy export and inbox behavior. Physical push open. |
| V2-OPS-01 | — | EF, deployment tooling | Migration histories | V1 isolated baseline, V2 upgrade/restore pending | Public quotas checked. Production measurement and manual deployment pending. |
| V2-QA-01 | — | CI and acceptance tooling | Disposable PostgreSQL | Pre-change baseline, V2 and compatibility fixture suites, 100-user loopback | 100 WebSocket clients all reconnected after restart with zero unexpected workload errors. Production capacity and physical device evidence still open. |

### Local V2 load measurement

On 3 December 2026, `deployment/load-local.mjs` ran 100 simulated users against the V2 Release API and a disposable loopback PostgreSQL database. Across the 950 measured workload HTTP requests, p50 was 130.1 ms and p95 was 555.3 ms, with zero unexpected errors. Chat-send p95 was 697.3 ms. All 100 WebSockets reconnected after an API restart. Reconnect p95 was 3,966.5 ms, peak sampled API RSS was 280.8 MiB, and the synthetic fixture database was 12.8 MiB. This workload covered chat, game and authorization lifecycles. Hosted capacity, physical Web Push and production database usage require separate checks.
