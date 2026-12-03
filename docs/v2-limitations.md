# V2 release limitations

- This checkpoint covers the verified rows in the [feature traceability matrix](feature-traceability.md#v2-feature-traceability). Release acceptance for the full V2 prompt remains open.
- Image, microphone and camera uploads remain unavailable. Neon production database headroom, decoder safety, media retention and physical browser support require verification before enabling them. No production project data or secrets were queried during local implementation.
- Post-sign-in location uses device-reported coordinates and reported accuracy. Denial or unsupported browser APIs prevent collection. Privacy Center controls future collection. The server age gate hides any earlier retained record after 30 days and the maintenance command removes expired values.
- Refresh is explicitly enrolled with a trusted device and expires after 30 days. A cleared browser profile, removed device, account restriction, logout or token replay can require sign-in. Test isolated browser cases before releasing to iOS and Android users.
- Push provider acceptance and browser display acknowledgement are separate outcomes. Device settings such as quiet mode can affect whether a person sees a notification. Provider VAPID configuration, all notification categories and physical-device acceptance need additional checks.
- The V1 games and Dice Sprint remain part of the catalog. Chess, Checkers, Sudoku, Typing Challenge, Reaction Challenge and Draw and Guess have local evidence. FCM Wild Cards uses original rules, a two-lane board and an 80-card deck.
- Peace Zone journal and Studio scrapbook data are local to the current browser profile. Save a local copy of any asset you need to keep. Device loss or clearing browser data can remove saved entries.
- Render Free startup and sleep can delay processing. Use existing provider deployment files and a verified email sender before manually deploying the V2 approval gate. No paid infrastructure or automatic keepalive is required.
