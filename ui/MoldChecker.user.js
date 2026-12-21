// ==UserScript==
// @name         MoldChecker — експорт забігів із кешу браузера
// @version      1.1
// @match        https://*.raider.io/characters/*
// @match        https://*.raiderio.com/characters/*
// @grant        none
// ==/UserScript==

(() => {
  "use strict"
  const button = document.createElement("button")
  button.textContent = "Скопіювати для MoldChecker"
  button.style.cssText = "position:fixed;bottom:76px;right:20px;z-index:999998;background:#171b26;color:#ffbd62;border:1px solid currentColor;border-radius:8px;padding:10px 14px;cursor:pointer"
  document.body.append(button)
  button.onclick = async () => {
    const path = location.pathname.split("/").slice(1, 5)
    if (path.length !== 4 || path[0] !== "characters") return alert("Відкрийте профіль персонажа.")
    const normalize = value => String(value).normalize().toLowerCase().replace(/\s+/g, "-")
    const target = path.slice(1).map(value => normalize(decodeURIComponent(value))).join("|")
    try {
      const cache = JSON.parse(localStorage.getItem("rio_runs_cache") || "{}")
      const ids = Object.entries(cache)
        .filter(([id, members]) => /^[1-9]\d*$/.test(id) && Array.isArray(members) &&
          members.some(m => m && !m.isAnon && [m.reg, m.sl, m.name].map(normalize).join("|") === target))
        .map(([id]) => "#" + id)
      if (!ids.length) return alert("Немає збережених забігів цього персонажа. Перевірте, чи збігаються браузер і домен Raider.IO, де збережено забіги.")
      const text = ["MoldChecker/runs", location.origin + "/" + path.join("/"), ...ids].join("\n")
      try {
        await navigator.clipboard.writeText(text)
        button.textContent = "Скопійовано забігів — " + ids.length
      } catch {
        prompt("Скопіюйте дані для MoldChecker", text)
      }
    } catch {
      alert("Не вдалося прочитати кеш забігів у браузері.")
    }
  }
})()
