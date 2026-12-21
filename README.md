# MoldChecker

[![Build status](https://github.com/prostomaxym/MoldChecker/actions/workflows/build.yml/badge.svg)](https://github.com/prostomaxym/MoldChecker/actions/workflows/build.yml)

MoldChecker checks Mythic+ teammates for Cyrillic characters in their names or current guilds. The Windows x64 app and the web client share a Ukrainian interface and report format.

Contributors and coding assistants can start with the [repository instructions](AGENTS.md), [architecture guide](docs/ai/architecture.md) and [verification guide](docs/ai/verification.md).

## Run a check

1. Open **Сканер** and paste one Raider.IO character URL per line. **Вставити з буфера** appends the clipboard contents. Both `raider.io` and `raiderio.com` links work.
2. Leave **Повна історія** selected to check each dungeon for the current season, or choose **Обмежена історія** for the quicker public API sample. Both modes accept optional run URLs under **Додаткові забіги**. A single profile accepts up to 4,000 imported runs. A batch accepts up to 250 distinct profiles and 250 manual runs.
3. Choose **Почати сканування**. The compact view keeps progress visible. **Стоп після поточного** finishes the active character. **Зупинити зараз** cancels the current work and saves its partial report under **Звіти → Перерваний**.
4. Open **Звіти** to copy or download a TXT report. **Архів** keeps the latest completed check per character for up to 250 characters. Search, sort, open details or export the filtered table as semicolon-delimited UTF-8 CSV. Deleting the last report and removing archive entries are independent.

### Coverage

Both modes use the [Raider.IO Developer API](https://raider.io/api) for character profiles, run details and current guilds. Season and run ID together identify a run. Only verified rosters enter the denominator. Multiple matches in a run count once. A name can match even if the guild could not be checked.

### Season history from a character URL

The scanner sums all current-season dungeon counts from Raider.IO, including untimed completions. **Усього** is the total and **Вчасно** is the timed subset. Select a dungeon to expand the available run dates, levels, times and roster links. **Підземелля CSV** exports the dungeon rows and season sum.

**Повна історія** is selected on launch. The scanner resolves the character ID from a matching profile roster, then requests scored runs for each active dungeon across all roles and weeks using the original 2.9 script's `/api/characters/mythic-plus-runs` route. This website route is outside the published developer API. Use it only where permitted by Raider.IO. It may change or become unavailable. If discovery fails or returns fewer IDs than expected, the report displays a warning and the scanner checks the IDs it could obtain.

**Обмежена історія** uses only published endpoints. It combines recent, best, alternate, highest-level and weekly high runs with explicit imports. Archived IDs remain available for later full scans and are excluded from limited checks. To select this mode through `POST /api/scans`, set `"fullHistory": false`. Omitting the field selects full history.

For dungeons with incomplete lists, the published run review can add up to 12 recent entries without roster IDs. **У списку** counts distinct entries. **Перевірено** counts confirmed rosters. **З кирилицею** counts matches from those rosters. Compare coverage with the season total before interpreting a zero. Removing an archive entry clears that character's saved history. Names and guilds can change. Successful guild lookups expire after six hours.

### Import dungeon history

Choose **Імпорт історії → Вибрати файл** or paste a single-character MoldChecker TXT report into **Персонажі**. The app reads the profile and distinct run links. It checks rosters and current guilds again when you start the scan. After a completed check, the same character URL reuses the verified IDs for that season on this device.

If you only have the character page, you can also supply a local browser export.

1. Paste one profile URL into **Персонажі**. Open that profile in Chrome or Edge. Open the Network panel with F12 and clear its request list.
2. Under **Mythic+ Progression**, select **All Runs** and **Entire Season**. Expand each dungeon and wait for its list of runs.
3. Save a sanitized HAR with response content. Keep this file private because even sanitized exports may contain unrelated browsing data. Choose it under **Імпорт історії**. Individual saved dungeon JSON responses with season and run IDs are also supported.
4. Check the number of additional runs and start scanning. Compare the verified counts against the season totals in the report. Unopened dungeons and missing response bodies can leave gaps.

The importer reads the selected file locally. Only profile and run links go to the scanner. It accepts up to 100 MB per file and 4,000 distinct imported runs per character.

### Recover earlier runs from the 2.9 userscript

1. Choose **Імпорт історії → Імпорт із кешу браузера** and copy the exporter. Save it as a separate script in the same userscript manager. Its source is in `ui/MoldChecker.user.js`.
2. Reload the character page in the browser profile and on the exact domain where you used 2.9. Click **Скопіювати для MoldChecker**. The exporter makes no network requests. It reads only `rio_runs_cache` and copies the current profile URL and matching run IDs.
3. Paste into **Персонажі** and start the scan. Version 2.9 stored IDs without seasons, so MoldChecker resolves them against the current season and verifies membership through run details. For older seasons use complete run links instead. A missing or evicted cache cannot be reconstructed from a screenshot.

## Build from source

Use .NET SDK `10.0.405`, Node.js `24.22.3` and pnpm `11.25.0`. From the repository root run the following commands.

```powershell
npm install --global pnpm@11.25.0
dotnet restore tests --locked-mode
pnpm install --frozen-lockfile
dotnet test tests --no-restore
pnpm test
pnpm build
```

The backend uses xUnit and a fake Raider.IO HTTP handler. The UI tests use Vitest and jsdom. The build runs TypeScript checks and Vite. No live profile is required for tests.

### Windows desktop

Run `pnpm desktop` to launch the app or `pnpm installer` to create `out/installer/MoldChecker-Setup-1.4.1.exe`. Use Windows x64 for these commands. The full NSIS installer includes Electron and the self-contained .NET backend. Local builds are unsigned. A packaged smoke test runs with the `--smoke-test` flag and a disposable user data directory.

The desktop process starts an authenticated API on a random loopback port. The SQLite database `scans.db` lives in Electron's per-user application data directory. Saved reports work offline. New scans require access to Raider.IO.

### Web

Run `pnpm web` and open [localhost on port 5000](http://localhost:5000). Rebuild with `pnpm build` after UI changes. For the combined Linux image use Docker.

```powershell
docker build -t moldchecker:web .
docker run --rm -p 127.0.0.1:8080:8080 moldchecker:web
```

Open [localhost on port 8080](http://localhost:8080). Jobs and SignalR progress belong to a browser session. Reload the page to reconnect to its current job. The web archive lives in IndexedDB for that browser origin. Clearing site data removes it. The server keeps a shared roster and guild cache and holds the latest job in memory for result retrieval. Use a single server instance.

### Offline Windows rebuild

On a connected Windows x64 build machine with the pinned tools, use PowerShell 7 and run `./scripts/New-OfflineKit.ps1` from a fresh checkout. It downloads the portable toolchain, builds the installer, and writes `offline-kit/` with a source snapshot, locks, local NuGet feed including runtime packs, pnpm store and metadata, Electron, NSIS and packaging tools.

Copy the entire kit to a short local path. In a new PowerShell session with networking disconnected, run the following command from the kit directory. Use a destination that does not exist.

```powershell
./Rebuild.ps1 -Destination C:\MoldBuild
```

The script verifies `SHA256SUMS`, unpacks the tools using Windows `tar.exe`, runs locked restores, tests and packaging, and writes the installer under `C:\MoldBuild\src\out\installer`. Verify a release on a clean Windows machine by installing offline, launching, scanning with connectivity, closing, disconnecting, reopening and viewing the saved report. The GitHub Actions workflow produces installer and Linux image artifacts without publishing or deploying them.
