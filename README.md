# Definition Server

A small ASP.NET Core service that lets a trusted circle of FFXIV source-checkers **share and
update Godbert / SaintCoinach data files** between builds:

- **Definitions** — the `SaintCoinach/Definitions/*.json` column metadata.
- **Icon versions** — a per-client-type map of "the patch each icon first appeared in".
- **Icon remarks** — human labels/notes for icon sets.

Clients (the Godbert app) speak plain HTTP: they pull changed files on launch and submit edits back,
write-gated by a username + PIN. The server holds the source of truth in a **git repository** (one
commit per accepted submission, authored as the submitting user) and exposes a small **admin web
backend** for managing users, reviewing submissions, and auditing activity.

> The client never needs git. Git is purely a server-side storage/history detail.

---

## How it works

### Resource kinds

| Kind | Stored at | Write behaviour |
|------|-----------|-----------------|
| `definition` | `Definitions/<Sheet>.json` | Validated, then **Tier 2 auto-accept** or **Tier 1 queued for review**. |
| `remark` | `IconRemarks.json` (global) | Same review pipeline as definitions. Per icon-set `{ label, note }`. |
| `iconversion` | `IconVersions/<ClientType>.json` | **Earliest-wins merge**, always auto-accepted. Every raw submission is retained for recompute. |

- **Tiers**: each user is Tier 1 (submissions need admin approval) or Tier 2 (auto-accepted).
- **Icon versions** can't be "last-write-wins": a fresh client stamps every icon at its install patch,
  so the server merges keeping the *earliest* version per icon. Raw contributions are kept so the
  authoritative map can be **recomputed** from scratch if it's ever poisoned.
- **Validation**: definitions are round-tripped through SaintCoinach's real parser
  (`SheetDefinition.FromJson` / `ToJson`); the stored canonical text is byte-identical to what the
  client produces locally.
- **Versioning**: every accepted change bumps a manifest version `yyyymmdd-vNNNN` (decoupled from the
  game version). The manifest lists a normalized SHA-256 per file so clients download only what changed.
- **Abuse limits**: per-user daily/burst submit caps, a bad-PIN lockout, and a max request size.

### Storage layout (the git repo)

```
<DefinitionsRepoPath>/
  Definitions/<Sheet>.json     ~810 files, seeded on first run
  Definitions/game.ver
  IconVersions/<ClientType>.json   created on first icon-version submit
  IconRemarks.json
```

### HTTP API

```
GET  /manifest.json
     → { "version": "yyyymmdd-vNNNN",
         "files": { "Definitions/Item.json": "<sha256>", "IconRemarks.json": "<sha256>", ... } }

GET  /files/{**path}                 raw file by repo-relative path
     e.g. /files/Definitions/Item.json, /files/IconVersions/SquareEnix.json, /files/IconRemarks.json

POST /submit
     body { "user": "...", "pin": "1234", "kind": "definition|remark|iconversion",
            "key": "<sheet | IconRemarks | clientType>", "json": "<file text or map>" }
     → 200 { "ok": true,  "status": "accepted", "newVersion": "yyyymmdd-vNNNN" }
     → 200 { "ok": true,  "status": "pending",  "message": "Submitted for review." }
     → 200 { "ok": false, "error": "bad pin" | "invalid json" | "rate limited" | ... }
```

Reads (`/manifest.json`, `/files/...`) are public. Only `/submit` requires valid credentials.

### Admin backend (cookie login)

`GET /` redirects to `/Admin`. Pages:

- **Dashboard** — current version, counts, recent activity.
- **Review** — Tier-1 queue with a line-level diff; approve (commits as the original submitter) or reject.
- **Icon versions** — per-client-type contribution stats + **Recompute** (rebuild the merged map).
- **Users** — add/disable users, set tier, reset PIN, mark admins.
- **Audit** — every submit attempt (accepted / queued / rejected) with filters.

The first admin account is seeded from configuration on first run (see below).

---

## Tech stack

- **ASP.NET Core (net8.0)**, Razor Pages for the admin UI.
- **EF Core + SQLite** for users, audit log, review queue, and raw icon-version contributions.
- **LibGit2Sharp** for the git-backed file store (no `git` binary required on the host).
- A **project reference to `SaintCoinach`** for definition validation and byte-identical serialization.

