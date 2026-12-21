// @vitest-environment jsdom
import { describe, expect, it, vi } from "vitest"
import { fireEvent, render } from "@testing-library/react"
import { Archive, Details } from "./Reports"
import { csv, dungeonCsv, empty, plain, save, type Report } from "./model"
import { savedRuns } from "./api"

const record = (name: string): Report => ({
  target: { key: name, name, realm: "test", region: "eu", url: "https://raider.io/characters/eu/test/" + name },
  guild: 'Колія;"Гільдія"', date: "2026-11-01T10:00:00Z", source: "Raider.IO API",
  seasons: ["season-test"], discovered: 4, checked: 3, excluded: 1, failedRuns: 0,
  matchedRuns: 3, matchedPlayers: 2, partial: false, profileState: "ok", unchecked: 0,
  findings: [{ player: null, match: false, guild: null, state: "anonymous", runs: [] }]
})

describe("reports", () => {
  it("uses the current source label for archived reports and exports", () => {
    const report = { ...record("Hero"), source:"Повна історія · режим 2.9 + архів" }
    const page = render(<Details reports={[report]}/>)
    for (const text of [page.container.textContent, plain([report]), csv([report])]) {
      expect(text).toContain("Повна історія · Raider.IO + архів")
      expect(text).not.toContain("2.9")
    }
    page.unmount()
  })

  it("shows all dungeon totals and distinguishes review entries from roster checks", () => {
    const target = { ...record("Hero").target, key:"eu|test|hero" }
    const run = { level:20, completedAt:"2026-12-03T12:13:14Z", clearTimeMs:1201000,
      ref:null, verified:false, timed:true, matched:false }
    const report: Report = {
      ...record("Hero"), target, currentSeason:"season-test", seasonTotal:6, verifiedIds:[22], checked:1, matchedRuns:1,
      dungeons:[
        { dungeon:{zoneId:1,name:"Altar",total:4,timed:3}, checked:1, matched:1, reviewFailed:false,
          runs:[{...run,ref:{url:"https://raider.io/mythic-plus-runs/season-test/22"},verified:true,matched:true},
            {...run,completedAt:"2026-12-02T12:13:14Z"}] },
        { dungeon:{zoneId:2,name:"Temple",total:2,timed:1}, checked:0, matched:0, reviewFailed:true,runs:[] }
      ]
    }
    const screen = render(<Details reports={[report]}/>)
    expect(screen.getByText("Разом").parentElement?.textContent).toBe("Разом64211")
    fireEvent.click(screen.getByText("Altar"))
    expect(screen.getByText("Склад недоступний")).toBeTruthy()
    expect(screen.getByText("Є кирилиця")).toBeTruthy()
    expect(screen.getAllByText("20:01")).toHaveLength(2)
    expect(plain([report])).toContain("усього 6 · вчасно 4 · у списку 2 · перевірено 1")
    expect(dungeonCsv([report])).toContain('"Разом";"6";"4";"2";"1";"1"')
    const lib = save(empty, {id:"a",reports:[report]})
    expect(savedRuns(target.url,lib)).toEqual({[target.key]:{season:"season-test",ids:[22]}})
    expect(savedRuns(target.url + "x",lib)).toEqual({})
    const scan = { ...report, dungeons:report.dungeons!.map(d => ({...d,runs:d.runs.filter(r => r.ref)})) }
    expect(save(lib,{id:"b",reports:[scan]}).archive[0].dungeons?.[0].runs).toHaveLength(2)
    expect(save(lib,{id:"c",reports:[{...scan,currentSeason:"season-next"}]}).archive[0].dungeons?.[0].runs).toHaveLength(1)
    screen.unmount()
  })
  it("keeps the latest 250 distinct targets and separates partial scans", () => {
    const reports = Array.from({length: 251}, (_, i) => record(String(i)))
    const first = save(empty, { id:"1", reports })
    expect(first.archive).toHaveLength(250)
    expect(first.archive.at(-1)?.target.name).toBe("1")
    const next = save(first, { id:"2", reports:[{ ...record("2"), partial:true }] })
    expect(next.last).toBe(first.last)
    expect(next.partial?.id).toBe("2")
    expect(next.archive).toBe(first.archive)
    const latest = save(next,{ id:"3", reports:[record("1")] })
    expect(latest.archive[0].target.name).toBe("1")
    expect(latest.archive).toHaveLength(250)
    expect(save({ ...latest, last:null },{id:"3",reports})).toHaveProperty("last",null)
  })

  it("exports only the checked denominator and quotes CSV safely", () => {
    const report = record("Hero")
    expect(plain([report])).toContain("3/3")
    expect(csv([report])).toContain('"Колія;""Гільдія"""')
    expect(csv([{ ...report,guild:"=1+1" }])).toContain("'=1+1")
    expect(csv([report]).charCodeAt(0)).toBe(0xfeff)
    const screen = render(<Details reports={[report]}/>)
    expect(screen.getByText("100,0%")).toBeTruthy()
    expect(screen.getByText(/Анонімні — 1/)).toBeTruthy()
    screen.unmount()
  })

  it("filters, sorts, opens and deletes individual rows", () => {
    const open = vi.fn(), remove = vi.fn()
    const items = [record("Zed"),record("Anna")]
    const screen = render(<Archive archive={items} open={open} remove={remove}/>)
    fireEvent.click(screen.getByText("Персонаж"))
    expect(screen.getAllByRole("row")[1].textContent).toContain("Anna")
    fireEvent.change(screen.getByRole("searchbox"),{ target: {value:"zeD"} })
    expect(screen.queryByText("Anna")).toBeNull()
    fireEvent.click(screen.getByText("Zed"))
    expect(open).toHaveBeenCalledWith(items[0])
    fireEvent.click(screen.getByTitle("Видалити запис"))
    expect(remove).toHaveBeenCalledWith("Zed")
    screen.unmount()
  })
})
