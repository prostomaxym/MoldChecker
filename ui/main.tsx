import { useEffect, useRef, useState, type ReactNode } from "react"
import { createRoot } from "react-dom/client"
import {
  Archive as ArchiveIcon, ArrowRight, ChevronDown, CircleHelp, ClipboardPaste, FileChartColumn,
  History, Info, Link2, Maximize2, Minimize2, Play, ScanLine, Square, Users, X
} from "lucide-react"
import "@fontsource-variable/manrope"
import "./style.css"
import { api, collect } from "./api"
import { date, empty, percent, type Job, type Report, type Section } from "./model"
import { Archive, Details } from "./Reports"
import { Landscape } from "./Landscape"
import { dungeonExport, legacyExport, reportImport, runLinks } from "./history"
import exporter from "./MoldChecker.user.js?raw"

type Page = "scan" | Section
const active = (job: Job | null) => job?.state === "running" || job?.state === "queued"
const tokens = (s: string) => s.trim().split(/[\s,]+/).filter(Boolean)

function Modal({ close, title, children }: { close: () => void; title: string; children: ReactNode }) {
  const dialog = useRef<HTMLDialogElement>(null)
  useEffect(() => { dialog.current?.showModal() }, [])
  return <dialog ref={dialog} onCancel={close} onClick={e => { if (e.target === dialog.current) close() }}>
    <section><div className="row"><h2>{title}</h2><button title="Закрити" onClick={close}><X/></button></div>
      {children}
    </section>
  </dialog>
}

