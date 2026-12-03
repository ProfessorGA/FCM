# Data relationships and retention

Identity, Social, Games, Wallet and Community use separate EF Core contexts on one PostgreSQL database. Each keeps its own migration history. The modules reference identity UUIDs across contexts and resolve permissions using the current authenticated account.

```mermaid
erDiagram
  IDENTITY_ACCOUNT ||--o{ CREDENTIAL : authenticates
  IDENTITY_ACCOUNT ||--o{ SESSION : starts
  IDENTITY_ACCOUNT ||--o{ USER_PASSKEY : enrolls
  USER_PASSKEY o|--o{ SESSION : authenticates
  IDENTITY_ACCOUNT o|--o{ PASSKEY_CHALLENGE : authorizes
  IDENTITY_ACCOUNT ||--o{ TRUSTED_DEVICE : enrolls
  TRUSTED_DEVICE ||--o{ IDENTITY_REFRESH_TOKEN : rotates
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
  IDENTITY_ACCOUNT ||--o| WALLET : owns
  WALLET ||--o{ WALLET_LEDGER : records
  WALLET ||--o{ DAILY_REWARD_CLAIM : grants
  IDENTITY_ACCOUNT ||--o{ SUPPORT_THREAD : opens
  SUPPORT_THREAD ||--o{ SUPPORT_MESSAGE : contains
  IDENTITY_ACCOUNT ||--o{ COMMUNITY_POST : authors
  COMMUNITY_POST ||--o{ COMMUNITY_COMMENT : receives
  COMMUNITY_POST ||--o{ COMMUNITY_REACTION : receives
  COMMUNITY_POST ||--o{ COMMUNITY_SAVE : kept_by
  IDENTITY_ACCOUNT ||--o{ PLANNER_EVENT : plans
  PLANNER_EVENT ||--o{ PLANNER_RSVP : receives
  IDENTITY_ACCOUNT ||--o{ ROADMAP_ITEM : authors
  ROADMAP_ITEM ||--o{ ROADMAP_VOTE : receives
```

## History

- Main chat history requires current membership. Members can read from their current membership start. Joining or rejoining a group does not grant access to older messages. Trusted-only history is an opt-in account policy.
- Saved messages remain available until explicitly deleted or a documented moderation or privacy action applies. Temporary windows range from one to 168 hours. A retention change applies to subsequent messages. Expired content stops being visible immediately and maintenance removes ciphertext, edits, and reactions. Message identifiers and operation metadata remain as tombstones for deduplication.
- An author can delete a message for participants, and permitted group moderators can remove content. The application cannot erase screenshots, copies, or backup media already taken. Review is limited to the elevated role, requires a reason, and is recorded before content is returned.
- Chat bodies and support details are encrypted by the service. Authorized server code can decrypt them, including for elevated chat review. All network transport uses HTTPS in the hosting configuration. The chat is not end-to-end encrypted.
- Delivery cursors can reconcile committed chat changes within the retained event window. A reconnect starting beyond the window must reload current state. A pending operation can be retried with its original client operation ID. Presence is based on active connections and can lag abrupt browser exit.

## Passkeys

PostgreSQL stores public credentials, authenticator state and account-selected labels. The authenticator retains the private key. FCM encrypts ceremony state and consumes each challenge once. Challenges expire after three minutes and new ceremonies prune expired rows in batches. Retirement revokes sessions opened with the retired passkey. Account erasure removes the user's passkey records and registration challenges.

## Operational retention

After affirmative consent, FCM records coarse public or registered area aliases and capped durations. Guest records use a pseudonymous cookie and expire after seven days. Guest browser and OS data is classified into broad categories. Raw URLs, exact location, and full user agent strings are excluded. Social detail events are aggregated by month and event kind after 30 days in bounded, transactional maintenance batches. Delivery invalidations and read notices are eligible for cleanup after 30 days. Push jobs older than one day and expired invitations are eligible for cleanup. Security and audit records serve a separate operational purpose. Privacy requests, holds and erasure transitions are recorded in a signed, append-only chain.

Durable database writes are separate from live invalidation and push. A worker can retry a committed invalidation after a restart or during a maintenance pass. A recorded Web Push provider response cannot establish that the device displayed a notification.

Presence estimates have their own opt-in. The API measures between authenticated WebSocket reports and discards gaps longer than 70 seconds. Active time requires positive activity at both ends of an interval. PostgreSQL unions overlapping ranges from all tabs and devices, grouped by UTC day. Staff aggregate views require three distinct accounts in a day. Sensitive per-account totals are exported to the member and recorded in the audit log when viewed in an investigation. Maintenance removes daily rows older than 30 calendar days after rolling them into monthly totals without account IDs.

## Participant data rights and platform settings

A Main account can export current profile information, consent, preferences, recent security-related metadata and game activity, and the text it authored. Each page contains up to 100 authored messages. Other participants' messages are excluded. The first page includes up to 100 records per additional category.

An elevated reviewer can pause, release, decline or fulfill an erasure request with a recorded reason. Fulfillment uses one PostgreSQL transaction across Identity, Social, Games and Community. It deactivates the Main and Demo credentials, revokes active sessions, clears authenticators and direct profile data, and removes text the requester authored in chat. Message and account tombstones, selected safety evidence and append-only audit records preserve references and accountability. Explore, Planner and Roadmap erase the requester's authored records and personal interactions. Owned posts, events and suggestions are removed with their dependent comments, responses or votes. Backups, recipient copies and normal message expiry follow their respective lifecycle.

Community content and support text use authenticated service-side encryption. Exports include the requester's posts, comments, saved post IDs, reactions, authored plans, RSVP status, suggestions and vote IDs within the first-page limits. Cross-module community changes and their associated notification or audit records use the same PostgreSQL transaction. Wallet history uses integer deltas and durable operation IDs for duplicate detection and balance reconciliation.

Super Admin group archival keeps accessible history and disables new conversation activity. A transfer is required when changing an owner's role. Removing an owner promotes an eligible active member or archives the empty group. Changing the platform's retention default affects new groups that opt in to it. The global guest analytics setting pauses new guest collection when disabled.
