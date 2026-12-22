import { useRef, useState } from "react";
import CloudUpload from "@mui/icons-material/CloudUpload";
import PlayArrow from "@mui/icons-material/PlayArrow";
import { upload } from "../api.js";
import { needsWork } from "../App.jsx";

const STATE = {
  none: "Не размечена",
  done: "Размечена",
  skipped: "Пропущена",
  stale: "Нужно проверить",
};
const STATE_HINT = { stale: "Текст карты изменили после разметки" };
const TABS = [["all", "Все"], ["todo", "Нужно разметить"], ["done", "Размечены"], ["skipped", "Пропущены"]];

export default function CardsScreen({ cards, reload, open, start, setMsg }) {
  const [over, setOver] = useState(false);
  const [busy, setBusy] = useState(false);
  const [tab, setTab] = useState("all");
  const input = useRef();

  async function send(files) {
    if (!files.length) return;
    if (window.smpDemo && (files.length > 3 || files.some(f => f.size > 65536 || !/\.(json|xml)$/i.test(f.name)))) {
      setMsg({ text: "До 3 файлов JSON или XML АДИС по 64 КиБ.", bad: true });
      return;
    }
    setBusy(true);
    try {
      const res = await upload(files);
      const added = res.filter(r => r.status === "added").length;
      const updated = res.filter(r => r.status === "updated").length;
      const bad = res.filter(r => r.status === "error");
      const parts = [];
      if (added) parts.push(`добавлено карт: ${added}`);
      if (updated) parts.push(`обновлено: ${updated}`);
      if (bad.length) parts.push(`не загружено: ${bad.map(b => `${b.file} (${b.error})`).join("; ")}`);
      setMsg({ text: parts.join(", ") || "Нет файлов", bad: bad.length > 0 && !added && !updated });
      await reload();
    } catch (e) { setMsg({ text: e.message, bad: true }); }
    setBusy(false);
  }

  const done = cards.filter(c => c.labelState === "done").length;
  const skipped = cards.filter(c => c.labelState === "skipped").length;
  const todo = cards.filter(needsWork).length;
  const pct = n => (cards.length ? (100 * n) / cards.length : 0);
  const shown = cards.filter(c =>
    tab === "all" ? true : tab === "todo" ? needsWork(c) : c.labelState === tab);

  return (
    <>
      <h1>Карты для разметки</h1>
      {window.smpDemo ? <p className="lead">Размечайте только вымышленные карты. Свои карты в этой сессии — {cards.filter(c => c.id.startsWith("USER-")).length} из 5.</p> :
      <p className="lead">Загрузите карты вызова, затем отметьте в тексте каждой карты боль, онкологию, прививки, судороги и рвоту.
        Из размеченных карт собирается датасет для дообучения нейросети.</p>}

      <div className={"drop" + (over ? " over" : "")}
        onClick={() => input.current.click()}
        onDragOver={e => { e.preventDefault(); setOver(true); }}
        onDragLeave={() => setOver(false)}
        onDrop={e => { e.preventDefault(); setOver(false); send([...e.dataTransfer.files]); }}>
        <CloudUpload />
        <b>{busy ? "Загружаю…" : "Перетащите сюда файлы карт или нажмите, чтобы выбрать"}</b>
        <span className="muted">{window.smpDemo ? "JSON или XML АДИС · до 3 файлов по 64 КиБ" : "JSON или XML АДИС, можно сразу несколько файлов"}</span>
        <input ref={input} type="file" multiple accept=".xml,.json,.txt" hidden
          onChange={e => { send([...e.target.files]); e.target.value = ""; }} />
      </div>

      <div className="panel" style={{ marginTop: 20 }}>
        <div className="row" style={{ marginBottom: 10 }}>
          <div>
            <b style={{ fontSize: 18 }}>Размечено {done} из {cards.length}</b>
            <div className="muted small">осталось: {todo}{skipped ? `, пропущено: ${skipped}` : ""}</div>
          </div>
          <span className="sp" />
          <button className="b blue big" onClick={start} disabled={!todo}><PlayArrow /> {done ? "Продолжить разметку" : "Начать разметку"}</button>
        </div>
        <div className="progress">
          <i style={{ width: `${pct(done)}%`, background: "var(--green)" }} />
          <i style={{ width: `${pct(skipped)}%`, background: "#cbd5e1" }} />
        </div>
      </div>

      <div className="tabs">
        {TABS.map(([k, t]) => (
          <button key={k} className={"tab" + (tab === k ? " on" : "")} onClick={() => setTab(k)}>{t}</button>
        ))}
      </div>
      <div className="table">
        <div className="thead"><div>Вызов</div><div>Пациент</div><div>Диагноз</div><div>Разметка</div></div>
        {shown.length === 0 && <div className="tempty">Карт нет.</div>}
        {shown.map(c => (
          <div key={c.id} className="trow" onClick={() => open(c.id)} title="Открыть для разметки">
            <div><b>№{c.callNumber ?? c.id}</b>
            {window.smpDemo && <button className="b" style={{marginLeft:8,color:"#b42318"}} onClick={async e => {
              e.stopPropagation();
              if (!confirm("Удалить карту и её разметку из вашей сессии?")) return;
              try {
                const res = await fetch("/api/store/cards/" + encodeURIComponent(c.id), {method:"DELETE"});
                if (!res.ok) throw new Error();
                await reload();
              } catch { setMsg({text:"Не удалось удалить карту.",bad:true}); }
            }}>Удалить</button>}<div className="muted small">{window.smpDemo ? c.title?.replace(/^\d+ · | \(синтетическая карта\)$/g, "") : c.callDate}</div></div>
            <div>{c.age != null ? `${c.age} л.` : "—"}{c.sex ? `, ${c.sex === "F" ? "жен." : "муж."}` : ""}</div>
            <div>{[c.diagnosis, c.diagnosisText].filter(Boolean).join(" ") || "—"}</div>
            <div><span className={"state " + c.labelState} title={STATE_HINT[c.labelState]}>{STATE[c.labelState]}</span></div>
          </div>
        ))}
      </div>
      <p className="muted small">Фамилии пациентов в АРМ разметки не показываются: для разметки они не нужны и в датасет не попадают.</p>
    </>
  );
}
