# FCM V2 requirements

V2 upgrades the Angular 21 PWA, ASP.NET Core 10 API, SignalR and PostgreSQL monorepo in place. The supplied December 2026 V2 master prompt is the product specification. The [V1 requirements](requirements-v1.md) and repository history establish the starting behavior. The [feature traceability matrix](feature-traceability.md#v2-feature-traceability) tracks implementation and evidence separately.

## Acceptance requirements

| ID | Acceptance |
| --- | --- |
| V2-IAM-01 | Registration requires email verification and an audited Admin approval. Existing approved accounts retain access. Pending and rejected accounts can sign in only to status and free support. Crafted Main, Demo and hub requests are denied. Approval updates an existing restricted session. |
| V2-IAM-02 | Explicitly trusted installed mobile PWA sessions rotate hashed refresh tokens with replay detection and remote revocation. Browser sessions still use short configurable durations and extensions. Logout, reset, suspension, lost-device removal and storage eviction are handled. |
| V2-IAM-03 | Offer informed, opt-in post-sign-in device location with an ON preference by default. Denial, revocation and opt-out stop collection. Short retained coordinates include accuracy and time and are visible only in audited investigation or to the owner. |
| V2-RT-01 | Presence aggregates connected, active, idle/background and unavailable state across devices, with bounded privacy-preserving observations and expiry. Peer and staff views enforce their separate permissions. |
| V2-RT-02 | Durable notifications, reconnect and Web Push cover chat, requests, invitations, account decisions, support, wallet, planner and challenges. Delivery reports separate queued, accepted, client confirmed and failed. Include category mutes, a test notification, safe deep links and device checks. |
| V2-CHAT-01 | Preserve V1 text and group features. Desktop Enter sends, Shift+Enter inserts a newline, mobile Enter inserts a newline, and IME composition never submits. Count normalized graphemes and use authoritative integer quotes. Pricing and commit are atomic and retry-safe. |
| V2-CHAT-02 | Text costs one coin per started 100 graphemes. Once finite balance is exactly zero, up to ten short messages per Kolkata calendar day are free. Edits charge only the positive cost difference. Reading, delivery, reporting, support and requests stay free. |
| V2-MEDIA-01 | Photo upload/capture strips metadata and caps safe output at 1,000,000 bytes. In-app audio and video recording cap 120 s/2,000,000 bytes and 60 s/10,000,000 bytes respectively. Validate format, decoding, membership and duration on the server. Sticker/GIF functions must use verified licensing and quota. |
| V2-MEDIA-02 | Neon-backed private, bounded media storage uses reservations, expiry, cleanup, access control, capacity monitoring and safe feature flags. A failed upload or commit never costs coins. Existing dated text remains readable after media expires. |
| V2-WAL-01 | Immutable integer ledger, locking and idempotency protect balances and reconciliation. Approved users receive exactly one 500-coin bonus, including legacy approved members. Daily opens and claims are separate; the reward schedule is 10, 20, 30, 40, 50, 75, 100 in Asia/Kolkata by default with a one-level drop per missed day. |
| V2-WAL-02 | Friend transfers and accepted requests are atomic, require both approved and unblocked, leave at least 100 finite coins after the amount and one-coin fee and never disclose another balance. Unlimited entitlement waives feature charges only. Admin operations require permissions, reasons and audit. |
| V2-WAL-03 | Effective-dated integer quotes govern charges, refunds, game starts and the cosmetic shop. Multiplayer match entry is ten coins per player, atomically at start; resume/reconnect/spectate remain free. Record ledger, fees and waived charges for genuine analytics. |
| V2-GAME-01 | Preserve and polish Ludo, Snakes and Ladders, Tic-Tac-Toe, Connect Four, Memory Match, Friends Quiz and Word Puzzle. Quiz and Word Puzzle support up to ten, with server validation. Preserve the additional existing Dice Sprint game. |
| V2-GAME-02 | Wild Cards uses an original 108-card deck, private hands and spectators, regulation draw actions, challenges, declaration penalties, and scoring to 500 by default. Verify the classic rules and ten-player reconnects. |
| V2-GAME-03 | Add Chess (orthodox legality, draws and bot) and English Checkers (mandatory capture, multi-jump, kings and bot). |
| V2-GAME-04 | Add timed Draw and Guess, Typing Challenge, Reaction Challenge and uniquely solvable Sudoku. Implement the specified solo or multiplayer modes for each, with server validation and latency or anti-cheat limitations documented. |
| V2-GAME-05 | Every game has an original accessible board or surface, rules, relevant animations and mute, safe matchmaking/rooms, accurate timers, resume, results and rematch. Staff sees real rooms, players, teams where applicable, matches and analytics. |
| V2-SOC-01 | Live home and responsive navigation expose friends and shortcuts. Friends-only Explore provides chronological posts, comments, reactions, saves, spaces, polls, memories and moderation, plus quota-dependent media and optional stories. |
| V2-SOC-02 | Planner includes shared events, RSVP, date polls, reminders and countdown. Challenges and achievements use bounded, fixed rewards, separate XP and opt-in leaderboards. |
| V2-SOC-03 | Creative Studio provides original locally usable creation tools, export and quota-safe sharing. Peace Zone includes a timer, breathing, licensed/local content and an optional device-local private journal. What's Next provides roadmap, voting, suggestions and releases. Calls and screen sharing are roadmap items. |
| V2-ADM-01 | Admin lists have status filters, cursor pagination, audit and export. Archive and erasure differ; legitimate retained names and both chat participants appear where known. Investigation divides account, sessions, chats, groups, games, rewards, devices, reports, activity, location, security and audit. |
| V2-ADM-02 | Measured active/connected durations union overlapping observed intervals, with bounded heartbeat gaps, retention and honest unknowns. Analytics use real data and are scoped to authorized roles. |
| V2-ADM-03 | Pending and approved members can open, track, reopen and rate threaded free support tickets. Staff sees queues and actual analytics; sensitive text review is elevated and audited. |
| V2-OPS-01 | Use only the approved free-tier hosting and database. Validate additive migrations in isolation against V1 data, backup/restore, record capacity and provision safe rollback. Keep secrets and real personal data out of Git. Deploy manually. |
| V2-QA-01 | Exercise relevant unit, PostgreSQL, HTTP, Angular and browser checks per milestone. Before complete acceptance run upgrade/restore, hosted quota and device checklists, accessibility, security checks and a measured local 100-user mixed workload. |

## Decisions and constraints

- Authentication derives `limited` or `main` from the stored account status on each request. A restricted cookie remains valid for status and support. Account decisions revoke active sessions when access is withdrawn. The compatibility setting exists for the isolated V1 test pass and transition rollback.
- The Postgres database remains the source of truth. Migrations are additive. Keep existing identifiers and encrypted fields when adding tables, indexes or columns. Media remains unavailable until an actual Neon capacity measurement and end-to-end validation exist.
- Use explicit stored consent before invoking browser geolocation. Treat browser coordinates as device-reported, and never infer exact GPS from IP or inspect browser activity outside FCM.
- All coin balances are integer virtual credits. Payments, wagering, cashouts and random paid prizes are excluded by the product specification.
- Keep approved V1 accounts and conversations intact. Existing pending accounts with no primary email can submit their address on the restricted status screen. Grandfathering an approved account does not populate previously absent verification or location records.

## Free-tier sources

Provider terms were checked on 2 December 2026. The Neon announcement lists 1 GB per project and 100 CU-hours per project per month. Actual available project headroom still requires an operator measurement. Do not enable media until measured. [Neon Free plan announcement](https://neon.com/blog/neon-free-plan-1-gb-per-project)

Vercel Hobby is limited to personal noncommercial use. Render Free has an ephemeral disk, spins down after 15 idle minutes and provides 750 free instance hours per workspace per month. These can affect delivery and reconnect. [Vercel Hobby](https://vercel.com/docs/plans/hobby), [Render Free](https://render.com/docs/free)

Production email verification uses the existing HTTPS delivery adapter and requires a configured verified sender. With no available adapter, registration returns HTTP 503. Development pickup delivery writes local mail for isolated tests. [Resend sending limits](https://resend.com/docs/knowledge-base/account-quotas-and-limits)