> The reference to `..\..\SaintCoinach\SaintCoinach.csproj` is **build-time only** — keep this repo
> next to the SaintCoinach tree when building. `dotnet publish` bundles the compiled `SaintCoinach.dll`,
> so the published server is self-contained and does not need the SaintCoinach source at runtime.
> (The validation path never touches imaging, so SaintCoinach's Windows-only `System.Drawing`
> dependency stays dormant on Linux.)

## Project layout

```
DefinitionServer.csproj      net8.0 web app
Program.cs                   DI wiring, startup seeding, public API endpoints
appsettings.json             non-secret defaults (paths, rate limits)
appsettings.Development.json local dev secrets (gitignored)
.env.example                 production environment-variable reference
Data/                        EF Core DbContext + entities
Services/                    storage, manifest, validation, merge, submit pipeline, hashing
Pages/Admin/                 Razor Pages admin backend
```

---

## Configuration

Settings come from `appsettings.json`, then `appsettings.Development.json` (Development only), then
**environment variables** (which win — use these in production). Nested keys use a double-underscore
separator. See `.env.example` for the full list.

| Key | Env var | Default | Meaning |
|-----|---------|---------|---------|
| `Server:DefinitionsRepoPath` | `Server__DefinitionsRepoPath` | `App_Data/definitions` | Git-backed file store. |
| `Server:DatabasePath` | `Server__DatabasePath` | `App_Data/server.db` | SQLite database. |
| `Server:SeedDefinitionsPath` | `Server__SeedDefinitionsPath` | `../../SaintCoinach/Definitions` | Read **only on first run** to seed the store. |
| `Server:MaxSubmitBytes` | `Server__MaxSubmitBytes` | `33554432` (32 MB) | Max request body (icon-version maps can be large). |
| `Server:PublicBaseUrl` | `Server__PublicBaseUrl` | — | Your public domain (display only). |
| `RateLimit:MaxSubmitsPerDay` | `RateLimit__MaxSubmitsPerDay` | `100` | Per-user daily submit cap. |
| `RateLimit:MaxSubmitsPerMinute` | `RateLimit__MaxSubmitsPerMinute` | `10` | Per-user burst cap. |
| `RateLimit:MaxBadPinsPerHour` | `RateLimit__MaxBadPinsPerHour` | `10` | Bad-PIN lockout threshold. |
| `Admin:Username` | `Admin__Username` | — | First admin (seeded once if missing). |
| `Admin:Password` | `Admin__Password` | — | First admin backend password. |
| `Admin:Pin` | `Admin__Pin` | `0000` | First admin submit PIN. |
| `Admin:GitName` / `Admin:GitEmail` | `Admin__GitName` / `Admin__GitEmail` | — | Git identity for the admin's commits. |

Relative paths resolve against the app's content root (the project directory under `dotnet run`).
Use absolute paths in production.

---

## Run locally

Requires the .NET SDK (8.0+). From this directory:

```bash
# Development env loads appsettings.Development.json, which seeds admin / changeme
ASPNETCORE_ENVIRONMENT=Development dotnet run
```

```powershell
# Windows PowerShell
$env:ASPNETCORE_ENVIRONMENT="Development"; dotnet run
```

The console prints the listening URL. Open `/Admin` and sign in with `admin` / `changeme`. On first
run the server seeds the definition store from `Server:SeedDefinitionsPath` and creates the database.

---

## Deploy to a Linux server (CentOS 9 Stream)

ASP.NET Core apps are self-hosted (Kestrel). The standard production shape is:

```
Internet → nginx (443, TLS) → Kestrel (127.0.0.1:5080, HTTP) → the app (a systemd service)
```

### 1. Publish (on a machine that has both this repo and SaintCoinach)

Self-contained avoids installing the .NET runtime on the server:

```bash
dotnet publish -c Release -r linux-x64 --self-contained true -o publish
```

The `publish/` folder contains a native `DefinitionServer` executable plus every dependency
(including the Linux native libraries for libgit2 and SQLite).

### 2. Copy to the server

```bash
scp -r publish you@server:/tmp/definitionserver
scp -r ../../SaintCoinach/Definitions you@server:/tmp/seed   # one-time, for first-run seeding
```

