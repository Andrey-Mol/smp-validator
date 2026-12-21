import { useEffect, useMemo, useRef, useState } from "react";
import ArrowBack from "@mui/icons-material/ArrowBack";
import ArrowForward from "@mui/icons-material/ArrowForward";
import AutoFixHigh from "@mui/icons-material/AutoFixHigh";
import SkipNext from "@mui/icons-material/SkipNext";
import { FIELDS, LABEL, LABELS, getMarkup, saveMarkup } from "../api.js";

const WORD = /[\p{L}\p{N}]/u;
const EDGE = /[\s.,;:!?()«»"'\-–—/]/u;

/** Позиция точки выделения внутри поля, в символах текста поля. */
function offsetIn(container, node, offset) {
  const r = document.createRange();
  r.selectNodeContents(container);
  r.setEnd(node, offset);
  return r.toString().length;
}

/** Выделение растягивается до целых слов, по краям убираются пробелы и знаки препинания. */
function snap(text, s, e) {
  while (s > 0 && WORD.test(text[s - 1]) && WORD.test(text[s])) s--;
  while (e < text.length && WORD.test(text[e]) && WORD.test(text[e - 1])) e++;
  while (s < e && EDGE.test(text[s])) s++;
  while (e > s && EDGE.test(text[e - 1])) e--;
  return [s, e];
}

/** Текст поля, разбитый на куски по границам отметок; у каждого куска — список отметок, которые его покрывают. */
function segments(text, spans) {
  const cuts = new Set([0, text.length]);
  spans.forEach(s => { cuts.add(s.start); cuts.add(s.start + s.length); });
  const pts = [...cuts].filter(p => p >= 0 && p <= text.length).sort((a, b) => a - b);
  const out = [];
  for (let i = 0; i < pts.length - 1; i++) {
    const a = pts[i], b = pts[i + 1];
    out.push({ a, b, cover: spans.filter(s => s.start <= a && s.start + s.length >= b) });
  }
  return out;
}

export default function LabelScreen({ id, cards, open, afterSave, back, setMsg }) {
  const [data, setData] = useState(null);
  const [answers, setAnswers] = useState({});
  const [spans, setSpans] = useState([]);
  const [comment, setComment] = useState("");
  const [popup, setPopup] = useState(null);     // { x, y, mode: "add", field, start, end } | { x, y, mode: "remove", list }
  const [missing, setMissing] = useState(false);
  const [busy, setBusy] = useState(false);
  const [stale, setStale] = useState(false);
  const textRef = useRef();

  useEffect(() => {
    getMarkup(id).then(d => {
      setData(d);
      const saved = d.label;
      if (saved) {
        setAnswers(saved.labels || {});
        setComment(saved.comment || "");
        // если бригада поменяла текст после разметки, оставляем только отметки, которые всё ещё совпадают с текстом
        const ok = (saved.spans || []).filter(s => (d.texts[s.field] || "").substr(s.start, s.length) === s.text);
        setSpans(ok);
        setStale(d.labelState === "stale");
      }
    }).catch(e => setMsg({ text: e.message, bad: true }));
  }, [id]);

  useEffect(() => {
    const close = e => { if (!e.target.closest?.(".popup") && !e.target.closest?.(".ftext")) setPopup(null); };
    const esc = e => { if (e.key === "Escape") setPopup(null); };
    document.addEventListener("mousedown", close);
    document.addEventListener("keydown", esc);
    return () => { document.removeEventListener("mousedown", close); document.removeEventListener("keydown", esc); };
  }, []);

  const pos = cards.findIndex(c => c.id === id);
  const suggestion = useMemo(() => Object.fromEntries((data?.suggestion || []).map(f => [f.code, f])), [data]);

  if (!data) return <p className="muted">Загрузка карты…</p>;

  function onMouseUp(field, e) {
    const sel = window.getSelection();
    const box = e.currentTarget;
    if (!sel || sel.isCollapsed) {
      // щелчок по отметке — предложить её убрать
      const m = e.target.closest("mark");
      if (m) {
        const list = JSON.parse(m.dataset.spans);
        const r = m.getBoundingClientRect();
        setPopup({ x: r.left, y: r.bottom + 6, mode: "remove", list });
      }
      return;
    }
    if (!box.contains(sel.anchorNode) || !box.contains(sel.focusNode)) {
      setMsg({ text: "Выделяйте текст в пределах одного поля (жалобы, анамнез или эпиданамнез).", bad: true });
      return;
    }
    const text = data.texts[field];
    let s = offsetIn(box, sel.anchorNode, sel.anchorOffset), t = offsetIn(box, sel.focusNode, sel.focusOffset);
    if (s > t) [s, t] = [t, s];
    [s, t] = snap(text, s, t);
    if (t <= s) return;
    const r = sel.getRangeAt(0).getBoundingClientRect();
    setPopup({ x: Math.min(r.left, window.innerWidth - 260), y: r.bottom + 8, mode: "add", field, start: s, end: t });
  }

  function addSpan(code) {
    const { field, start, end } = popup;
    // пересекающиеся отметки того же признака сливаются в одну
    let s = start, e = end;
    const keep = spans.filter(x => {
      const same = x.field === field && x.label === code && x.start <= e && x.start + x.length >= s;
      if (same) { s = Math.min(s, x.start); e = Math.max(e, x.start + x.length); }
      return !same;
    });
    setSpans([...keep, { field, start: s, length: e - s, label: code, text: data.texts[field].slice(s, e) }]);
    setAnswers(a => ({ ...a, [code]: true }));
    setPopup(null);
    window.getSelection()?.removeAllRanges();
  }

  function removeSpan(sp) {
    setSpans(spans.filter(x => !(x.field === sp.field && x.start === sp.start && x.length === sp.length && x.label === sp.label)));
    setPopup(null);
  }

  function answer(code, v) {
    if (v === false && spans.some(s => s.label === code)) {
      if (!confirm(`В тексте отмечены фрагменты «${LABEL[code].title}». Ответить «Нет» и убрать эти отметки?`)) return;
      setSpans(spans.filter(s => s.label !== code));
    }
    setAnswers(a => ({ ...a, [code]: v }));
  }

  function applySuggestion() {
    const has = Object.values(answers).some(v => v != null) || spans.length;
    if (has && !confirm("Заменить ваши ответы и отметки подсказкой нейросети?")) return;
    const a = {}, sp = [];
    for (const l of LABELS) {
      const f = suggestion[l.code];
      a[l.code] = !!f?.present;
      for (const ev of f?.evidence || [])
        sp.push({ field: ev.field, start: ev.start, length: ev.length, label: l.code, text: ev.text });
    }
    setAnswers(a); setSpans(sp);
    setMsg({ text: "Ответы заполнены по подсказке нейросети. Проверьте каждый вопрос: подсказка может ошибаться." });
  }

  async function save(skip) {
    if (!skip) {
      const unanswered = LABELS.filter(l => answers[l.code] == null);
      if (unanswered.length) {
        setMissing(true);
        setMsg({ text: `Ответьте на все вопросы: ${unanswered.map(l => l.title).join(", ")}.`, bad: true });
        return;
      }
      const noFrag = LABELS.filter(l => answers[l.code] === true && !spans.some(s => s.label === l.code));
      if (noFrag.length && !confirm(`Для «${noFrag.map(l => l.title).join("», «")}» ответ «Да», но в тексте ничего не отмечено.\n`
        + "Лучше выделить слова, на которых основан ответ. Сохранить без отметок?")) return;
    }
    setBusy(true);
    try {
      await saveMarkup(id, skip
        ? { skipped: true, labels: {}, spans: [], comment }
        : { skipped: false, labels: answers, spans, comment });
      afterSave(id, skip ? "Карта пропущена." : "Разметка сохранена.");
    } catch (e) { setMsg({ text: e.message, bad: true }); }
    setBusy(false);
  }

  const ctx = data.context;
  const sexAge = [ctx.sex === "F" ? "Пациентка" : ctx.sex === "M" ? "Пациент" : "Пациент(ка)", ctx.age != null ? `${ctx.age} лет` : null]
    .filter(Boolean).join(", ");

  return (
    <>
      <div className="row" style={{ marginBottom: 8 }}>
        <button className="b ghost" onClick={back}><ArrowBack /> К списку</button>
        <h1 style={{ margin: 0 }}>Карта {pos >= 0 ? `${pos + 1} из ${cards.length}` : ""}</h1>
        <span className="sp" />
        {pos > 0 && <button className="b ghost" onClick={() => open(cards[pos - 1].id)}><ArrowBack /> Предыдущая</button>}
        {pos >= 0 && pos < cards.length - 1 && <button className="b ghost" onClick={() => open(cards[pos + 1].id)}>Следующая <ArrowForward /></button>}
      </div>
      <div className="context">
        <span><b>{sexAge}</b></span>
        {ctx.diagnosis && <span>Диагноз: <b>{ctx.diagnosis}</b> {ctx.diagnosisText}</span>}
        {ctx.reason && <span>Повод: {ctx.reason}</span>}
      </div>
      {stale && <div className="msg bad" style={{ position: "static", boxShadow: "none" }}>
        <span>Текст карты изменили после разметки. Проверьте ответы и отметки и сохраните заново.</span></div>}

      <div className="label-layout">
        <div className="panel" ref={textRef}>
          <div className="howto">
            Выделите мышью слова в тексте и выберите, что они означают. Чтобы убрать отметку, нажмите на неё.
          </div>
          {FIELDS.map(f => {
            const text = data.texts[f.key] || "";
            if (!text && f.key === "epidAnamnesis") return null;
            const own = spans.filter(s => s.field === f.key);
            return (
              <div key={f.key}>
                <div className="ftitle">{f.title}</div>
                {text ? (
                  <div className="ftext" onMouseUp={e => onMouseUp(f.key, e)}>
                    {segments(text, own).map(seg => {
                      const piece = text.slice(seg.a, seg.b);
                      if (!seg.cover.length) return <span key={seg.a}>{piece}</span>;
                      const colors = seg.cover.map(s => LABEL[s.label].color);
                      const style = colors.length === 1 ? { background: colors[0] }
                        : { background: `repeating-linear-gradient(135deg, ${colors.map((c, i) => `${c} ${i * 8}px ${(i + 1) * 8}px`).join(", ")})` };
                      return <mark key={seg.a} style={style} data-spans={JSON.stringify(seg.cover)}
                        title={seg.cover.map(s => LABEL[s.label].title).join(", ")}>{piece}</mark>;
                    })}
                  </div>
                ) : <div className="ftext empty">не заполнено</div>}
              </div>
            );
          })}
          <div className="ftitle">Комментарий (необязательно)</div>
          <textarea value={comment} onChange={e => setComment(e.target.value)}
            placeholder="Например: непонятная запись, опечатка в диагнозе…" />
        </div>

        <div>
          {data.suggestion && (
            <button className="b" style={{ width: "100%", marginBottom: 12 }} onClick={applySuggestion}>
              <AutoFixHigh /> Заполнить по подсказке нейросети
            </button>
          )}
          {LABELS.map(l => {
            const v = answers[l.code];
            const frags = spans.filter(s => s.label === l.code);
            const sug = suggestion[l.code];
            return (
              <div key={l.code} className={"q" + (v === true ? " answered-yes" : v === false ? " answered-no" : missing ? " missing" : "")}>
                <h3><span className="sw" style={{ background: l.color }} />{l.question}</h3>
                <div className="help">{l.help}</div>
                <div className="yn">
                  <button className={"yes" + (v === true ? " on" : "")} onClick={() => answer(l.code, true)}>Да</button>
                  <button className={"no" + (v === false ? " on" : "")} onClick={() => answer(l.code, false)}>Нет</button>
                </div>
                {frags.length > 0 && (
                  <div className="frags">
                    {frags.map(s => (
                      <span key={`${s.field}${s.start}`} className="frag" style={{ background: l.color }}>
                        «{s.text}»<button title="Убрать отметку" onClick={() => removeSpan(s)}>×</button>
                      </span>
                    ))}
                  </div>
                )}
                {v === true && !frags.length && <div className="warn">Выделите в тексте слова, где об этом сказано.</div>}
                {sug && (
                  <div className="ai-hint">Нейросеть: <b>{sug.present ? "скорее да" : "скорее нет"}</b> ({Math.round(sug.probability * 100)}%)</div>
                )}
              </div>
            );
          })}
        </div>
      </div>

      <div className="actions">
        <button className="b" onClick={() => save(true)} disabled={busy} title="Если текст непонятен или карта не подходит для обучения">
          <SkipNext /> Пропустить карту
        </button>
        <span className="sp" />
        <button className="b go big" onClick={() => save(false)} disabled={busy}>Сохранить и дальше <ArrowForward /></button>
      </div>

      {popup && (
        <div className="popup" style={{ left: popup.x, top: Math.min(popup.y, window.innerHeight - 300) }}>
          {popup.mode === "add" ? (
            <>
              <div className="ttl">«{data.texts[popup.field].slice(popup.start, popup.end)}» — это:</div>
              {LABELS.map(l => (
                <button key={l.code} className="opt" onClick={() => addSpan(l.code)}>
                  <span className="sw" style={{ background: l.color }} />{l.title}
                </button>
              ))}
            </>
          ) : (
            <>
              <div className="ttl">Убрать отметку?</div>
              {popup.list.map(s => (
                <button key={s.label + s.start} className="opt" onClick={() => removeSpan(s)}>
                  <span className="sw" style={{ background: LABEL[s.label].color }} />Убрать «{LABEL[s.label].title}»: «{s.text}»
                </button>
              ))}
            </>
          )}
        </div>
      )}
    </>
  );
}
