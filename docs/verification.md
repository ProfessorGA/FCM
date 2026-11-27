# Verification evidence

Local runs on 27 November 2026 used Windows, .NET 10, Node.js 22, PostgreSQL 17.11 on loopback, and disposable synthetic accounts. This section records local evidence. Render, Neon, and Vercel were consulted for plan limits and weren't used as test targets.

| ID | Evidence |
| --- | --- |
| OPS-02 | .NET Release builds succeeded. A fresh PostgreSQL database applied the Identity, Social, and Games migrations. OpenAPI generated from the running service. |
| ID-CRYPTO / ID-HTTP | Three unit tests and a live HTTP identity acceptance case passed during module verification. The scenario covered verification, password reset and token reuse, mode restrictions, trusted-device transfer, TOTP, one-time recovery codes, administrator elevation, timed suspension and session expiry, explicit admin grants, and normal-role denial of private chat content. Elevated content review produced two linked audit records and passed integrity verification. |
| SOC-01–07 | The running API passed all seven social checks. The retry test sent the same operation concurrently and observed HTTP 200 and 201 referencing one committed message. Cursor replay returned the missed event. A removed member and Demo identity received the expected denials. |
| GAME-RULES / GAME-DB | 11 tests passed, including four real PostgreSQL cases covering room state, deduplication and version conflicts, ticket replay, invitation privacy, expiry, and moderation. |
| WEB-01 | Chromium rendered the public and authenticated narrow layouts. A verified Main user signed in, created a solo Tic-Tac-Toe room, started play, and used Enter to make a move. The browser tab title changed with the saved setting and the title and favicon reverted on sign-out. |
| WEB-02 | Angular production build and eight unit tests passed. The production npm dependency audit reported zero known vulnerabilities at the time of the scan. The build emitted the manifest and Angular service worker. |
| OPS-03 | The repository's `backup.sh` piped a custom-format PostgreSQL dump into GnuPG. `restore.sh` restored into a fresh database. Test row counts matched for users, chat messages, and game definitions, and all three migration history tables were present. |
| OPS-04 | An isolated migrated database contained an expired guest and guest detail, one old registered event, and an expired message. The first maintenance run removed guest detail, aggregated the event, and cleared ciphertext while retaining the deletion tombstone. The second run repeated no data changes. |
| LOAD-01 | 100 distinct authenticated synthetic users and 100 active WebSockets. Across 950 HTTP requests, 0 unexpected errors, p50 91.6 ms, p95 454.0 ms. During an actual API restart, 100/100 WebSockets reconnected, with p50 3,504.7 ms and p95 3,790.1 ms from the restart request. The benchmark verified 50 missed chat cursors, 50 idempotent chat retries, 50 idempotent game retries, and 100 room snapshots. Sampled API RSS peaked at 173.7 MiB, total sampled API CPU was 2.91 s, and the fixture database occupied 11.4 MiB. |
| HOST-01 | Pending manual cloud setup and physical-device PWA and VAPID testing. |
| GIT-01 | See current local and remote Git refs for publication state. The CI workflow runs secret scanning on commits and local verification runs before any push attempt. |

The first benchmark exposed connection pool contention under simultaneous writes. The API now bounds transaction admission before taking the PostgreSQL write lock. The results above are from the passing repeat run. [Reproduce the local load test](game-rules.md#local-load-test)
