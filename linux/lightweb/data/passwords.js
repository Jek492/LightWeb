// LightWeb: compilazione dei moduli di accesso e proposta di salvataggio delle password.
// Gira in un mondo JavaScript separato ("lightweb"): la pagina non vede né le sue variabili né il canale "lwpw"
// verso LightWeb, quindi non può chiedere le password salvate. Le password arrivano solo dopo un clic dell'utente.
(() => {
  if (window.__lwPw) return;
  window.__lwPw = true;
  const handler = window.webkit && window.webkit.messageHandlers && window.webkit.messageHandlers.lwpw;
  if (!handler || location.origin === "null") return;
  const ask = (msg) => handler.postMessage(JSON.stringify(Object.assign({ origin: location.origin }, msg)))
    .then((r) => (typeof r === "string" ? JSON.parse(r) : r)).catch(() => null);

  const USER_TYPES = new Set(["text", "email", "tel", ""]);
  const USER_HINT = /user|email|e-mail|login|account|identif|utente|nome|mail|phone|cell/i;
  const isPw = (el) => el instanceof HTMLInputElement && el.type === "password";
  const isText = (el) => el instanceof HTMLInputElement && USER_TYPES.has(el.type);
  const visible = (el) => !!(el.offsetWidth || el.offsetHeight || el.getClientRects().length) &&
    getComputedStyle(el).visibility !== "hidden";
  const scopeOf = (el) => (el && el.form) || document;
  const pwFields = (scope) => [...scope.querySelectorAll("input[type=password]")].filter(visible);
  const looksUser = (el) => isText(el) && (el.type === "email" || /username|email/.test(el.autocomplete || "") ||
    USER_HINT.test((el.name || "") + " " + (el.id || "") + " " + (el.placeholder || "") + " " + (el.getAttribute("aria-label") || "")));

  // Il campo del nome utente: quello dichiarato, altrimenti l'ultimo campo di testo prima della password
  function userFieldFor(pw) {
    const scope = scopeOf(pw);
    const inputs = [...scope.querySelectorAll("input")];
    const declared = inputs.find((i) => /\busername\b/.test(i.autocomplete || "") && i !== pw);
    if (declared && (visible(declared) || declared.value)) return declared;
    let best = null;
    for (const i of inputs) {
      if (i === pw) break;
      if (isText(i) && visible(i)) best = i;
    }
    return best;
  }

  const isNewPw = (pw) => {
    if (/new-password/.test(pw.autocomplete || "")) return true;
    if (/current-password/.test(pw.autocomplete || "")) return false;
    return pwFields(scopeOf(pw)).length >= 2;
  };

  // ------------------------------------------------------------------ dopo l'invio: salvare?
  let lastSent = "";
  function capture(scope) {
    const pws = pwFields(scope).filter((p) => p.value);
    if (!pws.length) {
      // Accesso in due passaggi (prima il nome utente, poi la password in un'altra pagina)
      const users = [...scope.querySelectorAll("input")].filter((i) => visible(i) && looksUser(i) && i.value);
      if (users.length === 1) ask({ t: "username", username: users[0].value.trim() });
      return;
    }
    let password = pws[0].value;
    if (pws.length === 2) password = pws[1].value;                                    // vecchia + nuova, o nuova + conferma
    if (pws.length >= 3) password = pws[pws.length - 2].value;                       // attuale, nuova, conferma
    const uf = userFieldFor(pws[0]);
    const username = uf ? uf.value.trim() : "";
    const key = username + "\n" + password;
    if (key === lastSent) return;
    lastSent = key;
    setTimeout(() => { if (lastSent === key) lastSent = ""; }, 4000);
    ask({ t: "submit", username, password });
  }

  document.addEventListener("submit", (e) => capture(e.target), true);
  document.addEventListener("click", (e) => {
    const b = e.target instanceof Element && e.target.closest("button, input[type=submit], input[type=image], [role=button]");
    if (!b) return;
    // I pulsanti "mostra/nascondi password" non sono un invio
    const label = (b.textContent || "") + " " + (b.getAttribute("aria-label") || "") + " " + (b.title || "") + " " + (b.className || "");
    if (/show|hide|mostra|nascondi|visib|reveal|eye|occhio|toggle/i.test(label) && label.trim().length < 80) return;
    capture(b.form || document);
  }, true);
  document.addEventListener("keydown", (e) => {
    if (e.key === "Enter" && e.target instanceof HTMLInputElement && !(menu && sel >= 0)) capture(scopeOf(e.target));
  }, true);

  // ------------------------------------------------------------------ menu sotto il campo
  let host = null, root = null, menu = null, field = null, items = [], sel = -1;

  function setValue(el, v) {
    if (!el) return;
    el.focus();
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value").set.call(el, v);
    el.dispatchEvent(new Event("input", { bubbles: true }));
    el.dispatchEvent(new Event("change", { bubbles: true }));
  }

  function generate() {
    const lower = "abcdefghijkmnpqrstuvwxyz", upper = "ABCDEFGHJKLMNPQRSTUVWXYZ", digits = "23456789", sym = "-_!@#$%*?";
    const all = lower + upper + digits + sym;
    for (;;) {
      const buf = new Uint32Array(16);
      crypto.getRandomValues(buf);
      const pw = [...buf].map((n) => all[n % all.length]).join("");
      if ([lower, upper, digits, sym].every((g) => [...pw].some((c) => g.includes(c)))) return pw;
    }
  }

  function hide() {
    if (host) host.remove();
    host = root = menu = null;
    items = [];
    sel = -1;
  }

  function place() {
    if (!host || !field || !field.isConnected) return hide();
    const r = field.getBoundingClientRect();
    const below = innerHeight - r.bottom > 220 || r.top < 220;
    host.style.left = Math.max(4, Math.min(r.left, innerWidth - Math.max(r.width, 280) - 4)) + "px";
    host.style.top = (below ? r.bottom + 4 : Math.max(4, r.top - 4 - menu.offsetHeight)) + "px";
    host.style.width = Math.max(r.width, 280) + "px";
  }

  function highlight(i) {
    sel = i;
    items.forEach((it, n) => it.el.classList.toggle("sel", n === i));
  }

  const CSS = `
    :host { all: initial; }
    .m { font: 13px/1.35 system-ui, sans-serif; background: #fff; color: #1f1f1f; border: 1px solid rgba(0,0,0,.15);
         border-radius: 10px; box-shadow: 0 8px 28px rgba(0,0,0,.22); padding: 5px; max-height: 300px; overflow: auto; }
    .i { display: flex; align-items: center; gap: 10px; padding: 7px 9px; border-radius: 7px; cursor: default; }
    .i.sel, .i:hover { background: rgba(0,0,0,.07); }
    .k { width: 26px; height: 26px; border-radius: 50%; background: #e8eaed; display: grid; place-items: center;
         font-weight: 600; flex: none; }
    .t { min-width: 0; flex: 1; }
    .u { font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .d { opacity: .65; font-size: 12px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .g { font-family: ui-monospace, monospace; }
    .f { border-top: 1px solid rgba(0,0,0,.1); margin-top: 4px; padding-top: 4px; }
    .f .i { opacity: .8; }
    @media (prefers-color-scheme: dark) {
      .m { background: #2b2b2e; color: #eee; border-color: rgba(255,255,255,.14); }
      .i.sel, .i:hover { background: rgba(255,255,255,.09); }
      .k { background: #44464b; }
      .f { border-color: rgba(255,255,255,.12); }
    }`;

  function addItem(icon, title, desc, action, cls) {
    const el = document.createElement("div");
    el.className = "i";
    const k = document.createElement("div");
    k.className = "k";
    k.textContent = icon;
    const t = document.createElement("div");
    t.className = "t";
    const u = document.createElement("div");
    u.className = "u";
    u.textContent = title;
    t.append(u);
    if (desc) {
      const d = document.createElement("div");
      d.className = "d" + (cls ? " " + cls : "");
      d.textContent = desc;
      t.append(d);
    }
    el.append(k, t);
    el.addEventListener("mousedown", (e) => { e.preventDefault(); e.stopPropagation(); });
    el.addEventListener("click", (e) => { e.preventDefault(); e.stopPropagation(); action(); });
    items.push({ el, action });
    return el;
  }

  async function show(el) {
    const res = await ask({ t: "list" });
    if (document.activeElement !== el || !res || !res.on) return;
    const accounts = res.accounts || [];
    const offerNew = isPw(el) && isNewPw(el);
    if (!accounts.length && !offerNew) return;
    hide();
    field = el;
    host = document.createElement("lightweb-passwords");
    host.style.cssText = "position:fixed;z-index:2147483647;display:block;margin:0;padding:0;border:0";
    root = host.attachShadow({ mode: "closed" });
    const style = document.createElement("style");
    style.textContent = CSS;
    menu = document.createElement("div");
    menu.className = "m";
    root.append(style, menu);

    if (offerNew) {
      const pw = generate();
      menu.append(addItem("🔑", "Usa una password sicura", pw, () => {
        const fields = pwFields(scopeOf(el));
        const targets = fields.length >= 3 ? fields.slice(-2) : fields.filter(isNewPw);
        (targets.length ? targets : [el]).forEach((f) => setValue(f, pw));
        hide();
      }, "g"));
    }
    if (!offerNew || accounts.length) {
      for (const a of accounts) {
        const name = a.username || "(senza nome utente)";
        menu.append(addItem((a.username || "?").charAt(0).toUpperCase(), name,
          "••••••••" + (a.related ? "  ·  " + a.site : ""), () => fill(el, a.id)));
      }
    }
    const foot = document.createElement("div");
    foot.className = "f";
    foot.append(addItem("⚙", "Gestisci le password…", "", () => { hide(); ask({ t: "manage" }); }));
    menu.append(foot);
    document.documentElement.append(host);
    place();
  }

  async function fill(el, id) {
    hide();
    const r = await ask({ t: "fill", id });
    if (!r || !r.ok) return;
    let pw = null, user = null;
    if (isPw(el)) {
      pw = el;
      user = userFieldFor(el);
    } else {
      user = el;
      const all = [...scopeOf(el).querySelectorAll("input")];
      pw = all.slice(all.indexOf(el) + 1).find((i) => isPw(i) && visible(i)) || pwFields(scopeOf(el))[0] || null;
    }
    if (user && r.username) setValue(user, r.username);
    if (pw) setValue(pw, r.password);
    (pw || user).focus();
  }

  document.addEventListener("focusin", (e) => {
    const el = e.target;
    if (el === field && host) return;
    hide();
    if (!(el instanceof HTMLInputElement) || el.readOnly || el.disabled) return;
    if (isPw(el) || (isText(el) && (looksUser(el) || pwFields(scopeOf(el)).length) &&
                     !/off|one-time-code/.test(el.autocomplete || ""))) {
      field = el;
      show(el);
    }
  }, true);
  document.addEventListener("focusout", (e) => {
    if (e.target === field) setTimeout(() => { if (document.activeElement !== field) { hide(); field = null; } }, 120);
  }, true);
  document.addEventListener("mousedown", (e) => {
    if (host && e.target !== field && e.composedPath()[0] !== host && !e.composedPath().includes(host)) hide();
  }, true);
  document.addEventListener("keydown", (e) => {
    if (!host || e.target !== field) return;
    if (e.key === "ArrowDown" || e.key === "ArrowUp") {
      e.preventDefault();
      const n = items.length;
      highlight(sel < 0 ? (e.key === "ArrowDown" ? 0 : n - 1) : (sel + (e.key === "ArrowDown" ? 1 : n - 1)) % n);
    } else if (e.key === "Enter" && sel >= 0) {
      e.preventDefault();
      e.stopImmediatePropagation();
      items[sel].action();
    } else if (e.key === "Escape") {
      hide();
    } else if (e.key.length === 1 || e.key === "Backspace") {
      hide();  // l'utente scrive da sé
    }
  }, true);
  addEventListener("scroll", () => host && place(), true);
  addEventListener("resize", () => host && place());
})();
