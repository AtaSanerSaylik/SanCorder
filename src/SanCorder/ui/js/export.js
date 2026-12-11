import { call } from './rpc.js';
import { store, bus, updateSettings } from './app.js';
import { t } from './i18n.js';
import { h, ic, btn, sheet, toggle, bytes, tc, clear } from './ui.js';

const SIZES = [null, 10, 25, 50, 100, 'custom'];
let lastChoice = null;
let lastCustom = 20;

export function openExport(item) {
  let choice = lastChoice;
  let custom = lastCustom;
  let includeCam = !!(item.cam && item.cam.enabled);
  const estimates = new Map();
  const s = store.settings;
  const folder = () => store.settings.output.videoFolder || store.init.defaults.videoFolder;

  const body = h('div', { class: 'sheet-body' });
  const foot = h('div', { class: 'sheet-foot' });
  const sizes = h('div', { class: 'sizes' });
  const spec = h('div', { class: 'specline' });
  const warn = h('div', { class: 'warnbox hidden', style: { marginTop: '12px' } }, ic('warn', 17), h('span', null, t('x.tooSmall')));
  const nameInput = h('input', { class: 'input', style: { width: '100%' }, value: item.baseName, spellcheck: 'false' });
  const pathText = h('span', { class: 'p' }, folder());
  const pathRow = h('div', { class: 'pathrow' }, ic('folder', 16), pathText,
    btn(t('x.change'), { cls: 'sm ghost', onClick: async () => {
      const p = await call('dialog.folder', { initial: folder() });
      if (p) { updateSettings((x) => { x.output.videoFolder = p; }); pathText.textContent = p; }
    } }));

  const targetMB = () => (choice === 'custom' ? custom : choice);

  function sizeButton(v) {
    const b = h('button', { type: 'button', class: 'size' + (v === choice ? ' on' : '') });
    const sub = h('span', { class: 'b' }, '');
    if (v === null) b.append(h('span', { class: 'a' }, t('x.original')), sub);
    else if (v === 'custom') {
      const inp = h('input', { type: 'number', min: 1, max: 4000, value: custom, 'aria-label': t('x.custom') });
      inp.addEventListener('input', () => { custom = Math.max(1, parseFloat(inp.value) || 1); lastCustom = custom; choice = 'custom'; paintSel(); refreshEstimate('custom'); });
      inp.addEventListener('click', (e) => e.stopPropagation());
      b.append(h('span', { class: 'a', style: { display: 'flex', alignItems: 'baseline', gap: '4px' } }, inp, 'MB'), sub);
    } else b.append(h('span', { class: 'a' }, `${v} MB`), sub);
    b.addEventListener('click', () => { choice = v; lastChoice = v; paintSel(); paintSpec(); });
    b._v = v; b._sub = sub;
    return b;
  }

  const buttons = SIZES.map(sizeButton);
  sizes.append(...buttons);

  function paintSel() { buttons.forEach((b) => b.classList.toggle('on', b._v === choice)); paintSpec(); }

  function subText(v, e) {
    if (!e) return '';
    if (v === null) return '≈ ' + bytes(e.estimatedBytes);
    if (e.tooSmall) return t('x.tooSmallShort');
    return `${e.height}p  ${e.fps} fps`;
  }

  function paintSubs() {
    for (const b of buttons) {
      const e = estimates.get(b._v === 'custom' ? 'custom' : b._v);
      b._sub.textContent = subText(b._v, e);
      b._sub.classList.toggle('warntext', !!(e && e.tooSmall && b._v !== null));
    }
  }

  function paintSpec() {
    const e = estimates.get(choice === 'custom' ? 'custom' : choice);
    clear(spec);
    if (!e) return;
    spec.append(
      h('span', null, h('b', null, tc(e.duration)), t('x.length').toLowerCase()),
      h('span', null, h('b', null, `${e.width}×${e.height}`)),
      h('span', null, h('b', null, `${e.fps}`), 'fps'),
      h('span', null, h('b', null, '≈ ' + bytes(e.estimatedBytes))));
    warn.classList.toggle('hidden', !e.tooSmall || choice === null);
  }

  async function refreshEstimate(v) {
    const mb = v === 'custom' ? custom : v;
    try {
      const e = await call('item.estimate', { id: item.id, targetMB: mb || 0 });
      estimates.set(v, e);
      paintSubs(); paintSpec();
    } catch { }
  }

  body.append(sizes, spec, warn);
  if (item.cam) {
    body.append(h('div', { class: 'field', style: { marginTop: '8px' } },
      h('div', { class: 'label' }, h('div', { class: 't' }, t('x.camera'))),
      toggle(includeCam, (v) => { includeCam = v; }, { label: t('x.camera') })));
  }
  body.append(
    h('div', { class: 'field col', style: { marginTop: '6px' } }, h('div', { class: 'label' }, h('div', { class: 'd' }, t('x.name'))), nameInput),
    h('div', { class: 'field col' }, h('div', { class: 'label' }, h('div', { class: 'd' }, t('x.folder'))), pathRow));

  const cancelB = btn(t('e.cancel'), { cls: 'ghost', onClick: () => dlg.close() });
  const goB = btn(t('x.go'), { cls: 'primary', icon: 'export', onClick: start });
  foot.append(cancelB, goB);

  let jobId = null, off = null, running = false;
  const dlg = sheet({
    title: t('x.title'), body, foot,
    // closing mid-export hands the result over to the global toast
    onClose: () => { if (running && jobId) store.watchedJobs.delete(jobId); off && off(); },
  });
  SIZES.forEach((v) => refreshEstimate(v));
  setTimeout(() => goB.focus(), 30);

  async function start() {
    running = true;
    const opts = { folder: folder(), fileName: nameInput.value.trim() || item.baseName, targetMB: targetMB(), includeCam };
    clear(foot);
    const bar = h('i', { style: { width: '0%' } });
    const pct = h('span', { class: 'num muted', style: { width: '44px', textAlign: 'right' } }, '0%');
    const stopB = btn(t('x.stop'), { cls: 'ghost', onClick: () => jobId && call('job.cancel', { id: jobId }) });
    foot.append(h('span', { class: 'muted', style: { marginRight: 'auto' } }, t('x.working')), h('div', { class: 'progress', style: { maxWidth: '220px' } }, bar), pct, stopB);
    sizes.style.pointerEvents = 'none'; sizes.style.opacity = '.55';
    try {
      jobId = await call('item.export', { id: item.id, options: opts });
      store.watchedJobs.add(jobId);
    } catch (e) { done('error', null, e.message); return; }
    off = bus.on('job', (j) => {
      if (j.id !== jobId) return;
      if (j.state === 'running') { bar.style.width = Math.round(j.progress * 100) + '%'; pct.textContent = Math.round(j.progress * 100) + '%'; }
      else done(j.state, j.result, j.error);
    });
  }

  function done(state, path, error) {
    running = false;
    off && off();
    clear(foot);
    sizes.style.pointerEvents = ''; sizes.style.opacity = '';
    if (state === 'done') {
      foot.append(h('span', { class: 'row', style: { marginRight: 'auto' } }, ic('check', 18), t('x.done')),
        btn(t('x.show'), { cls: '', icon: 'folder', onClick: () => { call('item.reveal', { id: item.id }); } }),
        btn(t('x.close'), { cls: 'primary', onClick: () => dlg.close() }));
    } else {
      const msg = state === 'canceled' ? t('x.canceled') : t('x.failed') + (error ? ': ' + error : '');
      foot.append(h('span', { class: state === 'canceled' ? 'muted' : 'warntext', style: { marginRight: 'auto', maxWidth: '320px' } }, msg),
        btn(t('e.cancel'), { cls: 'ghost', onClick: () => dlg.close() }), btn(t('x.go'), { cls: 'primary', icon: 'export', onClick: start }));
    }
  }
}
