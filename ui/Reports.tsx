import { Fragment, useState } from "react"
import { ArrowDown, ArrowUp, ArrowUpDown, ChevronDown, Copy, Download, ExternalLink, FileText, Search, Trash2 } from "lucide-react"
import { api } from "./api"
import { count, csv, date, download, labels, percent, plain, ratio, reportSource, season, summary, type Report } from "./model"
import { dungeonCsv, dungeonTotals, duration, rosterStatus, runDate, type DungeonHistory } from "./model"

function DungeonTable({ rows }: { rows: DungeonHistory[] }) {
  const [expanded,setExpanded] = useState<number>()
  const totals = dungeonTotals(rows)
  return <section className="dungeons">
    <h3>Історія підземель за поточний сезон</h3>
    <small>Натисніть назву підземелля, щоб переглянути доступні забіги. У стовпці «З кирилицею» враховано лише підтверджені склади.</small>
    <div className="table">
      <table aria-label="Забіги за підземеллями">
        <thead><tr>
          <th>Підземелля</th><th>Усього</th><th>Вчасно</th><th>У списку</th><th>Перевірено</th><th>З кирилицею</th>
        </tr></thead>
        <tbody>{rows.map(({ dungeon:d, runs, checked, matched, reviewFailed }) => {
          const open = expanded === d.zoneId
          return <Fragment key={d.zoneId}>
            <tr>
              <td><button aria-expanded={open} onClick={() => setExpanded(open ? undefined : d.zoneId)}>
                <ChevronDown/>{d.name}
              </button></td>
              <td>{d.total}</td><td>{d.timed ?? "—"}</td><td>{runs.length}</td>
              <td>{checked}</td><td>{checked ? matched : "—"}</td>
            </tr>
            {open && <tr><td colSpan={6} className="timeline">
              {reviewFailed && <small className="warning">Додаткову історію підземелля не отримано.</small>}
              {d.total === 0 && !runs.length && <small>Цього сезону забігів немає.</small>}
              {runs.map((run,i) => <div className="event" key={i}>
                <span>{runDate(run)}</span>
                {run.ref ? <a href={run.ref.url} target="_blank" rel="noreferrer">+{run.level} <ExternalLink/></a> : <span>+{run.level}</span>}
                <span>{duration(run.clearTimeMs)}</span>
                <span>{run.timed == null ? "—" : run.timed ? "Вчасно" : "Поза часом"}</span>
                <span className={run.matched ? "gold" : ""}>{rosterStatus(run)}</span>
              </div>)}
              {runs.length < d.total && <small>Забігів без детальних даних — {d.total - runs.length}</small>}
            </td></tr>}
          </Fragment>
        })}</tbody>
        <tfoot><tr><th>Разом</th><td>{totals.total}</td><td>{totals.timed ?? "—"}</td><td>{totals.listed}</td>
          <td>{totals.checked}</td><td>{totals.checked ? totals.matched : "—"}</td>
        </tr></tfoot>
      </table>
    </div>
    {totals.checked < totals.total && <small>Без перевірки складу — {totals.total - totals.checked}. Відсоток розраховано лише для перевірених забігів.</small>}
  </section>
}

