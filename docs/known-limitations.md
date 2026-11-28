# Known limitations and remaining V1 checks

The application is runnable and has been exercised against local PostgreSQL. The items below distinguish release verification from provider and device setup.

| Area | Remaining work or evidence |
| --- | --- |
| Hosting and mail | Configure Vercel, Render and Neon through the manual deployment guide. Confirm hosted browser sessions, realtime negotiation and cold-start recovery. Resend delivery to real recipients requires a verified sender domain. |
| Realtime | Local tests cover process restart, an offline recipient, stale group access, revoked and expired sessions, and concurrent connections. Render and Neon sleep and proxy behavior require checks on the running deployment. Tabs keep drafts and queued operations in account-scoped memory. Closing the tab or ending the session can discard unsent data. |
| PWA and notifications | Verify installation and VAPID delivery on physical desktop, Android and iOS devices. Provider acceptance metrics show the sender's delivery attempt. The device may still suppress a notification. Preview text remains generic at the provider boundary. |
| Identity | Signed WebAuthn requests passed against the actual API, including wrong-origin and replay rejection. Check enrollment, sign-in and trusted-device recovery on physical authenticators and the deployed relying-party domain. |
| Chat and moderation | Group roles, archiving, history access, search and a local keyboard smoke have coverage. Broader browser automation for every role action and a full accessibility audit remain. Encrypted search reads bounded pages. Shared group history can remain visible to participants who block each other. |
| Analytics and health | Consent-gated device cohorts, registrations, live latency, delivery, queue and database estimates are available. Country-level enrichment needs a separately configured provider. Provider-account quota and billing meters remain in operator dashboards. Latency and delivery samples reset when the process restarts. |
| Data rights and security operations | Exports paginate authored messages and cap each other section at the 100 most recent records. Erasure preserves participant-authored content and narrow audit metadata. A hold pauses fulfillment of the request, while normal expiry and backup lifecycle rules continue. A future rotation needs a coordinated rewrite of encrypted records and an audit verification plan. |
| Verification | See [verification evidence](verification.md) and the [traceability matrix](feature-traceability.md) for local and CI coverage. Hosted smoke tests, physical-device PWA coverage and independent accessibility review remain open. |
