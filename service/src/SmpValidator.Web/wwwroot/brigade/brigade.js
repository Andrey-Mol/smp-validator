// АРМ бригады (имитация): карта вызова в виде формы, проверка на лету, исправление и отправка.
"use strict";

const FEAT = { pain: "Боль", oncology: "Онкология", vaccine: "Прививки", seizures: "Судороги", vomiting: "Рвота" };
const SEV = { Error: "Ошибка", Warning: "Замечание", Info: "Сведения" };
const KIND = { medication: "Медикамент", procedure: "Манипуляция", consumable: "Расходник", note: "Запись" };
const AXES = ["", "нормальная", "вертикальная", "полувертикальная", "горизонтальная", "полугоризонтальная",
  "отклонение вправо", "отклонение резко вправо", "отклонение влево", "отклонение резко влево"];
const TIMES = [["accepted", "Приём вызова"], ["transferred", "Передача бригаде"], ["departure", "Выезд"], ["arrival", "Прибытие на место"],
  ["transportStart", "Начало транспортировки"], ["hospitalArrival", "Прибытие в МО"], ["completed", "Окончание вызова"], ["returned", "Возвращение"]];

const $ = s => document.querySelector(s);
const $$ = s => [...document.querySelectorAll(s)];
const esc = s => String(s ?? "").replace(/[&<>"]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
const clone = o => JSON.parse(JSON.stringify(o));

let cards = [];          // список вызовов
let cur = null;          // { id, meta, base } — открытая карта (base — как сохранена на сервере)
let rows = [];           // строки «оказанной помощи»
let ecg = {};            // { before: {...}, after: {...} }
let lastCard = null;     // карта, по которой построен последний отчёт (для сопоставления индексов)
let lastReport = null;
let dirty = false;
let seq = 0, timer = 0;

async function api(url, opts = {}) {
  const r = await fetch(url, opts);
  const body = await r.json().catch(() => null);
  if (!r.ok) { const e = new Error(body?.error || body?.detail || `Ошибка ${r.status}`); e.body = body; e.status = r.status; throw e; }
  return body;
}
function toast(text, bad) {
  const t = $("#toast"); t.textContent = text; t.className = "on" + (bad ? " bad" : "");
  clearTimeout(t._h); t._h = setTimeout(() => t.className = "", 3500);
}

// ------------------------------------------------------------ пути в карте
function get(o, path) { return path.split(".").reduce((a, k) => a?.[k], o); }
function set(o, path, v) {
  const ks = path.split("."); let x = o;
  for (const k of ks.slice(0, -1)) x = x[k] ??= {};
  x[ks.at(-1)] = v;
}

// ------------------------------------------------------------ время: в карте ISO, в форме ЧЧ:ММ
const hm = iso => (iso && /T(\d\d:\d\d)/.exec(iso)?.[1]) || "";
function baseDate() {
  const acc = cur.base.times?.accepted;
  if (acc) return acc.slice(0, 10);
  const [d, m, y] = (cur.base.callDate || "").split(".");
  return y ? `${y}-${m}-${d}` : new Date().toISOString().slice(0, 10);
}
function toIso(value, acceptedIso) {
  if (!value) return null;
  const d = new Date(`${baseDate()}T${value}:00`);
  // время «раньше» приёма вызова больше чем на 12 часов — это уже следующие сутки
  if (acceptedIso && d < new Date(new Date(acceptedIso).getTime() - 12 * 3600e3)) d.setDate(d.getDate() + 1);
  const p = n => String(n).padStart(2, "0");
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}:00`;
}

// ------------------------------------------------------------ список вызовов
async function loadList(selectId) {
  try {
    cards = await api("/api/store/cards?withReport=true");
  } catch (e) { toast(e.message, true); return; }
  $("#cards").innerHTML = cards.length ? cards.map(c => `
    <div class="call ${cur?.id === c.id ? "on" : ""}" data-id="${esc(c.id)}">
      <div class="n">Вызов №${esc(c.callNumber ?? c.id)} <span class="muted">${c.callDate ? "· " + esc(c.callDate) : ""}</span></div>
      <div class="p">${esc(window.smpDemo ? (c.title || c.id).replace(" (синтетическая карта)", "") : c.patientName || "пациент не указан")}${c.age != null ? `, ${c.age} л.` : ""}</div>
      <div class="p">${esc([c.diagnosis, c.diagnosisText].filter(Boolean).join(" "))}</div>
      <div class="row">${statusBadges(c)}</div>
    </div>`).join("") : `<div class="placeholder">Карт нет. Загрузите JSON или XML АДИС.</div>`;
  $$(".call").forEach(el => el.onclick = () => openCard(el.dataset.id));
  if (selectId && cards.some(c => c.id === selectId)) openCard(selectId);
}
function statusBadges(c) {
  const b = [];
  if (c.brigadeStatus === "sent") b.push(`<span class="badge sent">отправлена</span>`);
  if (c.errors) b.push(`<span class="badge err">ошибок: ${c.errors}</span>`);
  if (c.warnings) b.push(`<span class="badge warn">замечаний: ${c.warnings}</span>`);
  if (!c.errors && !c.warnings) b.push(`<span class="badge ok">без ошибок</span>`);
  if (c.brigadeStatus === "edited") b.push(`<span class="badge grey">исправлена</span>`);
  return b.join("");
}

// ------------------------------------------------------------ открытие карты и форма
async function openCard(id) {
  if (dirty && cur && !confirm("Изменения в текущей карте не сохранены. Перейти без сохранения?")) return;
  try {
    const r = await api(`/api/store/cards/${encodeURIComponent(id)}`);
    cur = { id, meta: r.meta, base: r.card };
    dirty = false;
    renderForm();
    showReport(r.card, r.report);
    $$(".call").forEach(el => el.classList.toggle("on", el.dataset.id === id));
  } catch (e) { toast(e.message, true); }
}

function field(path, title, opts = {}) {
  const v = get(cur.base, path);
  const ro = opts.ro || isSent() ? "readonly" : "";
  const cls = opts.full ? "f full" : "f";
  if (opts.hl) return `<label class="${cls}"><span>${title}</span>
      <div class="hl"><div class="back" data-back="${path}"></div>
      <textarea data-path="${path}" data-type="text" rows="${opts.rows || 3}" ${ro}>${esc(v)}</textarea></div></label>`;
  if (opts.area) return `<label class="${cls}"><span>${title}</span><textarea data-path="${path}" data-type="text" rows="${opts.rows || 2}" ${ro}>${esc(v)}</textarea></label>`;
  if (opts.options) return `<label class="${cls}"><span>${title}</span><select data-path="${path}" data-type="${opts.type || "text"}" ${isSent() ? "disabled" : ""}>
      ${opts.options.map(([val, t]) => `<option value="${esc(val)}" ${String(v ?? "") === val ? "selected" : ""}>${esc(t)}</option>`).join("")}</select></label>`;
  const type = opts.type || "text";
  const inputType = type === "time" ? "time" : type === "num" ? "number" : "text";
  const value = type === "time" ? hm(v) : v ?? "";
  return `<label class="${cls}"><span>${title}</span><input type="${inputType}" step="any" data-path="${path}" data-type="${type}" value="${esc(value)}" ${ro}></label>`;
}

const isSent = () => cur?.meta?.brigadeStatus === "sent";

function renderForm() {
  const c = cur.base;
  rows = clone(c.manipulations || []);
  ecg = { before: {}, after: {} };
  for (const e of c.ecg || []) ecg[e.which === "after" ? "after" : "before"] = clone(e);
  const sex = c.patient?.sex === "F" ? "жен." : c.patient?.sex === "M" ? "муж." : "—";

  $("#main").innerHTML = `
    <div class="cardbar">
      <h1>Вызов №${esc(c.callNumber ?? c.id)} <span class="muted">${c.callDate ? "от " + esc(c.callDate) : ""}</span></h1>
      <span class="dirty" id="dirty"></span>
      <span class="sp"></span>
      <button class="btn" id="bReset" title="Отменить все исправления и вернуть карту в исходный вид">Вернуть исходную</button>
      <a class="btn" title="Скачать сохранённую версию" href="/api/store/cards/${encodeURIComponent(cur.id)}/file">Скачать ${cur.meta.format === "adis" ? "XML" : "JSON"}</a>
      <button class="btn demo-only" id="bDelete" style="color:#b42318">Удалить карту</button>
      <button class="btn primary" id="bSave">Сохранить</button>
      <button class="btn go" id="bSend">${window.smpDemo ? "Отправить (демо)" : "Отправить карту"}</button>
    </div>
    ${isSent() ? `<div class="banner sent">Карта отправлена ${esc(new Date(cur.meta.sentAt).toLocaleString("ru-RU"))}. Для правки верните исходную карту.</div>` : ""}

    <section class="blk"><h2>Вызов и пациент</h2><div class="grid">
      <label class="f"><span>Бригада</span><input readonly value="${esc([c.brigade?.number, c.brigade?.profile].filter(Boolean).join(", "))}"></label>
      <label class="f full"><span>Повод</span><input readonly value="${esc(c.reason?.text)}"></label>
      <label class="f full"><span>Пациент</span><input readonly value="${esc(window.smpDemo ? "Учебная карта" : c.patientName || "—")}"></label>
      <label class="f"><span>Возраст</span><input readonly value="${esc(c.patient?.age ?? "—")}"></label>
      <label class="f"><span>Пол</span><input readonly value="${sex}"></label>
      ${field("patient.pregnant", "Беременность", { type: "bool", options: [["", "не указано"], ["true", "да"], ["false", "нет"]] })}
    </div></section>

    <section class="blk"><h2>Время вызова</h2><div class="grid">
      ${TIMES.map(([k, t]) => field("times." + k, t, { type: "time" })).join("")}
    </div></section>

    <section class="blk"><h2>Жалобы</h2><div class="grid wide">
      ${field("complaints", "Жалобы", { hl: true, full: true, rows: 3 })}
      ${field("vash", "ВАШ, баллы 0–10", { type: "num" })}
      ${field("painNature", "Характер боли")}
      ${field("painLocalization", "Локализация боли")}
      ${field("painIrradiation", "Иррадиация боли")}
    </div></section>

    <section class="blk"><h2>Анамнез</h2><div class="grid wide">
      ${field("anamnesis", "Анамнез заболевания", { hl: true, full: true, rows: 3 })}
      ${field("epidAnamnesis", "Эпиданамнез", { hl: true, full: true, rows: 2 })}
    </div></section>

    <section class="blk"><h2>Объективные данные</h2><div class="grid">
      ${field("localStatus", "Локальный статус", { area: true, full: true })}
      ${field("otherSymptoms", "Другие симптомы", { area: true, full: true })}
      ${field("vitals.bp", "АД, мм рт. ст.")}
      ${field("vitals.hr", "ЧСС", { type: "num" })}
      ${field("vitals.saturation", "SpO₂, %", { type: "num" })}
      ${field("vitals.glucose", "Глюкоза, ммоль/л", { type: "num" })}
      ${field("lams", "Шкала LAMS", { type: "num" })}
    </div></section>

    <section class="blk"><h2>Диагноз</h2><div class="grid">
      ${field("diagnosis.main", "Основной, МКБ-10")}
      ${field("diagnosis.mainText", "Формулировка", { full: true })}
      ${field("diagnosis.second", "Осложнение, МКБ-10")}
    </div></section>

    <section class="blk" id="secManip"><h2>Оказанная помощь</h2>
      <div class="tablewrap"><table class="items" data-path="manipulations[]"><thead><tr>
        <th>Название</th><th>Вид</th><th>Время</th><th>Доза</th><th>Ед.</th><th>Кол-во</th><th>Способ</th><th>Где</th><th></th>
      </tr></thead><tbody id="manip"></tbody></table></div>
      ${isSent() ? "" : `<button class="btn small" id="bAdd" style="margin-top:8px">+ Добавить медикамент или манипуляцию</button>`}
    </section>

    <section class="blk" id="secEcg" data-path="ecg[]"><h2>ЭКГ</h2><div class="ecgs">
      ${["before", "after"].map(w => `<div class="ecg" data-slot="${w}"><h3>${w === "before" ? "До оказания помощи" : "После оказания помощи"}</h3>
        <div class="grid">
          <label class="f"><span>Время</span><input type="time" data-ecg="${w}" data-f="time" value="${hm(ecg[w].time)}"></label>
          <label class="f"><span>Ритм</span><select data-ecg="${w}" data-f="rhythm">${["", "синусовый", "не синусовый"].map(o =>
            `<option ${ecg[w].rhythm === o ? "selected" : ""} value="${o}">${o || "—"}</option>`).join("")}</select></label>
          <label class="f"><span>Ось (ЭОС)</span><select data-ecg="${w}" data-f="axis">${AXES.map(o =>
            `<option ${ecg[w].axis === o ? "selected" : ""} value="${o}">${o || "—"}</option>`).join("")}</select></label>
          <label class="f"><span>ЧСС</span><input type="number" data-ecg="${w}" data-f="hr" value="${esc(ecg[w].hr ?? "")}"></label>
        </div></div>`).join("")}
    </div></section>

    <section class="blk"><h2>Результат выезда</h2><div class="grid">
      ${field("result.code", "Код результата")}
      ${field("result.text", "Результат", { ro: true })}
      ${field("result.hospital", "Медорганизация (стационар)", { full: true })}
    </div></section>`;

  renderRows();
  if (isSent()) $$("#main input, #main textarea, #main select").forEach(e => e.disabled = true);

  $$(".hl textarea").forEach(t => t.addEventListener("scroll", () => { t.previousElementSibling.scrollTop = t.scrollTop; }));
  $("#bSave").onclick = save;
  $("#bSend").onclick = send;
  $("#bReset").onclick = reset;
  if (window.smpDemo) $("#bDelete").onclick = async () => {
    const id = cur.id;
    if (!confirm("Удалить карту и её разметку из вашей сессии?")) return;
    try {
      await api("/api/store/cards/" + encodeURIComponent(id), { method: "DELETE" });
      dirty = false; clearTimeout(timer); ++seq; cur = null;
      $("#main").textContent = "Выберите другую карту слева.";
      $("#check").replaceChildren();
      await loadList();
      toast("Карта удалена из вашей сессии");
    } catch (e) { toast(e.message, true); }
  };
  $("#bAdd") && ($("#bAdd").onclick = () => {
    rows.push({ name: "", kind: "medication", time: null, dose: null, unit: "", quantity: 1, route: "", place: "scene", code: "" });
    renderRows(); markDirty(); validateSoon();
    $(`#manip tr:last-child input[data-f=name]`).focus();
  });
  $("#bSave").disabled = $("#bSend").disabled = isSent();
}

