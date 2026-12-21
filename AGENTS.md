# MoldChecker repository instructions

MoldChecker checks Mythic+ rosters for Cyrillic characters in teammate names and current guild names. The Windows desktop and web clients share one Ukrainian interface. A match describes the text in those fields. It does not establish a player's nationality.

## Start here

1. Read [README.md](README.md) for setup, scan modes and imports. Check `git status --short` and review existing staged and unstaged work before editing.
2. Use the [architecture guide](docs/ai/architecture.md) to trace changes across the UI, API and storage. Use the [verification guide](docs/ai/verification.md) to select focused checks.
3. Keep changes scoped to the request. Preserve unrelated work, local reference files and existing user data. Put disposable output under `out/`.

## Project Structure

- `server/` holds the ASP.NET Core API, SignalR hub, scanner, HTTP client and EF Core SQLite storage.
- `desktop/` contains the Electron main process and sandboxed preload bridge.
- `ui/` contains the shared React and TypeScript app, styles, SVG landscape, imports and report utilities. Vite bundles fonts and icons from installed packages.
- `tests/*Tests.cs` contains xUnit backend tests and offline HTTP fixtures. Vitest tests live in `ui/*.test.tsx`.
- `scripts/` builds and verifies the offline kit. Packaging uses `electron-builder.yml`, `Dockerfile` and `.github/workflows/build.yml`.

## Behavior to preserve

- Keep the UI, help, progress messages and reports in Ukrainian. Use MoldChecker labels and keep older imports and saved reports readable.
- Start in full history mode. Keep limited mode independent of archived run IDs. Both modes accept explicit imports and show actual coverage.
- Verify the target on each roster. Count distinct players and distinct matching runs separately. Base percentages on checked rosters.
- Keep tests offline with synthetic fixtures. Never commit HAR captures, real reports, tokens, SQLite files or build caches. Use a disposable data directory for manual checks.
- Keep desktop credentials in the main process and isolate web jobs by browser session. Preserve cancellation, partial reports and archive behavior.

## Build, Test, and Development

Use the SDK in `global.json`, Node.js in `.node-version` and pnpm in `package.json`. From the repository root, restore with `dotnet restore tests --locked-mode` and `pnpm install --frozen-lockfile`. For application changes run `dotnet test tests --no-restore`, `pnpm test` and `pnpm build`. The repository defines no coverage target.

For documentation changes, run `git diff --check HEAD` after staging any new files to catch whitespace errors, and review the rendered Markdown.

## Coding Style

Follow the surrounding C# and TypeScript conventions. Keep the C# request and report records aligned with the TypeScript client and Electron bridge. Use descriptive Markdown headings and backticks for commands and paths. If adding a formatter or linter, include its configuration and document how to run it.

Keep setup and usage in `README.md`, shared contributor rules here, and technical details in `docs/ai/`. Keep assistant-specific entry points short so these guides stay consistent.

## Commits and Pull Requests

Use short, descriptive subjects such as `Document local setup`. In pull requests, summarize the change and how you verified it. Link the relevant issue when one exists and include screenshots for visible interface changes.
