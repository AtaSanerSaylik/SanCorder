import { call } from '../rpc.js';
import { store, bus, updateSettings } from '../app.js';
import { t, LANGS } from '../i18n.js';
import { h, ic, btn, clear, toggle, seg, field, section, keys, bytes } from '../ui.js';

const CODE_MAP = {
  Space: 'Space', Enter: 'Enter', Tab: 'Tab', Insert: 'Insert', Delete: 'Delete', Home: 'Home', End: 'End',
  PageUp: 'PageUp', PageDown: 'PageDown', ArrowUp: 'Up', ArrowDown: 'Down', ArrowLeft: 'Left', ArrowRight: 'Right',
  PrintScreen: 'PrintScreen', Pause: 'Pause', ScrollLock: 'ScrollLock', Minus: '-', Equal: '=', Comma: ',', Period: '.',
  Slash: '/', Semicolon: ';', Quote: "'", BracketLeft: '[', BracketRight: ']', Backslash: '\\', Backquote: '`',
};

function keyName(e) {
  const c = e.code;
  if (/^Key[A-Z]$/.test(c)) return c.slice(3);
  if (/^Digit[0-9]$/.test(c)) return c.slice(5);
  if (/^F([1-9]|1[0-9]|2[0-4])$/.test(c)) return c;
  if (/^Numpad[0-9]$/.test(c)) return 'Num' + c.slice(6);
  return CODE_MAP[c] || null;
}

const HOTKEYS = [['saveReplay', 's.hkSave'], ['toggleRecord', 's.hkRecord'], ['screenshot', 's.hkShot'], ['toggleReplay', 's.hkReplay']];

