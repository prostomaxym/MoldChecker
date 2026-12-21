import { HubConnectionBuilder } from "@microsoft/signalr"
import { get, update } from "idb-keyval"
import { empty, save, type Batch, type Job, type Library, type Section } from "./model"

interface Bridge {
  status(): Promise<{ job: Job | null }>
  start(profiles: string, runs: string, fullHistory?: boolean): Promise<Job>
  stop(id: string, now: boolean): Promise<Job>
  result(id: string): Promise<Batch>
  subscribe(listener: (job: Job) => void): () => void
  read(): Promise<Library>
  remove(section: Section, key?: string): Promise<void>
  paste(): Promise<string>
  copy(text: string): Promise<void>
  compact(state: boolean): void
}

declare global {
  interface Window { desktop?: Bridge }
}

async function request<T>(url: string, body?: unknown): Promise<T> {
  const response = await fetch("/api/" + url, body === undefined ? {} : {
    method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body)
  })
  if (!response.ok) throw new Error(String(response.status))
  return response.json()
}

export const api: Bridge = window.desktop ?? {
  status: () => request("status"),
  start: async (profiles, runs, fullHistory = true) => {
    const library = await get<Library>("library").catch(() => undefined)
    return request<Job>("scans", { profiles, runs, fullHistory, previous: savedRuns(profiles, library ?? empty, runs) })
  },
  stop: (id, now) => request(`scans/${id}/stop?now=${now}`, {}),
  result: id => request("scans/" + id),
  subscribe: listener => {
    const hub = new HubConnectionBuilder().withUrl("/progress").withAutomaticReconnect().build()
    hub.on("progress", listener)
    void hub.start().catch(() => {}) // Snapshot polling continues if SignalR is unavailable.
    return () => { void hub.stop() }
  },
  read: async () => await get<Library>("library") ?? empty,
  remove: (section, key) => update<Library>("library", (lib = empty) => ({
    ...lib, [section]: section === "archive" ? lib.archive.filter(r => key && r.target.key !== key) : null
  })),
  paste: () => navigator.clipboard.readText(),
  copy: text => navigator.clipboard.writeText(text),
  compact: () => {}
}

// Send only IDs for the selected characters. The server rechecks roster
// membership and ignores the IDs after a season change.
export function savedRuns(profiles: string, library: Library, runs = "") {
  const selected = new Set<string>()
  for (const value of profiles.trim().split(/[\s,]+/)) {
    try {
      const parts = new URL(value).pathname.split("/").slice(2, 5)
      selected.add(parts.map(p => decodeURIComponent(p).normalize().toLowerCase().replaceAll(" ", "-")).join("|"))
    } catch { /* Server-side validation reports invalid URLs. */ }
  }
  const previous: Record<string,{season:string; ids:number[]}> = {}
  let bytes = new TextEncoder().encode(JSON.stringify({ profiles, runs })).length
  for (const r of library.archive) {
    const ids = r.historyIds ?? r.verifiedIds
    if (!selected.has(r.target.key) || !r.currentSeason || !ids?.length) continue
    const saved = { season:r.currentSeason, ids:ids.slice(-4000) }
    bytes += new TextEncoder().encode(JSON.stringify({ [r.target.key]:saved })).length
    if (bytes > 200_000) break
    previous[r.target.key] = saved
  }
  return previous
}

export async function collect(job: Job) {
  const batch = await api.result(job.id)
  if (!window.desktop) await update<Library>("library", (lib = empty) => save(lib, batch))
  return { lib: await api.read(), batch }
}
