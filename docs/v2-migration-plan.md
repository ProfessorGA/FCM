# V2 migration and recovery

1. Confirm `git status --short --branch`, remote `ProfessorGA/FCM` and the intended next commit. No production environment is used for automated fixture tests.
2. Before deployment take an encrypted backup using the existing [deployment runbook](deployment.md). Recover it into a separate PostgreSQL database and verify counts and schema history for accounts, sessions, conversations, messages, rooms and settings. Use synthetic tests or a restricted approved backup environment.
3. Apply additive Identity, Social, Games and any new module migrations to the disposable upgrade database. Re-run migration application and check one-time backfills and existing references. Existing approved accounts retain their status. Verify the email adapter before adopting the approval gate.
4. Run Release tests, both V1 compatibility and default V2 approval fixtures, frontend checks, browser checks and secret scanning. Review the [traceability matrix](feature-traceability.md#v2-feature-traceability) for requirements with missing evidence.
5. The operator deploys the API and frontend to their existing destinations. Verify database readiness and manual handling of a verification email before sharing the release. Validate static cache refresh, then exercise approved, restricted, Demo and Admin navigation from separate browsers.
6. On failure, keep the last known working frontend and API matched. Prefer forward fixes or a verified prior application release against the additive schema. Use `Identity__RequireApproval=false` only for an intentional V1 compatibility rollback. A restore to an earlier database point has potential post-backup data loss and requires explicit operator approval.

## Limited accounts

Set `Identity__RequireApproval=true` for V2 (the application default). Configure `Identity__PublicUrl` for the actual HTTPS frontend and `Identity__Email__Mode`, `Identity__Email__From` and `Identity__Email__ApiKey` for [Resend or Brevo](deployment.md#email-and-web-push). Keep real values in the provider environment. Development may use pickup mode. When delivery is unavailable the signup flow reports the failure instead of granting unverified access.

Approved V1 accounts keep access even when no old verification timestamp exists. A pending legacy account can sign in to its limited status page and request email verification. If a legacy member also has a Demo credential, it remains linked and becomes usable once the Main account is approved.

The default `Wallet__ChargeFeatures=true` enables the V2 text and match-entry debits. Set it to `false` only for a deliberate compatibility run with legacy clients or an emergency transition rollback. The wallet schema still migrates and preserves balances and its immutable ledger. `Wallet__RewardTimeZone` defaults to `Asia/Kolkata`.

The Identity, Social, Games, Wallet and Community contexts each maintain their own migration history. For a repeat check, run `dotnet FriendsPlatform.Api.dll --migrate` twice against the same isolated database and compare wallet joining credits and migration IDs. Apply Social before Community because Explore and Planner read existing account, friendship and block records. Expired location cleanup runs through the existing `--maintenance` command. The [V2 limitations](v2-limitations.md) record manual gates.

## Verified V1 upgrade

On 3 December 2026, the test harness created records using the Release build of V1 commit `afbe8ac`, streamed a PostgreSQL dump into encryption, and restored the archive to a second disposable database. Two consecutive V2 migration runs preserved account IDs, live browser sessions, profile settings, a friendship, the original encrypted chat message, and a saved game board. Each restored approved account received one 500-coin joining credit. Both databases used local synthetic records. Production recovery and a browser service-worker upgrade still require operator verification.

On 6 December 2026, the same encrypted backup and upgrade checks passed from `401670c`, the backend commit Render reported live at the time. The restored fixture also passed the chat and Explore photo tests and Chromium smoke.

Build the V1 and V2 API projects in separate worktrees, then run the harness with the two Release DLL paths, PostgreSQL binaries, a disposable PostgreSQL server on loopback, and GnuPG. The test creates fresh databases with random names and removes them when it finishes.

```sh
python deployment/test-v2-upgrade.py --baseline-api /path/to/v1/FriendsPlatform.Api.dll \
  --target-api /path/to/v2/FriendsPlatform.Api.dll --pg-bin /path/to/postgresql/bin --pg-port 55438
```

To also run the Playwright smoke, build the Angular frontend and pass `--browser-assets frontend/dist/fcm/browser`. Install Playwright locally with a Chromium browser, or set `FCM_PLAYWRIGHT_MODULE` to the installed Playwright `index.mjs` and `FCM_CHROMIUM_PATH` to the installed Chrome or Chromium executable. The smoke uses a local HTTP frontend on port 4297 and verifies registration, restricted chat access, email pickup, approval, the roadmap, and navigation at a phone-sized viewport. Physical camera, microphone, installed PWA and Web Push checks remain separate.

Add `--test-media` to exercise attachment uploads against the restored fixture. FFmpeg and FFprobe must be on the executable path or supplied via `--ffmpeg` and `--ffprobe`. The harness verifies all three formats, shared chat and Explore quotas, invalid uploads, duplicate retries, wallet debits, encrypted history, ranged access and expiry. Playwright exercises both photo flows and simulated microphone capture when browser assets and media tests are enabled.

Add `--test-presence` alongside the browser assets to verify that two authenticated WebSocket connections contribute one union of observed intervals. The smoke verifies the separate consent setting, the account export, and collection stopping after consent is withdrawn.

The upgrade harness also schedules a Planner reminder and runs maintenance twice to verify one in-app notification per eligible attendee. On a sleeping host, reminders are processed when the API or maintenance process next runs.
