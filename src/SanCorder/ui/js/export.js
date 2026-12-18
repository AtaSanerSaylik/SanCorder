import { call } from './rpc.js';
import { store, bus, go, updateSettings } from './app.js';
import { t } from './i18n.js';
import { h, ic, btn, sheet, toggle, bytes, tc, clear } from './ui.js';
import { tiktokCrop } from './crop.js';

const SIZES = ['tiktok', null, 10, 25, 50, 100, 'custom'];
let lastChoice = null;
let lastCustom = 20;

/** pickCrop: opens the crop tool for this clip (the editor passes its own; elsewhere the editor is opened for it). */
export function openExport(item, { pickCrop } = {}) {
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
  const note = h('div', { class: 'x-note hidden' });
  const nameInput = h('input', { id: 'x-name', value: item.baseName, spellcheck: 'false', maxlength: 120 });
  // the path reads right to left so its end stays visible; the marks keep the drive letter in front
  const showPath = (p) => '\u200e' + p + '\u200e';
  const pathText = h('span', { class: 'p' }, showPath(folder()));
  const pathRow = h('button', { type: 'button', class: 'x-folder', title: folder() }, ic('folder', 16), pathText, h('span', { class: 'go' }, t('x.change')));
  pathRow.addEventListener('click', async () => {
    const p = await call('dialog.folder', { initial: folder() });
    if (p) { updateSettings((x) => { x.output.videoFolder = p; }); pathText.textContent = showPath(p); pathRow.title = p; }
  });

  const targetMB = () => (choice === 'custom' ? custom : choice === 'tiktok' ? null : choice);
  const tt = tiktokCrop(item);

  function sizeButton(v) {
    const b = h('button', { type: 'button', class: 'size' + (v === 'tiktok' ? ' wide' : '') + (v === choice ? ' on' : '') });
    const sub = h('span', { class: 'b' }, '');
    if (v === 'tiktok') b.append(h('span', { class: 'a' }, 'TikTok'), sub);
    else if (v === null) b.append(h('span', { class: 'a' }, t('x.original')), sub);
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
    if (v === 'tiktok') return `${e.width}×${e.height}  ${e.fps} fps`;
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
    paintNote(e);
    if (!e) return;
    spec.append(
      h('span', null, h('b', null, tc(e.duration)), t('x.length').toLowerCase()),
      h('span', null, h('b', null, `${e.width}×${e.height}`)),
      h('span', null, h('b', null, `${e.fps}`), 'fps'),
      h('span', null, h('b', null, (e.upTo ? '≤ ' : '≈ ') + bytes(e.estimatedBytes))));
    const bad = choice !== null && (e.tooSmall ? 'x.tooSmall' : e.tooLong ? 'x.ttLong' : null);
    warn.classList.toggle('hidden', !bad);
    if (bad) warn.lastChild.textContent = t(bad);
  }

  /** What a crop means for this export: which part is used, and that the clip is not replaced by it. */
  function paintNote() {
    clear(note);
    const auto = choice === 'tiktok' && tt.auto;
    const keeps = item.type === 'clip' && (choice === 'tiktok' || item.crop);
    note.classList.toggle('hidden', !auto && !keeps);
    note.append(h('span', null, [auto ? t('x.ttAuto') : '', keeps ? t('x.keeps') : ''].filter(Boolean).join(' ')));
    if (auto) note.append(btn(t('x.ttPick'), { cls: 'sm', icon: 'crop', onClick: () => { dlg.close(); if (pickCrop) pickCrop(); else { store.cropFor = item.id; go('editor', item.id); } } }));
  }

  async function refreshEstimate(v) {
    const mb = v === 'custom' ? custom : v === 'tiktok' ? 0 : v;
    try {
      const e = await call('item.estimate', { id: item.id, targetMB: mb || 0, preset: v === 'tiktok' ? 'tiktok' : undefined });
      estimates.set(v, e);
      paintSubs(); paintSpec();
    } catch { }
  }

  body.append(sizes, spec, warn, note);
  if (item.cam) {
    body.append(h('div', { class: 'field', style: { marginTop: '8px' } },
      h('div', { class: 'label' }, h('div', { class: 't' }, t('x.camera'))),
      toggle(includeCam, (v) => { includeCam = v; }, { label: t('x.camera') })));
  }
  const save = h('div', { class: 'x-save' },
    h('label', { for: 'x-name' }, t('x.name')), h('div', { class: 'x-name' }, nameInput, h('span', null, '.mp4')),
    h('span', { class: 'lbl' }, t('x.where')), pathRow);
  body.append(save);

  const cancelB = btn(t('e.cancel'), { cls: 'ghost', onClick: () => dlg.close() });
  const goB = btn(t('x.go'), { cls: 'primary', icon: 'export', onClick: start });
  foot.append(cancelB, goB);

  let jobId = null, off = null, running = false, resultId = null;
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
    if (choice === 'tiktok') { opts.preset = 'tiktok'; opts.crop = tt.crop; }
    clear(foot);
    const bar = h('i', { style: { width: '0%' } });
    const pct = h('span', { class: 'num muted', style: { width: '44px', textAlign: 'right' } }, '0%');
    const stopB = btn(t('x.stop'), { cls: 'ghost', onClick: () => jobId && call('job.cancel', { id: jobId }) });
    foot.append(h('span', { class: 'muted', style: { marginRight: 'auto' } }, t('x.working')), h('div', { class: 'progress', style: { maxWidth: '220px' } }, bar), pct, stopB);
    for (const el of [sizes, save, note]) { el.style.pointerEvents = 'none'; el.style.opacity = '.55'; }
    try {
      jobId = await call('item.export', { id: item.id, options: opts });
      store.watchedJobs.add(jobId);
    } catch (e) { done('error', null, e.message); return; }
    off = bus.on('job', (j) => {
      if (j.id !== jobId) return;
      if (j.state === 'running') { bar.style.width = Math.round(j.progress * 100) + '%'; pct.textContent = Math.round(j.progress * 100) + '%'; }
      else { resultId = j.resultId; done(j.state, j.result, j.error); }
    });
  }

  function done(state, path, error) {
    running = false;
    off && off();
    clear(foot);
    for (const el of [sizes, save, note]) { el.style.pointerEvents = ''; el.style.opacity = ''; }
    if (state === 'done') {
      foot.append(h('span', { class: 'row', style: { marginRight: 'auto' } }, ic('check', 18), t('x.done')),
        btn(t('x.show'), { cls: '', icon: 'folder', onClick: () => { call('item.reveal', { id: resultId || item.id }); } }),
        btn(t('x.close'), { cls: 'primary', onClick: () => dlg.close() }));
    } else {
      const msg = state === 'canceled' ? t('x.canceled') : t('x.failed') + (error ? ': ' + error : '');
      foot.append(h('span', { class: state === 'canceled' ? 'muted' : 'warntext', style: { marginRight: 'auto', maxWidth: '320px' } }, msg),
        btn(t('e.cancel'), { cls: 'ghost', onClick: () => dlg.close() }), btn(t('x.go'), { cls: 'primary', icon: 'export', onClick: start }));
    }
  }
}
