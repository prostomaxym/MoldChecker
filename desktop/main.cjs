const { app, BrowserWindow, dialog, ipcMain, shell, clipboard } = require("electron")
const { randomBytes } = require("node:crypto")
const { spawn } = require("node:child_process")
const { createInterface } = require("node:readline")
const path = require("node:path")
const { HubConnectionBuilder, HttpTransportType, LogLevel } = require("@microsoft/signalr")

const smoke = process.argv.includes("--smoke-test")
if (smoke) app.setPath("userData", require("node:fs").mkdtempSync(path.join(app.getPath("temp"), "mold-smoke-")))
const base = app.isPackaged ? process.resourcesPath : path.resolve(__dirname, "../out")
const html = path.join(__dirname, "../dist/index.html")
const token = randomBytes(32).toString("hex")
const headers = { Authorization: "Bearer " + token, "Content-Type": "application/json" }
let child, origin, hub, win, quitting = false, exitCode = 0

async function request(route, method = "GET", body) {
  const response = await fetch(origin + "/api/" + route, {
    method, headers, body: JSON.stringify(body), redirect: "error"
  })
  if (!response.ok) throw Error(String(response.status))
  if (method !== "DELETE") return response.json()
}

function launch() {
  child = spawn(path.join(base, "server", "MoldChecker.exe"), [], {
    cwd: path.join(base, "server"), windowsHide: true,
    env: { ...process.env, MOLDCHECKER_TOKEN: token, MOLDCHECKER_DATA: app.getPath("userData") }
  })
  child.stderr.pipe(process.stderr)
  child.once("exit", () => {
    if (quitting) app.exit(exitCode)
    else fail()
  })
  return new Promise((resolve, reject) => {
    const timer = setTimeout(reject, 30000)
    child.once("error", reject)
    createInterface({ input: child.stdout }).on("line", line => {
      if (/^READY http:\/\/127\.0\.0\.1:\d+$/.test(line)) {
        clearTimeout(timer)
        origin = line.slice(6)
        resolve()
      }
    })
  })
}

function fail() {
  if (quitting) return
  exitCode = 1
  if (!smoke) dialog.showErrorBox("MoldChecker", "Не вдалося запустити локальний сервіс.")
  app.quit()
}

function bind(channel, action) {
  ipcMain.handle(channel, (event, ...args) => {
    if (event.senderFrame !== win.webContents.mainFrame) throw Error("Invalid frame")
    return action(...args)
  })
}

function scanPath(id) {
  if (typeof id !== "string" || !/^[0-9a-f-]{36}$/.test(id)) throw Error("Invalid ID")
  return "scans/" + id
}

app.whenReady().then(async () => {
  await launch()
  await request("status")
  win = new BrowserWindow({
    width: 1180, height: 880, minWidth: 480, minHeight: 420,
    show: !smoke, autoHideMenuBar: true, backgroundColor: "#0c0f16",
    webPreferences: {
      preload: path.join(__dirname, "preload.cjs"),
      sandbox: true, contextIsolation: true, nodeIntegration: false
    }
  })
  win.webContents.on("will-navigate", event => event.preventDefault())
  win.webContents.setWindowOpenHandler(({ url }) => {
    if (/^https:\/\/raider\.io\/(characters|mythic-plus-runs)\//.test(url)) void shell.openExternal(url)
    return { action: "deny" }
  })
  bind("status", () => request("status"))
  bind("start", (profiles, runs, fullHistory = true) => request("scans", "POST", { profiles, runs, fullHistory }))
  bind("result", id => request(scanPath(id)))
  bind("stop", (id, now) => request(scanPath(id) + "/stop?now=" + Boolean(now), "POST"))
  bind("read", () => request("library"))
  bind("remove", (section, key) => {
    if (!["archive", "last", "partial"].includes(section)) throw Error("Invalid section")
    return request("library/" + section + (key ? "?key=" + encodeURIComponent(key) : ""), "DELETE")
  })
  bind("paste", () => clipboard.readText())
  bind("copy", text => clipboard.writeText(text))
  let bounds
  bind("compact", compact => {
    if (compact && !bounds) {
      bounds = win.getBounds()
      win.setMinimumSize(400, 160)
      win.setSize(500, 206)
    } else if (!compact && bounds) {
      win.setMinimumSize(480, 420)
      win.setBounds(bounds)
      bounds = undefined
    }
    win.setAlwaysOnTop(Boolean(compact))
  })

  hub = new HubConnectionBuilder().withUrl(origin + "/progress", {
    headers: { Authorization: headers.Authorization }, transport: HttpTransportType.LongPolling
  }).configureLogging(LogLevel.None).withAutomaticReconnect().build()
  hub.on("progress", job => {
    if (!win.isDestroyed()) win.webContents.send("progress", job)
  })
  await hub.start()
  await win.loadFile(html)
  if (smoke) {
    if ((await fetch(origin + "/api/status")).status !== 401) throw Error()
    await win.webContents.executeJavaScript("window.desktop.read()")
    if (!await win.webContents.executeJavaScript("!!document.querySelector('main')")) throw Error()
    if (process.env.MOLD_SCREENSHOT) {
      await win.webContents.executeJavaScript("document.fonts.ready.then(() => true)")
      const capture = await win.webContents.capturePage()
      require("node:fs").writeFileSync(process.env.MOLD_SCREENSHOT, capture.toPNG())
    }
    console.log("Desktop ready")
    app.quit()
  }
}).catch(err => {
  if (smoke) console.error(err.message)
  fail()
})

app.on("window-all-closed", () => app.quit())
app.on("before-quit", event => {
  if (!child?.pid || child.exitCode !== null) return
  event.preventDefault()
  if (quitting) return
  quitting = true
  void hub?.stop()
  child.stdin.end()
  setTimeout(() => { exitCode = 1; child.kill() }, 10000).unref()
})