```bash
# on the server
sudo useradd --system --no-create-home --shell /sbin/nologin definitionserver
sudo mkdir -p /opt/definitionserver /var/lib/definitionserver
sudo cp -r /tmp/definitionserver/* /opt/definitionserver/
sudo cp -r /tmp/seed /var/lib/definitionserver/seed
sudo chmod +x /opt/definitionserver/DefinitionServer
sudo chown -R definitionserver:definitionserver /opt/definitionserver /var/lib/definitionserver
```

### 3. Configuration (secrets via an env file)

Create `/etc/definitionserver.env` (then `sudo chmod 640` it, owned by `root:definitionserver`):

```ini
ASPNETCORE_ENVIRONMENT=Production
ASPNETCORE_URLS=http://127.0.0.1:5080
Server__DefinitionsRepoPath=/var/lib/definitionserver/definitions
Server__DatabasePath=/var/lib/definitionserver/server.db
Server__SeedDefinitionsPath=/var/lib/definitionserver/seed
Server__PublicBaseUrl=https://definitions.example.com
Admin__Username=admin
Admin__Password=use-a-strong-password
Admin__Pin=1234
Admin__GitName=Admin
Admin__GitEmail=admin@example.com
```

### 4. systemd service

`/etc/systemd/system/definitionserver.service`:

```ini
[Unit]
Description=Godbert Definition Sharing Server
After=network.target

[Service]
WorkingDirectory=/opt/definitionserver
ExecStart=/opt/definitionserver/DefinitionServer
EnvironmentFile=/etc/definitionserver.env
User=definitionserver
Group=definitionserver
Restart=always
RestartSec=5

[Install]
WantedBy=multi-user.target
```

```bash
sudo systemctl daemon-reload
sudo systemctl enable --now definitionserver
journalctl -u definitionserver -f                     # watch startup
curl -s http://127.0.0.1:5080/manifest.json | head    # local sanity check
```

### 5. nginx + HTTPS

```bash
sudo dnf install nginx
sudo dnf install epel-release && sudo dnf install certbot python3-certbot-nginx
```

`/etc/nginx/conf.d/definitionserver.conf`:

```nginx
server {
    listen 80;
    server_name definitions.example.com;

    location / {
        proxy_pass         http://127.0.0.1:5080;
        proxy_http_version 1.1;
        proxy_set_header   Host              $host;
        proxy_set_header   X-Real-IP         $remote_addr;
        proxy_set_header   X-Forwarded-For   $proxy_add_x_forwarded_for;
        proxy_set_header   X-Forwarded-Proto $scheme;
    }
}
```

```bash
sudo systemctl enable --now nginx
sudo nginx -t && sudo systemctl reload nginx
sudo certbot --nginx -d definitions.example.com       # free TLS cert + rewrites config to 443
```

### 6. CentOS gotchas

SELinux blocks nginx from reaching the backend by default (you'll get `502` until):

```bash
sudo setsebool -P httpd_can_network_connect 1
```

Open the web ports:

```bash
sudo firewall-cmd --permanent --add-service=http --add-service=https
sudo firewall-cmd --reload
```

Point your domain's DNS at the server and you're live at `https://definitions.example.com/Admin`.

### Updating

Re-publish, copy the new `publish/` over, and restart:

```bash
sudo systemctl stop definitionserver
sudo cp -r /tmp/definitionserver/* /opt/definitionserver/
sudo chown -R definitionserver:definitionserver /opt/definitionserver
sudo systemctl start definitionserver
```

Data under `/var/lib/definitionserver` is preserved across updates.

> **When the storage layout or DB schema changes** (noted in release notes), delete the data
> directory (`definitions/` and `server.db`) before restarting so it re-seeds cleanly. Keep the
> `seed/` folder available for that first run.

---

## Security notes

- The PIN is a **write-gate token, not real security** — always run behind HTTPS.
- Admin credentials and PINs are stored as PBKDF2 hashes; never commit `appsettings.Development.json`
  (it's gitignored).
- Behind a reverse proxy the audit log records the proxy's IP for every request unless forwarded
  headers are wired up.
- All responses are sent with `Cache-Control: no-store` — the manifest must always be fresh, and file
  URLs are stable while their content changes per version. If you put a CDN in front, do **not** add a
  cache rule that overrides this, or clients will miss updates.
