// 화면 언어 (FN-040, NFR-16, SET-09). 문구는 js/lang/ko.js, js/lang/en.js에 두고 여기서는 고르기만 한다.
//  - 로그인 뒤에는 서버 설정(GET /api/me/settings)의 language를 따른다.
//  - 로그인 전에는 이 브라우저에 마지막으로 쓴 언어를 쓴다. 없으면 한국어.
//  - 날짜와 시간은 고른 언어의 형식으로 보여 준다.
"use strict";
const PuzzleI18n = (() => {
  const LANGS = ["ko", "en"];
  const LOCALE = { ko: "ko-KR", en: "en-US" };
  const KEY = "puzzle.lang";
  const warned = new Set();
  let lang = "ko";
  try { if (LANGS.includes(localStorage.getItem(KEY))) lang = localStorage.getItem(KEY); } catch { /* 저장소를 쓸 수 없음 */ }
  document.documentElement.lang = lang;

  // 고른 언어에 없는 문구는 한국어로, 한국어에도 없으면 키를 그대로 보여 준다.
  function t(key, vars) {
    const dict = window.PuzzleLang || {};
    let text = dict[lang]?.[key] ?? dict.ko?.[key];
    if (text === undefined) {
      if (!warned.has(key)) { warned.add(key); console.warn("번역 문구 없음:", key); }
      text = key;
    }
    return vars ? text.replace(/\{(\w+)\}/g, (m, k) => (k in vars ? String(vars[k]) : m)) : text;
  }

  function set(next) {
    if (!LANGS.includes(next)) return false;
    const changed = next !== lang;
    lang = next;
    document.documentElement.lang = lang;
    try { localStorage.setItem(KEY, lang); } catch { /* 저장소를 쓸 수 없음 */ }
    if (changed) cache.clear();
    return changed;
  }

  const cache = new Map();
  const fmt = (name, opts) => (d) => {
    if (!cache.has(name)) cache.set(name, new Intl.DateTimeFormat(LOCALE[lang], opts));
    return cache.get(name).format(d);
  };

  return {
    t,
    set,
    get lang() { return lang; },
    other: () => (lang === "ko" ? "en" : "ko"),
    time: fmt("time", { hour: "numeric", minute: "2-digit" }),
    day: fmt("day", { year: "numeric", month: "long", day: "numeric", weekday: "long" }),
    until: fmt("until", { month: "long", day: "numeric", hour: "numeric", minute: "2-digit" }),
    date: fmt("date", { year: "numeric", month: "short", day: "numeric" }),
  };
})();
window.t = PuzzleI18n.t;
