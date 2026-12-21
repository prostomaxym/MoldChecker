// @vitest-environment jsdom
import { expect, it, vi } from "vitest"
import { dungeonExport, legacyExport, reportImport, runLinks } from "./history"
import exporter from "./MoldChecker.user.js?raw"

it("recovers the target and three distinct run links from four guild findings", () => {
  const profile = "https://raider.io/characters/eu/tarren-mill/Qbit"
  const prefix = "https://raider.io/mythic-plus-runs/season-mn-2/"
  const report = ["Qbit (tarren-mill, eu)", profile,
    "Кирилиця · https://raider.io/characters/eu/silvermoon/Pastelgirl · " + prefix + "17022521",
    "Кирилиця · https://raider.io/characters/eu/kazzak/Angelerio · " + prefix + "17022521",
    "Кирилиця · https://raider.io/characters/eu/kazzak/Eskaonlypma · " + prefix + "17687572",
    "Кирилиця · https://raider.io/characters/eu/kazzak/Eskabigd · " + prefix + "6366420",
    "  +16 · Є кирилиця " + prefix + "6366420"
  ].join("\r\n")
  expect(reportImport(report)).toEqual({profile,runs:[prefix+"17022521", prefix+"17687572", prefix+"6366420"]})
  expect(reportImport(profile)).toBeUndefined()
  expect(reportImport(report + "\nhttps://raider.io/characters/eu/kazzak/Other")).toBeUndefined()
})

it("combines saved dungeon responses, ignoring headers, unrelated hosts and invalid IDs", () => {
  const saved = (id: number) => JSON.stringify({runs:[{summary:{keystone_run_id:id}}, {summary:{keystone_run_id:-1}}]})
  const url = "https://raiderio.com/api/characters/mythic-plus-runs?season=season-test&characterId=10"
  const entry = (url:string, id:number, encoded = false) => ({
    request:{ url, headers:[{name:"unrelated", value:"discard"}] },
    response:{ status:200, content:encoded ? {encoding:"base64", text:btoa(saved(id))} : {text:saved(id)} }
  })
  const entries = [entry(url,1), entry(url,1), entry(url+"&dungeonId=2",2,true),
    entry(url.replace(".com",".com.example.org"),3), entry(url.replace("mythic-plus-runs","other"),4)]
  expect(dungeonExport(JSON.stringify({log:{entries}}))).toEqual([
    "https://raider.io/mythic-plus-runs/season-test/1", "https://raider.io/mythic-plus-runs/season-test/2"
  ])
  entries.push(entry(url.replace("Id=10","Id=11"),5))
  expect(() => dungeonExport(JSON.stringify({log:{entries}}))).toThrow()
  expect(dungeonExport(JSON.stringify({runs:[{summary:{season:"season-next",keystone_run_id:"1"}}]})))
    .toEqual(["https://raider.io/mythic-plus-runs/season-next/1"])
})

it("imports a copied run table without sending other links or executing markup", () => {
  const html = '<a href="/mythic-plus-runs/season-mn-2/12-dungeon">+20</a>' +
    '<a href="https://raiderio.com/mythic-plus-runs/season-mn-2/12">Same</a>' +
    '<a href="https://raider.io.evil.test/mythic-plus-runs/season-mn-2/13">Other</a>'
  expect(runLinks(html, "https://raider.io/characters/eu/kazzak/Name")).toEqual([
    "https://raider.io/mythic-plus-runs/season-mn-2/12"
  ])
})

it("exports only run IDs matching the active character from the original 2.9 cache", async () => {
  const cache = {
    "14": [{ reg:"eu", sl:"tarren-mill", name:"Qbit" }, { name:"Pastelgirl" }],
    "15": [{ reg:"eu", sl:"other", name:"Qbit" }],
    "16": [{ reg:"us", sl:"tarren-mill", name:"Qbit" }],
    "17": [{ reg:"EU", sl:"Tarren Mill", name:"QBIT" }]
  }
  const writeText = vi.fn()
  const storage = { getItem: (key: string) => key === "rio_runs_cache" ? JSON.stringify(cache) : null }
  const profile = "https://raiderio.com/characters/eu/tarren-mill/Qbit"
  new Function("location","localStorage","navigator",exporter)(new URL(profile),storage,{clipboard:{writeText}})
  const button = document.querySelector("button")!
  button.click()
  await Promise.resolve()
  const text = writeText.mock.calls[0][0]
  expect(text).toMatch(/^MoldChecker\/runs\n/)
  expect(legacyExport(text)).toEqual({profile,runs:["#14","#17"]})
  expect(legacyExport("MoldChecker/2.9\n" + profile + "\n#14\n#17")).toEqual(legacyExport(text))
  button.remove()
})
