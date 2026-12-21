# MoldChecker architecture

Start with the [repository instructions](../../AGENTS.md). See [Verification](verification.md) for regression checks.

## Trace a scan

| Stage | Code | Responsibilities |
| --- | --- | --- |
| Inputs | [main.tsx](../../ui/main.tsx), [history.ts](../../ui/history.ts) | Select a mode, parse pasted links or local exports, start or stop a job |
| Transport | [api.ts](../../ui/api.ts), [preload.cjs](../../desktop/preload.cjs), [main.cjs](../../desktop/main.cjs) | Share one client interface between browser HTTP and desktop IPC |
| Request and job | [Program.cs](../../server/Program.cs), [Models.cs](../../server/Models.cs), [Queue.cs](../../server/Queue.cs) | Validate links, assign a session, enqueue work and publish progress |
| Discovery | [Raider.cs](../../server/Raider.cs), [Scanner.cs](../../server/Scanner.cs) | Resolve characters, discover runs, check rosters and look up current guilds |
| Results | [SeasonHistory.cs](../../server/SeasonHistory.cs), [model.ts](../../ui/model.ts), [Reports.tsx](../../ui/Reports.tsx) | Merge dungeon timelines, calculate coverage, render and export reports |
| Persistence | [Storage.cs](../../server/Storage.cs), [api.ts](../../ui/api.ts) | Cache lookups in SQLite and save reports in the appropriate client store |

## Discovery and counting

- `POST /api/scans` accepts `profiles`, `runs`, optional `previous` and `fullHistory`. Omission of `fullHistory` selects full history. Preserve an explicit `false` through both clients and the job queue.
- Full mode requests scored runs per active dungeon using the website's undocumented history route. A missing character ID, unavailable listing or short result can leave gaps. Show the warning and the verified coverage.
- Limited mode uses the public profile sample and explicit imports. Both modes retain same-season history for future full scans. `verifiedIds` describes this scan. `historyIds` can include previously verified IDs.
- Deduplicate runs by season and ID. Verify membership by stable character ID when available, otherwise by normalized region, realm and name. Exclude the target. Keep same-name characters on other realms distinct.
- Season counts include untimed completions. A review entry without a run ID can populate the timeline but cannot verify a roster. Two matching teammates in one run add two players and one matching run. With no checked runs, display an unavailable percentage.

## State and boundaries

- The queue allows one active job per owner. SignalR sends progress on `/progress`. The UI also polls `GET /api/status` and uses the job ID and revision to handle reconnects. The completed batch comes from `GET /api/scans/{id}`.
- A graceful stop finishes the current character. An immediate stop propagates cancellation through queue work, rate-limit waits and HTTP calls. Save the interrupted character separately from completed reports.
- Desktop starts the backend on a random loopback port. The main process holds the bearer token. Expose narrow commands through preload and keep the renderer sandboxed. Desktop reports live in the user's SQLite database.
- Web jobs and progress are scoped to a session cookie. The web archive lives in browser IndexedDB. The backend shares roster and guild caches across jobs. Successful guild lookups expire after six hours.
- Imports are parsed locally. Send only the intended profile and run identifiers to the scanner. Preserve old clipboard formats and missing optional fields in archived records. Keep the last batch, partial report and 250-character archive independently deletable.