function renderRows() {
  $("#manip").innerHTML = rows.map((r, i) => `
    <tr class="${r.kind === "consumable" || r.kind === "note" ? "cons" : ""}" data-row="${i}">
      <td><input data-i="${i}" data-f="name" value="${esc(r.name)}"></td>
      <td><select data-i="${i}" data-f="kind">${Object.entries(KIND).map(([k, t]) => `<option value="${k}" ${r.kind === k ? "selected" : ""}>${t}</option>`).join("")}</select></td>
      <td><input type="time" data-i="${i}" data-f="time" value="${hm(r.time)}"></td>
      <td><input data-i="${i}" data-f="dose" value="${esc(r.dose ?? "")}" style="width:70px"></td>
      <td><input data-i="${i}" data-f="unit" value="${esc(r.unit ?? "")}" style="width:56px"></td>
      <td><input type="number" data-i="${i}" data-f="quantity" value="${esc(r.quantity ?? "")}" style="width:64px"></td>
      <td><input data-i="${i}" data-f="route" value="${esc(r.route ?? "")}" style="width:70px"></td>
      <td><select data-i="${i}" data-f="place"><option value="scene" ${r.place !== "car" ? "selected" : ""}>на месте</option>
          <option value="car" ${r.place === "car" ? "selected" : ""}>в авто</option></select></td>
      <td>${isSent() ? "" : `<button class="x" data-del="${i}" title="Удалить">×</button>`}</td>
    </tr>`).join("");
  $$("[data-del]").forEach(b => b.onclick = () => { rows.splice(+b.dataset.del, 1); renderRows(); markDirty(); validateSoon(); });
}

