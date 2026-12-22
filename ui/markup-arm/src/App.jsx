import { useEffect, useState } from "react";
import EditNote from "@mui/icons-material/EditNote";
import ListAlt from "@mui/icons-material/ListAlt";
import Draw from "@mui/icons-material/Draw";
import Storage from "@mui/icons-material/Storage";
import { listCards } from "./api.js";
import CardsScreen from "./components/CardsScreen.jsx";
import LabelScreen from "./components/LabelScreen.jsx";
import DatasetScreen from "./components/DatasetScreen.jsx";

// Открытая карта хранится в адресе (?card=…), чтобы обновление страницы не сбрасывало работу.
function syncUrl(id) {
  const u = new URL(location.href);
  if (id) u.searchParams.set("card", id); else u.searchParams.delete("card");
  history.replaceState(null, "", u);
}
const urlCard = new URLSearchParams(location.search).get("card");

/** Очередь разметки: сначала неразмеченные и устаревшие, по порядку списка. */
export const needsWork = c => c.labelState === "none" || c.labelState === "stale";

export default function App() {
  const [view, setView] = useState(urlCard ? "label" : "cards");
  const [cards, setCards] = useState([]);
  const [current, setCurrent] = useState(urlCard);
  const [msg, setMsg] = useState(null);   // { text, bad }

  async function reload() {
    try { const list = await listCards(); setCards(list); return list; }
    catch (e) { setMsg({ text: e.message, bad: true }); return cards; }
  }
  useEffect(() => { reload(); }, []);

  function open(id) { setCurrent(id); setView("label"); syncUrl(id); setMsg(null); }
  function go(v) { setView(v); if (v !== "label") syncUrl(null); setMsg(null); }

  function startNext() {
    const next = cards.find(needsWork);
    if (next) open(next.id);
    else setMsg({ text: "Все загруженные карты уже размечены." });
  }

  // после сохранения — следующая карта, которую ещё нужно разметить
  async function afterSave(savedId, text) {
    const list = await reload();
    const i = list.findIndex(c => c.id === savedId);
    const order = [...list.slice(i + 1), ...list.slice(0, Math.max(i, 0))];
    const next = order.find(needsWork);
    if (next) { open(next.id); setMsg({ text }); }
    else { go("cards"); setMsg({ text: text + " Все карты размечены." }); }
  }

  return (


    <div className="app">
      <nav>
        <div className="logo"><EditNote /></div>
        <div className="app-name">АРМ разметки<br /><span className="muted small" style={{ fontWeight: 400 }}>карты вызова СМП</span></div>
        <button className={view === "cards" ? "on" : ""} onClick={() => go("cards")}><ListAlt /> Карты</button>
        <button className={view === "label" ? "on" : ""} onClick={() => (current ? setView("label") : startNext())}><Draw /> Разметка</button>
        <button className={view === "dataset" ? "on" : ""} onClick={() => go("dataset")}><Storage /> Датасет и модель</button>
        {window.smpDemo && <button onClick={window.resetDemo}>Сбросить демо</button>}
        <div className="nav-foot">
          <a href="/brigade/">АРМ бригады</a> · <a href="/">главная</a>
        </div>
      </nav>
      <main>
        {window.smpDemo && <div style={{background:"#fff3d4", color:"#62400b", padding:10, textAlign:"center"}}>Демо · Не вводите реальные данные. Разметка удаляется после 30 минут бездействия.</div>}
        {msg && (
          <div className={"msg" + (msg.bad ? " bad" : "")}>
            <span>{msg.text}</span>
            <button className="x" onClick={() => setMsg(null)} aria-label="Закрыть">×</button>
          </div>
        )}
        {view === "cards" && <CardsScreen cards={cards} reload={reload} open={open} start={startNext} setMsg={setMsg} />}
        {view === "label" && current && (
          <LabelScreen key={current} id={current} cards={cards} open={open} afterSave={afterSave}
            back={() => go("cards")} setMsg={setMsg} />
        )}
        {view === "dataset" && <DatasetScreen setMsg={setMsg} />}
      </main>
    </div>
  );
}
