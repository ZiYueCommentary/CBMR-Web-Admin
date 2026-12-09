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
- **Follow up on in-game reports.** Players submit reports with `/report`. Admins can filter the queue and reply from the portal; offline players receive replies when they return.
- **Reach players as they join.** Publish announcements with an expiry date. Players see unread, unexpired announcements as in-game pop-ups on join.
- **Share admin access without sharing an account.** The primary admin manages individual accounts. The audit log shows who performed admin actions, and the session log tracks player joins and departures.

See the [feature table](docs/FEATURES.md) for a role-by-role reference and the [AI project prompt](docs/AI_PROMPT.md) for a reusable project brief. Update both when user-facing features or permissions change.

## Screenshots

These screenshots show the actual web portal with fictional players, Steam IDs, reports, and announcements.

**Central Console** — Broadcast, maintain the map, and restart the server.

![Central Console with player communication, map maintenance, moderation, and restart controls](docs/screenshots/central-console.png)

<details>
<summary>See the Players, Reports, and Announcements pages</summary>

**Players** — See who's online and take action from the player list.

![Online players with fictional Steam IDs and Ban, Mute, and Kick controls](docs/screenshots/players.png)

**Reports** — Filter incoming reports, track their status, and reply.

![Pending reports with search filters and reply buttons](docs/screenshots/reports.png)

**Announcements** — Create and edit in-game notices and check their expiry.

![Announcement list showing active and expired notices](docs/screenshots/announcements.png)

</details>

## Overview

CBMR Web Admin has two parts that communicate over local named pipes by default, or over TCP when configured:

- **WebPortal**: an ASP.NET Core Blazor site that serves the admin interface and stores admin accounts and audit events in SQLite.
- **ServerBinding**: a [CCB](https://github.com/EasyT-T/ccb) plugin that applies admin actions in game and runs player-facing features like `/report`. It stores game-side records in a separate SQLite database.

Always deploy the portal and the binding from the same version; a newer portal may send requests an older binding does not understand.
When using named pipes, run WebPortal and the game server under the same OS account: only the account running ServerBinding can connect to its command and events pipes.

## Installation

### Prerequisites

- A Windows CBMR server with [CCB](https://github.com/EasyT-T/ccb/releases) installed (follow its *Installing CCB* steps). The Windows server and binding can also run under Wine on Linux.
- The [.NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) runtimes: the Windows x86 .NET Runtime for CCB and the ASP.NET Core Runtime for the portal's OS and architecture.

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

### Wine and TCP

For a native Linux portal and a server running under Wine, use TCP; Wine's named pipes aren't accessible to a native Linux process. Use a Wine installation that can run 32-bit Windows programs. Set an absolute `WINEPREFIX` for the dedicated server prefix before installing the Windows x86 .NET runtime and the server, and use that same prefix when starting the server:

```shell
export WINEPREFIX="$HOME/.wine-cbmr"
cd /path/to/server
wine ./YourServer.exe
```

Use the Windows ServerBinding release as above. Publish the portal for Linux from source, then run it from the published folder with the native ASP.NET Core Runtime:

```shell
dotnet publish WebPortal/WebPortal.csproj -c Release -r linux-x64 --no-self-contained -o publish/portal-linux
cd publish/portal-linux
dotnet CbmrWebAdmin.WebPortal.dll
```

Add these top-level settings to **both** the binding's `webadmin.json` and the portal's `appsettings.json`, then restart both:

```json
{
  "BindingTransport": "Tcp",
  "BindingTcp": {
    "Address": "127.0.0.1",
    "CommandPort": 47100,
    "EventsPort": 47101,
    "AllowedAddresses": ["127.0.0.0/8", "::1"]
  }
}
```

- `BindingTransport` defaults to `NamedPipe`. The `BindingTcp` settings shown above are the TCP defaults.
- `BindingTcp.Address` is the listener address on the binding and the destination address on the portal. Use literal IP addresses, not hostnames. Both sides must use the same command and events ports.
- `BindingTcp.AllowedAddresses` accepts IPv4/IPv6 addresses and CIDR networks; an empty list allows none. The binding checks the connecting portal's source IP; the portal checks the destination binding IP before connecting. Both checks apply to commands and events. Named pipes continue to use OS account permissions.

TCP does not encrypt traffic or authenticate processes. Leave it on loopback unless you have an isolated, trusted network, and use firewall rules to keep both TCP ports inaccessible from untrusted hosts. Other processes on the local machine can connect if their source IP matches the binding's allowlist.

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

On Windows, Force Restart uses the executable path and process details reported by ServerBinding. The portal force-stops that process if it is still running, then starts the reported executable from its own folder, without extra arguments, like double-clicking it in Explorer.

On Linux with Wine, Force Restart stops **all** Wine processes in the reported prefix with `wineserver -k`, waits for them to stop, then runs the reported executable with `wine` in its own directory and with no extra arguments. Use a dedicated prefix that contains only the game server. Run the portal and Wine under the same Linux account with the same Wine installation (`wine` and `wineserver` on the portal's `PATH`). For a graphical server, the portal also needs access to the display.

Force Restart is only available over a local named pipe or loopback TCP. It can restart the server while disconnected as long as ServerBinding reported its launch details since the portal started. No launch paths need to be configured in the portal.

For a server managed by a service manager or watchdog, restart through that manager instead. A successful Force Restart means the new process started, not that the game server is ready to accept connections.

### Updating

Stop the portal and the server, then extract both zips from the same new release over the existing folders, as in steps 2 and 3. Your `appsettings.json`, `webadmin.json` and both databases are kept: back up `appsettings.json` first if you changed it, since the zip contains the default one.

### Build from Source

Building requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```shell
git clone https://github.com/ZiYueCommentary/CBMR-Web-Admin.git
cd CBMR-Web-Admin
dotnet publish ServerBinding/ServerBinding.csproj -c Release -r win-x86 --no-self-contained -o publish/binding
dotnet publish WebPortal/WebPortal.csproj -c Release -r win-x64 --no-self-contained -o publish/portal
```

Copy `publish/binding/CbmrWebAdmin.ServerBinding.dll` into `ccb/plugins` and the other `.dll` files from `publish/binding` into `ccb/dependencies`, skipping `CCB.dll`, which CCB already provides. Copy the full `publish/portal` folder, including `wwwroot`, as the portal folder and create a `Data` folder in it. If deploying from `dotnet build` instead, copy the entire output folder.