function onEdit(e) {
  const t = e.target;
  if (t.dataset.i != null) {
    const r = rows[+t.dataset.i], f = t.dataset.f;
    if (f === "time") r.time = toIso(t.value, collectTimes().accepted);
    else if (f === "quantity") r.quantity = t.value === "" ? null : +t.value;
    else if (f === "dose") r.dose = t.value === "" ? null : (isNaN(+t.value.replace(",", ".")) ? t.value : +t.value.replace(",", "."));
    else r[f] = t.value;
    if (f === "kind") t.closest("tr").className = r.kind === "consumable" || r.kind === "note" ? "cons" : "";
  } else if (t.dataset.ecg) {
    const w = t.dataset.ecg, f = t.dataset.f;
    ecg[w][f] = f === "time" ? toIso(t.value, collectTimes().accepted) : f === "hr" ? (t.value === "" ? null : +t.value) : t.value || null;
  } else if (!t.dataset.path || !t.dataset.type) return;
  if (t.tagName === "TEXTAREA" && t.previousElementSibling?.dataset.back) t.previousElementSibling.innerHTML = esc(t.value) + "\n";
  markDirty();
  validateSoon();
}

function markDirty() { dirty = true; $("#dirty").textContent = "● есть несохранённые изменения"; }

function collectTimes() {
  const out = {};
  const accEl = $(`[data-path="times.accepted"]`);
  const accepted = toIso(accEl?.value, null);
  for (const [k] of TIMES) out[k] = toIso($(`[data-path="times.${k}"]`)?.value, accepted);
  return out;
}

