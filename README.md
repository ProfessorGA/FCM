# Friends Platform

Friends Platform is a private space for friends to chat and play. The Angular 21 app talks to one .NET 10 API and SignalR service backed by PostgreSQL. Main, Demo, and the two admin roles have separate access rules.

## Run locally

On Windows x64, the [Visual Studio 2026 and VS Code setup](docs/deployment.md#windows-ides) installs the local runtimes and configures the API to use a dedicated development database.

1. Install Docker Compose and Node.js 22.12 or later in the 22.x line.
2. Copy `.env.example` to `.env`. Enter a random database password and two distinct Base64-encoded 32-byte keys. Keep this file private. The keys must stay stable across restarts so stored data remains readable.
3. Start the API and PostgreSQL.

   ```sh
   docker compose up --build -d
   ```

4. Start Angular from the repository root.

   ```sh
   npm --prefix frontend ci
   npm --prefix frontend start
   ```

5. Visit [http://localhost:4200](http://localhost:4200). Register with a test email address and phone number, then sign in. An Admin can review your contacts in the user directory while you use FCM. [Native .NET run instructions](docs/deployment.md#native-development)

## Verify the build

```sh
dotnet build FriendsPlatform.slnx -c Release
dotnet test FriendsPlatform.slnx -c Release --no-build
npm --prefix frontend test
npm --prefix frontend run build
```

Set `FCM_TEST_POSTGRES` to a disposable local PostgreSQL connection whose role can create databases to run database-backed tests. The local OpenAPI document is available at [http://localhost:8080/api/v1/openapi/v1.json](http://localhost:8080/api/v1/openapi/v1.json).

- [Manual deployment and provider limits](docs/deployment.md)
- [Data model, history, and retention](docs/data-model.md)
- [Game rules](docs/game-rules.md)
- [Requirements and verification matrix](docs/feature-traceability.md)
- [V2 upgrade and recovery](docs/v2-migration-plan.md)
- [V2 release limitations](docs/v2-limitations.md)
- [V1 baseline limitations](docs/known-limitations.md)
