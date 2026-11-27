# Data relationships and retention

Identity, social, and games use three EF Core contexts on one PostgreSQL database. They keep migration history independently in `__IdentityMigrations`, `__SocialMigrations`, and `__GamesMigrations`. Same-context ownership uses foreign keys. The modules reference identity UUIDs across contexts and resolve permissions using the current authenticated account.

```mermaid
erDiagram
  IDENTITY_ACCOUNT ||--o{ CREDENTIAL : authenticates
  IDENTITY_ACCOUNT ||--o{ SESSION : starts
  IDENTITY_ACCOUNT ||--o{ TRUSTED_DEVICE : enrolls
  IDENTITY_ACCOUNT ||--o{ CONSENT_RECORD : records
  SESSION ||--o| ADMIN_ELEVATION : authorizes
  IDENTITY_ACCOUNT ||--o{ CONVERSATION_MEMBER : joins
  CONVERSATION ||--o{ CONVERSATION_MEMBER : includes
  CONVERSATION ||--o{ MESSAGE : stores
  CONVERSATION ||--o{ GROUP_INVITATION : issues
  MESSAGE ||--o{ MESSAGE_EDIT : changed
  MESSAGE ||--o{ MESSAGE_REACTION : reacts
  IDENTITY_ACCOUNT ||--o{ DELIVERY_EVENT : receives
  IDENTITY_ACCOUNT ||--o{ PUSH_SUBSCRIPTION : registers
  GAME_DEFINITION ||--o{ GAME_ROOM : defines
  GAME_ROOM ||--o{ GAME_PARTICIPANT : seats
  GAME_ROOM ||--o{ GAME_MOVE : orders
  GAME_ROOM ||--o{ GAME_SNAPSHOT : records
  GAME_ROOM ||--o{ GAME_RESULT : scores
  GAME_PARTICIPANT ||--o{ RESUME_TICKET : transfers
```

## History

- Main chat history requires current membership. Members can read from their current membership start. Joining or rejoining a group does not grant access to older messages. Trusted-only history is an opt-in account policy.
- Saved messages remain available until explicitly deleted or a documented moderation or privacy action applies. Temporary windows range from one to 168 hours. A retention change applies to subsequent messages. Expired content stops being visible immediately and maintenance removes ciphertext, edits, and reactions. Message identifiers and operation metadata remain as tombstones for deduplication.
- An author can delete a message for participants, and permitted group moderators can remove content. The application cannot erase screenshots, copies, or backup media already taken. Review is limited to the elevated role, requires a reason, and is recorded before content is returned.
- Chat bodies and support details are encrypted by the service. Authorized server code can decrypt them, including for elevated chat review. All network transport uses HTTPS in the hosting configuration. The chat is not end-to-end encrypted.
- Delivery cursors can reconcile committed chat changes within the retained event window. A reconnect starting beyond the window must reload current state. A pending operation can be retried with its original client operation ID. Presence is based on active connections and can lag abrupt browser exit.

## Operational retention

After affirmative consent, FCM records coarse public or registered area aliases and capped durations. Guest records use a pseudonymous cookie and expire after seven days. Guest browser and OS data is classified into broad categories. Raw URLs, exact location, and full user agent strings are excluded. Social detail events are aggregated by month and event kind after 30 days in bounded, transactional maintenance batches. Delivery invalidations and read notices are eligible for cleanup after 30 days. Push jobs older than one day and expired invitations are eligible for cleanup. Security and audit records serve a separate operational purpose. Legal holds, account export, and shared-data privacy workflows require further V1 work.

Durable database writes are separate from live invalidation and push. A worker can retry a committed invalidation after a restart or during a maintenance pass. A recorded Web Push provider response cannot establish that the device displayed a notification.
