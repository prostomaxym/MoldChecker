export type Player = { key: string; name: string; region: string; realm: string; url: string }
export type State = "missing" | "anonymous" | "failed" | "pending" | "ok"
export type HistoryRun = {
  ref: { url: string } | null
  level: number
  completedAt: string | null
  clearTimeMs: number | null
  timed: boolean | null
  verified: boolean
  matched: boolean
}
export type DungeonHistory = {
  dungeon: { zoneId: number; name: string; total: number; timed: number | null }
  runs: HistoryRun[]
  checked: number
  matched: number
  reviewFailed: boolean
}
export type Finding = {
  player: Player | null
  guild: string | null
  state: State
  match: boolean
  runs: { ref: { url: string }; dungeon: string; level: number }[]
}
export type Report = {
  target: Player
  date: string
  partial: boolean
  profileState: State
  guild: string | null
  source: string
  seasons: string[]
  currentSeason?: string | null
  seasonTotal?: number | null
  verifiedIds?: number[] | null
  historyIds?: number[] | null
  fullHistory?: boolean | null
  historyWarning?: string | null
  dungeons?: DungeonHistory[] | null
  discovered: number
  checked: number
  excluded: number
  failedRuns: number
  unchecked: number
  matchedRuns: number
  matchedPlayers: number
  findings: Finding[]
}
export type Job = {
  id: string
  targets: Player[]
  index: number
  percent: number
  message: string
  stopping: boolean
  state: "queued" | "running" | "done" | "stopped" | "error"
  revision: number
}
export type Batch = { id: string; reports: Report[] }
export type Library = { last: Batch | null; partial: Batch | null; archive: Report[]; seen?: string }
export type Section = "last" | "archive" | "partial"
export const empty: Library = { last: null, partial: null, archive: [] }

function retainReviews(report: Report, archive: Report[]): Report {
  if (report.fullHistory === false || !report.currentSeason || !report.dungeons?.length) return report
  const earlier = archive.find(old => old.target.key === report.target.key && old.currentSeason === report.currentSeason)
  if (!earlier?.dungeons?.length) return report
  const stamp = (r: HistoryRun) => [Math.floor(Date.parse(r.completedAt!) / 1000),r.level,r.clearTimeMs].join("|")
  const dungeons = report.dungeons.map(d => {
    const previous = earlier.dungeons!.find(p => p.dungeon.zoneId === d.dungeon.zoneId)
    if (!previous) return d
    const keys = new Set(d.runs.map(stamp))
    const older = previous.runs.filter(r => !r.ref && r.completedAt && !keys.has(stamp(r)))
    if (!older.length) return d
    const runs = [...d.runs, ...older].sort((a,b) =>
      (b.completedAt ? Date.parse(b.completedAt) : 0) - (a.completedAt ? Date.parse(a.completedAt) : 0))
    return { ...d, runs }
  })
  return { ...report, dungeons }
}

export function save(lib: Library, batch: Batch): Library {
  if (batch.id === lib.seen) return lib
  const next = { ...lib, seen: batch.id }
  const merged = batch.reports.map(r => retainReviews(r, lib.archive))
  const reports = merged.filter(r => !r.partial)
  if (reports.length) next.last = { id: batch.id, reports }
  for (const report of merged) {
    if (report.partial) next.partial = { id: batch.id, reports: [report] }
    else if (report.profileState === "ok" || report.checked > 0)
      next.archive = [report, ...next.archive.filter(r => r.target.key !== report.target.key)].slice(0, 250)
  }
  return next
}

export const labels = {
  missing: "Профіль приховано або не знайдено",
  anonymous: "Анонімний гравець",
  failed: "Помилка запиту",
  pending: "Не перевірено",
  ok: "Без гільдії"
}
export const ratio = (r: Report) => r.checked ? 100 * r.matchedRuns / r.checked : -1
export const percent = (r: Report) => r.checked ? ratio(r).toFixed(1).replace(".", ",") + "%" : "—"
export const count = (r: Report, s: State) => r.findings.filter(f => f.state === s).length
export const date = (r: Report) => new Date(r.date).toLocaleString("uk-UA", {dateStyle:"short",timeStyle:"short"})
export const season = (r: Report) => r.seasons.join(", ") || "невідомий"
// Keep source details on older reports without rewriting the user's archive.
export const reportSource = (r: Report) => r.source.replace("Повна історія · режим 2.9", "Повна історія · Raider.IO")
export const runDate = (r: HistoryRun) => r.completedAt
  ? new Date(r.completedAt).toLocaleString("uk-UA", {dateStyle:"short", timeStyle:"short"}) : "—"
export function duration(ms: number | null) {
  if (ms == null) return "—"
  return Math.floor(ms / 60000) + ":" + String(Math.floor(ms / 1000) % 60).padStart(2, "0")
}
export const rosterStatus = (run: HistoryRun) => run.matched ? "Є кирилиця" :
  run.verified ? "Склад перевірено" : run.ref ? "Склад не підтверджено" : "Склад недоступний"

export function dungeonTotals(rows: DungeonHistory[]) {
  return {
    total: rows.reduce((sum, d) => sum + d.dungeon.total, 0),
    timed: rows.every(d => d.dungeon.timed != null)
      ? rows.reduce((sum, d) => sum + (d.dungeon.timed ?? 0), 0) : null,
    checked: rows.reduce((sum, d) => sum + d.checked, 0),
    matched: rows.reduce((sum, d) => sum + d.matched, 0),
    listed: rows.reduce((sum, d) => sum + d.runs.length, 0)
  }
}

