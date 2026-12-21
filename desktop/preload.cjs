const { contextBridge, ipcRenderer } = require("electron")

const bridge = {}
for (const command of ["status", "start", "result", "stop", "read", "remove", "copy", "paste", "compact"]) {
  bridge[command] = (...args) => ipcRenderer.invoke(command, ...args)
}
bridge.subscribe = callback => {
  const listener = (_, job) => callback(job)
  ipcRenderer.on("progress", listener)
  return () => ipcRenderer.removeListener("progress", listener)
}
contextBridge.exposeInMainWorld("desktop", bridge)
