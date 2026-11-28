# Verification evidence

Local runs on 27–28 November 2026 used Windows, .NET 10, Node.js 22, PostgreSQL 17.11 on loopback, and disposable synthetic accounts. Managed hosting remains a separate deployment check.

| ID | Evidence |
| --- | --- |
| OPS-02 | .NET Release built with zero warnings and errors. A fresh PostgreSQL database applied the Identity, Social, and Games migrations. OpenAPI generated from the running service. |
| ID-CRYPTO / ID-HTTP | All 15 backend tests passed with zero skipped in the combined Release run. The live identity scenario verified signup, email verification, password recovery and token reuse, timed suspension, session expiry, role isolation, trusted device transfer, account MFA, elevated private chat review and linked audit records. Signed WebAuthn registration and assertions exercised wrong-origin and replay rejection and credential retirement. |
| SOC-01–07 | The running API passed friendship, group membership, chat actions, cursor sync, Demo isolation and preference checks. Concurrent submission of one operation returned HTTP 200 and 201 for one committed message. |
| GAME-RULES / GAME-DB | 11 game tests passed, including four PostgreSQL cases covering duplicate moves, concurrent versions, same-slot cross-mode tickets, invitation privacy, expiry and moderation. |
| WEB-01 | Chromium rendered narrow public and authenticated layouts. A verified Main user created a Tic-Tac-Toe room and used Enter to move. The title and favicon returned to generic branding on sign-out. The privacy center submitted and cancelled a request for a disposable account. |
| WEB-02 | Angular production build and 21 tests passed. The production npm dependency audit reported zero known vulnerabilities at the time of the scan. The build emitted the manifest and service worker. |
| OPS-03 | The checked-in scripts streamed an encrypted PostgreSQL backup and restored it into a new database. Row counts matched for users, messages, game definitions, privacy audit and the passkey table. All three migration histories were present. |
| OPS-04 | A migrated database contained an expired guest and its detail, an old registered event and an expired message. Maintenance removed guest detail, aggregated the event and cleared the ciphertext while preserving its tombstone. The second run made no further changes to those rows. |
| PRIV-01 / OPS-05 | Export excluded the conversation partner's messages and denied a session without required device proof. A hold paused erasure. After release, erasure cleared the requester's personal credentials, passkeys, pending challenges and text while preserving the partner's messages. The same fixture tested group archival and ownership, global settings, consent, database telemetry and notification categories. |
| LOAD-01 | 100 authenticated users and WebSockets. Across 950 HTTP requests there were zero unexpected errors, p50 was 126.8 ms and p95 was 446.6 ms. All 100 WebSockets reconnected after a real process restart. Reconnect p50 was 3,655 ms and p95 was 3,977.9 ms. Sampled API RSS peaked at 248.2 MiB and sampled API CPU was 13.28 seconds. The fixture database occupied 11.3 MiB. Offline resync, revocation, device proof, stale membership and scoped live investigation checks passed. |
| HOST-01 | Pending manual cloud setup and physical-device authenticator, PWA and VAPID testing. |
| GIT-01 | Pre-push scans ran against the local commits. The CI workflow repeats the secret scan and runs the integration, UI and container checks. |

The first benchmark exposed connection pool contention under simultaneous writes. The API now queues writes before opening their PostgreSQL transactions. [Reproduce the local load test](game-rules.md#local-load-test)

The Windows IDE setup was also verified with Node.js 22.23.5, PostgreSQL 17.12 and the API under the Visual Studio 2026 debugger. The live social smoke suite and an authenticated SignalR WebSocket passed through the Angular proxy. The debugger stayed in run mode after eight immediate WebSocket disconnects and a cancelled HTTP request.
