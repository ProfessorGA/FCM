# Games and rooms

The server validates turns, rolls, winners, and room versions. A player's device sends the requested action and shows the committed board returned by the server. The Games library provides concise, keyboard-accessible rules and has separate Main and Demo histories.

| Game | Players | How it works |
| --- | --- | --- |
| Tic-Tac-Toe | 2, or solo against the computer | Place one mark per turn on an empty square. Three in a row, column, or diagonal wins. A full board without a line is a draw. |
| Connect Four | 2, or solo against the computer | Drop a piece into a nonfull column of the six-by-seven board. Four horizontally, vertically, or diagonally wins. A full board without a line is a draw. |
| Memory Match | 2–4, or solo | Flip two cards in a 16-card deck. A match earns one point and another turn. A mismatch remains visible until the next flip. Find all eight pairs in practice, or finish with the highest number of pairs in a multiplayer room. |
| Friends Quiz | 2–10, or solo | Start with three randomized general-knowledge questions per starting player. Players answer in turn and earn one point per correct answer. Highest score wins in multiplayer. Solo play is a three-question score challenge. |
| Word Puzzle | 2–10, or solo | Guess a five-letter answer from a clue. Each player gets up to six attempts. An exact letter earns a correct marker, a letter elsewhere earns a present marker, and unused letters earn an absent marker. Repeated letters count only as many times as they occur in the answer. The server accepts five letters A–Z as an attempt. First correct guess wins. |
| Snakes and Ladders | 2–4, or solo against the computer | Roll a six-sided die to advance on a 100-square board. Land on the foot of a ladder to climb or the head of a snake to slide. Reach square 100 exactly. An overshoot leaves the token in place and passes the turn. |
| Ludo | 2–4, or solo against the computer | Roll a six to move a token from base onto the shared track. Six allows another roll. Move one eligible token each time. Landing on an opponent on a shared square sends their tokens there back to base except on a marked safe square. Bring all four tokens to the end of your own lane with exact rolls to win. |
| FCM Wild Cards | 2–10, or solo against the computer | Match suit or face in either of two lanes. Bridge swaps the lane suits, Echo gives another play in the opposite lane, and Prism changes the active suit. Empty your hand to score Sparks. Reach 12 Sparks to win. |
| Draw and Guess | 2–10, or solo practice | Take turns drawing a word visible only to the drawer. Everyone else can guess eight times per round. The first correct guess earns two points and gives the drawer one point. A solo player draws three prompts. |

Ludo uses a 52-square common track with starting offsets 0, 13, 26, and 39. The safe spaces are numbered 1, 9, 14, 22, 27, 35, 40, and 48 on the board. Token progress 51–56 is the player's own finishing lane. A sequence of sixes does not incur an additional penalty. Choose the token to move before the current turn expires.

## Joining and reconnecting

- Create a room, choose the turn timer, lobby deadline, and reconnection grace, then share its code or join link. Main players can send a room link to a direct chat or group. A username invitation belongs to the specific credential that received it.
- Players mark themselves ready. The host can start once all players are ready and the minimum seat count is met. A computer takes its own turns on the server automatically.
- Missing a turn passes it. Repeated missed turns after the configured grace can forfeit a player. An expired lobby cannot be joined. Leaving a playing room forfeits that player's seat. You can create a new lobby from a completed game's rematch action.
- Refreshing or reconnecting restores the most recently committed snapshot. Retry an interrupted move with the same move ID to avoid playing it twice. If another move already changed the board, refresh and submit a new valid move.
- Use **Switch sign-in and keep my slot** while the room is open. The server grants a five-minute, single-use ticket for the other Main or Demo credential tied to your account. Switching changes the credential and public nickname attached to your seat. Game-only access follows the active seat.

## Local load check

The load harness creates a randomly named disposable PostgreSQL database on loopback, builds fixture sessions with synthetic accounts, and starts the Release API on port 5190. It uses 100 authenticated clients and 50 pairs. It exercises games and chats, restarts the API process, reconnects WebSockets, checks missed chat event cursors, retries the same operation IDs, and confirms the recovered game boards. It reports sampled API CPU and resident memory, HTTP latency, errors, and WebSocket reconnection timing.

Run with Node 22, .NET 10, a local PostgreSQL test role that can create databases, and `psql` available. The PostgreSQL defaults are port 55432 and username `fcm`. Set `FCM_LOAD_PG_PORT`, `FCM_LOAD_PG_USER`, or `FCM_LOAD_PSQL` in your shell to use a different local test setup. The API and database hosts are fixed to loopback. Run these commands from the repository root.

```sh
npm --prefix frontend ci
dotnet build backend/FriendsPlatform.Api -c Release
node deployment/load-local.mjs
```

The reported resource figures cover the API process only. The benchmark uses a loopback PostgreSQL connection, pre-provisioned sessions, a single API process at a time, and direct WebSocket transport. It supplies no hosting-capacity estimate.


## Measured local run

The 28 November 2026 loopback run used 100 pre-provisioned synthetic Main accounts across 50 chat and game pairs. It made 950 authenticated HTTP requests with zero unexpected errors. All 100 WebSockets connected and all 100 reconnected after a real API process restart.

| Measure | Result |
| --- | --- |
| HTTP end-to-end latency | p50 126.8 ms, p95 446.6 ms |
| Room snapshot latency across 200 requests | p50 44.4 ms, p95 63.8 ms |
| Game move latency across 50 requests | p50 128.6 ms, p95 135.0 ms |
| Chat send latency across 50 requests | p50 453.7 ms, p95 638.4 ms |
| All first WebSocket connections ready | 316 ms |
| WebSocket reconnection time measured from restart request | p50 3,655 ms, p95 3,977.9 ms |
| WebSocket game invalidations received | 600 |
| Sampled API peak resident memory | 248.2 MiB |
| Sampled API CPU across both processes | 13.28 seconds |
| Disposable PostgreSQL database size | 11.3 MiB |

All 50 recipient cursors recovered the unseen chat event. Retrying 50 chat writes and 50 game moves with their original operation IDs each returned the committed result without duplication. The 100 post-restart game snapshots had the expected move.

Separate cases passed for offline state recovery, group and game authorization changes, expired and revoked sessions, closing two transports for one revoked session while keeping another session active, trusted-device proof per WebSocket, and audited live activity scoped to a Super Admin.

An earlier run returned HTTP 503 during concurrent chat creation. Writes waiting on the PostgreSQL advisory lock held pool connections while the active write needed a connection for its identity lookup. The API now queues those writes before opening their transactions.