export function App() {
  const [page,setPage] = useState<Page>("scan")
  const [profiles,setProfiles] = useState("")
  const [runs,setRuns] = useState("")
  const [fullHistory,setFullHistory] = useState(true)
  const [manual,setManual] = useState(false)
  const [importHelp,setImportHelp] = useState(false)
  const [importError,setImportError] = useState("")
  const [reading,setReading] = useState(false)
  const fileInput = useRef<HTMLInputElement>(null)
  const [busy,setBusy] = useState(false)
  const [job,setJob] = useState<Job | null>(null)
  const [lib,setLib] = useState(empty)
  const [error,setError] = useState("")
  const [online,setOnline] = useState(false)
  const [detail,setDetail] = useState<Report>()
  const [help,setHelp] = useState(false)
  const [compact,setCompact] = useState(false)
  const current = useRef<Job | null>(null)
  const received = useRef("")
  const running = active(job)
  const count = tokens(profiles).length

  function resize(value: boolean) {
    setCompact(value)
    api.compact(value)
  }

  async function accept(next: Job, restore = false) {
    const prev = current.current
    if (prev?.id === next.id && prev.revision > next.revision) return
    current.current = next
    setJob(next)
    if (active(next) || received.current === next.id) return
    received.current = next.id
    try {
      const {lib, batch} = await collect(next)
      setLib(lib)
      if (!restore || active(prev)) {
        resize(false)
        if (batch.reports.length) setPage(batch.reports.some(r => r.partial) ? "partial" : "last")
        if (next.state !== "done") setError(next.message)
      }
    } catch {
      received.current = ""
      setError("Не вдалося отримати або зберегти звіт.")
    }
  }

  useEffect(() => {
    let unsubscribe: (() => void) | undefined
    let stopped = false
    async function refresh() {
      const previous = current.current
      try {
        const {job} = await api.status()
        if (stopped) return
        setOnline(true)
        unsubscribe ??= api.subscribe(next => { void accept(next) })
        if (previous === current.current && job) await accept(job, true)
        if (!job && active(previous)) {
          current.current = null
          setJob(null)
          resize(false)
          setError("Сеанс завершено. Запустіть сканування знову.")
        }
      } catch { setOnline(false) }
    }
    api.read().then(setLib).catch(() => setError("Сховище недоступне."))
    void refresh()
    const timer = setInterval(refresh, 3000)
    return () => { stopped = true; clearInterval(timer); unsubscribe?.() }
  }, [])

  async function start() {
    setError("")
    if (!count) { setError("Вставте хоча б одне посилання на персонажа."); return }
    setBusy(true)
    try { await accept(await api.start(profiles, runs, fullHistory)) }
    catch (e) {
      setError(String(e).includes("400")
        ? "Перевірте посилання Raider.IO. Для імпорту ID виберіть одного персонажа. Ліміт — 4 000 забігів для одного персонажа або 250 для групи."
        : "Не вдалося почати перевірку. Перевірте з’єднання або стан черги.")
    } finally { setBusy(false) }
  }

  async function stop(now: boolean) {
    if (!job) return
    try { await accept(await api.stop(job.id, now)) }
    catch { setError("Не вдалося зупинити сканування. Перевірте стан черги.") }
  }

  async function remove(section: Section, key?: string) {
    if (!confirm(section === "archive" && !key ? "Видалити весь архів?" : "Видалити цей запис?")) return
    try {
      await api.remove(section,key)
      setLib(await api.read())
    } catch { setError("Не вдалося видалити запис.") }
  }

  function importHistory(text: string) {
    const data = legacyExport(text) ?? reportImport(text)
    if (!data) return false
    if ((runs || (profiles.trim() && profiles.trim() !== data.profile)) &&
      !confirm("Замінити поточні посилання даними з файлу або буфера?")) return true
    setProfiles(data.profile)
    setRuns(data.runs.join("\n"))
    setManual(true)
    setError("")
    return true
  }

  async function readHistory(file: File) {
    setReading(true)
    setImportError("")
    try {
      if (file.size > 100 * 1024 * 1024) {
        setImportError("Файл завеликий. Виберіть файл до 100 МБ.")
        return
      }
      const text = await file.text()
      if (/\.txt$/i.test(file.name)) {
        if (!importHistory(text)) {
          setImportError("Потрібен TXT-звіт одного персонажа з посиланнями на забіги.")
          return
        }
      } else {
        if (count !== 1) {
          setImportError("Спочатку вставте посилання на одного персонажа в поле «Персонажі».")
          return
        }
        const links = dungeonExport(text)
        if (!links.length) {
          setImportError("Немає забігів з ID. Розгорніть підземелля під час запису й збережіть відповіді з вмістом.")
          return
        }
        setRuns(old => [...new Set([...tokens(old), ...links])].join("\n"))
        setError("")
      }
      setImportHelp(false)
    } catch {
      setImportError("Перевірте формат файлу. Виберіть історію одного персонажа до 4 000 забігів.")
    } finally { setReading(false) }
  }

  async function paste() {
    try {
      const text = await api.paste()
      if (importHistory(text)) return
      setProfiles(p => [p.trim(), text.trim()].filter(Boolean).join("\n"))
      setError("")
    } catch { setError("Буфер обміну недоступний. Вставте посилання за допомогою Ctrl+V.") }
  }

  const progress = job && <div className="progress">
    <div className="row">
      <h2>{job.targets[job.index].name} · {job.index + 1}/{job.targets.length}</h2>
      <button title={compact ? "Розгорнути" : "Згорнути"} onClick={() => resize(!compact)}>
        {compact ? <Maximize2/> : <Minimize2/>}
      </button>
    </div>
    <progress max={100 * job.targets.length} value={100 * job.index + job.percent}/>
    <small role="status">{job.message}{job.stopping && " · Зупиняємо"}</small>
  </div>
  if (compact && running) return <main className="compact">{progress}</main>

  function navigate(p: Page) {
    setError("")
    setPage(p)
  }
  const batch = page === "last" || page === "partial" ? lib[page] : null
  return <>
    <header><div className="shell row">
      <button className="brand" onClick={() => navigate("scan")}>
        <svg viewBox="0 0 40 44" fill="currentColor" aria-hidden="true">
          <path d="M20 1 38 8v18L20 43 2 26V8zm0 4L6 10.5v14L20 38l14-13.5v-14z" fillRule="evenodd"/>
          <path d="M9 24V12l11 8 11-8v12l-5 5V21l-6 5-6-5v8zM16 12l4-4 4 4-4 4z"/>
        </svg>
        <span>Mold<strong>Checker</strong></span>
      </button>
      <nav>
        <button className={page === "scan" ? "active" : ""} onClick={() => navigate("scan")}><ScanLine/>Сканер{running && <i/>}</button>
        <button className={batch || page === "last" || page === "partial" ? "active" : ""} onClick={() => navigate(lib.last ? "last" : lib.partial ? "partial" : "last")}><FileChartColumn/>Звіти</button>
        <button className={page === "archive" ? "active" : ""} onClick={() => navigate("archive")}><ArchiveIcon/>Архів</button>
      </nav>
      <div className="connection"><span><i className={online ? "" : "offline"}/>{online ? "Підключено" : "Немає зв’язку"}</span>
        <button title="Як це працює" onClick={() => setHelp(true)}><CircleHelp/></button>
      </div>
    </div></header>
    <main className="shell">
      {page === "scan" ? <>
        <div className="hero">
          <Landscape/>
          <div className="intro">
            <div className="eyebrow"><span/>RAIDER.IO <b>◆</b> MYTHIC+</div>
            <h1>Сканер кирилиці</h1>
            <p>Перевірте імена та назви гільдій учасників<br className="desktop"/> групи у забігах Mythic+.</p>
          </div>
        </div>
        <section className="panel scanner">
          {running && job ? <>
            {progress}
            <div className="queue">{job.targets.map((p,i) =>
              <div className="row" key={p.key}><span>{p.name} · {p.realm}</span>
                <small>{i < job.index ? "Завершено" : i === job.index && job.state === "running" ? "Перевірка" : "У черзі"}</small></div>)}
            </div>
            <div className="actions"><button className="outline" disabled={job.stopping} onClick={() => stop(false)}>Стоп після поточного</button>
              <button className="danger" onClick={() => stop(true)}><Square/>Зупинити зараз</button></div>
          </> : <>
            <div className="row wrap">
              <h2><Users/><label htmlFor="profiles">Персонажі</label><span className="badge">{count}</span></h2>
              <div className="actions">
                {!!profiles && <button onClick={() => { setProfiles(""); setRuns("") }}>Очистити</button>}
                <button className="outline" onClick={paste}><ClipboardPaste/>Вставити з буфера</button>
              </div>
            </div>
            <textarea id="profiles" spellCheck={false} value={profiles} onChange={e => setProfiles(e.target.value)}
              onPaste={e => { if (importHistory(e.clipboardData.getData("text/plain"))) e.preventDefault() }}
              placeholder={"Вставте посилання на профілі Raider.IO, кожне з нового рядка\nhttps://raider.io/characters/eu/silvermoon/Name"}/>
            <div className="row wrap">
              <button className="manual" aria-expanded={manual} onClick={() => setManual(!manual)}>
                <Link2/>Додаткові забіги {runs.trim() && `· ${tokens(runs).length}`}<ChevronDown/>
              </button>
              <button className="gold" onClick={() => { setImportError(""); setImportHelp(true) }}>Імпорт історії</button>
            </div>
            {manual && <>
              <textarea spellCheck={false} value={runs} onChange={e => setRuns(e.target.value)} aria-label="Посилання на забіги"
                onPaste={e => {
                  const text = e.clipboardData.getData("text/plain")
                  if (importHistory(text)) { e.preventDefault(); return }
                  const links = runLinks(e.clipboardData.getData("text/html"), text)
                  if (!links.length) return
                  e.preventDefault()
                  setRuns(old => [...new Set([...tokens(old), ...links])].join("\n"))
                }}
                placeholder="Вставте посилання або скопійовану таблицю забігів Raider.IO (Ctrl+V)"/>
              <div className="row wrap">
                <small>Номери забігів без зазначеного сезону перевіряються за поточний сезон.</small>
                {runs && <button onClick={() => setRuns("")}>Очистити забіги</button>}
              </div>
            </>}
            <div className="row bottom wrap">
              <div>
                <div className="historyMode" role="group" aria-label="Режим сканування">
                  <button aria-pressed={fullHistory} disabled={busy} onClick={() => setFullHistory(true)}>Повна історія</button>
                  <button aria-pressed={!fullHistory} disabled={busy} onClick={() => setFullHistory(false)}>Обмежена історія</button>
                </div>
                <button className="info" onClick={() => setHelp(true)}><Info/>
                  {fullHistory ? "Усі підземелля поточного сезону" : "Вибірка з публічного API · швидша перевірка"}
                </button>
              </div>
              <button className="primary" disabled={busy || !online} onClick={start}><Play fill="currentColor"/>Почати сканування</button>
            </div>
          </>}
        </section>
        {error && <p role="alert">{error}</p>}
        <section className="recent">
          <div className="row"><h2><History/>Останні перевірки</h2>
            <button className="gold" onClick={() => navigate("archive")}>Увесь архів<ArrowRight/></button></div>
          {!lib.archive.length ? <div className="empty"><FileChartColumn/>Тут з’являться результати ваших перевірок</div> :
            lib.archive.slice(0,4).map(r => <button key={r.target.key} className="row recentItem" onClick={() => setDetail(r)}>
              <span>{r.target.name} · {r.target.realm}</span><small>{date(r)}</small><strong>{percent(r)}</strong><ArrowRight/>
            </button>)}
        </section>
      </> : <section className="content">
        <h1>{page === "archive" ? "Архів" : "Звіти"}</h1>
        {error && <p role="alert">{error}</p>}
        {page === "archive" ? lib.archive.length ?
          <Archive archive={lib.archive} open={setDetail} remove={key => remove("archive", key)}/> :
          <div className="empty"><ArchiveIcon/>Архів поки що порожній</div>
          : <>
            <nav>
              <button className={page === "last" ? "active" : ""} onClick={() => navigate("last")}>Останній звіт</button>
              <button className={page === "partial" ? "active" : ""} onClick={() => navigate("partial")}>Перерваний</button>
            </nav>
            {batch ? <Details reports={batch.reports} remove={() => remove(page)}/> :
              <div className="empty"><FileChartColumn/>Звітів ще немає</div>}
          </>}
      </section>}
    </main>
    {detail && <Modal title="Деталі перевірки" close={() => setDetail(undefined)}><Details reports={[detail]}/></Modal>}
    {importHelp && <Modal title="Імпорт історії" close={() => { if (!reading) setImportHelp(false) }}>
      <p>Виберіть TXT-звіт MoldChecker для одного персонажа або додайте історію підземель до введеного профілю. Після запуску сканер перевірить склад кожної групи.</p>
      <input type="file" hidden ref={fileInput} accept=".txt,.har,.json" onChange={e => {
        const file = e.target.files?.[0]
        e.target.value = ""
        if (file) void readHistory(file)
      }}/>
      <button className="outline" disabled={reading} onClick={() => fileInput.current?.click()}>
        <FileChartColumn/>{reading ? "Читаємо файл…" : "Вибрати файл · TXT, HAR, JSON"}
      </button>
      {importError && <p role="alert">{importError}</p>}
      <details>
        <summary>Як зберегти історію підземель із профілю</summary>
        <p>1. Відкрийте профіль у Chrome або Edge. Натисніть F12, відкрийте Network і очистьте список запитів.</p>
        <p>2. У Mythic+ Progression виберіть All Runs і Entire Season. Розгорніть кожне підземелля та дочекайтеся списків забігів.</p>
        <p>3. Збережіть HAR із вмістом відповідей без конфіденційних даних. Також можна додавати окремі JSON-відповіді підземель.</p>
        <small>HAR може містити приватні дані. Нікому його не надсилайте. Файл обробляється на пристрої. Для перевірки передаються лише профіль і посилання на забіги.</small>
      </details>
      <details>
      <summary>Імпорт із кешу браузера</summary>
      <p>1. Скопіюйте код експорту. У менеджері користувацьких скриптів створіть новий скрипт, замініть його вміст і збережіть.</p>
      <button className="outline" onClick={async e => {
        const button = e.currentTarget
        try { await api.copy(exporter); button.textContent = "Скопійовано" }
        catch { button.textContent = "Буфер недоступний" }
      }}><ClipboardPaste/>Скопіювати код експорту</button>
      <p>2. Відкрийте профіль у тому самому браузері й на тому самому домені Raider.IO, де збережено забіги. Натисніть «Скопіювати для MoldChecker».</p>
      <p>3. Вставте дані в поле «Персонажі» та запустіть сканування. Експортер копіює лише адресу профілю та номери забігів з локального кешу.</p>
      </details>
    </Modal>}
    {help && <Modal title="Як працює сканер" close={() => setHelp(false)}>
      <p>Вставте посилання на персонажів із raider.io або raiderio.com. Повторні посилання об’єднуються. За потреби додайте забіги, у яких брав участь персонаж.</p>
      <p><strong>Повна історія</strong> охоплює всі залікові забіги в кожному підземеллі поточного сезону. Сканер отримує їх із сайту Raider.IO через недокументований API. Якщо список неповний, у звіті з’явиться попередження.</p>
      <p><strong>Обмежена історія</strong> використовує лише публічний API. Сканер перевіряє склади з вибірки профілю без забігів з архіву. Обидва режими перевіряють додані вручну забіги.</p>
      <p>Сканер шукає кирилицю в іменах інших учасників і назвах їхніх поточних гільдій. Відсоток враховує лише забіги з підтвердженим складом і персонажем. Кожен забіг рахується один раз.</p>
      <p>Архів зберігає останню перевірку кожного з 250 персонажів на цьому пристрої. Видалення звіту не змінює архів.</p>
    </Modal>}
  </>
}

const root = document.getElementById("root")
if (root) createRoot(root).render(<App/>)
