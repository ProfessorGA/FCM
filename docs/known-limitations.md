# Known limitations and remaining V1 work

This checkpoint is a working local application. It does not satisfy every V1 acceptance item.

| Area | Remaining work or evidence |
| --- | --- |
| Hosting and mail | Deploy through the documented manual provider setup. Confirm cross-host browser sessions, realtime transport and restart behavior on the actual free services. Configure a verified Resend sender and test deliveries to real recipients. |
| Realtime | Extend tests across long offline intervals, multiple tabs, denied or stale connections, and Render plus Neon cold starts. The local clients reload authorized snapshots and persist committed messages. Local drafts and unsent operations can disappear if a tab is closed or if the session ends. |
| Notifications | Verify physical device PWA installation and VAPID delivery across browsers. Generic previews are supported. Fine-grained chat notification preferences, browser delivery metrics and category coverage need expansion. |
| Identity | Users can enroll TOTP. Passkey support and a full cross-browser trusted-device and recovery test matrix still need implementation or verification. |
| Chat | Additional pagination, detailed group moderation and frontend automation for each role operation need coverage. Encrypted search reads bounded pages. Direct blocking stops new direct interaction and does not remove shared group membership or historical copies. |
| Administration | Complete global settings, retention and group-management workflows. Normal Admin provisioning and grants are available to elevated administrators. The browser provisioning form still needs live end-to-end coverage. Add live authorized investigation updates, historical incident charts and operational alert views. |
| Analytics | Consent-gated area counts and coarse guest device categories are available. Approximate location enrichment, registered device mix, individual funnel steps, delivery latency, failure monitoring and provider quota consumption are incomplete. |
| Data rights | Add account exports and erasure with participant-aware rules and audited legal holds. Establish operational key rotation and retention for security and audit records. |
| Verification | See the matrix for local tests and exact measured evidence. Docker runtime, managed hosting, the physical-device PWA matrix and an accessibility audit require additional execution. |

## Continuation

Resume in the FCM checkout on `main`. Read `docs/requirements-v1.md`, `docs/feature-traceability.md`, and `docs/verification.md`. Complete outstanding V1 items by requirement ID, exercising each with the existing local PostgreSQL and Angular workflows. Prioritize the group-management and data-rights flows, then analytics and hosted transport verification. Run the relevant Release, Angular, PostgreSQL, browser, backup and secret checks before sending changes to GitHub. Keep deployment manual and free-tier only. Leave any hosted verification that requires user-owned accounts or DNS identified as blocked until that environment is available.
