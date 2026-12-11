import { call } from '../rpc.js';
import { store, bus, updateSettings } from '../app.js';
import { t, dur } from '../i18n.js';
import { h, ic, btn, iconBtn, clear, toggle, seg, select, range, field, section, disclosure, keys, appIcon, bytes, sheet, vfWrap, toast } from '../ui.js';
import { camHandles, bindCamDrag } from '../camdrag.js';

const LENGTHS = [15, 30, 60, 120, 180, 300, 600, 1200];
const FAMILY = { qsv: 'Intel Quick Sync', nvenc: 'NVIDIA NVENC', amf: 'AMD AMF' };
let advOpen = false;

export function monitorInfo() {
  const s = store.settings, ms = store.init.monitors || [];
  return ms.find((m) => m.index === s.target.monitor) || ms.find((m) => m.primary) || ms[0] || { width: 1920, height: 1080, refresh: 60 };
}

/** What the engine will actually record with the current settings. */
export function effective(q = store.settings.quality) {
  const mon = monitorInfo();
  const p = q.preset > 0 ? store.init.presets.find((x) => x.id === q.preset) : null;
  const res = p ? p.resolution : q.resolution;
  let fps = p ? p.fps : q.fps;
  const rc = p ? p.rateControl : q.rateControl;
  const kbps = p ? p.bitrateKbps : q.bitrateKbps;
  if (!fps) fps = Math.min(144, mon.refresh || 60);
  let w = mon.width, hh = mon.height;
  if (res !== 'native') {
    const want = parseInt(res, 10);
    if (want < mon.height) { hh = want; w = Math.round((want * mon.width) / mon.height / 2) * 2; }
  }
  const fam = family(q);
  let estKbps = rc === 'quality' ? Math.min(kbps || 90000, (w * hh * fps * 0.12) / 1000) : kbps;
  return { w, h: hh, fps, rc, kbps, estKbps, fam, mon };
}

export function family(q = store.settings.quality) {
  const av = store.init.encoders || [];
  const codec = q.codec || 'h264';
  if (q.encoder === 'cpu') return 'cpu';
  if (q.encoder !== 'auto' && av.includes(`${codec}_${q.encoder}`)) return q.encoder;
  for (const f of ['qsv', 'nvenc', 'amf']) if (av.includes(`${codec}_${f}`)) return f;
  return 'cpu';
}

function ramBytes(seconds, e) {
  return ((e.estKbps * 1000) / 8 + 192000 * 3) * seconds * 1.08;
}
function ramHeavy(b) {
  const total = (store.init.totalRamMB || 16000) * 1e6;
  return b > 3e9 || b > total * 0.2;
}

