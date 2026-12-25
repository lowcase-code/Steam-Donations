# Steam Donations

A small self-hosted service for receiving voluntary Steam inventory-item donations. A stable public URL redirects to the recipient's configured Steam Trade Offer URL. An authorized Telegram administrator can switch the destination, pause or resume the redirect, and receive notifications about donation offers accepted by ArchiSteamFarm (ASF).

**C# · ASP.NET Core / .NET 10 · ArchiSteamFarm 6.3.9.6 · Telegram Bot API**

> Portfolio/source archive of an independent project, separated from Aster. It does not include live credentials, account configurations, production records, or a preconfigured Steam account. This is not affiliated with Valve or Telegram.

## Architecture

```mermaid
flowchart LR
    Visitor[Browser] -->|GET /donate| Service[DonationService]
    Service -->|302 if enabled| Steam[Steam Trade Offer]
    Admin[Private Telegram admin chat] <-->|commands / notifications| Service
    ASF[ArchiSteamFarm] -->|accepted incoming trade| Journal[DonationJournal plugin]
    Journal -->|append JSONL| Receipts[(Donation journal)]
    Receipts --> Service
    Service --> State[(Atomic local state)]
```

- **DonationService**: ASP.NET Core HTTP redirect, Telegram long-polling, administrator authorization, persisted update offset and receipt deduplication.
- **DonationJournal**: ASF plugin records accepted trades only when the recipient gives zero items and receives at least one item.
- **DonationJournalChecks**: console verification using real pinned ASF types and synthetic offers, without connecting to Steam.

The public endpoint never accepts a redirect target from a query parameter. The destination can be changed only through the authorized private administrator's Telegram chat. Responses are marked `no-store`; a paused or unset destination returns HTTP 503.

## Repository layout

```
src/DonationService/           ASP.NET Core service
src/DonationJournal/           ASF plugin
tests/DonationJournalChecks/   deterministic receipt filtering checks
scripts/fetch-asf.sh           download and verify pinned ASF release (Linux)
scripts/fetch-asf.ps1          equivalent bootstrap (PowerShell 7)
deploy/                        example configuration, not production settings
UPSTREAM.md                    dependency pin and provenance
```

## Build and local checks

Install the .NET 10 SDK. The service does not need ASF to compile. To build the plugin and its checks, obtain the matching ASF release first; the project files reference assemblies in `runtime/asf/` rather than vendoring upstream binaries or source.

Linux/macOS (Bash, curl, unzip, sha256sum or shasum):

```bash
dotnet build src/DonationService/DonationService.csproj -c Release
bash scripts/fetch-asf.sh
dotnet build src/DonationJournal/DonationJournal.csproj -c Release
dotnet run --project tests/DonationJournalChecks/DonationJournalChecks.csproj -c Release
```

Windows (PowerShell 7):

```powershell
dotnet build src/DonationService/DonationService.csproj -c Release
pwsh -File scripts/fetch-asf.ps1
dotnet build src/DonationJournal/DonationJournal.csproj -c Release
dotnet run --project tests/DonationJournalChecks/DonationJournalChecks.csproj -c Release
```

ASF's archive is pinned by release and an observed SHA-256 (see [UPSTREAM.md](UPSTREAM.md)); the helper refuses mismatches and an existing nonempty installation. Building or running these checks does not require a Steam or Telegram login. No live trades are part of the checks.

## Configure and run

1. Provision a dedicated recipient account through Steam in accordance with Steam's rules. Use the official ASF configuration documentation for the pinned release. Keep ASF's IPC disabled unless needed; do not expose it publicly. Never use a personal account's credentials in examples or commit configuration files.
2. Configure the bot for **incoming donations only**. The archived original setup documented `TradingPreferences=1` (AcceptDonations), `BotBehaviour=2` (RejectInvalidTrades), `FarmingPreferences=1` (farming paused), `SendTradePeriod=0`, an empty `SteamUserPermissions` and `SteamOwnerID=0`. Review these against the pinned ASF version before enabling it; privileged permissions can change the trade policy. Do not configure the receiver to give items.
3. Build the plugin and place its `DonationJournal.dll` into ASF's `plugins/` directory. Set `DONATIONS_JOURNAL_PATH` in the ASF process to the absolute path of a writable, private shared journal, e.g. `/srv/steam-donations/data/donations.jsonl`. Do not start multiple instances against the same state/journal.
4. Create a dedicated Telegram bot using BotFather and open its private chat. Get your own numerical Telegram user/chat ID. Configure the service using environment variables or a private, untracked `src/DonationService/appsettings.Local.json` created from [the example](deploy/appsettings.Local.example.json). For example on Linux, provide the secret through a secret manager or interactive environment configuration, not a command-line argument:

```text
Donation__TelegramToken=<private bot token>
Donation__AdminUserId=<your numeric Telegram user ID>
Donation__AdminChatId=<same ID, private chat>
Donation__JournalPath=/srv/steam-donations/data/donations.jsonl
Donation__StatePath=/srv/steam-donations/data/service-state.json
ASPNETCORE_URLS=http://127.0.0.1:5088
```

5. Run the service with the above environment (`dotnet run --project src/DonationService/DonationService.csproj`). Start ASF separately using its official instructions. Verify `GET /health` locally; it reports process availability, not Telegram/Steam health. Keep the HTTP service on loopback and use your own HTTPS reverse proxy for the public `/donate` endpoint. See [example Nginx configuration](deploy/nginx.conf.example).
6. In the administrator's private bot chat, use `/setlink` with the recipient's own standard Steam Trade Offer URL. Do not disclose the real trade URL in the repository.

### Telegram commands

| Command | Purpose |
|---|---|
| `/setlink URL` | Validate and store a standard Steam Trade Offer URL; enable redirect |
| `/link` | Show current destination and redirect state |
| `/pause` | Disable public redirect, not the ASF process |
| `/resume` | Enable redirect if a destination exists |
| `/status` | Show redirect state, not account health |

Commands are accepted only from the configured private chat/user. Stale, forwarded or via-bot messages are ignored. The service validates the URL's format, not its ownership or current account status.

## Design and operational limitations

- A receipt represents ASF's acceptance; it does not prove inventory settlement. Verify holds and final trade state in Steam.
- Persistence uses a local JSONL journal and atomically replaced JSON state. Notification deduplication is by bot name + trade offer ID. A crash after sending but before persisting can cause a repeated notification; this is not exactly-once delivery.
- A state file lock prevents concurrent service instances. Corrupt state fails startup rather than silently resetting. Journal rotation and multi-instance storage are not implemented. Events lost before journal write are not automatically reconstructed.
- The public redirect is not a payment processor, and `/pause` does not cancel already submitted offers or stop ASF.
- Do not log bot tokens, Steam credentials, trade URLs, production journals or customer data. Back up private operational data separately. Never publish account database files, authenticators, cookies, API keys or login scripts.

## Verification status

Original application and receipt-check code preserved from the owner's local project archive, with new public-facing setup documentation and examples. Two service containers were observed running on the owner's VPS on 24 December 2026; live Steam trades and Telegram delivery were not tested for this publication. The included checks are source-level artifacts, not a claim of a freshly passing build.

## Third-party software

ArchiSteamFarm is a separate upstream project (Apache-2.0). Its binaries and source are intentionally not committed; retrieve the pinned release via the setup helpers. See [UPSTREAM.md](UPSTREAM.md) and the [upstream project](https://github.com/JustArchiNET/ArchiSteamFarm).

## License and use

Original project code and documentation are released under the [MIT License](LICENSE). Anyone may use, modify, redistribute, sublicense, or sell this software, including in commercial or closed-source projects. Retain the copyright notice (including the author's GitHub URL) and MIT permission notice in copies or substantial portions of the software.

**Original project author:** [lowcase-code](https://github.com/lowcase-code). A credit in your README or credits page is appreciated.

The MIT grant applies only to original project material that lowcase-code has the right to license. Third-party software, including ArchiSteamFarm (Apache-2.0), remains subject to its own license. See [UPSTREAM.md](UPSTREAM.md). This license does not grant rights to third-party services, trademarks, account data, or Steam items.
