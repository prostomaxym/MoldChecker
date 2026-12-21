// @vitest-environment jsdom
import { afterEach, expect, it, vi } from "vitest"
import { fireEvent, render, waitFor } from "@testing-library/react"
import { empty, type Job, type Report, type Library } from "./model"

let library: Library
vi.mock("idb-keyval", () => ({
  get: async () => library,
  update: async (_: string, updater: (lib: Library) => Library) => { library = updater(library) }
}))

afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  vi.resetModules()
})

it("starts in full history and passes the user's mode to the scan", async () => {
  library = empty
  const {api} = await import("./api")
  vi.spyOn(api,"status").mockResolvedValue({ job:null })
  vi.spyOn(api,"subscribe").mockReturnValue(() => {})
  const start = vi.spyOn(api,"start").mockRejectedValue(new Error("offline"))
  const {App} = await import("./main")
  const page = render(<App/>)
  const profile = "https://raider.io/characters/eu/tarren-mill/Qbit"
  const go = page.getByRole("button",{name:"Почати сканування"}) as HTMLButtonElement
  await waitFor(() => expect(go.disabled).toBe(false))
  expect(page.getByText("Повна історія").getAttribute("aria-pressed")).toBe("true")
  fireEvent.change(page.getByLabelText("Персонажі"),{target:{value:profile}})
  fireEvent.click(go)
  await waitFor(() => expect(go.disabled).toBe(false))
  expect(start).toHaveBeenCalledWith(profile,"",true)
  fireEvent.click(page.getByText("Обмежена історія"))
  fireEvent.click(go)
  await waitFor(() => expect(go.disabled).toBe(false))
  expect(start).toHaveBeenLastCalledWith(profile,"",false)
  page.unmount()
})

it("sends full history by default and preserves an explicit false over HTTP", async () => {
  library = empty
  const sent: boolean[] = []
  vi.stubGlobal("fetch",async (_url:string, init:RequestInit) => {
    sent.push(JSON.parse(String(init.body)).fullHistory)
    return Response.json({id:"test"})
  })
  const {api} = await import("./api")
  await api.start("profile","")
  await api.start("profile","",false)
  expect(sent).toEqual([true,false])
})

it.each(["desktop", "web"])("recovers the two-run fixture from the %s snapshot", async client => {
  library = empty
  const job = { id: "first", state: "done" } as Job
  const hero = { key:"eu|test|hero", region:"eu", realm:"test", name:"Hero", url:"https://raider.io/characters/eu/test/Hero" }
  const runs = [1,2].map(id => ({
    dungeon:"Dungeon", level:15, ref:{ url:"https://raider.io/mythic-plus-runs/season-test/" + id }
  }))
  const report: Report = {
    target:hero, source:"Raider.IO API", guild:null, seasons:["season-test"], partial:false,
    profileState:"ok", discovered:2, checked:2, failedRuns:0, excluded:0, unchecked:0,
    matchedRuns:2, matchedPlayers:2, date:"2026-10-01T10:00:00Z",
    findings:[
      { player:{...hero, realm:"other", url:hero.url.replace("test","other")}, guild:"Облік", match:true, state:"ok", runs },
      { player:{...hero, name:"Єнот", url:hero.url.replace("Hero","Єнот")}, guild:"Guild", match:true, state:"ok", runs },
      { player:null, guild:null, match:false, state:"anonymous", runs },
      { player:{...hero,name:"Hidden"}, guild:null, match:false, state:"missing", runs },
      { player:{...hero,name:"Broken"}, guild:null, match:false, state:"failed", runs }
    ]
  }
  const batch = { id:job.id, reports:[report] }
  if (client === "desktop") {
    vi.stubGlobal("desktop", {
      status: async () => ({job}), result: async () => batch,
      read: async () => ({last:batch, archive:[report], partial:null})
    })
  } else {
    vi.stubGlobal("fetch", async (url:string) => Response.json(url.endsWith("status") ? {job} : batch))
  }
  const {api,collect} = await import("./api")
  const snapshot = await api.status()
  const result = await collect(snapshot.job!)
  expect(result.lib.archive).toEqual([report])
  const {Details} = await import("./Reports")
  const screen = render(<Details reports={result.lib.last!.reports}/>)
  expect(screen.getByText("2 / 2")).toBeTruthy()
  expect(screen.getByText("Hero (other)")).toBeTruthy()
  expect(screen.getByText("Єнот (test)")).toBeTruthy()
  expect(screen.getByText(/Помилки профілів — 1/)).toBeTruthy()
  screen.unmount()
})
