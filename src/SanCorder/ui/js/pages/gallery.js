import { call } from '../rpc.js';
import { store, bus, go } from '../app.js';
import { t, dur } from '../i18n.js';
import { h, ic, btn, clear, seg, keys, appIcon, tc, dayLabel, clockTime, vfWrap, menu, sheet, toast } from '../ui.js';
import { openExport } from '../export.js';

let filter = 'all';
let scrollTop = 0;

const FILTERS = {
  all: () => true,
  clips: (it) => it.origin === 'replay' && it.type !== 'image',
  recordings: (it) => it.origin !== 'replay' && it.type !== 'image',
  shots: (it) => it.type === 'image',
};

export default {
  mount(root) {
    const inner = h('div', { class: 'page-inner wide' });
    root.append(inner);
    const head = h('div', { class: 'page-head' });
    const body = h('div');
    inner.append(head, body);

    let hoverTimer = 0;
    let selecting = false;
    const picked = new Set();

    // ---------------------------------------------------------------- header: filters, or the selection bar
    function renderHead() {
      clear(head).append(h('h1', null, t('nav.gallery')));
      if (!store.library.length) return;
      if (!selecting) {
        const filters = seg([['all', t('g.all')], ['clips', t('g.clips')], ['recordings', t('g.recordings')], ['shots', t('g.shots')]], filter, (v) => { filter = v; render(); }, 'filters');
        head.append(filters, btn(t('g.select'), { cls: 'ghost', icon: 'check', onClick: () => startSelect() }));
        return;
      }
      const visible = store.library.filter(FILTERS[filter]);
      const delB = btn(t('g.deleteSel'), { cls: 'danger', icon: 'trash', disabled: !picked.size, onClick: () => askDeleteMany(delB) });
      head.append(h('div', { class: 'selbar' },
        h('span', { class: 'count num' }, t('g.selected', { n: picked.size })),
        btn(t('g.selectAll'), { cls: 'ghost', onClick: () => { visible.forEach((it) => picked.add(it.id)); refreshPicks(); } }),
        delB,
        btn(t('g.done'), { cls: 'primary', onClick: () => stopSelect() })));
    }

    function startSelect(firstId) {
      selecting = true;
      picked.clear();
      if (firstId) picked.add(firstId);
      body.classList.add('selecting');
      renderHead();
      refreshPicks();
    }
    function stopSelect() {
      selecting = false;
      picked.clear();
      body.classList.remove('selecting');
      render();
    }
    function refreshPicks() {
      for (const el of body.querySelectorAll('.tile')) {
        const on = picked.has(el.dataset.id);
        el.classList.toggle('picked', on);
        if (selecting) el.setAttribute('aria-pressed', String(on)); else el.removeAttribute('aria-pressed');
        el.querySelector('.thumb').classList.toggle('on', on);
      }
      renderHead();
    }

    function askDeleteMany(anchor) {
      const ids = [...picked];
      if (!ids.length) return;
      const box = h('div', { class: 'confirm' }, h('span', null, t('g.confirmMany', { n: ids.length })),
        btn(t('e.cancel'), { cls: 'sm ghost', onClick: () => box.replaceWith(anchor) }),
        btn(t('g.deleteSel'), { cls: 'sm danger', onClick: async () => {
          try { await call('item.deleteMany', { ids }); toast(t('e.deleted')); } catch (e) { toast(e.message, { err: true }); }
          stopSelect();
        } }));
      anchor.replaceWith(box);
    }

    function askDeleteOne(it) {
      const dlg = sheet({
        title: t('g.confirmOne'),
        body: h('div', { class: 'sheet-body' }, h('p', { class: 'muted', style: { margin: 0 } }, t(it.keepsFile ? 'e.deleteAskKeep' : 'e.deleteAsk'))),
        foot: h('div', { class: 'sheet-foot' },
          btn(t('e.cancel'), { cls: 'ghost', onClick: () => dlg.close() }),
          btn(t('g.delete'), { cls: 'danger', icon: 'trash', onClick: async () => {
            dlg.close();
            try { await call('item.delete', { id: it.id }); toast(t('e.deleted')); } catch (e) { toast(e.message, { err: true }); }
          } })),
      });
    }

    // ---------------------------------------------------------------- right-click menu
    function openMenu(it, x, y) {
      const isImage = it.type === 'image';
      menu(x, y, [
        { label: t('g.open'), icon: isImage ? 'image' : 'play', run: () => { scrollTop = root.scrollTop; go('editor', it.id); } },
        !isImage ? { label: t('g.export'), icon: 'export', run: () => openExport(it) } : null,
        isImage ? { label: t('g.copy'), icon: 'image', run: async () => { await call('item.copyImage', { id: it.id }); toast(t('g.copied')); } } : null,
        { label: t('g.reveal'), icon: 'folder', run: () => call('item.reveal', { id: it.id }) },
        'sep',
        { label: t('g.select'), icon: 'check', run: () => startSelect(it.id) },
        { label: t('g.delete'), icon: 'trash', danger: true, run: () => askDeleteOne(it) },
      ]);
    }

    // ---------------------------------------------------------------- tiles
    function tile(it) {
      const job = store.jobs.get(it.id);
      const thumb = h('div', { class: 'thumb' });
      const clipBox = h('div', { class: 'clip' });
      thumb.append(clipBox);
      if (it.thumb || it.image) clipBox.append(h('img', { src: it.thumb || it.image, alt: '', loading: 'lazy', draggable: 'false' }));
      else clipBox.append(h('div', { class: 'ph' }, ic(it.type === 'image' ? 'image' : 'film', 26)));
      if (it.type !== 'image' && it.duration > 0) thumb.append(h('span', { class: 'dur' }, tc(it.duration)));
      if (it.type === 'image') thumb.append(h('span', { class: 'kind' }, ic('image', 14)));
      else if (it.origin === 'recording') thumb.append(h('span', { class: 'kind' }, ic('rec', 14)));
      if (it.exports && it.exports.length) thumb.append(h('span', { class: 'done' }, ic('check', 13), t('g.exported')));
      if (job) thumb.append(h('div', { class: 'prog' }, h('i', { style: { width: Math.round(job.progress * 100) + '%' } })));
      thumb.append(h('span', { class: 'check' }, ic('check', 13)));
      vfWrap(thumb);

      const name = it.app || (it.type === 'image' ? t('g.shots') : t('c.wholeScreen'));
      const el = h('button', { type: 'button', class: 'tile' + (store.fresh.has(it.id) ? ' fresh' : ''), 'data-id': it.id },
        thumb,
        h('div', { class: 'meta' }, appIcon(it.appIcon, name, 18), h('span', { class: 'name' }, name), h('span', { class: 'time num' }, clockTime(it.created))));
      el.classList.add('vf-hover');
      thumb.classList.add('vf-hover');
      store.fresh.delete(it.id);

      el.addEventListener('click', () => {
        if (selecting) {
          if (picked.has(it.id)) picked.delete(it.id); else picked.add(it.id);
          refreshPicks();
          return;
        }
        scrollTop = root.scrollTop;
        go('editor', it.id);
      });
      el.addEventListener('contextmenu', (e) => {
        e.preventDefault();
        if (selecting) return;
        openMenu(it, e.clientX, e.clientY);
      });
      if (it.video) {
        let v = null;
        el.addEventListener('mouseenter', () => {
          if (selecting) return;
          thumb.classList.add('on');
          clearTimeout(hoverTimer);
          hoverTimer = setTimeout(() => {
            v = h('video', { src: it.video, muted: true, playsinline: true, preload: 'auto' });
            v.muted = true;
            v.addEventListener('loadeddata', () => {
              const start = Math.max(0, Math.min(it.duration - 4, (it.trimIn || 0) + Math.min(2, it.duration * 0.1)));
              v.currentTime = start;
              v.play().catch(() => { });
              v.classList.add('show');
            }, { once: true });
            clipBox.append(v);
          }, 380);
        });
        el.addEventListener('mouseleave', () => {
          if (!picked.has(it.id)) thumb.classList.remove('on');
          clearTimeout(hoverTimer);
          if (v) { v.pause(); v.removeAttribute('src'); v.load(); v.remove(); v = null; }
        });
      } else {
        el.addEventListener('mouseenter', () => thumb.classList.add('on'));
        el.addEventListener('mouseleave', () => { if (!picked.has(it.id)) thumb.classList.remove('on'); });
      }
      return el;
    }

    function empty() {
      const s = store.settings;
      const box = h('div', { class: 'box' },
        h('div', { class: 'mark vf on' }, h('img', { src: 'img/logo.svg', alt: '' }), h('span', { class: 'vf2' })),
        h('h2', null, t('g.emptyTitle')),
        h('p', null, t('g.emptyText')),
        h('div', { class: 'hints' },
          s.replay.enabled ? h('div', null, h('span', null, t('g.hintSave', { d: dur(s.replay.seconds) })), keys(s.hotkeys.saveReplay)) : null,
          h('div', null, h('span', null, t('g.hintRec')), keys(s.hotkeys.toggleRecord)),
          h('div', null, h('span', null, t('g.hintShot')), keys(s.hotkeys.screenshot))));
      return h('div', { class: 'empty' }, box);
    }

    function render() {
      clear(body);
      const all = store.library;
      // forget picks for items that are gone
      for (const id of [...picked]) if (!all.some((x) => x.id === id)) picked.delete(id);
      if (!all.length) { selecting = false; renderHead(); body.append(empty()); return; }
      renderHead();
      const list = all.filter(FILTERS[filter]);
      if (!list.length) { body.append(h('div', { class: 'faint', style: { padding: '40px 0' } }, t('g.emptyFilter'))); return; }
      let day = null, grid = null;
      for (const it of list) {
        const d = new Date(it.created);
        const key = d.toDateString();
        if (key !== day) {
          day = key;
          grid = h('div', { class: 'grid' });
          body.append(h('div', { class: 'day' }, h('h3', null, dayLabel(d)), grid));
        }
        grid.append(tile(it));
      }
      if (selecting) refreshPicks();
    }

    render();
    root.scrollTop = scrollTop;

    const onKey = (e) => {
      if (!selecting || document.getElementById('layer').childElementCount) return;
      if (e.key === 'Escape') { e.preventDefault(); stopSelect(); }
      else if (e.key === 'Delete' && picked.size) {
        const delB = head.querySelector('.btn.danger');
        if (delB) askDeleteMany(delB);
      }
    };
    document.addEventListener('keydown', onKey);

    const offs = [
      bus.on('library', render),
      bus.on('job', (j) => {
        const el = body.querySelector(`[data-id="${j.itemId}"] .thumb`);
        if (!el) return;
        let p = el.querySelector('.prog');
        if (j.state !== 'running') { if (p) p.remove(); return; }
        if (!p) { p = h('div', { class: 'prog' }, h('i')); el.append(p); }
        p.firstChild.style.width = Math.round(j.progress * 100) + '%';
      }),
    ];
    return () => { offs.forEach((f) => f()); document.removeEventListener('keydown', onKey); clearTimeout(hoverTimer); scrollTop = root.scrollTop; };
  },
};
