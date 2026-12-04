// Обращения к сервису проверки карт (тот же сервер, что отдаёт этот интерфейс).

async function req(url, opts = {}) {
  const r = await fetch(url, opts);
  const body = await r.json().catch(() => null);
  if (!r.ok) throw new Error(body?.error || body?.detail || `Сервер ответил ошибкой ${r.status}`);
  return body;
}

export const LABELS = [
  { code: "pain", title: "Боль", color: "#ffcdc7", ink: "#b42318",
    question: "Есть ли у пациента боль?",
    help: "Жалобы на боль, «болит», «ноет», «колет», болезненность." },
  { code: "oncology", title: "Онкология", color: "#e2d2ff", ink: "#6d28d9",
    question: "Есть ли онкологическое заболевание?",
    help: "Рак, опухоль, ЗНО, метастазы, химиотерапия — сейчас или в прошлом." },
  { code: "vaccine", title: "Прививки", color: "#c8ecd6", ink: "#15803d",
    question: "Есть ли сведения о прививках пациента?",
    help: "«Привит по календарю», «не привит», «прививки не делали». Прививки родственников не считаются." },
  { code: "seizures", title: "Судороги", color: "#ffe39a", ink: "#a15c00",
    question: "Были ли судороги?",
    help: "Судороги, судорожный приступ, подёргивания, «сводило», «бился»." },
  { code: "vomiting", title: "Рвота", color: "#c7e2ff", ink: "#1d4ed8",
    question: "Была ли рвота?",
    help: "Рвота, «вырвало», «стошнило». Только тошнота без рвоты — это «нет»." },
];
export const LABEL = Object.fromEntries(LABELS.map(l => [l.code, l]));

export const FIELDS = [
  { key: "complaints", title: "Жалобы" },
  { key: "anamnesis", title: "Анамнез" },
  { key: "epidAnamnesis", title: "Эпиданамнез" },
];

export const listCards = () => req("/api/store/cards");
export const getMarkup = id => req(`/api/markup/${encodeURIComponent(id)}`);
export const saveMarkup = (id, label) =>
  req(`/api/markup/${encodeURIComponent(id)}`, {
    method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify(label),
  });
export const stats = () => req("/api/dataset/stats");
export const model = () => req("/api/model");
export const exportUrl = "/api/dataset/export";

export async function upload(files) {
  const fd = new FormData();
  for (const f of files) fd.append("files", f);
  return req("/api/store/upload", { method: "POST", body: fd });
}
