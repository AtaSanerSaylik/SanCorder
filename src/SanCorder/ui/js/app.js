import { call, on } from './rpc.js';
import { setLang, t, dur } from './i18n.js';
import { h, ic, clear, appIcon, tc, toast, debounce } from './ui.js';

// ---------------------------------------------------------------- store + bus
export const store = {
  init: null,
  settings: null,
  state: null,
  stateAt: 0,
  library: [],
  jobs: new Map(),     // itemId -> job
  watchedJobs: new Set(),
  seen: new Set(),
  fresh: new Set(),
};

const subs = new Map();
export const bus = {
  on(name, fn) { if (!subs.has(name)) subs.set(name, new Set()); subs.get(name).add(fn); return () => subs.get(name).delete(fn); },
  emit(name, d) { const s = subs.get(name); if (s) for (const fn of [...s]) { try { fn(d); } catch (e) { console.error(e); } } },
};

// ---------------------------------------------------------------- settings
let settingsRev = 0, savedRev = 0;
const pushSettings = debounce(async () => {
  const rev = settingsRev;
  try {
    const res = await call('settings.save', store.settings);
    if (rev === settingsRev && res) { savedRev = rev; applySettings(res); }
  } catch (e) { if (rev === settingsRev) savedRev = rev; toast(e.message, { err: true }); }
}, 280);

function applySettings(next) {
  if (JSON.stringify(next) === JSON.stringify(store.settings)) return;
  store.settings = next;
  bus.emit('settings', next);
}

/** Settings changed on the native side (an app was picked, a page saved): take them unless a local edit is still on its way. */
function onNativeSettings(next) {
  if (savedRev !== settingsRev) return;
  applySettings(next);
}

/** Mutates a copy of the settings, applies it at once, saves shortly after. */
export function updateSettings(fn) {
  const next = structuredClone(store.settings);
  fn(next);
  const langChanged = next.language !== store.settings.language;
  store.settings = next;
  settingsRev++;
  pushSettings();
  bus.emit('settings', next);
  if (langChanged) { setLang(next.language); renderNav(); renderMonitor(); bus.emit('lang'); remount(); }
}

// ---------------------------------------------------------------- library
export async function loadLibrary() {
  const list = await call('library.list');
  list.sort((a, b) => new Date(b.created) - new Date(a.created));
  if (store.seen.size) for (const it of list) if (!store.seen.has(it.id)) store.fresh.add(it.id);
  for (const it of list) store.seen.add(it.id);
  store.library = list;
  bus.emit('library', list);
}
const reloadLibrary = debounce(() => loadLibrary().catch(() => {}), 150);

// ---------------------------------------------------------------- navigation
const PAGES = {
  gallery: () => import('./pages/gallery.js'),
  editor: () => import('./pages/editor.js'),
  capture: () => import('./pages/capture.js'),
  audio: () => import('./pages/audio.js'),
  settings: () => import('./pages/settings.js'),
};
const NAV = [['gallery', 'gallery', 'nav.gallery'], ['capture', 'capture', 'nav.capture'], ['audio', 'audio', 'nav.audio'], ['settings', 'settings', 'nav.settings']];
let current = { name: null, arg: null, cleanup: null };
let navSeq = 0;

export async function go(name, arg) {
  const seq = ++navSeq;
  const mod = (await PAGES[name]()).default;
  if (seq !== navSeq) return;
  if (current.cleanup) { try { current.cleanup(); } catch (e) { console.error(e); } }
  const main = clear(document.getElementById('main'));
  const root = h('div', { class: name === 'editor' ? 'editor' : 'page' });
  main.append(root);
  current = { name, arg, cleanup: null };
  current.cleanup = (await mod.mount(root, arg)) || null;
  renderNav();
}

function remount() { if (current.name) go(current.name, current.arg); }

function renderNav() {
  const nav = clear(document.getElementById('nav'));
  const active = current.name === 'editor' ? 'gallery' : current.name;
  for (const [id, icn, key] of NAV) {
    const b = h('button', { type: 'button', class: id === active ? 'on' : '', 'aria-current': id === active ? 'page' : null }, ic(icn, 19), h('span', null, t(key)));
    b.addEventListener('click', () => go(id));
    nav.append(b);
  }
}

