// Shared fine-tune panel for a track's filters (editor tracks and the mic defaults).
import { t } from './i18n.js';
import { h, range, toggle } from './ui.js';

export const AUTO = {
  mic: { leveler: true, levelerTarget: -20, gate: true, gateThreshold: -55, comp: true, threshold: -24, ratio: 3.5, attack: 5, release: 140, makeup: 7, limiter: true, ceiling: -1 },
  app: { leveler: false, levelerTarget: -20, gate: false, gateThreshold: -52, comp: true, threshold: -18, ratio: 2, attack: 10, release: 220, makeup: 3, limiter: true, ceiling: -1 },
};

export const autoFor = (kind) => ({ ...AUTO[kind === 'mic' ? 'mic' : 'app'] });

const GROUPS = [
  ['gate', 'fx.gate', [['gateThreshold', 'fx.threshold', -80, -20, 1, 'dB']]],
  ['leveler', 'fx.leveler', [['levelerTarget', 'fx.target', -32, -10, 1, 'dB']]],
  ['comp', 'fx.comp', [
    ['threshold', 'fx.threshold', -50, 0, 1, 'dB'],
    ['ratio', 'fx.ratio', 1, 12, 0.1, ':1'],
    ['attack', 'fx.attack', 0.5, 100, 0.5, 'ms'],
    ['release', 'fx.release', 20, 1000, 5, 'ms'],
    ['makeup', 'fx.makeup', 0, 24, 0.5, 'dB'],
  ]],
  ['limiter', 'fx.limiter', [['ceiling', 'fx.ceiling', -12, 0, 0.1, 'dB']]],
];

function fmt(v, unit) {
  const n = Math.abs(v) >= 100 || Number.isInteger(v) ? Math.round(v) : v.toFixed(1);
  return unit === ':1' ? `${n}:1` : `${n} ${unit}`;
}

/**
 * mix: { auto, filters }. onChange(mix) fires on every move.
 * Touching a control while on auto switches to manual, starting from the auto values.
 */
export function fxPanel(mix, kind, onChange) {
  const el = h('div', { class: 'fx' });
  const shown = () => ({ ...autoFor(kind), ...(mix.filters || {}) });
  const controls = [];

  // touching a control keeps the values shown (automatic or not) and makes them manual from there on
  const takeManual = () => {
    mix.auto = false;
    mix.filters = { ...autoFor(kind), ...(mix.filters || {}) };
  };

  for (const [key, label, params] of GROUPS) {
    const f0 = shown();
    const tg = toggle(f0[key], (v) => { takeManual(); mix.filters[key] = v; onChange(mix); }, { label: t(label) });
    const group = h('div', { class: 'fx-group' }, h('div', { class: 'gh' }, h('span', null, t(label)), tg));
    controls.push(() => tg.set(shown()[key]));
    for (const [pk, pl, min, max, step, unit] of params) {
      const val = h('span', { class: 'num' }, fmt(f0[pk], unit));
      const r = range({
        min, max, step, value: f0[pk], label: t(pl),
        onInput: (v) => { takeManual(); mix.filters[pk] = v; val.textContent = fmt(v, unit); onChange(mix); },
      });
      r.reset = autoFor(kind)[pk];
      group.append(h('div', { class: 'fx-row' }, h('span', null, t(pl)), r, val));
      controls.push(() => { const v = shown()[pk]; r.set(v); val.textContent = fmt(v, unit); });
    }
    el.append(group);
  }
  el.refresh = () => controls.forEach((c) => c());
  return el;
}
