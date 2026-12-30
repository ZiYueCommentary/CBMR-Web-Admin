<div align="center">

# CBMR Web Admin

A website that manages a CBMR server without launching the game, powered by *[CB2 CSharp Binding](https://github.com/EasyT-T/ccb)*.

![License](https://img.shields.io/github/license/ZiYueCommentary/CBMR-Web-Admin)
[![Release](https://img.shields.io/github/v/release/ZiYueCommentary/CBMR-Web-Admin)](https://github.com/ZiYueCommentary/CBMR-Web-Admin/releases/latest)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)
![C#](https://img.shields.io/badge/C%23-14.0-239120?logo=csharp&logoColor=white)
![PRs Welcome](https://img.shields.io/badge/PRs-welcome-brightgreen.svg)

Translation: https://weblate.ziyuesinicization.site/engage/cbmr-web-admin/

[![翻译状态](https://weblate.ziyuesinicization.site/widget/cbmr-web-admin/multi-auto.svg)](https://weblate.ziyuesinicization.site/engage/cbmr-web-admin/)

</div>

## Highlights

- **Manage the server from a browser.** Broadcast to players, fix the elevator, clear dropped items, and restart the server without launching the game.
- **Moderate players in one place.** See who's online, follow live chat, kick or ban players, and mute text or voice chat separately.
- **See the facility in real time.** Follow live player positions and inspect rooms and doors on the map. Open, close, lock, or unlock doors from the portal.
- **Manage in-game votes.** Configure player-initiated kick votes, start yes/no polls as an admin, and review the results.
- **Follow up on in-game reports.** Players submit reports with `/report`. Admins can filter the queue and reply from the portal; offline players receive replies when they return.
- **Reach players as they join.** Publish announcements and choose when they expire, or expire them early. Players see unread, active announcements as in-game pop-ups on join.
- **Set your portal language and time zone.** Choose both in your account settings or use the browser defaults.
- **Share admin access without sharing an account.** The primary admin manages individual accounts. The audit log shows who performed admin actions, and the session log tracks player joins and departures.

See the [feature table](docs/FEATURES.md) for a role-by-role reference and the [AI project prompt](docs/AI_PROMPT.md) for a reusable project brief. Update both when user-facing features or permissions change.

## Screenshots

These screenshots show the actual web portal with fictional players, Steam IDs, map activity, votes, reports, and announcements.

**Central Console** — Broadcast, maintain the map, and restart the server.

![Central Console with player communication, map maintenance, moderation, and restart controls](docs/screenshots/central-console.png)

<details>
<summary>See the Players, Facility Map, Game Votes, Reports, and Announcements pages</summary>

**Players** — See who's online and take action from the player list.

![Online players with fictional Steam IDs and Ban, Mute, and Kick controls](docs/screenshots/players.png)

**Facility Map** — Follow live player positions, inspect room connections, and control doors.

![Facility map showing color-coded zones, player markers, door states, and controls for a selected door](docs/screenshots/facility-map.png)

**Game Votes** — Review player-initiated kick votes and run admin polls.

![Active kick vote and yes/no poll with vote totals and admin actions](docs/screenshots/game-votes.png)

**Reports** — Filter incoming reports, track their status, and reply.

![Pending reports with search filters and reply buttons](docs/screenshots/reports.png)

**Announcements** — Create and edit in-game notices, check their expiry, or expire them early.

![Active announcements with expiry dates, an Expired tab, and Expire early controls](docs/screenshots/announcements.png)

</details>

## Overview

CBMR Web Admin has two parts that talk to each other over a local named pipe (`CbmrWebAdmin`), so both must run on the same machine:

- **WebPortal**: an ASP.NET Core Blazor site that serves the admin interface and stores admin accounts and audit events in SQLite.
- **ServerBinding**: a [CCB](https://github.com/EasyT-T/ccb) plugin that applies admin actions in game and runs player-facing features like `/report`. It stores game-side records in a separate SQLite database.

Always deploy the portal and the binding from the same version; a newer portal may send requests an older binding does not understand.
Run WebPortal and the game server under the same OS account: only the account running ServerBinding can connect to its command and events pipes.

## Installation

### Prerequisites

- A Windows CBMR server with [CCB](https://github.com/EasyT-T/ccb/releases) installed (follow its *Installing CCB* steps).
- The [.NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) runtimes, version 10.0.16 or a later .NET 10 security patch: the x86 .NET Runtime for CCB and the x64 ASP.NET Core Runtime for the portal. Both apps use the installed runtimes, so keep them patched separately from app updates.

### 1. Download

Download both files from the [latest release](https://github.com/ZiYueCommentary/CBMR-Web-Admin/releases/latest):

- `CBMR-Web-Admin-ServerBinding-<version>-win-x86.zip`: the CCB plugin.
- `CBMR-Web-Admin-WebPortal-<version>-win-x64.zip`: the web portal.

Always use the binding and the portal from the same release.

### 2. Install the binding

1. Extract `CBMR-Web-Admin-ServerBinding-<version>-win-x86.zip` into `path/to/server/ccb`. Its `plugins` folder holds `CbmrWebAdmin.ServerBinding.dll`, with English and Simplified Chinese embedded; its `dependencies` folder holds the libraries the plugin needs (MessagePack, Entity Framework Core, SQLite and `Microsoft.Extensions.*`, including the native `e_sqlite3.dll`).
2. Start the server. The plugin creates its config `webadmin.json` on first load; `DatabasePath` (default `Data/webportal.db`) sets where its database is stored.

### 3. Install the portal

1. Extract `CBMR-Web-Admin-WebPortal-<version>-win-x64.zip` to a folder on the same machine as the game server.
2. Review `appsettings.json` there. The defaults store the database in `Data/webadmin.db` and listen on `http://*:5000`; change the port in `Kestrel` as you like:

   ```json
   {
     "ConnectionStrings": {
       "DefaultConnection": "DataSource=Data/webadmin.db;Cache=Shared"
     },
     "Kestrel": {
       "Endpoints": {
         "Http": { "Url": "http://*:5000" }
       }
     },
     "PipeName": "",
     "PipeReconnectDelaySeconds": 5
   }
   ```

3. Run `CbmrWebAdmin.WebPortal.exe` from that folder.
4. On first start the portal creates the primary admin account (`admin` by default). Set `InitialAdmin__Password` (or `InitialAdmin:Password` in configuration, and optionally `InitialAdmin__UserName`) to inject the password at deployment; otherwise a random password is written to `Data/initial-admin-credentials.txt` (or `InitialAdmin:CredentialsFilePath`) instead of the log. Sign in at `http://<host>:5000`, delete the credentials file if generated, and add other accounts from the *Accounts* page.

The portal reconnects to the binding automatically; until the game server is running it shows a "No connection with server" banner.

To change the pipe name, set the same top-level `PipeName` in the binding's `webadmin.json` and the portal's `appsettings.json`, then restart both. An omitted or blank value uses `CbmrWebAdmin`. The events pipe always appends `.Events` to that name.

### Security Path

Set `SecurityPath` in `appsettings.json` (for example `"SecurityPath": "/my-secret-panel"`) to mount the entire portal, its APIs, and static assets under a custom path prefix. Leading and trailing slashes are optional, and nested paths such as `"/admin/secret"` are supported.

- Leave `SecurityPath` empty (the default) to serve the portal at `/`.
- When enabled, any request outside the configured prefix (including `/`, `/Account/Login`, and static assets, as well as case mismatches) receives an empty `404 Not Found` response.
- Visiting the exact prefix without a trailing slash (e.g. `/my-secret-panel`) redirects to `/my-secret-panel/`.
- Authentication and antiforgery cookies are automatically scoped to the configured path prefix.

### HTTPS and Domain

All settings in the portal's `Https` section of `appsettings.json` are optional; restart the portal after changing them.

Enable HTTPS with a trusted certificate before exposing the portal outside the local machine. The default HTTP listener does not encrypt passwords or session cookies. Restrict access to the deployment's `Data` directory, including the initial credentials and audit database, to the application account and authorized operators.

```json
"Https": {
  "Enabled": true,
  "Port": 5001,
  "CertificatePath": "certs/fullchain.pem",
  "CertificateKeyPath": "certs/privkey.pem",
  "CertificatePassword": "",
  "Domain": "admin.example.com"
}
```

- `Enabled`: also listen for HTTPS on `Port` (default `5001`) and redirect HTTP requests there. The HTTP endpoint in `Kestrel` stays as configured.
- `CertificatePath`: a `.pfx`/`.p12` file, or a PEM certificate with its key in `CertificateKeyPath` (or in the same file). `CertificatePassword` unlocks a protected `.pfx` or an encrypted PEM key. Relative paths start from the portal folder. Leave it blank to use a self-signed certificate created in `Data/https-self-signed.pfx`; browsers warn about it until you trust it.
- `Domain`: only answer requests for this host name (plus `localhost`), and use it as the self-signed certificate's name. Leave it blank to answer any host name or IP address.

### Reverse Proxy

If a reverse proxy is the portal's direct network peer, set `ReverseProxy:KnownProxies` in `appsettings.json` to its IP address or addresses. The list is empty by default. The portal uses one `X-Forwarded-For` hop from a configured proxy for login rate limiting and login audit addresses. Configure the proxy to supply the actual client address as the rightmost value, and do not list client IP addresses or proxies you do not control. This setting does not change the HTTP or HTTPS listeners.

### Force Restart

Force Restart uses the executable path and process details reported by ServerBinding on Windows. The portal force-stops that process if it is still running, then starts the reported executable from its own folder, without extra arguments, like double-clicking it in Explorer. It can also start the executable while disconnected, as long as ServerBinding reported its launch details since the portal started. No launch settings are needed.

For a server managed by a service manager or watchdog, restart through that manager instead. A successful Force Restart means the new process started, not that the game server is ready to accept connections.

### Updating

Stop the portal and the server, then extract both zips from the same new release over the existing folders, as in steps 2 and 3. Your `appsettings.json`, `webadmin.json` and both databases are kept: back up `appsettings.json` first if you changed it, since the zip contains the default one.

### Build from Source

Building requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) version 10.0.116 or later within the .NET 10.0 line (for example, `10.0.116` from Linux distribution packages or `10.0.405` from Microsoft, both shipping .NET 10.0.16).

```shell
git clone https://github.com/ZiYueCommentary/CBMR-Web-Admin.git
cd CBMR-Web-Admin
dotnet publish ServerBinding/ServerBinding.csproj -c Release -r win-x86 --no-self-contained -o publish/binding
dotnet publish WebPortal/WebPortal.csproj -c Release -r win-x64 --no-self-contained -o publish/portal
```

Copy `publish/binding/CbmrWebAdmin.ServerBinding.dll` into `ccb/plugins` and the other `.dll` files from `publish/binding` into `ccb/dependencies`, skipping `CCB.dll`, which CCB already provides. Copy the full `publish/portal` folder, including `wwwroot`, as the portal folder and create a `Data` folder in it. If deploying from `dotnet build` instead, copy the entire output folder.
