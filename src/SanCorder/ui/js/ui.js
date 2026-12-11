import { icon } from './icons.js';
import { t, locale } from './i18n.js';

export function h(tag, attrs, ...kids) {
  const el = document.createElement(tag);
  if (attrs) {
    for (const [k, v] of Object.entries(attrs)) {
      if (v == null || v === false) continue;
      if (k === 'class') el.className = v;
      else if (k === 'style' && typeof v === 'object') Object.assign(el.style, v);
      else if (k.startsWith('on') && typeof v === 'function') el.addEventListener(k.slice(2).toLowerCase(), v);
      else if (k === 'value' || k === 'checked' || k === 'disabled' || k === 'selected') el[k] = v;
      else el.setAttribute(k, v === true ? '' : v);
    }
  }
  add(el, kids);
  return el;
}

function add(el, kids) {
  for (const k of kids) {
    if (k == null || k === false) continue;
    if (Array.isArray(k)) add(el, k);
    else el.append(k instanceof Node ? k : document.createTextNode(String(k)));
  }
}

export const ic = (name, size, cls) => {
  const s = document.createElement('span');
  s.style.display = 'contents';
  s.innerHTML = icon(name, size, cls);
  return s.firstElementChild;
};

export function clear(el) { while (el.firstChild) el.firstChild.remove(); return el; }

export function btn(label, opts = {}) {
  const b = h('button', { class: 'btn ' + (opts.cls || ''), type: 'button', title: opts.title, disabled: opts.disabled, onclick: opts.onClick });
  if (opts.icon) b.append(ic(opts.icon, opts.iconSize || 17));
  if (label) b.append(h('span', null, label));
  return b;
}

export function iconBtn(name, title, onClick, cls = '') {
  return h('button', { class: 'btn icon ghost ' + cls, type: 'button', title, 'aria-label': title, onclick: onClick }, ic(name, 18));
}

export function toggle(checked, onChange, opts = {}) {
  const input = h('input', { type: 'checkbox', checked: !!checked, disabled: opts.disabled, 'aria-label': opts.label });
  input.addEventListener('change', () => onChange(input.checked));
  const el = h('label', { class: 'toggle' }, input, h('span'));
  el.set = (v) => { input.checked = !!v; };
  return el;
}

export function seg(options, value, onChange, cls = '') {
  const el = h('div', { class: 'seg ' + cls, role: 'radiogroup' });
  const buttons = options.map(([v, label, extra]) => {
    const b = h('button', { type: 'button', role: 'radio', class: (v === value ? 'on ' : '') + (extra || '') }, label);
    b.addEventListener('click', () => { el.set(v); onChange(v); });
    b._v = v;
    return b;
  });
  el.append(...buttons);
  el.set = (v) => buttons.forEach((b) => { b.classList.toggle('on', b._v === v); b.setAttribute('aria-checked', b._v === v); });
  el.set(value);
  return el;
}

export function select(options, value, onChange, cls = '') {
  const el = h('select', { class: 'select ' + cls });
  for (const [v, label] of options) el.append(h('option', { value: v ?? '' }, label));
  el.value = value ?? '';
  el.addEventListener('change', () => onChange(el.value));
  return el;
}

/** Slider. Optional live meter drawn under the track. */
export function range({ min = 0, max = 1, step = 0.01, value = 0, onInput, onChange, meter = false, disabled = false, label }) {
  const input = h('input', { type: 'range', min, max, step, disabled, 'aria-label': label });
  input.value = value;
  const fill = h('div', { class: 'fill' });
  const m = meter ? h('div', { class: 'meter' }) : null;
  const el = h('div', { class: 'range' + (meter ? ' has-meter' : '') }, h('div', { class: 'rtrack' }, fill, m), input);
  const paint = () => { fill.style.width = ((input.value - min) / (max - min)) * 100 + '%'; };
  input.addEventListener('input', () => { paint(); onInput && onInput(parseFloat(input.value)); });
  input.addEventListener('change', () => onChange && onChange(parseFloat(input.value)));
  input.addEventListener('dblclick', () => { if (el.reset != null) { input.value = el.reset; paint(); onInput && onInput(el.reset); onChange && onChange(el.reset); } });
  paint();
  el.input = input;
  el.set = (v) => { input.value = v; paint(); };
  el.level = (lin) => {
    if (!m) return;
    const pct = levelPct(lin);
    m.style.width = pct + '%';
    m.classList.toggle('hot', lin > 0.94);
  };
  return el;
}

