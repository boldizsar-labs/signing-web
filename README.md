# Direct Signer

A web application for sealing documents with organisation seals and for signing them with the user's own
qualified key. ASP.NET Core 9, Razor Pages, PostgreSQL. The UI is in Hungarian and English.

It is one of three parts:

- **sign-service**: the signing service that does all cryptographic work. Its source is not public.
- **Direct Signer** (this repository): users, uploads, sessions and results.
- **[Direct Signer Bridge](https://github.com/boldizsar-labs/signing-bridge)**: a local Windows program that signs
  digests with the user's own key.

The design, the decisions behind it and screenshots are in the
[project write-up](https://github.com/boldizsar-labs/signing-case-study).

This is a portfolio project. It has only been used with test certificates.

## What you can run

The application needs a running sign-service for sealing, signing, validation and extension, so these cannot be
tried from this repository alone. The project builds and its tests run without the service: they use a fake HTTP
handler and an in-memory database.

```
dotnet test DirectSigner.slnx
```

## How it works

1. Files are streamed to disk into a draft session as soon as they are selected. PDFs are recognised by content.
2. PDFs are sent to the service as one PAdES batch. Other files go into ASiC-E containers: one shared container,
   or one per file.
3. Seals need no further action. For a personal signature the service returns a one-time token, and the page
   opens the Bridge through a `sign-client://` link.
4. The application downloads the results and keeps them for 24 hours by default. A background service then deletes
   them, both locally and in the service.

The Bridge does not call the service directly. The application forwards `/api/v1/approval` requests, and only
those, so users' computers need to reach only the web application.

### Code map

| Path | Content |
|---|---|
| `src/DirectSigner.Web/Services/SigningOrchestrator.cs` | Sessions: submission, polling, download, cancellation |
| `src/DirectSigner.Web/Services/BackgroundWorkers.cs` | Follow-up of delayed sessions, deletion of expired files |
| `src/DirectSigner.Web/Services/ApprovalProxyEndpoint.cs` | Forwarding for the Bridge |
| `src/DirectSigner.Web/Services/ApprovalTokenCache.cs` | One-time tokens, in memory only |
| `src/SignService.Client` | C# client library of the service's REST API |
| `tests/DirectSigner.Tests` | Unit and integration tests |

UI texts use the Hungarian text as the resource key; the English texts are in
`src/DirectSigner.Web/Resources/SharedResource.en.resx`.

## Configuration

Settings come from `appsettings.json` or environment variables (`SignService__Url` and so on).

| Setting | Meaning |
|---|---|
| `ConnectionStrings:DefaultConnection` | PostgreSQL connection |
| `SignService:Url`, `SignService:ApiKey` | Address and client API key of the service |
| `SignService:TrustCertificatePath` | The service's own TLS certificate, if the system does not trust it |
| `Storage:RootPath`, `MaxFileSizeMb`, `MaxFilesPerSession` | File storage and upload limits (50 MB, 20 files) |
| `SeedAdmin:UserName`, `Password`, `FullName` | First administrator, created if there is none. The password must be changed at first login |
| `ForwardedHeaders:KnownNetworks` | The reverse proxy's network. Without it, only a proxy on loopback is trusted |
| `PathBase` | Path prefix, e.g. `/direct-signer` |

Database migrations run at startup.

## Deployment

`docker-compose.yml` runs the application and PostgreSQL behind a reverse proxy:

1. Copy `.env.example` to `.env` and fill it in.
2. Put the service's TLS certificate at `config/sign-service.crt`.
3. Create the proxy's network if it does not exist: `docker network create proxy-net`.
4. `docker compose build`, then `docker compose up -d`.

`Caddyfile.example` is a matching Caddy configuration. The Content Security Policy is set there, not in the
application, so another proxy has to add it too.

## Security notes

- ASP.NET Core Identity, passwords of at least 12 characters, lockout for 15 minutes after 5 failed logins.
- A login ends after 30 minutes without activity, and after 8 hours in any case.
- Each user can use only the seals an administrator assigned. A personal signature is accepted only from the
  certificate recorded for the user.
- One-time signing tokens are never logged or written to the database.
- Logins, signatures (with the document's SHA-256) and administrator actions are in the audit log.

## Limitations

- An existing ASiC container cannot be signed again, only validated.
- Extension of existing signatures is available for PDFs only.
- There is no two-factor login.
