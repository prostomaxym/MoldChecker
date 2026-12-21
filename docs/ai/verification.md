# Verifying MoldChecker changes

Run commands from the repository root. Follow [Build from source](../../README.md#build-from-source) for pinned tools and locked restores. Use the [architecture guide](architecture.md) to find related components.

## Select focused checks

| Change | Command | What to check |
| --- | --- | --- |
| Discovery and coverage | `dotnet test tests --no-restore --filter FullyQualifiedName~GuildHistoryTests` | Default full mode, limited mode after full, failed listings, dungeon totals, imports and season changes |
| Identity, queue or HTTP | `dotnet test tests --no-restore --filter FullyQualifiedName~ScannerTests` | Namesakes, session isolation, cache expiry, cancellation and shared rate-limit pauses |
| Client or bridge | `pnpm exec vitest run ui/clients.test.tsx` | Mode selection, request payloads and progress recovery in both clients |
| Imports | `pnpm exec vitest run ui/history.test.tsx` | Duplicate links, invalid IDs, unrelated hosts and cache compatibility |
| Reports | `pnpm exec vitest run ui/reports.test.tsx` | Older records, denominator, exports, sorting and independent deletion |

For application changes, run the complete checks after focused tests.

```powershell
dotnet test tests --no-restore
pnpm test
pnpm build
```

The backend tests use fake HTTP handlers and disposable SQLite databases. Extend the fixtures for new response shapes. Keep live API calls and personal scan data out of routine tests.

## Desktop and web checks

- For Windows packaging, run `pnpm installer` and the hidden `--smoke-test` in [the build workflow](../../.github/workflows/build.yml). It uses disposable app data and checks startup, authentication, the preload bridge and shutdown.
- For web changes, follow [Web](../../README.md#web). Check the UI and `GET /api/status`. Use two separate browser sessions when testing job isolation.
- For release or toolchain changes, check [Offline Windows rebuild](../../README.md#offline-windows-rebuild). The kit has an explicit source list in [New-OfflineKit.ps1](../../scripts/New-OfflineKit.ps1). Update it if a build needs files outside the packaged paths.

## Documentation and ignore rules

Review rendered Markdown and resolve relative links from each document's directory. Stage only the files you changed, then run `git diff --check HEAD`. Review `git diff --cached` for unrelated or generated content before committing.

Use `git check-ignore -v --no-index -- <path>` to inspect a rule without creating files. An ignored path prints its matching rule. A normal source file such as `ui/MoldChecker.user.js` should produce no output and exit with status 1.