/** linear peak -> 0..100 on a -60..0 dB scale */
export function levelPct(lin) {
  if (!(lin > 0.001)) return 0;
  const db = 20 * Math.log10(lin);
  return Math.max(0, Math.min(100, ((db + 60) / 60) * 100));
}

export function meterBar() {
  const i = h('i');
  const el = h('div', { class: 'meterbar' }, i);
  el.level = (lin) => { i.style.width = levelPct(lin) + '%'; i.classList.toggle('hot', lin > 0.94); };
  return el;
}

export function field(title, desc, control, cls = '') {
  return h('div', { class: 'field ' + cls },
    h('div', { class: 'label' }, h('div', { class: 't' }, title), desc ? h('div', { class: 'd' }, desc) : null),
    control);
}

export function section(title, lead, ...kids) {
  return h('section', { class: 'section' }, h('h2', null, title), lead ? h('p', { class: 'lead' }, lead) : null, ...kids);
}

export function disclosure(label, open, onToggle) {
  const b = h('button', { type: 'button', class: 'disclose' + (open ? ' open' : '') }, h('span', null, label), ic('chevron', 15));
  b.addEventListener('click', () => { b.classList.toggle('open'); onToggle(b.classList.contains('open')); });
  return b;
}

export function keys(combo) {
  if (!combo) return h('span', { class: 'faint' }, t('s.hkNone'));
  return h('span', { class: 'keys' }, combo.split('+').map((k) => h('span', { class: 'kbd' }, k === 'Win' ? '⊞' : k)));
}

export function appIcon(src, name, size) {
  if (src) return h('img', { src, alt: '', width: size, height: size, draggable: 'false' });
  const ch = (name || '?').trim().charAt(0).toUpperCase();
  return h('span', { class: 'appmono', style: size ? { width: size + 'px', height: size + 'px' } : null }, ch);
}

export function vfWrap(el) { el.classList.add('vf'); el.append(h('span', { class: 'vf2' })); return el; }

// ---------------------------------------------------------------- formatting

export function tc(sec, dec = 0) {
  if (!isFinite(sec) || sec < 0) sec = 0;
  const h_ = Math.floor(sec / 3600), m = Math.floor((sec % 3600) / 60), s = sec % 60;
  const ss = dec ? s.toFixed(dec).padStart(3 + dec, '0') : String(Math.floor(s)).padStart(2, '0');
  return (h_ ? h_ + ':' + String(m).padStart(2, '0') : String(m)) + ':' + ss;
}

export function bytes(b) {
  if (!b || b < 0) return '0 MB';
  const nf = (v, d) => v.toLocaleString(locale(), { maximumFractionDigits: d, minimumFractionDigits: 0 });
  if (b >= 1e9) return nf(b / 1e9, 1) + ' GB';
  if (b >= 1e6) return nf(b / 1e6, b >= 1e8 ? 0 : 1) + ' MB';
  return nf(Math.max(1, b / 1e3), 0) + ' KB';
}

export function clockTime(d) { return new Date(d).toLocaleTimeString(locale(), { hour: '2-digit', minute: '2-digit' }); }

export function dayLabel(d) {
  const x = new Date(d); const now = new Date();
  const k = (q) => new Date(q.getFullYear(), q.getMonth(), q.getDate()).getTime();
  const diff = Math.round((k(now) - k(x)) / 86400000);
  if (diff === 0) return t('g.today');
  if (diff === 1) return t('g.yesterday');
  const opts = { day: 'numeric', month: 'long', weekday: 'long' };
  if (x.getFullYear() !== now.getFullYear()) opts.year = 'numeric';
  return x.toLocaleDateString(locale(), opts);
}

export function longDate(d) {
  return new Date(d).toLocaleString(locale(), { day: 'numeric', month: 'long', hour: '2-digit', minute: '2-digit' });
}