// ---------------------------------------------------------------- sidebar monitor
let monTimer = 0;
export function renderMonitor() {
  const el = document.getElementById('monitor');
  const st = store.state, s = store.settings;
  if (!st || !s) return;
  clear(el);

  let tallyCls = '', status;
  const watching = st.watching || [];
  if (st.recording) { tallyCls = 'live'; status = t('mon.recording'); }
  else if (st.saving) { tallyCls = 'armed'; status = t('mon.saving'); }
  else if (st.phase === 'buffering') { tallyCls = 'armed'; status = s.replay.enabled ? t('mon.buffering') : t('mon.idle'); }
  else if (st.phase === 'nosource') status = t('mon.nosource');
  else if (st.phase === 'waiting') status = watching.length > 1 ? t('mon.waitingMany', { app: watching[0], n: watching.length - 1 }) : t('mon.waiting', { app: st.targetName || '' });
  else if (st.phase === 'error') { tallyCls = 'err'; status = t('mon.error'); }
  else status = s.replay.enabled ? t('mon.idle') : t('mon.replayOff');
  el.append(h('div', { class: 'mon-status' }, h('span', { class: 'tally ' + tallyCls }), h('span', null, status)));

  const isScreen = st.targetMode !== 'window';
  const name = isScreen ? t('c.wholeScreen') : (st.targetName || t('mon.choose'));
  const sub = st.width ? `${st.width}×${st.height}  ${st.fps} fps` : '';
  const target = h('button', { type: 'button', class: 'mon-target', title: t('c.source') },
    isScreen || !st.targetName ? h('span', { class: 'appmono', style: { width: '22px', height: '22px' } }, ic(isScreen ? 'monitor' : 'window', 14)) : appIcon(st.targetIcon, name, 22),
    h('div', { class: 'grow' }, h('div', { class: 't1' }, name), sub ? h('div', { class: 't2 num' }, sub) : null));
  target.addEventListener('click', () => go('capture'));
  el.append(target);

  if (st.recording) {
    const clock = h('div', { class: 'rec-clock' }, tc(recNow(), 0));
    el.append(clock);
    clearInterval(monTimer);
    monTimer = setInterval(() => { clock.textContent = tc(recNow(), 0); }, 250);
  } else clearInterval(monTimer);

  const canClip = st.phase === 'buffering' && !st.saving;
  const clipB = h('button', { type: 'button', class: 'mbtn', disabled: !canClip, title: s.hotkeys.saveReplay }, ic('replay', 17), h('span', null, t('mon.clip')));
  clipB.addEventListener('click', () => call('engine.saveReplay'));
  const recB = h('button', { type: 'button', class: 'mbtn rec' + (st.recording ? ' on' : ''), title: s.hotkeys.toggleRecord },
    ic(st.recording ? 'stop' : 'rec', 17), h('span', null, st.recording ? t('mon.stop') : t('mon.rec')));
  recB.addEventListener('click', () => call('engine.toggleRecord'));
  const shotB = h('button', { type: 'button', class: 'mbtn', title: t('mon.shot') + '  ' + (s.hotkeys.screenshot || ''), 'aria-label': t('mon.shot') }, ic('camera', 17));
  shotB.addEventListener('click', () => call('engine.screenshot').catch((e) => toast(e.message, { err: true })));
  el.append(h('div', { class: 'mon-actions' }, clipB, recB, shotB));
}

function recNow() {
  const st = store.state;
  return st.recordSeconds + (performance.now() - store.stateAt) / 1000;
}

let lastMonKey = '';
function onState(st) {
  store.state = st;
  store.stateAt = performance.now();
  // state arrives often; rebuild the block only when something it shows changed
  const key = JSON.stringify([st.phase, st.recording, st.saving, st.targetName, st.targetMode, st.targetIcon, st.width, st.height, st.fps, st.watching, store.settings?.language, store.settings?.hotkeys, store.settings?.replay?.enabled]);
  if (key !== lastMonKey) { lastMonKey = key; renderMonitor(); }
  bus.emit('state', st);
}

// ---------------------------------------------------------------- jobs
function onJob(j) {
  if (j.state === 'running') store.jobs.set(j.itemId, j);
  else store.jobs.delete(j.itemId);
  bus.emit('job', j);
  if (store.watchedJobs.has(j.id)) { if (j.state !== 'running') store.watchedJobs.delete(j.id); return; }
  if (j.state === 'done' && j.kind === 'export') toast(t('x.done'), { action: { label: t('x.show'), run: () => call('item.reveal', { id: j.resultId || j.itemId }) } });
  else if (j.state === 'done' && j.kind === 'trim') toast(t('e.trimmed'));
  else if (j.state === 'error') toast((j.kind === 'export' ? t('x.failed') : t('err.generic')) + (j.error ? ': ' + j.error : ''), { err: true, ms: 7000 });
}

// ---------------------------------------------------------------- boot
async function boot() {
  const init = await call('app.init');
  store.init = init;
  store.settings = init.settings;
  store.state = init.state;
  store.stateAt = performance.now();
  setLang(init.settings.language);

  on('state', onState);
  on('library', () => reloadLibrary());
  on('job', onJob);
  on('hotkeys', (hk) => { if (store.state) store.state.hotkeys = hk; bus.emit('hotkeys', hk); });
  on('notice', (n) => bus.emit('notice', n));
  on('settings', onNativeSettings);

  await loadLibrary();
  renderNav();
  renderMonitor();
  const tg = init.settings.target || {};
  const first = !store.library.length && tg.mode === 'window' && !(tg.apps || []).length;
  await go(first ? 'capture' : 'gallery');

  // the engine may still be probing encoders when the page opens
  setTimeout(async () => { try { const i = await call('app.init'); store.init.encoders = i.encoders; bus.emit('encoders'); } catch { } }, 2500);
}

document.addEventListener('contextmenu', (e) => { if (!e.target.closest('input, textarea')) e.preventDefault(); });
boot().catch((e) => { document.body.append(h('pre', { style: { color: '#ff7a6b', padding: '20px' } }, String(e && e.stack || e))); });

export { dur };