export function coverage(r: Report) {
  if (r.seasonTotal == null || !r.verifiedIds)
    return "Охоплення сезону невідоме. Результат стосується лише перевірених забігів."
  const total = r.seasonTotal
  const verified = r.verifiedIds.length
  return `Поточний сезон ${r.currentSeason ?? ""} · перевірено ${verified} із ${total} забігів.` +
    (verified < total ? ` Без перевірки складу — ${total - verified}.` :
      verified > total ? " Лічильники Raider.IO ще не узгоджені зі списком забігів." : "")
}
export const summary = (r: Report) => [
  coverage(r),
  ...(r.historyWarning ? [r.historyWarning] : []),
  `Забігів з ID — ${r.discovered} · Перевірено складів — ${r.checked} · Без персонажа — ${r.excluded}`,
  `Помилки запитів складу — ${r.failedRuns} · Не опрацьовано ID — ${r.unchecked}`,
  `Анонімні — ${count(r,"anonymous")} · Приховані або відсутні — ${count(r,"missing")} · Помилки профілів — ${count(r,"failed")} · Не перевірено гільдій — ${count(r,"pending")}`
]

function historyLines(rows: DungeonHistory[]) {
  if (!rows.length) return []
  const totals = dungeonTotals(rows)
  return [
    `Підземелля поточного сезону · усього ${totals.total} · вчасно ${totals.timed ?? "—"} · у списку ${totals.listed} · перевірено ${totals.checked} · з кирилицею ${totals.matched}`,
    ...rows.flatMap(d => [
      `${d.dungeon.name} · усього ${d.dungeon.total} · вчасно ${d.dungeon.timed ?? "—"} · у списку ${d.runs.length} · перевірено ${d.checked} · з кирилицею ${d.matched}`,
      ...d.runs.map(run => `  ${runDate(run)} · +${run.level} · ${duration(run.clearTimeMs)} · ${rosterStatus(run)} ${run.ref?.url ?? ""}`.trimEnd())
    ])
  ]
}

export function plain(reports: Report[]) {
  return reports.map(r => [
    `${r.target.name} (${r.target.realm}, ${r.target.region}) · ${r.guild || labels[r.profileState]}`,
    r.target.url,
    `${date(r)} · ${r.partial ? "Перервано · " : ""}${reportSource(r)} · Сезон — ${season(r)}`,
    ...summary(r),
    `З кирилицею — ${r.matchedPlayers} гравців · ${r.matchedRuns}/${r.checked} забігів у перевіреній вибірці (${percent(r)})`,
    ...r.findings.map(f => [
      f.match ? "Кирилиця" : "Неповні дані", f.player && `${f.player.name} (${f.player.realm}) ${f.player.url}`,
      f.guild || labels[f.state], ...f.runs.map(run => `+${run.level} ${run.dungeon} ${run.ref.url}`)
    ].filter(Boolean).join(" · ")),
    ...historyLines(r.dungeons ?? [])
  ].join("\n")).join("\n\n")
}

export function dungeonCsv(reports: Report[]) {
  const rows = [["Персонаж","Сервер","Регіон","Сезон","Підземелля","Усього","Вчасно","У списку","Перевірено","З кирилицею"]]
  for (const r of reports) {
    if (!r.dungeons?.length) continue
    const identity = [r.target.name, r.target.realm, r.target.region, r.currentSeason ?? ""]
    for (const d of r.dungeons) rows.push([...identity, d.dungeon.name,
      ...[d.dungeon.total, d.dungeon.timed ?? "", d.runs.length, d.checked, d.matched].map(String)])
    const t = dungeonTotals(r.dungeons)
    rows.push([...identity, "Разом", ...[t.total,t.timed ?? "",t.listed,t.checked,t.matched].map(String)])
  }
  return encodeCsv(rows)
}

export function csv(reports: Report[]) {
  const rows = [
    ["Персонаж","Регіон","Сервер","Гільдія","Джерело","Сезон","Знайдено","Перевірено","Без персонажа",
      "Помилки складу","Не перевірено","Гравців з кирилицею","Забігів з кирилицею","% вибірки","Анонімні",
      "Приховані або відсутні","Помилки профілів","Не перевірено гільдій","Дата","Посилання","Охоплення сезону"],
    ...reports.map(r => [r.target.name,r.target.region,r.target.realm,r.guild || labels[r.profileState],
      reportSource(r),season(r),r.discovered,r.checked,r.excluded,r.failedRuns,r.unchecked,r.matchedPlayers,
      r.matchedRuns,percent(r),count(r,"anonymous"),count(r,"missing"),count(r,"failed"),count(r,"pending"),
      date(r),r.target.url,coverage(r)])
  ]
  return encodeCsv(rows)
}

function encodeCsv(rows: (string | number)[][]) {
  return "\uFEFF" + rows.map(row => row.map(v => '"' + String(v)
    .replace(/^(?=\s*[=+@-])/, "'").replaceAll('"','""') + '"').join(";")).join("\r\n")
}

export function download(value: string, ext: "txt" | "csv") {
  const a = document.createElement("a")
  a.href = URL.createObjectURL(new Blob([value], { type: "text/" + ext + ";charset=utf-8" }))
  a.download = "MoldChecker." + ext
  a.click()
  setTimeout(() => URL.revokeObjectURL(a.href), 1000)
}