export function Details({ reports, remove }: { reports: Report[]; remove?: () => void }) {
  const [copied, setCopied] = useState("")
  async function copy() {
    try {
      await api.copy(plain(reports))
      setCopied("Скопійовано")
    } catch { setCopied("Буфер недоступний") }
    setTimeout(() => setCopied(""), 2000)
  }
  return <>
    <div className="actions">
      <button className="outline" onClick={copy}><Copy/>{copied || "Скопіювати"}</button>
      <button className="outline" onClick={() => download(plain(reports),"txt")}><Download/>TXT</button>
      {reports.some(r => r.dungeons?.length) && <button className="outline" onClick={() => download(dungeonCsv(reports),"csv")}><Download/>Підземелля CSV</button>}
      {remove && <button className="danger push" onClick={remove}><Trash2/>Видалити звіт</button>}
    </div>
    {reports.map(r => <article className="panel report" key={r.target.key}>
      <div className="row wrap">
        <h2><a href={r.target.url} rel="noreferrer" target="_blank">{r.target.name} <ExternalLink/></a> · {r.target.realm} ({r.target.region.toUpperCase()})</h2>
        <small>{date(r)}</small>
      </div>
      <p>{r.guild || labels[r.profileState]} · {reportSource(r)} · Сезон — {season(r)}</p>
      {r.partial && <p className="warning">Сканування перервано. Дані неповні.</p>}
      <div className="stats">
        {r.seasonTotal != null && <div><b>{r.seasonTotal}</b>Забігів за сезон</div>}
        <div><b>{r.matchedPlayers}</b>Гравців з кирилицею</div>
        <div><b>{r.matchedRuns} / {r.checked}</b>Забігів з кирилицею</div>
        <div><b>{percent(r)}</b>Частка у перевіреній вибірці</div>
      </div>
      {summary(r).map((line,i) => <small className={i === 0 || line === r.historyWarning ? "warning" : ""} key={line}>{line}</small>)}
      {r.unchecked > 0 && !r.currentSeason && r.source.includes("імпорт ID") &&
        <small className="warning">Не вдалося визначити сезон для імпортованих ID. Додайте повні посилання на забіги.</small>}
      {!!r.dungeons?.length && <DungeonTable rows={r.dungeons}/>}
      {r.findings.map((f,i) => <div className="finding row wrap" key={i}>
        <div>
          {f.match && <strong>Кирилиця · </strong>}
          {f.player && <a href={f.player.url} rel="noreferrer" target="_blank">{f.player.name} ({f.player.realm}) <ExternalLink/></a>}
          <small>{f.guild || labels[f.state]}</small>
        </div>
        <div className="tags">{f.runs.map(run =>
          <a className="tag" key={run.ref.url} href={run.ref.url} rel="noreferrer" target="_blank">+{run.level} {run.dungeon}</a>)}</div>
      </div>)}
    </article>)}
  </>
}

const columns = {
  "Персонаж": (r:Report) => r.target.name,
  "Гільдія": (r:Report) => r.guild || "",
  "За сезон": (r:Report) => r.seasonTotal ?? -1,
  "Гравців": (r:Report) => r.matchedPlayers,
  "З кирилицею": ratio,
  "Приховані": (r:Report) => count(r,"missing"),
  "Дата": (r:Report) => r.date
}
type Column = keyof typeof columns

export function Archive({ archive, open, remove }: {
  archive: Report[]; open: (r: Report) => void; remove: (key?: string) => void
}) {
  const [query,setQuery] = useState("")
  const [sort,setSort] = useState<Column>("Дата")
  const [direction,setDirection] = useState(-1)
  const rows = archive.filter(r => [r.target.name,r.target.realm,r.guild,r.target.region]
    .some(value => value?.toLowerCase().includes(query.trim().toLowerCase())))
    .sort((a,b) => {
      const x = columns[sort](a), y = columns[sort](b)
      return direction * (typeof x === "number" && typeof y === "number" ? x-y : String(x).localeCompare(String(y),"uk"))
    })
  return <>
    <div className="actions">
      <label className="search"><Search/><input type="search" placeholder="Персонаж, сервер або гільдія" value={query} onChange={e => setQuery(e.target.value)}/></label>
      <button className="outline" disabled={!rows.length} onClick={() => download(csv(rows),"csv")}><Download/>Експорт CSV</button>
      <button className="danger" onClick={() => remove()}><Trash2/>Очистити архів</button>
    </div>
    <div className="panel table">
      <table>
        <thead><tr>{(Object.keys(columns) as Column[]).map(key =>
          <th key={key}><button onClick={() => {
            setDirection(sort === key ? -direction : typeof columns[key](archive[0]) === "string" && key !== "Дата" ? 1 : -1)
            setSort(key)
          }}>{key}{sort !== key ? <ArrowUpDown/> : direction > 0 ? <ArrowUp/> : <ArrowDown/>}</button></th>)}
          <th>Дії</th></tr></thead>
        <tbody>{rows.map(r => <tr key={r.target.key}>
          <td><button onClick={() => open(r)}>{r.target.name}</button><small>{r.target.realm} · {r.target.region}</small></td>
          <td>{r.guild || labels[r.profileState]}</td><td>{r.seasonTotal ?? "—"}</td><td>{r.matchedPlayers}</td>
          <td>{r.matchedRuns}/{r.checked} · {percent(r)}</td><td>{count(r,"missing")}</td><td>{date(r)}</td>
          <td><div className="actions"><button title="Деталі" onClick={() => open(r)}><FileText/></button>
            <button title="Видалити запис" onClick={() => remove(r.target.key)}><Trash2/></button></div></td>
        </tr>)}</tbody>
      </table>
      {!rows.length && <p className="center">Нічого не знайдено</p>}
    </div>
  </>
}
