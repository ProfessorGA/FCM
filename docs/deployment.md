# Local development and manual deployment

## Windows IDEs

The Windows x64 setup uses the .NET 10 SDK and the **ASP.NET and web development** workload in Visual Studio 2026. From PowerShell 7 at the repository root, run:

```powershell
.\deployment\windows-dev.ps1
```

The script verifies the publisher checksums for Node.js and PostgreSQL before extracting them to `.local/tools`. It starts a dedicated SCRAM-protected PostgreSQL database on loopback port 55433 and saves the API configuration in .NET User Secrets. The generated credentials and data directory stay outside Git. Keep the data directory and generated development keys together to retain readable data across restarts.

1. Open `FriendsPlatform.slnx` in Visual Studio. Set **FriendsPlatform.Api** as the startup project, select its launch profile, and press **F5**. Check [API readiness](http://localhost:8080/api/v1/health/ready).
2. Open the repository root in VS Code. Run **Tasks: Run Task**, then **FCM: Install frontend dependencies** once after setup or a lockfile change. Run **FCM: Start frontend** for each development session.
3. Open [FCM](http://localhost:4200) and register with a test email address. Open the link from the newest matching `.eml` file in `.local/dev-mail`. An Admin can then approve the account from the user list. Before approval, the account can sign in to check its status or open a support ticket. The Angular development proxy sends API and SignalR requests to port 8080.

After reboot, run **FCM: Start PostgreSQL** from VS Code's task list before pressing **F5**. PowerShell 7 also supports `.\deployment\windows-dev.ps1 -StartDatabase` and `.\deployment\windows-dev.ps1 -StopDatabase`.

## Native development

With PostgreSQL 17 running locally, create a development database, set the environment variables below, and start the API. Generate two independent random 32-byte values. In PowerShell, `[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))` generates one value. Store these keys privately and reuse them between development runs.

| Variable | Local value |
| --- | --- |
| `ASPNETCORE_ENVIRONMENT` | `Development` |
| `ASPNETCORE_URLS` | `http://localhost:8080` |
| `ConnectionStrings__Platform` | `Host=127.0.0.1;Port=5432;Database=fcm;Username=YOUR_USER;Password=YOUR_PASSWORD` |
| `Database__Migrate` | `true` |
| `Identity__DataKey` and `Social__DataKey` | Independent private Base64 keys |
| `Identity__PublicUrl` | `http://localhost:4200` |
| `Identity__Email__Mode` | `Pickup` |
| `Identity__Email__PickupPath` | An absolute private path under the Git-ignored `.local` directory |

```sh
dotnet run --project backend/FriendsPlatform.Api
npm --prefix frontend start
```

The default Angular development proxy routes API and hub traffic to port 8080. Apply database migrations separately with `dotnet run --project backend/FriendsPlatform.Api -- --migrate`.

## Neon Free

1. Create a Free PostgreSQL project in a region close to the Render service. Use the direct endpoint for migrations and backups.
2. In Render, set `ConnectionStrings__Platform` to an Npgsql connection string with `SSL Mode=VerifyFull`. Copy the host, database, role and password from the Neon dashboard. Quote values when they contain connection-string delimiters. The API caps its Npgsql pool at 16 and allows it to shrink to zero.
3. Store the connection string in the Render environment. Keep it out of Vercel, Git, and logs. Review storage, compute, and egress in the provider console before enabling traffic. You can set `Database__StorageBudgetBytes` to show a chosen comparison value in the Admin Health panel. The dashboard reports PostgreSQL database size, and the provider console tracks billed usage and plan limits. [Neon plan announcement](https://neon.com/blog/neon-free-plan-1-gb-per-project)

## Render Free

1. Create a Blueprint from the repository's `render.yaml`. It provisions one Free Docker web service. Select your region and verify that the service plan is Free before submitting. Keep manual deployment enabled.
2. Set `Frontend__Origins__0` to the exact Vercel origin that browsers will use. Set `Identity__PublicUrl` to the same Angular origin. Additional approved origins use the next numeric index. Configure `Ingress__TrustedProxies__0` only for a verified immediate ingress address. Origin checks, secure production cookies, and same-origin rewrites do not require trusting arbitrary forwarded headers.
3. Keep the generated `Identity__DataKey` and `Social__DataKey` outside ephemeral storage. Back them up separately from the database. Replacing them without a managed rewrite makes encrypted data unreadable.
4. For first admin provisioning, set `Identity__Bootstrap__AdminUsername`, `Identity__Bootstrap__AdminPassword`, `Identity__Bootstrap__SuperUsername`, `Identity__Bootstrap__SuperPassword`, and `Identity__Bootstrap__SuperTotpSecret`. Use distinct accounts and credentials. The Super Admin TOTP seed is an authenticator-compatible Base32 value containing at least 20 random bytes. Set optional suspension and session-revocation permission flags only for admins who need them. The initializer creates missing accounts. Existing accounts retain their credentials and grants. At first successful provisioning, remove bootstrap secrets from the Render environment.
5. Complete the isolated restore and upgrade checks before deploying. Deploy manually and check `/api/v1/health` and `/api/v1/health/ready`. Keep the live health check on the database-independent endpoint. The API applies the Identity, Social, Community, Games and Wallet migration histories at startup when `Database__Migrate=true`. Take an encrypted backup before the upgrade. [V2 migration plan](v2-migration-plan.md), [Render Blueprint reference](https://render.com/docs/blueprint-spec)

The API authenticates from hashed, database-backed opaque session tokens. Account-scoped encryption relies on the environment keys, which survive container replacement. ASP.NET Core Data Protection stores its encrypted key XML in the Social schema using the stable Social key. Opaque session authentication is independent of the ASP.NET cookie-ticket format.

## Vercel Hobby

1. Import the repository as a personal Hobby project with `frontend` as the root, Node.js 22.x, and the committed `vercel.json`.
2. With the default Vercel and Render hostnames, use same-origin HTTP. Copy the two path rewrites in `deployment/vercel-rewrites.example.json` to the start of the Vercel project's `rewrites` array, before the SPA fallback, and set the actual Render hostname. Keep these deployment-specific values in your deployment configuration. They are public hostnames.
3. If you already own a domain and have same-site frontend and API subdomains, you can set `FCM_PUBLIC_API_ORIGIN` and `FCM_PUBLIC_HUB_ORIGIN` to the deployed API origin. Set the allowed Render frontend origin to your exact Vercel custom origin. Test the callback links, session cookies, cross-origin credentials, and direct WebSocket negotiation with your browser before sharing the app.
4. Check service-worker installation over HTTPS and verify a route refresh under both /app and /admin. Hosted WebSocket upgrade behavior through external rewrites must be verified on your project. Non-WebSocket SignalR transports can reconnect if the proxy closes a long request. [Vercel rewrites](https://vercel.com/docs/routing/rewrites) · [Vercel Hobby terms](https://vercel.com/legal/terms)

## Email and Web Push

V2 registration requires email verification before Admin approval. Set `Identity__RequireApproval=true` and configure one of these HTTPS providers in Render.

- With Resend, verify a sending domain, then set `Identity__Email__Mode=Resend`, `Identity__Email__From` to an address on that domain, and `Identity__Email__ApiKey` to the sending key. [Resend pricing](https://resend.com/pricing), [Resend domain verification](https://resend.com/docs/dashboard/domains/introduction)
- With Brevo Free, enable transactional sending, verify the sender using its inbox, then set `Identity__Email__Mode=Brevo`, `Identity__Email__From` to the exact sender mailbox address, and `Identity__Email__ApiKey` to the API key. Brevo can replace a public-mailbox sender with its own authenticated address. The application caps reservations at 100 per rolling day and 3,000 per 31 days to leave room below Brevo's published 300 daily limit. [Brevo sender verification](https://help.brevo.com/hc/en-us/articles/208836149-Create-a-new-sender-From-name-and-From-email), [Brevo sender rewriting](https://help.brevo.com/hc/en-us/articles/14925263522578-Comply-with-Gmail-Yahoo-and-Microsoft-s-requirements-for-email-senders), [Brevo Free limits](https://help.brevo.com/hc/en-us/articles/208580669-FAQs-What-are-the-limits-of-the-Free-plan)

An unavailable email adapter blocks signup. Local development uses pickup files. Confirm actual inbox delivery, the hosted verification callback and Admin approval with a test registration before inviting new users.

For optional Web Push, generate a VAPID pair locally and enter `Push__Subject` (contact URI), `Push__PublicKey`, and `Push__PrivateKey` in Render. The browser prompts after an explicit user action. Payloads are generic. Support varies by browser and installation state. Browser or email delivery may be delayed until the API runs.

## Chat attachments and Explore photos

The Docker image includes FFmpeg and FFprobe. A native API can use binaries on its executable path or the explicit `Media__FfmpegPath` and `Media__FfprobePath` settings. Uploads default to disabled. Check the Neon project's actual plan usage and leave at least 100 MB for text and account data. Set `Database__StorageBudgetBytes` to the budget allocated to this database, choose conservative `Media__GlobalBytes` and `Media__AccountBytes` limits, then set `Media__Enabled=true` for a verified deployment. System Health shows the stored bytes, reserved bytes and capacity warning.

Uploads reserve space for five minutes. The API accepts photos of at most 1,000,000 bytes, voice recordings of at most 120 seconds and 2,000,000 bytes, and videos of at most 60 seconds and 10,000,000 bytes. The decoder runs with bounded time and concurrency, rewrites photos and strips container metadata from voice and video. Verify the hosted upload path at the configured size and exercise capture and playback on physical iOS and Android devices. Attachments expire after 48 hours by default or earlier in a disappearing conversation. Maintenance removes expired blobs while retaining captions under normal chat retention. [FFmpeg inspection reference](https://ffmpeg.org/ffprobe.html)

Explore photos use the same free-tier budget, photo price and retention setting as chat photos. Only users who can view the post can fetch its photo. Its caption stays in Explore after the image expires. Turning uploads off blocks new attachments and retains authorized reads until the existing expiration time.

## Passkeys

Use `http://localhost:4200` for local passkey testing. For deployment, set `Identity__PublicUrl` to the exact HTTPS frontend origin and include that origin in `Frontend__Origins`. FCM derives the WebAuthn relying-party ID from its hostname. Use a stable hostname across deployments. Changing it requires users to enroll a replacement passkey on the new hostname. Set `Identity__Passkeys__Enabled=false` if you want to disable new enrollment and passkey sign-in. [ASP.NET Core WebAuthn passkeys](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/passkeys?view=aspnetcore-10.0)

Main users add or retire a passkey from their profile using their password and an authenticator or recovery code when enabled. Passkey sign-in uses a discoverable credential and requires verification by the browser or authenticator. Password sign-in and the existing authenticator or recovery flow remain available.

## Backups, restore, and portability

1. Install PostgreSQL client tools compatible with the target server and GnuPG. Create an encrypted backup location and import the intended recipient's public key. Keep its private key separately.
2. Set `PGHOST`, `PGPORT`, `PGUSER`, `PGDATABASE`, and `PGSSLMODE=verify-full`. Supply authentication using a private PostgreSQL password file or the host's secret manager.
3. Run `bash database/backup.sh /private/backup/fcm.dump.gpg YOUR_GPG_RECIPIENT`. The script streams directly from `pg_dump` into encryption.
4. Create a fresh empty PostgreSQL database. Point the `PG*` settings there and run `bash database/restore.sh /private/backup/fcm.dump.gpg`. Check row counts and EF migration-history tables, then verify login, old chat content, and game state in an isolated app using the same data encryption keys. Leave mail and push disabled during verification.
5. To migrate providers, start your destination PostgreSQL, restore a verified backup, run `--migrate`, and update the API's database connection. Run the same Docker image on a host that supports TLS ingress and WebSockets. Point the static Angular build at the new API, adjust frontend origins and email callback URL, and verify before changing DNS. Pause writes during the final dump and cutover.

Run `dotnet FriendsPlatform.Api.dll --maintenance` with destination environment variables in a trusted local shell or runner. It performs bounded batches and can be repeated. A scheduled job or free host can run late. The application does not send traffic solely to keep either provider awake.

## Free-tier facts checked 27 November 2026

| Provider | Checked allowance and implication |
| --- | --- |
| Vercel Hobby | Personal, noncommercial use. Plan documentation lists 100 GB Fast Data Transfer. External HTTP requests have a 120-second proxy timeout. [Plans](https://vercel.com/docs/plans) · [Limits](https://vercel.com/docs/limits) |
| Render Free | 750 instance hours per workspace per month. Idle after 15 minutes without inbound traffic, including WebSocket messages. Cold starts can take about a minute. Local storage is ephemeral. Check bandwidth and build-minute limits in the dashboard and avoid enabling paid overages. [Free services](https://render.com/docs/free) |
| Neon Free | The October 2026 announcement lists 1 GB storage and 100 CU-hours per project per month, ten branches, and a six-hour restore window. [Neon announcement](https://neon.com/blog/neon-free-plan-1-gb-per-project) |
| Resend Free | 100 transactional emails per day and 3,000 per month. Live delivery depends on a verified sender domain. [Resend pricing](https://resend.com/pricing) |

These are published plan limits as checked. This project has no measured hosted usage yet.