export default {
  mount(root) {
    const inner = h('div', { class: 'page-inner' });
    root.append(inner);
    inner.append(h('div', { class: 'page-head' }, h('h1', null, t('nav.capture'))));
    const offs = [];
    let camStream = null;

    // ---------------------------------------------------------------- source: remembered apps + live preview
    const preview = h('div', { class: 'preview' });
    const pclip = h('div', { class: 'pclip' });
    const shotImg = h('img', { class: 'shot hidden', alt: '' });
    const noneEl = h('div', { class: 'none' });
    pclip.append(shotImg, noneEl);
    preview.append(pclip);
    vfWrap(preview);
    const info = h('div', { class: 'source-info' });
    const src = section(t('c.source'), null, h('div', { class: 'source' }, preview, info));
    inner.append(src);

    // Live preview: the native side keeps a capture of the target open while this page asks for frames.
    let lastFrame = null, frameBusy = false, alive = true;
    async function pullFrame() {
      // Only while SanCorder is the window in use. With the game in front the preview would be a second capture of
      // the game running beside instant replay (about 5% of the GPU), so it pauses and keeps the last frame.
      if (frameBusy || document.hidden || !alive || !document.hasFocus()) return;
      frameBusy = true;
      let url = null;
      try { url = await call('target.frame'); } catch { }
      frameBusy = false;
      if (!alive) return;
      if (url && url !== lastFrame) { shotImg.src = url; lastFrame = url; }
      shotImg.classList.toggle('hidden', !url);
      noneEl.classList.toggle('hidden', !!url);
      if (!url) {
        lastFrame = null;
        // with nothing remembered yet the list beside the preview already explains what to do
        const windowMode = store.settings.target.mode === 'window';
        const noApps = windowMode && !(store.settings.target.apps || []).length;
        const someOpen = windowMode && appsCache.some((a) => a.open);
        const want = noApps ? 'empty' : someOpen ? 'min' : 'off';
        if (noneEl.dataset.k !== want) {
          noneEl.dataset.k = want;
          clear(noneEl).append(ic('window', 26), noApps ? '' : h('span', null, t(someOpen ? 'c.previewMin' : 'c.previewOff')));
        }
      }
      preview.classList.toggle('on', !!url);
      preview.classList.toggle('live', !!store.state.recording);
      const camShot = camBox.querySelector('.layout-ed img.shot');
      if (camShot && url) camShot.src = url;
    }
    const frameTimer = setInterval(pullFrame, 180);
    offs.push(() => { alive = false; clearInterval(frameTimer); });

    let appsCache = [], appsKey = null;
    async function loadApps() {
      let list = [];
      try { list = await call('target.apps'); } catch { }
      if (!alive) return;
      const s = store.settings;
      const key = JSON.stringify([list, s.target.mode, s.target.monitor, store.state.recording]);
      if (key === appsKey) return;  // unchanged: keep the controls (and their focus) as they are
      appsKey = key;
      appsCache = list;
      renderInfo();
    }

    function renderInfo() {
      const s = store.settings, st = store.state;
      clear(info);
      const isWin = s.target.mode === 'window';
      if (isWin) {
        info.append(h('div', null, h('div', { class: 'srchead' }, t('c.apps')), h('div', { class: 'faint', style: { fontSize: '13px' } }, t('c.appsLead'))));
        const list = h('div', { class: 'applist' });
        if (!appsCache.length) list.append(h('div', { class: 'faint', style: { padding: '10px 2px', fontSize: '13px' } }, t('c.noApps')));
        for (const a of appsCache) {
          const status = a.active ? t('c.appActive') : a.open ? t('c.appOpen') : t('c.appClosed');
          const forget = iconBtn('x', t('c.forget'), async () => { try { await call('target.forget', { exe: a.exe }); } catch { } loadApps(); });
          list.append(h('div', { class: 'approw' + (a.active ? ' active' : '') }, appIcon(a.icon, a.name, 30),
            h('div', { class: 'grow' }, h('div', { class: 't1' }, a.name),
              h('div', { class: 't2' }, h('span', { class: 'tally ' + (a.active ? (st.recording ? 'live' : 'armed') : '') }), status)),
            forget));
        }
        info.append(list,
          h('div', { class: 'row' }, btn(t('c.add'), { cls: 'primary', icon: 'window', onClick: () => openPicker('win') }),
            btn(t('c.useScreen'), { cls: 'ghost', icon: 'monitor', onClick: () => openPicker('mon') })));
      } else {
        const mon = monitorInfo();
        info.append(
          h('div', { class: 'source-name' }, h('span', { class: 'monic' }, ic('monitor', 20)),
            h('div', { class: 'grow' }, h('div', { class: 't1' }, t('mon.screen', { n: (mon.index ?? 0) + 1 })),
              h('div', { class: 't2 num' }, `${mon.width}×${mon.height}  ${mon.refresh} Hz`))),
          h('div', { class: 'faint', style: { fontSize: '13px' } }, t('c.screenMode')),
          h('div', { class: 'row' }, btn(t('c.pickScreen'), { icon: 'monitor', onClick: () => openPicker('mon') }),
            btn(t('c.useApps'), { cls: 'ghost', icon: 'window', onClick: async () => { try { await call('target.set', { mode: 'window' }); } catch { } loadApps(); } })));
      }
      info.append(h('div', { class: 'fields' },
        isWin ? field(t('c.autoStart'), null, toggle(s.replay.autoStart, (v) => updateSettings((x) => { x.replay.autoStart = v; }), { label: t('c.autoStart') })) : null,
        field(t('c.cursor'), null, toggle(s.quality.captureCursor, (v) => updateSettings((x) => { x.quality.captureCursor = v; }), { label: t('c.cursor') }))));
    }

    async function openPicker(startTab) {
      let tab = startTab || (store.settings.target.mode === 'window' ? 'win' : 'mon');
      const list = h('div', { class: 'wins' });
      const tabs = seg([['win', t('c.windows')], ['mon', t('c.screens')]], tab, (v) => { tab = v; fill(); });
      const body = h('div', null, h('div', { class: 'picktabs' }, tabs), list);
      const dlg = sheet({ title: t('c.pickTitle'), body, foot: h('div', { style: { height: '14px' } }), wide: true });
      let wins = [], mons = [];
      try { [wins, mons] = await Promise.all([call('windows.list'), call('monitors.list')]); } catch { }

      async function pick(p) {
        dlg.close();
        try { await call('target.set', p); } catch (e) { toast(e.message, { err: true }); }
        loadApps();
        setTimeout(loadApps, 1700);
      }

      function fill() {
        clear(list);
        const s = store.settings;
        if (tab === 'win') {
          if (!wins.length) list.append(h('div', { class: 'faint', style: { padding: '20px 2px' } }, t('c.noWindows')));
          const known = new Set((s.target.apps || []).map((a) => a.exe.toLowerCase()));
          for (const w of wins) {
            const on = s.target.mode === 'window' && known.has(w.exe.toLowerCase());
            const b = h('button', { type: 'button', class: 'win vf-hover' + (on ? ' on' : '') }, appIcon(w.icon, w.name, 30),
              h('div', { class: 'grow' }, h('div', { class: 't1' }, w.name), h('div', { class: 't2' }, w.title)));
            vfWrap(b);
            if (on) b.classList.add('on');
            b.addEventListener('click', () => pick({ mode: 'window', hwnd: w.hwnd }));
            list.append(b);
          }
        } else {
          for (const m of mons) {
            const on = s.target.mode !== 'window' && s.target.monitor === m.index;
            const b = h('button', { type: 'button', class: 'win vf-hover' }, h('span', { class: 'monic' }, ic('monitor', 17)),
              h('div', { class: 'grow' }, h('div', { class: 't1' }, t('mon.screen', { n: m.index + 1 }) + (m.primary ? ', ' + t('c.primary').toLowerCase() : '')),
                h('div', { class: 't2 num' }, `${m.width}×${m.height}  ${m.refresh} Hz`)));
            vfWrap(b);
            if (on) b.classList.add('on');
            b.addEventListener('click', () => pick({ mode: 'monitor', monitor: m.index }));
            list.append(b);
          }
        }
      }
      fill();
    }

    // ---------------------------------------------------------------- replay
    const replayBox = h('div', { class: 'fields' });
    inner.append(section(t('c.replay'), t('c.replayLead'), replayBox));

    function renderReplay() {
      const s = store.settings;
      const e = effective();
      clear(replayBox);
      replayBox.append(field(t('c.replayOn'), null, toggle(s.replay.enabled, (v) => updateSettings((x) => { x.replay.enabled = v; }), { label: t('c.replayOn') })));
      if (!s.replay.enabled) return;
      const chips = h('div', { class: 'seg', style: { flexWrap: 'wrap' } });
      for (const sec of LENGTHS) {
        const heavy = ramHeavy(ramBytes(sec, e));
        const b = h('button', { type: 'button', class: (sec === s.replay.seconds ? 'on ' : '') + (heavy ? 'warn' : '') }, dur(sec));
        b.addEventListener('click', () => { updateSettings((x) => { x.replay.seconds = sec; }); });
        chips.append(b);
      }
      const ram = ramBytes(s.replay.seconds, e);
      const heavy = ramHeavy(ram);
      replayBox.append(h('div', { class: 'field col' },
        h('div', { class: 'row' }, h('span', { class: 'grow' }, t('c.length')), h('span', { class: heavy ? 'warntext num' : 'faint num' }, t('c.ram', { size: bytes(ram) }))),
        chips,
        heavy ? h('div', { class: 'warnbox' }, ic('warn', 17), h('span', null, t('c.ramWarn'))) : null));
      replayBox.append(field(t('s.hkSave'), null, keys(s.hotkeys.saveReplay)));
    }

    // ---------------------------------------------------------------- quality
    const qualBox = h('div');
    inner.append(section(t('c.quality'), null, qualBox));

    function applyPreset(n) {
      const p = store.init.presets.find((x) => x.id === n);
      updateSettings((x) => {
        x.quality.preset = n;
        if (p) { x.quality.resolution = p.resolution; x.quality.fps = p.fps; x.quality.rateControl = p.rateControl; x.quality.bitrateKbps = p.bitrateKbps; x.quality.qualityLevel = p.quality; }
      });
    }
    const custom = (fn) => updateSettings((x) => { fn(x.quality); x.quality.preset = 0; });

    function renderQuality() {
      const s = store.settings, q = s.quality;
      const e = effective();
      clear(qualBox);
      const presets = store.init.presets;
      const best = presets.length;
      const steps = h('div', { class: 'steps', role: 'radiogroup', style: { gridTemplateColumns: `repeat(${presets.length}, 1fr)` } });
      const heights = [5, 7, 9, 11, 13, 16];
      for (const p of presets) {
        const bars = h('span', { class: 'bars' }, heights.map((hh, i) => h('i', { class: i < p.id ? 'f' : '', style: { height: hh + 'px' } })));
        const resTxt = p.resolution === 'native' ? t('c.native') : p.resolution + 'p';
        const sub = p.id === best ? t('c.q6sub') : `${resTxt} ${p.fps}`;
        const b = h('button', { type: 'button', role: 'radio', class: 'step' + (q.preset === p.id ? ' on' : '') + (p.id === best ? ' top' : ''), 'aria-checked': q.preset === p.id }, bars,
          h('span', { class: 'n' }, t('c.q' + p.id)), h('span', { class: 's' }, sub));
        b.addEventListener('click', () => applyPreset(p.id));
        steps.append(b);
      }
      qualBox.append(steps);

      const rateTxt = e.rc === 'quality' ? t('c.nearLossless') : `${Math.round(e.kbps / 100) / 10} Mbps`;
      qualBox.append(h('div', { class: 'spec' },
        q.preset === 0 ? h('div', null, h('span', { class: 'k' }, t('c.quality')), h('span', { class: 'v' }, t('c.q0'))) : null,
        h('div', null, h('span', { class: 'k' }, t('c.res')), h('span', { class: 'v' }, `${e.w}×${e.h}`)),
        h('div', null, h('span', { class: 'k' }, t('c.fps')), h('span', { class: 'v' }, `${e.fps} fps`)),
        h('div', null, h('span', { class: 'k' }, t('c.bitrate')), h('span', { class: 'v' }, rateTxt)),
        h('div', null, h('span', { class: 'k' }, t('c.usingEnc')), h('span', { class: 'v' + (e.fam === 'cpu' ? ' warntext' : '') }, FAMILY[e.fam] || t('c.cpu')))));

      // the red warning belongs to the top step only (and to recording without a graphics-card encoder)
      const warns = h('div', { class: 'warns' });
      if (e.fam === 'cpu') warns.append(h('div', { class: 'warnbox' }, ic('warn', 17), h('span', null, t('c.warnCpu'))));
      if (q.preset === best) warns.append(h('div', { class: 'warnbox' }, ic('warn', 17), h('span', null, t('c.warnBest'))));
      if (warns.childElementCount) qualBox.append(warns);

      const advHost = h('div', { class: advOpen ? '' : 'hidden' });
      qualBox.append(h('div', { style: { marginTop: '14px' } }, disclosure(t('c.advanced'), advOpen, (o) => { advOpen = o; advHost.classList.toggle('hidden', !o); })), advHost);

      const av = store.init.encoders || [];
      const codecs = [['h264', 'H.264']];
      if (av.some((x) => x.startsWith('hevc_'))) codecs.push(['hevc', 'HEVC']);
      if (av.some((x) => x.startsWith('av1_'))) codecs.push(['av1', 'AV1']);
      const encs = [['auto', t('c.auto')]];
      for (const f of ['qsv', 'nvenc', 'amf']) if (av.includes(`${q.codec}_${f}`)) encs.push([f, FAMILY[f]]);
      encs.push(['cpu', t('c.cpu')]);
      const mon = e.mon;
      const pres = q.preset > 0 ? store.init.presets.find((x) => x.id === q.preset) : null;
      const curRes = pres ? pres.resolution : q.resolution;
      const curFps = pres ? pres.fps : q.fps;
      const curRc = pres ? pres.rateControl : q.rateControl;
      const curKbps = pres ? pres.bitrateKbps : q.bitrateKbps;
      const curQ = pres ? pres.quality : q.qualityLevel;

      // Every standard size up to the screen, plus the current one even if it's bigger than the screen
      // (a preset can ask for 1080p on a 900p screen: it then records at 900p and says so).
      const resOpts = [['native', `${t('c.native')}  ${mon.width}×${mon.height}`]];
      for (const r of ['2160', '1440', '1080', '900', '720', '480']) {
        const n = parseInt(r, 10);
        if (n < mon.height) resOpts.push([r, r + 'p']);
        else if (r === String(curRes) && n !== mon.height) resOpts.push([r, t('c.resAbove', { res: r, h: mon.height })]);
        else if (n === mon.height && r === String(curRes)) resOpts.push([r, r + 'p']);
      }
      const fpsOpts = [[30, '30'], [60, '60']];
      if ((mon.refresh || 60) >= 100) fpsOpts.push([120, '120']);
      if ((mon.refresh || 60) >= 140) fpsOpts.push([144, '144']);
      fpsOpts.push([0, `${t('c.display')} ${mon.refresh || 60}`]);

      const keep = (x) => { x.resolution = curRes; x.fps = curFps; x.rateControl = curRc; x.bitrateKbps = curKbps; x.qualityLevel = curQ; };
      const mbps = h('span', { class: 'num', style: { width: '74px', textAlign: 'right' } }, `${Math.round(curKbps / 1000)} Mbps`);
      const qWord = (v) => t(v <= 18 ? 'q.l1' : v <= 22 ? 'q.l2' : v <= 26 ? 'q.l3' : v <= 30 ? 'q.l4' : 'q.l5');
      const qlv = h('span', { class: 'qval' }, h('b', { class: 'num' }, String(curQ)), h('span', null, qWord(curQ)));
      const setQ = (v) => { qlv.firstChild.textContent = String(v); qlv.lastChild.textContent = qWord(v); };

      const rateField = curRc === 'vbr'
        ? field(t('c.bitrate'), null, h('div', { class: 'row', style: { width: '260px' } },
          range({ min: 2000, max: 150000, step: 1000, value: curKbps, label: t('c.bitrate'),
            onInput: (v) => { mbps.textContent = `${Math.round(v / 1000)} Mbps`; },
            onChange: (v) => custom((x) => { keep(x); x.bitrateKbps = v; x.rateControl = 'vbr'; }) }), mbps))
        : field(t('c.qLevel'), t('c.qLevelHint'), h('div', { class: 'row', style: { width: '300px' } },
          range({ min: 10, max: 36, step: 1, value: curQ, label: t('c.qLevel'),
            onInput: setQ,
            onChange: (v) => custom((x) => { keep(x); x.qualityLevel = v; x.rateControl = 'quality'; }) }), qlv));

      advHost.append(h('div', { class: 'adv' },
        field(t('c.codec'), null, seg(codecs, q.codec, (v) => custom((x) => { keep(x); x.codec = v; }))),
        field(t('c.encoder'), null, select(encs, q.encoder, (v) => custom((x) => { keep(x); x.encoder = v; }), q.encoder === 'cpu' ? 'warntext' : '')),
        field(t('c.res'), t('c.resHint'), select(resOpts, String(curRes), (v) => custom((x) => { keep(x); x.resolution = v; }))),
        field(t('c.fps'), null, seg(fpsOpts, curFps, (v) => custom((x) => { keep(x); x.fps = v; }))),
        h('div', { class: 'field col adv-wide' },
          h('div', { class: 'row' }, h('div', { class: 'grow' }, h('div', { class: 't' }, t('c.rc'))),
            seg([['vbr', t('c.rcVbr')], ['quality', t('c.rcQuality')]], curRc, (v) => custom((x) => { keep(x); x.rateControl = v; }))),
          h('div', { class: 'note' }, curRc === 'vbr' ? t('c.rcVbrHint') : t('c.rcQualityHint')),
          curRc === 'quality' ? h('div', { class: 'note' }, ic('info', 15), h('span', null, t('c.cqTech', { tech: t('tech.' + e.fam) }))) : null),
        h('div', { class: 'adv-wide' }, rateField)));
    }

    // ---------------------------------------------------------------- webcam
    const camBox = h('div', { class: 'fields' });
    inner.append(section(t('c.camera'), t('c.camLead'), camBox));
    let devices = null;

    async function renderCam() {
      const s = store.settings, w = s.webcam;
      stopStream();
      clear(camBox);
      camBox.append(field(t('c.camOn'), null, toggle(w.enabled, (v) => updateSettings((x) => { x.webcam.enabled = v; }), { label: t('c.camOn') })));
      if (!w.enabled) return;
      if (!devices) { try { devices = await call('webcam.list'); } catch { devices = []; } }
      if (!store.settings.webcam.enabled) return;
      if (!devices.length) { camBox.append(h('div', { class: 'faint', style: { padding: '8px 0' } }, t('c.noCam'))); return; }
      const cur = w.device && devices.includes(w.device) ? w.device : devices[0];
      if (cur !== w.device) updateSettings((x) => { x.webcam.device = cur; });
      const qv = `${w.width}x${w.height}x${w.fps}`;
      camBox.append(
        field(t('c.device'), null, select(devices.map((d) => [d, d]), cur, (v) => updateSettings((x) => { x.webcam.device = v; }))),
        field(t('c.camQuality'), null, seg([['1280x720x30', '720p 30'], ['1920x1080x30', '1080p 30'], ['1280x720x60', '720p 60'], ['1920x1080x60', '1080p 60']], qv,
          (v) => { const [ww, hh, f] = v.split('x').map(Number); updateSettings((x) => { x.webcam.width = ww; x.webcam.height = hh; x.webcam.fps = f; }); })),
        field(t('c.shape'), null, seg([['rounded', t('shape.rounded')], ['circle', t('shape.circle')], ['rect', t('shape.rect')]], w.shape, (v) => updateSettings((x) => { x.webcam.shape = v; }))),
        field(t('e.mirror'), null, toggle(w.mirror, (v) => updateSettings((x) => { x.webcam.mirror = v; }), { label: t('e.mirror') })));

      // layout editor over the live source preview
      const ed = h('div', { class: 'layout-ed' });
      const edShot = h('img', { class: 'shot', alt: '' });
      if (lastFrame) edShot.src = lastFrame;
      ed.append(edShot);
      const vid = h('video', { muted: true, autoplay: true, playsinline: true });
      vid.muted = true;
      const clipEl = h('div', { class: 'camclip' }, vid);
      const ov = h('div', { class: 'cam-ov vf vf-hover ' + w.shape + (w.mirror ? ' mirror' : '') }, clipEl, ...camHandles(), h('span', { class: 'vf2' }));
      ed.append(ov);
      camBox.append(h('div', { class: 'field col' }, h('div', { class: 'label' }, h('div', { class: 't' }, t('c.layout')), h('div', { class: 'd' }, t('c.layoutHint'))), ed));

      const pos = { x: w.x, y: w.y, w: w.w };
      const aspect = w.width / w.height;
      const place = () => {
        const W = ed.clientWidth, H = ed.clientHeight;
        const pw = pos.w * W, ph = w.shape === 'circle' ? pw : pw / aspect;
        const px = Math.min(Math.max(0, pos.x * W), W - pw), py = Math.min(Math.max(0, pos.y * H), H - ph);
        Object.assign(ov.style, { left: px + 'px', top: py + 'px', width: pw + 'px', height: ph + 'px' });
        clipEl.style.borderRadius = w.shape === 'rounded' ? Math.min(pw, ph) * 0.08 + 'px' : '';
      };
      requestAnimationFrame(place);
      const ro = new ResizeObserver(place); ro.observe(ed);
      offs.push(() => ro.disconnect());

      bindCamDrag(ov, {
        area: () => ({ w: ed.clientWidth, h: ed.clientHeight }),
        get: () => pos,
        set: (p) => { Object.assign(pos, p); place(); },
        ratio: () => (w.shape === 'circle' ? 1 : aspect),
        min: 0.08, max: 0.6,
        onEnd: () => updateSettings((x) => { x.webcam.x = pos.x; x.webcam.y = pos.y; x.webcam.w = pos.w; }),
      });

      // live camera preview, matched to the same device by name
      try {
        const all = await navigator.mediaDevices.enumerateDevices();
        let dev = all.find((d) => d.kind === 'videoinput' && d.label && (d.label === cur || d.label.startsWith(cur) || cur.startsWith(d.label)));
        const stream = await navigator.mediaDevices.getUserMedia({ video: dev ? { deviceId: { exact: dev.deviceId }, width: 640 } : { width: 640 }, audio: false });
        if (!ov.isConnected) { stream.getTracks().forEach((tr) => tr.stop()); return; }
        camStream = stream;
        vid.srcObject = stream;
      } catch {
        clipEl.append(h('div', { class: 'ph' }, store.state.camActive ? t('c.camBusy') : ic('webcam', 22)));
      }
    }

    function stopStream() { if (camStream) { camStream.getTracks().forEach((tr) => tr.stop()); camStream = null; } }

    // ---------------------------------------------------------------- wiring
    renderInfo(); renderReplay(); renderQuality(); renderCam();
    loadApps();
    pullFrame();

    let prev = JSON.stringify(store.settings);
    offs.push(bus.on('settings', (s) => {
      const p = JSON.parse(prev);
      prev = JSON.stringify(s);
      if (JSON.stringify(p.replay) !== JSON.stringify(s.replay) || JSON.stringify(p.quality) !== JSON.stringify(s.quality)) { renderReplay(); renderQuality(); }
      if (JSON.stringify(p.target) !== JSON.stringify(s.target)) { appsKey = null; loadApps(); }
      else if (p.replay.autoStart !== s.replay.autoStart || p.quality.captureCursor !== s.quality.captureCursor) renderInfo();
      const pw = p.webcam, w = s.webcam;
      if (pw.enabled !== w.enabled || pw.device !== w.device || pw.width !== w.width || pw.height !== w.height || pw.fps !== w.fps || pw.shape !== w.shape || pw.mirror !== w.mirror) renderCam();
    }));
    let lastKey = '';
    offs.push(bus.on('state', (st) => {
      const key = [st.targetName, st.targetFound, st.targetExe, st.targetMode, st.recording, st.phase].join('|');
      if (key !== lastKey) { const first = !lastKey; lastKey = key; if (!first) loadApps(); }
      preview.classList.toggle('live', !!st.recording);
    }));
    lastKey = [store.state.targetName, store.state.targetFound, store.state.targetExe, store.state.targetMode, store.state.recording, store.state.phase].join('|');
    // apps open and close without the engine state changing (a remembered app that isn't the one recording)
    const appsTimer = setInterval(() => { if (!document.hidden && store.settings.target.mode === 'window') loadApps(); }, 4000);
    offs.push(() => clearInterval(appsTimer));
    offs.push(bus.on('encoders', () => { renderQuality(); renderReplay(); }));

    return () => { offs.forEach((f) => f()); stopStream(); };
  },
};