// ---------------------------------------------------------------- sheet + toast

export function sheet({ title, body, foot, wide = false, onClose, dismissable = true }) {
  const layer = document.getElementById('layer');
  const close = () => {
    document.removeEventListener('keydown', onKey, true);
    scrim.remove();
    onClose && onClose();
  };
  const onKey = (e) => { if (e.key === 'Escape' && dismissable) { e.stopPropagation(); close(); } };
  const head = h('div', { class: 'sheet-head' }, h('h2', null, title), iconBtn('x', t('x.close'), () => close()));
  const box = h('div', { class: 'sheet' + (wide ? ' wide' : ''), role: 'dialog', 'aria-modal': 'true', 'aria-label': title }, head, body, foot);
  const scrim = h('div', { class: 'scrim' }, box);
  scrim.addEventListener('mousedown', (e) => { if (e.target === scrim && dismissable) close(); });
  document.addEventListener('keydown', onKey, true);
  layer.append(scrim);
  return { close, box, head };
}

/**
 * Small context menu at (x, y). items: { label, icon, run, danger } or 'sep'.
 * Closes on choice, Escape, a click elsewhere, scroll or window blur. Arrow keys move, Enter picks.
 */
export function menu(x, y, items) {
  const layer = document.getElementById('layer');
  closeMenus();
  const el = h('div', { class: 'menu', role: 'menu' });
  const buttons = [];
  for (const it of items) {
    if (!it) continue;
    if (it === 'sep') { el.append(h('div', { class: 'menu-sep', role: 'separator' })); continue; }
    const b = h('button', { type: 'button', role: 'menuitem', class: 'menu-item' + (it.danger ? ' danger' : '') }, it.icon ? ic(it.icon, 16) : h('span', { class: 'menu-ic' }), h('span', null, it.label));
    b.addEventListener('click', () => { close(); it.run(); });
    buttons.push(b);
    el.append(b);
  }
  layer.append(el);
  const r = el.getBoundingClientRect();
  el.style.left = Math.max(6, Math.min(x, window.innerWidth - r.width - 6)) + 'px';
  el.style.top = Math.max(6, Math.min(y, window.innerHeight - r.height - 6)) + 'px';
  buttons[0] && buttons[0].focus({ preventScroll: true });

  const onDown = (e) => { if (!el.contains(e.target)) close(); };
  const onKey = (e) => {
    const i = buttons.indexOf(document.activeElement);
    if (e.key === 'Escape') { e.stopPropagation(); close(); }
    else if (e.key === 'ArrowDown') { e.preventDefault(); buttons[(i + 1) % buttons.length].focus(); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); buttons[(i - 1 + buttons.length) % buttons.length].focus(); }
  };
  const close = () => {
    el.remove();
    document.removeEventListener('pointerdown', onDown, true);
    document.removeEventListener('keydown', onKey, true);
    document.removeEventListener('scroll', close, true);
    window.removeEventListener('blur', close);
    window.removeEventListener('resize', close);
  };
  el._close = close;
  setTimeout(() => {
    document.addEventListener('pointerdown', onDown, true);
    document.addEventListener('scroll', close, true);
    window.addEventListener('blur', close);
    window.addEventListener('resize', close);
  });
  document.addEventListener('keydown', onKey, true);
  return { close };
}

export function closeMenus() {
  for (const m of document.querySelectorAll('#layer .menu')) m._close ? m._close() : m.remove();
}

export function toast(text, opts = {}) {
  const host = document.getElementById('toasts');
  const el = h('div', { class: 'toast' + (opts.err ? ' err' : '') }, opts.err ? ic('warn', 17) : null, h('span', { class: 'grow' }, text));
  if (opts.action) el.append(btn(opts.action.label, { cls: 'sm ghost', onClick: () => { opts.action.run(); el.remove(); } }));
  host.append(el);
  setTimeout(() => el.remove(), opts.ms || (opts.action ? 6000 : 3200));
}

export function debounce(fn, ms) {
  let id = 0;
  const d = (...a) => { clearTimeout(id); id = setTimeout(() => fn(...a), ms); };
  d.flush = (...a) => { clearTimeout(id); fn(...a); };
  return d;
}