/** Карта из формы: исходная карта + значения полей. Поля, которых нет в форме, сохраняются как были. */
function collect() {
  const card = clone(cur.base);
  for (const el of $$("[data-path]")) {
    const path = el.dataset.path, type = el.dataset.type;
    if (!type || path.startsWith("times.") || el.readOnly) continue;
    let v = el.value;
    if (type === "num") v = v === "" ? null : +v;
    else if (type === "bool") v = v === "" ? null : v === "true";
    set(card, path, v);
  }
  card.times = collectTimes();
  card.vitals ??= {};
  const sys = parseFloat(String(card.vitals.bp ?? "").split("/")[0]);
  card.vitals.systolicBp = isNaN(sys) ? null : sys;
  card.manipulations = clone(rows);
  card.ecg = ["before", "after"].filter(w => ["time", "rhythm", "axis", "hr"].some(f => ecg[w][f] != null && ecg[w][f] !== ""))
    .map(w => ({ ...ecg[w], which: w }));
  return card;
}

// ------------------------------------------------------------ проверка на лету
function validateSoon() {
  clearTimeout(timer);
  $("#spin") && ($("#spin").textContent = "проверяю…");
  timer = setTimeout(validateNow, 450);
}
async function validateNow() {
  const my = ++seq, card = collect();
  try {
    const rep = await api("/api/cards/validate", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(card) });
    if (my === seq) showReport(card, rep);
  } catch (e) { if (my === seq) toast(e.message, true); }
}