export default {
  mount(root) {
    const inner = h('div', { class: 'page-inner', style: { maxWidth: '860px' } });
    root.append(inner);
    inner.append(h('div', { class: 'page-head' }, h('h1', null, t('nav.settings'))));
    const offs = [];
    const s = () => store.settings;

    // language
    inner.append(section(t('s.language'), null,
      seg(LANGS.map(([v, l]) => [v, l]), s().language, (v) => updateSettings((x) => { x.language = v; }))));

    // shortcuts
    const hkBox = h('div', { class: 'fields' });
    inner.append(section(t('s.hotkeys'), t('s.hotkeysLead'), hkBox));
    let listening = null;

    function renderHotkeys() {
      clear(hkBox);
      const status = (store.state && store.state.hotkeys) || store.init.hotkeys || {};
      for (const [k, label] of HOTKEYS) {
        const combo = s().hotkeys[k];
        const bad = combo && status[k] === false;
        const b = h('button', { type: 'button', class: 'hk' + (bad ? ' bad' : '') }, keys(combo));
        b.addEventListener('click', () => listen(k, b));
        hkBox.append(field(t(label), bad ? h('span', { class: 'warntext' }, t('s.hkBusy')) : null, b));
      }
    }

    function listen(k, b) {
      stopListening();
      call('hotkeys.suspend', { on: true });
      b.classList.add('listening');
      clear(b).append(t('s.hkPress'));
      const handler = (e) => {
        e.preventDefault(); e.stopPropagation();
        if (e.type === 'keydown' && e.code === 'PrintScreen') return; // arrives on keyup only
        if (e.key === 'Escape') { stopListening(); renderHotkeys(); return; }
        if (e.key === 'Backspace' || e.key === 'Delete') { if (!e.ctrlKey && !e.altKey && !e.shiftKey) { finish(''); return; } }
        const name = keyName(e);
        const mods = [];
        if (e.ctrlKey) mods.push('Ctrl');
        if (e.altKey) mods.push('Alt');
        if (e.shiftKey) mods.push('Shift');
        if (e.metaKey) mods.push('Win');
        if (!name) { clear(b).append(mods.length ? keys(mods.join('+')) : t('s.hkPress')); return; }
        if (!mods.length && !/^F\d+$/.test(name) && !['PrintScreen', 'Pause', 'ScrollLock', 'Insert'].includes(name)) return;
        finish([...mods, name].join('+'));
      };
      const finish = (combo) => {
        stopListening();
        updateSettings((x) => { x.hotkeys[k] = combo; });
        renderHotkeys();
        setTimeout(renderHotkeys, 700);
      };
      document.addEventListener('keydown', handler, true);
      document.addEventListener('keyup', handler, true);
      listening = { b, off: () => { document.removeEventListener('keydown', handler, true); document.removeEventListener('keyup', handler, true); } };
    }
    function stopListening() {
      if (!listening) return;
      listening.off();
      listening = null;
      call('hotkeys.suspend', { on: false });
    }

    // folders
    const folderRow = (path, def, onPick) => {
      const p = path || def;
      return h('div', { class: 'row' },
        h('div', { class: 'pathrow', style: { width: '340px' } }, ic('folder', 16), h('span', { class: 'p', title: p }, p)),
        btn(t('x.change'), { cls: 'sm', onClick: async () => { const r = await call('dialog.folder', { initial: p }); if (r) onPick(r); } }),
        btn(t('s.open'), { cls: 'sm ghost', onClick: () => call('app.openFolder', { path: p }) }));
    };
    const foldersBox = h('div', { class: 'fields' });
    inner.append(section(t('s.folders'), null, foldersBox));
    function renderFolders() {
      clear(foldersBox);
      const o = s().output, d = store.init.defaults;
      foldersBox.append(
        field(t('s.videos'), t('s.exportNote'), folderRow(o.videoFolder, d.videoFolder, (v) => updateSettings((x) => { x.output.videoFolder = v; }))),
        field(t('s.shots'), null, folderRow(o.screenshotFolder, d.screenshotFolder, (v) => updateSettings((x) => { x.output.screenshotFolder = v; }))),
        field(t('s.clipboard'), null, toggle(o.screenshotToClipboard, (v) => updateSettings((x) => { x.output.screenshotToClipboard = v; }), { label: t('s.clipboard') })));
    }

    // on screen: notices, sounds, the replay indicator
    const overlayBox = h('div', { class: 'fields' });
    inner.append(section(t('s.overlay'), null, overlayBox));
    function renderOverlay() {
      clear(overlayBox);
      const g = s().general;
      const corners = [['top-left', t('s.tl')], ['top-right', t('s.tr')], ['bottom-left', t('s.bl')], ['bottom-right', t('s.br')]];
      overlayBox.append(
        field(t('s.notifications'), null, toggle(g.notifications, (v) => updateSettings((x) => { x.general.notifications = v; }), { label: t('s.notifications') })),
        field(t('s.sounds'), t('s.soundsHint'), h('div', { class: 'row' },
          btn(t('s.test'), { cls: 'sm ghost', icon: 'headphones', onClick: () => call('app.sound', { kind: 'saved' }) }),
          toggle(g.sounds, (v) => updateSettings((x) => { x.general.sounds = v; }), { label: t('s.sounds') }))),
        field(t('s.indicator'), t('s.indicatorHint'), toggle(g.indicator, (v) => updateSettings((x) => { x.general.indicator = v; }), { label: t('s.indicator') })),
        g.indicator ? h('div', { class: 'sub' }, field(t('s.corner'), (corners.find((c) => c[0] === g.indicatorCorner) || corners[1])[1],
          cornerPicker(corners, g.indicatorCorner, (v) => updateSettings((x) => { x.general.indicatorCorner = v; })))) : null);
    }

    /** A small screen with a button in each corner; the chosen corner shows the red dot. */
    function cornerPicker(corners, value, onPick) {
      const box = h('div', { class: 'corners', role: 'radiogroup', 'aria-label': t('s.corner') });
      for (const [v, label] of corners) {
        const b = h('button', { type: 'button', role: 'radio', class: 'corner ' + v + (v === value ? ' on' : ''), 'aria-checked': v === value, 'aria-label': label, title: label }, h('i'));
        b.addEventListener('click', () => onPick(v));
        box.append(b);
      }
      return box;
    }

    // startup
    const g = s().general;
    inner.append(section(t('s.startup'), null, h('div', { class: 'fields' },
      field(t('s.withWindows'), null, toggle(g.startWithWindows, (v) => updateSettings((x) => { x.general.startWithWindows = v; }), { label: t('s.withWindows') })),
      field(t('s.minimized'), null, toggle(g.startMinimized, (v) => updateSettings((x) => { x.general.startMinimized = v; }), { label: t('s.minimized') })),
      field(t('s.closeToTray'), null, toggle(g.closeToTray, (v) => updateSettings((x) => { x.general.closeToTray = v; }), { label: t('s.closeToTray') })))));

    // storage
    const used = h('span', { class: 'faint num' }, '');
    inner.append(section(t('s.storage'), null, h('div', { class: 'fields' },
      field(t('s.drafts'), used, btn(t('s.open'), { cls: 'sm ghost', icon: 'folder', onClick: () => call('app.openFolder', { path: store.init.defaults.library }) })))));
    call('library.stats').then((r) => { used.textContent = t('s.used', { size: bytes(r.draftBytes) }); }).catch(() => { });

    // about
    inner.append(section(t('s.about'), null, h('div', { class: 'about' }, h('img', { src: 'img/logo.svg', alt: '' }),
      h('div', null, h('div', { style: { fontWeight: 600 } }, 'SanCorder'), h('div', { class: 'faint num' }, t('s.version', { v: store.init.version || '' }))))));

    renderHotkeys(); renderFolders(); renderOverlay();
    offs.push(bus.on('hotkeys', () => { if (!listening) renderHotkeys(); }));
    offs.push(bus.on('settings', () => { if (!listening) { renderHotkeys(); renderFolders(); renderOverlay(); } }));
    return () => { stopListening(); offs.forEach((f) => f()); };
  },
};
