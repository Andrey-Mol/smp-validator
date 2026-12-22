import { useEffect, useState } from "react";
import Download from "@mui/icons-material/Download";
import { LABELS, exportUrl, model, stats } from "../api.js";

export default function DatasetScreen({ setMsg }) {
  const [s, setS] = useState(null);
  const [m, setM] = useState(null);

  useEffect(() => {
    stats().then(setS).catch(e => setMsg({ text: e.message, bad: true }));
    model().then(setM).catch(() => setM(null));
  }, []);

  if (!s) return <p className="muted">Загрузка…</p>;
  const max = Math.max(1, ...Object.values(s.positives));
  const tr = m?.info?.training;

  return (
    <>
      <h1>Датасет и модель</h1>
      {window.smpDemo ? <p className="lead">Экспорт включает только полностью размеченные карты вашей сессии. Проверьте текст перед передачей файла.</p> : <p className="lead">Размеченные карты выгружаются одним файлом. По нему нейросеть дообучается, и новая модель ставится на сервер.</p>}

      <div className="stats">
        <div className="stat"><div className="v">{s.total}</div><div className="k">карт загружено</div></div>
        <div className="stat"><div className="v" style={{ color: "#15803d" }}>{s.done}</div><div className="k">размечено</div></div>
        <div className="stat"><div className="v">{s.todo}</div><div className="k">ещё не размечено</div></div>
        <div className="stat"><div className="v" style={{ color: "#94a3b8" }}>{s.skipped}</div><div className="k">пропущено</div></div>
        {s.stale > 0 && <div className="stat"><div className="v" style={{ color: "#b45309" }}>{s.stale}</div><div className="k">нужно проверить заново</div></div>}
      </div>

      <div className="panel">
        <h2>Сколько примеров каждого признака</h2>
        <div className="bars">
          {LABELS.map(l => (
            <div className="line" key={l.code}>
              <span>{l.title}</span>
              <div className="track"><i style={{ width: `${(100 * s.positives[l.code]) / max}%`, background: l.ink }} /></div>
              <b>{s.positives[l.code]}</b>
            </div>
          ))}
        </div>
        <p className="muted small">Чтобы модель хорошо научилась, нужны и карты, где признак есть, и карты, где его нет.
          Если признака мало, стоит загрузить и разметить карты с ним.</p>
        <div className="row" style={{ marginTop: 12 }}>
          <a className="b blue big" href={exportUrl} download aria-disabled={!s.done}
            onClick={e => { if (!s.done) { e.preventDefault(); setMsg({ text: "Пока нет размеченных карт.", bad: true }); } }}>
            <Download /> Скачать датасет ({s.done} карт)
          </a>
          <span className="muted small">файл .jsonl: текст карты, ответы и отмеченные фрагменты; перед передачей проверьте свободный текст на персональные данные</span>
        </div>
      </div>

      {!window.smpDemo && <div className="panel">
        <h2>Как обновить модель</h2>
        <ol className="steps">
          <li>Скачайте датасет кнопкой выше и передайте файл разработчику.</li>
          <li>Разработчик дообучает модель: <code>python ml/retrain.py --markup dataset.jsonl</code> (около 15 минут на обычном компьютере).</li>
          <li>Новая модель кладётся на сервер командой <code>deploy/update-model.sh</code> — сервис подхватывает её без перезапуска.</li>
          <li>После обновления здесь изменятся дата и отпечаток модели.</li>
        </ol>
      </div>}

      <div className="panel">
        <h2>Модель на сервере</h2>
        {m ? (
          <dl className="kv">
            <dt>Состояние</dt><dd>{m.status === "loaded" ? "работает" : m.status}</dd>
            <dt>Загружена</dt><dd>{m.loadedAt ? new Date(m.loadedAt).toLocaleString("ru-RU") : "—"}</dd>
            {!window.smpDemo && <><dt>Файл</dt><dd>{m.info?.file} · {m.info?.sizeMb} МБ · от {m.info?.modified}</dd>
            <dt>Отпечаток (SHA-256)</dt><dd><code>{m.info?.sha256}</code></dd></>}
            {tr && <>
              <dt>Обучена</dt><dd>{tr.trainedAt}</dd>
              <dt>Обучающих примеров</dt><dd>{tr.trainExamples} (из них размеченных в АРМ: {tr.markupExamples})</dd>
              {tr.test && <><dt>Качество (macro-F1)</dt><dd>{tr.test.macro_f1}</dd></>}
            </>}
          </dl>
        ) : <p className="muted">Сведения о модели недоступны.</p>}
      </div>
    </>
  );
}