/** Находит элементы формы, соответствующие месту ошибки. */
function targetsOf(target) {
  let m = /^manipulations\[(\d+)\]\.(\w+)$/.exec(target);
  if (m) return $$(`[data-i="${m[1]}"][data-f="${m[2]}"]`);
  m = /^ecg\[(\d+)\]\.(\w+)$/.exec(target);
  if (m) {
    const which = lastCard?.ecg?.[+m[1]]?.which || "before";
    return $$(`[data-ecg="${which}"][data-f="${m[2]}"]`);
  }
  if (target.startsWith("manipulations[]")) return $$(`table.items`);
  if (target.startsWith("ecg[]")) return $$(`.ecg select, .ecg input`);
  return $$(`[data-path="${target}"]`);
}

function showReport(card, rep) {
  lastCard = card; lastReport = rep;
  $$(".bad, .badw").forEach(e => e.classList.remove("bad", "badw"));
  const v = rep.violations || [];
  for (const x of v) for (const t of x.targets || [])
    targetsOf(t).forEach(el => el.classList.add(x.severity === "Error" ? "bad" : "badw"));

  // подсветка фрагментов текста, на которых основан вывод нейросети
  const spans = { complaints: [], anamnesis: [], epidAnamnesis: [] };
  for (const f of rep.aiFeatures || []) for (const e of f.evidence) spans[e.field]?.push({ ...e, code: f.code });
  for (const back of $$("[data-back]")) {
    const field = back.dataset.back, text = back.nextElementSibling.value;
    const list = (spans[field] || []).sort((a, b) => a.start - b.start);
    let html = "", pos = 0;
    for (const s of list) {
      if (s.start < pos || text.substr(s.start, s.length) !== s.text) continue;
      html += esc(text.slice(pos, s.start)) + `<mark class="${s.code}">${esc(s.text)}</mark>`;
      pos = s.start + s.length;
    }
    back.innerHTML = html + esc(text.slice(pos)) + "\n";
  }

  const present = (rep.aiFeatures || []).filter(f => f.present);
  $("#check").innerHTML = `
    <h2>Проверка карты <span class="spin" id="spin"></span></h2>
    <div class="sum">
      ${rep.errors ? `<span class="badge err">ошибок: ${rep.errors}</span>` : ""}
      ${rep.warnings ? `<span class="badge warn">замечаний: ${rep.warnings}</span>` : ""}
      ${!rep.errors && !rep.warnings ? "" : `<span class="badge grey">нажмите на пункт, чтобы перейти к полю</span>`}
    </div>
    ${!rep.errors && !rep.warnings ? `<div class="okbox">Ошибок нет — карту можно отправлять.</div>` : ""}
    ${v.map((x, i) => `<div class="viol ${x.severity}" data-v="${i}">
        <div class="id">${esc(x.ruleId)} · ${SEV[x.severity]}${x.usesAi ? '<span class="ai">ИИ</span>' : ""}</div>
        <div class="t">${esc(x.title)}</div>
        <div class="m">${esc(x.message)}</div>
        ${x.evidence?.length ? `<div class="ev">Основание в тексте: ${x.evidence.map(e => `«${esc(e.text)}»`).join(", ")}</div>` : ""}
      </div>`).join("")}
    <h2 style="margin-top:18px">Нейросеть нашла в тексте</h2>
    ${rep.aiAvailable ? (present.length ? `<div class="chips">${present.map(f =>
        `<span class="chip" style="background:var(--${f.code})">${FEAT[f.code]} · ${(f.probability * 100).toFixed(0)}%</span>`).join("")}</div>
        <div class="ev">Фрагменты подсвечены в полях жалоб и анамнеза.</div>` : `<div class="ev">Ничего из отслеживаемых признаков.</div>`)
      : `<div class="ev">Нейросеть недоступна: проверены только формальные правила.</div>`}`;
  $$("[data-v]").forEach(el => el.onclick = () => jump(v[+el.dataset.v]));
}

