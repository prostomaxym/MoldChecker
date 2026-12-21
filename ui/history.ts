// Only use the links from a user-selected clipboard fragment. Its HTML never
// enters the document and unrelated page content is not sent to the server.
export function runLinks(html: string, text: string) {
  const links = new Set<string>()
  function accept(value: string) {
    try {
      const url = new URL(value, "https://raider.io")
      if (!/^https?:$/.test(url.protocol) || !/(^|\.)(raider\.io|raiderio\.com)$/.test(url.hostname)) return
      const match = url.pathname.match(/^\/mythic-plus-runs\/(season-[a-z0-9-]+)\/([1-9]\d*)(?:-|\/|$)/)
      if (match) links.add("https://raider.io/mythic-plus-runs/" + match[1] + "/" + match[2])
    } catch { /* Ignore unrelated links. */ }
  }
  for (const m of html.matchAll(/\bhref\s*=\s*["']([^"']+)["']/gi)) accept(m[1])
  for (const m of text.matchAll(/https?:\/\/[^\s"'<>]+/gi)) accept(m[0])
  return [...links]
}

export function legacyExport(text: string) {
  const [header, profile, ...runs] = text.trim().split(/\s+/)
  if (!["MoldChecker/runs", "MoldChecker/2.9"].includes(header) ||
      !profile || !runs.length || !runs.every(r => /^#[1-9]\d*$/.test(r))) return
  return { profile, runs:[...new Set(runs)] }
}

// Only standalone character URLs identify report owners. The URLs inside
// findings belong to teammates and must never start additional scans.
export function reportImport(text: string) {
  const owners = text.trim().split(/\r?\n/).filter(line =>
    /^https:\/\/(?:raider\.io|raiderio\.com)\/characters\/[^\s]+$/i.test(line))
  if (owners.length !== 1) return
  const runs = runLinks("", text)
  if (runs.length) return { profile: owners[0], runs }
}

// A locally saved dungeon response or a user-selected HAR. Never forward
// request URLs, headers, cookies, response bodies or reported guild names.
export function dungeonExport(text: string) {
  const data = JSON.parse(text)
  const links = new Set<string>()
  const characters = new Set<string>()
  function add(body: unknown, fallback: string | null) {
    if (!body || typeof body !== "object" || !("runs" in body) || !Array.isArray(body.runs)) return
    for (const row of body.runs) {
      const summary = row?.summary
      const id = String(summary?.keystone_run_id)
      const season = summary?.season ?? fallback
      if (!/^[1-9]\d*$/.test(id) || !Number.isSafeInteger(Number(id)) ||
          typeof season !== "string" || !/^season-[a-z0-9-]{1,60}$/.test(season)) continue
      links.add(`https://raider.io/mythic-plus-runs/${season}/${id}`)
      if (links.size > 4000) throw Error("Too many runs")
    }
  }
  if (!Array.isArray(data?.log?.entries)) add(data, null)
  else for (const entry of data.log.entries) {
    const address = entry?.request?.url
    if (typeof address !== "string" || !URL.canParse(address)) continue
    const url = new URL(address)
    if (url.protocol !== "https:" || !/^(?:www\.)?(?:raider\.io|raiderio\.com)$/.test(url.host) ||
        url.pathname !== "/api/characters/mythic-plus-runs" || entry.response?.status !== 200) continue
    const content = entry.response.content
    if (typeof content?.text !== "string" || !content.text) continue
    const character = url.searchParams.get("characterId")
    if (character) characters.add(character)
    if (characters.size > 1) throw Error("Multiple characters")
    const json = content.encoding === "base64"
      ? new TextDecoder().decode(Uint8Array.from(atob(content.text), c => c.charCodeAt(0)))
      : content.text
    add(JSON.parse(json), url.searchParams.get("season"))
  }
  return [...links]
}