function jump(x) {
  const el = (x.targets || []).flatMap(targetsOf)[0];
  if (!el) return;
  el.scrollIntoView({ behavior: "smooth", block: "center" });
  el.classList.remove("flash"); void el.offsetWidth; el.classList.add("flash");
  if (el.focus && !el.disabled) setTimeout(() => el.focus({ preventScroll: true }), 300);
}

// ------------------------------------------------------------ сохранение, отправка, сброс
async function save(quiet) {
  try {
    const r = await api(`/api/store/cards/${encodeURIComponent(cur.id)}`, {
      method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify(collect()) });
    cur = { id: cur.id, meta: r.meta, base: r.card };
    dirty = false;
    renderForm();
    showReport(r.card, r.report);
    if (quiet !== true) toast("Карта сохранена");
    loadList();
    return r.report;
  } catch (e) { toast(e.message, true); return null; }
}

async function send() {
  const rep = dirty ? await save(true) : lastReport;
  if (!rep) return;
  if (rep.errors) { toast(`Нельзя отправить: в карте ошибок — ${rep.errors}. Исправьте отмеченные поля.`, true); jump(rep.violations[0]); return; }
  try {
    const r = await api(`/api/store/cards/${encodeURIComponent(cur.id)}/send`, { method: "POST" });
    cur.meta = r.meta;
    renderForm(); showReport(cur.base, r.report);
    toast(rep.warnings ? `Карта отправлена (замечаний: ${rep.warnings})` : "Карта отправлена");
    loadList();
  } catch (e) { toast(e.message, true); }
}

async function reset() {
  if (!confirm("Вернуть карту в исходный вид? Все исправления будут потеряны.")) return;
  try {
    await api(`/api/store/cards/${encodeURIComponent(cur.id)}/reset`, { method: "POST" });
    dirty = false;
    const id = cur.id; cur = null;
    await loadList(id);
    toast("Карта возвращена в исходный вид");
  } catch (e) { toast(e.message, true); }
}

$("#upload").onchange = async e => {
  if (window.smpDemo && (e.target.files.length > 3 || [...e.target.files].some(f => f.size > 65536 || !/\.(json|xml)$/i.test(f.name)))) {
    e.target.value = "";
    toast("Выберите до 3 файлов JSON или XML АДИС по 64 КиБ.", true); return;
  }
  const fd = new FormData();
  for (const f of e.target.files) fd.append("files", f);
  e.target.value = "";
  try {
    const res = await api("/api/store/upload", { method: "POST", body: fd });
    const ok = res.filter(r => r.status !== "error"), bad = res.filter(r => r.status === "error");
    toast(`Загружено карт: ${ok.length}` + (bad.length ? `; не удалось: ${bad.map(b => `${b.file} — ${b.error}`).join("; ")}` : ""), bad.length > 0);
    await loadList(ok[0]?.id);
  } catch (err) { toast(err.message, true); }
};

$("#main").addEventListener("input", onEdit);
window.addEventListener("demo-reset", () => { dirty = false; });
window.addEventListener("beforeunload", e => { if (dirty) { e.preventDefault(); e.returnValue = ""; } });

api("/api/health").then(h => $("#aiStatus").textContent = h.ai === "loaded" ? "нейросеть подключена" : "нейросеть недоступна").catch(() => {});
loadList(new URLSearchParams(location.search).get("card") || (window.smpDemo ? "DEMO-02" : null));
