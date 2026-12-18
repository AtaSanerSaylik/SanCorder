import { call } from '../rpc.js';
import { store, bus, go, updateSettings } from '../app.js';
import { t } from '../i18n.js';
import { h, ic, btn, iconBtn, clear, toggle, seg, range, appIcon, tc, bytes, longDate, toast, debounce, disclosure } from '../ui.js';
import { fxPanel } from '../fx.js';
import { openExport } from '../export.js';
import { camHandles, bindCamDrag } from '../camdrag.js';
import { SHAPES, shapeRatio, cropRatio, centerCrop, withCam } from '../crop.js';

const MIN_SEL = 0.5;
let tuneOpen = false;   // the fine-tune panels stay open or closed across tracks and clips

export default {
  async mount(root, id) {
    let item;
    try { item = await call('item.get', { id }); } catch { item = null; }
    if (!item) { go('gallery'); return; }

    const disposers = [];
    const onDispose = (f) => disposers.push(f);
    const isImage = item.type === 'image';
    const isClip = item.type === 'clip';
    const appName = item.app || (isImage ? t('g.shots') : t('c.wholeScreen'));

    // ---------------------------------------------------------------- top bar
    const top = h('div', { class: 'ed-top' });
    top.append(
      iconBtn('back', t('nav.gallery'), () => go('gallery')),
      h('div', { class: 'ed-title grow' }, appIcon(item.appIcon, appName, 26),
        h('div', { style: { minWidth: 0 } }, h('div', { class: 't1' }, appName),
          h('div', { class: 't2' }, longDate(item.created) + (item.width ? `   ${item.width}×${item.height}` : '')))));
    if (isImage) top.append(btn(t('e.copy'), { cls: 'ghost', icon: 'image', onClick: async () => { await call('item.copyImage', { id }); toast(t('e.copied')); } }));
    top.append(iconBtn('folder', t('e.reveal'), () => call('item.reveal', { id })));

    const delB = iconBtn('trash', t('e.delete'), () => askDelete());
    top.append(delB);
    let exportB = null;
    if (!isImage) { exportB = btn(t('e.export'), { cls: 'primary', icon: 'export', onClick: () => { if (cropping) endCrop(true); openExport(item, { pickCrop: () => startCrop('9:16') }); } }); top.append(exportB); }

    function askDelete() {
      const box = h('div', { class: 'confirm' }, h('span', null, t(item.keepsFile ? 'e.deleteAskKeep' : 'e.deleteAsk')),
        btn(t('e.cancel'), { cls: 'sm ghost', onClick: () => box.replaceWith(delB) }),
        btn(t('e.delete'), { cls: 'sm danger', onClick: async () => {
          releaseMedia();
          await call('item.delete', { id });
          toast(t('e.deleted'));
          go('gallery');
        } }));
      delB.replaceWith(box);
    }

    // ---------------------------------------------------------------- body
    const body = h('div', { class: 'ed-body' + (isImage ? ' solo' : '') });
    const mainCol = h('div', { class: 'ed-main' });
    const stage = h('div', { class: 'stage paused' });
    mainCol.append(stage);
    body.append(mainCol);
    root.append(top, body);

    if (isImage) {
      stage.append(h('img', { class: 'main-i', src: item.image, alt: '' }));
      return () => disposers.forEach((f) => f());
    }

    // ---------------------------------------------------------------- media
    const video = h('video', { class: 'main-v', preload: 'auto', playsinline: true });
    video.crossOrigin = 'anonymous';
    video.src = item.video;
    video.muted = isClip;
    stage.append(video);
    const bigPlay = h('button', { type: 'button', class: 'bigplay', 'aria-label': 'play' }, ic('play', 26));
    stage.append(bigPlay);
    video.addEventListener('error', () => { stage.append(h('div', { class: 'busy' }, ic('warn', 22), h('span', { class: 'muted' }, t('e.missing')))); });

    // picture crop: `cropping` is the frame being edited in the crop tool; item.crop is the one in use
    let cropping = null;
    const srcW = () => item.width || video.videoWidth || 1920, srcH = () => item.height || video.videoHeight || 1080;

    let duration = item.duration || 0;
    let tin = Math.max(0, item.trimIn || 0);
    let tout = item.trimOut > 0 ? item.trimOut : duration;

    // audio graph for drafts: each track runs through the same DSP as the export
    let ctx = null, master = null;
    const tracks = [];
    if (isClip && item.tracks.length) {
      ctx = new AudioContext({ sampleRate: 48000, latencyHint: 'interactive' });
      try {
        await ctx.audioWorklet.addModule('js/dsp-worklet.js');
        master = new AudioWorkletNode(ctx, 'sc-master', { outputChannelCount: [2] });
        master.connect(ctx.destination);
        for (const tr of item.tracks) {
          const audio = new Audio();
          audio.crossOrigin = 'anonymous';
          audio.preload = 'auto';
          audio.src = tr.url;
          const src = ctx.createMediaElementSource(audio);
          const node = new AudioWorkletNode(ctx, 'sc-track', { outputChannelCount: [2], processorOptions: { mix: tr.mix, kind: tr.kind } });
          src.connect(node).connect(master);
          const T = { info: tr, audio, node, level: 0, ui: null };
          node.port.onmessage = (e) => { T.level = e.data; };
          tracks.push(T);
        }
      } catch (e) {
        console.error(e);
        toast(e.message, { err: true });
      }
    }

    // webcam layer
    let cam = null;
    if (item.cam && item.cam.url) cam = makeCam();

    function syncAudio(force) {
      const vt = video.currentTime;
      for (const T of tracks) {
        if (Math.abs(T.audio.currentTime - vt) > (force ? 0.015 : 0.07)) T.audio.currentTime = vt;
      }
      if (cam) {
        const ct = vt - (item.cam.offset || 0);
        if (ct >= 0 && Math.abs(cam.v.currentTime - ct) > (force ? 0.03 : 0.12)) cam.v.currentTime = ct;
      }
    }

    function playAll() {
      if (ctx && ctx.state !== 'running') ctx.resume();
      syncAudio(true);
      for (const T of tracks) T.audio.play().catch(() => { });
      if (cam) cam.v.play().catch(() => { });
    }
    function pauseAll() {
      for (const T of tracks) T.audio.pause();
      if (cam) cam.v.pause();
    }

    video.addEventListener('play', () => { stage.classList.remove('paused'); playAll(); paintPlay(); });
    video.addEventListener('playing', () => playAll());
    video.addEventListener('pause', () => { stage.classList.add('paused'); pauseAll(); paintPlay(); });
    video.addEventListener('waiting', () => pauseAll());
    video.addEventListener('seeked', () => syncAudio(true));
    video.addEventListener('loadedmetadata', () => {
      if (isFinite(video.duration) && video.duration > 0) {
        if (!duration || Math.abs(video.duration - duration) > 0.25) {
          const wasFull = tout >= duration - 0.01;
          duration = video.duration;
          if (wasFull || tout > duration) tout = duration;
        }
      }
      if (tin > 0) video.currentTime = tin;
      paintTimeline();
      layout();
    });
    const driftTimer = setInterval(() => { if (!video.paused) syncAudio(false); }, 400);
    onDispose(() => clearInterval(driftTimer));

    function togglePlay() {
      if (video.paused) {
        if (video.currentTime < tin - 0.02 || video.currentTime >= tout - 0.05) video.currentTime = tin;
        video.play().catch(() => { });
      } else video.pause();
    }
    bigPlay.addEventListener('click', togglePlay);
    video.addEventListener('click', togglePlay);
    video.addEventListener('dblclick', () => fullscreen());

    // ---------------------------------------------------------------- transport
    const playB = h('button', { type: 'button', class: 'playbtn', 'aria-label': 'play' });
    playB.addEventListener('click', togglePlay);
    const fsPlay = h('button', { type: 'button', class: 'playbtn', 'aria-label': 'play' });
    fsPlay.addEventListener('click', togglePlay);
    const paintPlay = () => { for (const b of [playB, fsPlay]) clear(b).append(ic(video.paused ? 'play' : 'pause', 18)); };
    paintPlay();
    const tcEl = h('span', { class: 'tc' });
    const fsB = iconBtn('expand', t('e.fullscreen') + ' (F)', () => fullscreen());
    const skipBtn = (sec) => iconBtn(sec < 0 ? 'back5' : 'fwd5', t(sec < 0 ? 'e.back5' : 'e.fwd5') + (sec < 0 ? ' (Shift+←)' : ' (Shift+→)'), () => skip(sec), 'skip');
    const cropB = btn(t('e.crop'), { cls: 'sm ghost', icon: 'crop', title: t('e.cropHint'), onClick: () => (cropping ? endCrop(true) : startCrop()) });
    const transport = h('div', { class: 'transport' }, playB, skipBtn(-5), skipBtn(5), tcEl, h('span', { class: 'grow' }), cropB, fsB);

    function fullscreen() {
      if (cropping) endCrop(true);
      if (document.fullscreenElement) document.exitFullscreen().catch(() => { });
      else stage.requestFullscreen().catch(() => { });
    }
    function skip(sec) {
      video.currentTime = Math.max(0, Math.min(duration || video.duration || 0, video.currentTime + sec));
      paintHead();
      wake();
    }

    // ---------------------------------------------------------------- full-screen player bar
    // The trim timeline is out of sight in full screen, so the stage carries its own seek bar and controls.
    // While playing they fade out (with the cursor) after a moment without mouse movement.
    const fsTc = h('span', { class: 'tc' });
    const seekKeep = h('div', { class: 'keep' }), seekFill = h('div', { class: 'fill' });
    const seekKnob = h('div', { class: 'knob' }), seekHover = h('div', { class: 'hover-t hidden' });
    const seek = h('div', { class: 'seek', role: 'slider', 'aria-label': t('e.seek') }, h('div', { class: 'rail' }, seekKeep, seekFill), seekKnob, seekHover);
    const pbar = h('div', { class: 'pbar' }, seek,
      h('div', { class: 'ctrls' }, fsPlay, skipBtn(-5), skipBtn(5), fsTc, h('span', { class: 'grow' }), iconBtn('shrink', t('e.exitFull') + ' (Esc)', () => fullscreen())));
    stage.append(pbar);

    let idleTimer = 0;
    function wake() {
      stage.classList.remove('idle');
      clearTimeout(idleTimer);
      idleTimer = setTimeout(() => {
        if (!video.paused && document.fullscreenElement === stage && !pbar.matches(':hover')) stage.classList.add('idle');
      }, 2200);
    }
    stage.addEventListener('pointermove', wake);
    video.addEventListener('play', wake);
    video.addEventListener('pause', wake);
    const onFs = () => { stage.classList.remove('idle'); if (document.fullscreenElement === stage) wake(); };
    document.addEventListener('fullscreenchange', onFs);
    onDispose(() => { clearTimeout(idleTimer); document.removeEventListener('fullscreenchange', onFs); });

    // ---------------------------------------------------------------- timeline
    const canvas = h('canvas');
    const shadeL = h('div', { class: 'shade' }), shadeR = h('div', { class: 'shade' });
    const sel = h('div', { class: 'sel' });
    const hIn = h('div', { class: 'h in', role: 'slider', tabindex: '0', 'aria-label': 'in' });
    const hOut = h('div', { class: 'h out', role: 'slider', tabindex: '0', 'aria-label': 'out' });
    const head = h('div', { class: 'head' });
    const hoverT = h('div', { class: 'hover-t hidden' });
    const timeline = h('div', { class: 'timeline' }, canvas, shadeL, shadeR, sel, hIn, hOut, head, hoverT);

    const inLbl = h('span', { class: 'num' }), outLbl = h('span', { class: 'num' }), lenLbl = h('span', { class: 'num len' });
    const resetB = btn(t('e.reset'), { cls: 'sm ghost', onClick: () => { tin = 0; tout = duration; paintTimeline(); saveTrim(); } });
    const trimB = btn(t('e.trim'), { cls: '', icon: 'scissors', onClick: () => askTrim() });
    const trimRight = h('div', { class: 'row', style: { marginLeft: 'auto' } }, resetB, trimB);
    const trimRow = h('div', { class: 'trimrow' }, inLbl, h('span', { class: 'faint' }, '—'), outLbl, lenLbl, trimRight);
    // audio lanes line up with the timeline above them (same width, same time scale)
    const lanes = h('div', { class: 'lanes' + (tracks.length ? '' : ' hidden') });
    const lanesHead = h('div', { class: 'head' });
    const laneShadeL = h('div', { class: 'shade', style: { left: '0' } }), laneShadeR = h('div', { class: 'shade', style: { right: '0' } });
    const rangeBar = h('div', { class: 'rangebar hidden' });
    const cropBar = h('div', { class: 'cropbar hidden' });
    mainCol.append(cropBar, transport, timeline, lanes, rangeBar, trimRow);

    let strip = null;
    if (item.strip) { strip = new Image(); strip.crossOrigin = 'anonymous'; strip.onload = () => drawStrip(); strip.src = item.strip; }

    function drawStrip() {
      const r = timeline.getBoundingClientRect();
      const dpr = window.devicePixelRatio || 1;
      canvas.width = Math.max(1, Math.round(r.width * dpr));
      canvas.height = Math.max(1, Math.round(r.height * dpr));
      const g = canvas.getContext('2d');
      g.fillStyle = '#1F2226';
      g.fillRect(0, 0, canvas.width, canvas.height);
      if (!strip || !strip.complete || !strip.naturalWidth) {
        g.fillStyle = '#272A30';
        for (let x = 0; x < canvas.width; x += 14 * dpr) g.fillRect(x, canvas.height * 0.35, 1 * dpr, canvas.height * 0.3);
        return;
      }
      const frames = 24;
      const fw = strip.naturalWidth / frames, fh = strip.naturalHeight;
      const th = canvas.height, tw = th * (fw / fh);
      const n = Math.ceil(canvas.width / tw);
      for (let i = 0; i < n; i++) {
        const center = (i * tw + tw / 2) / canvas.width;
        const fi = Math.min(frames - 1, Math.max(0, Math.floor(center * frames)));
        g.drawImage(strip, fi * fw, 0, fw, fh, i * tw, 0, tw, th);
      }
    }
    const ro = new ResizeObserver(() => { drawStrip(); paintTimeline(); layout(); drawLanes(); });
    ro.observe(timeline); ro.observe(stage);
    onDispose(() => ro.disconnect());

    const pct = (x) => (duration > 0 ? (x / duration) * 100 : 0);
    function paintTimeline() {
      if (!duration) return;
      tout = Math.min(tout, duration);
      shadeL.style.left = '0'; shadeL.style.width = pct(tin) + '%';
      shadeR.style.left = pct(tout) + '%'; shadeR.style.right = '0';
      laneShadeL.style.width = pct(tin) + '%';
      laneShadeR.style.left = pct(tout) + '%';
      sel.style.left = pct(tin) + '%'; sel.style.width = pct(tout - tin) + '%';
      hIn.style.left = pct(tin) + '%';
      hOut.style.left = pct(tout) + '%';
      inLbl.textContent = tc(tin, 1); outLbl.textContent = tc(tout, 1);
      lenLbl.textContent = tc(tout - tin, 1);
      const trimmed = tin > 0.05 || tout < duration - 0.05;
      resetB.classList.toggle('hidden', !trimmed);
      trimB.disabled = !trimmed || !!store.jobs.get(id);
      paintHead();
    }
    function paintHead() {
      const ct = video.currentTime || 0;
      head.style.left = pct(ct) + '%';
      lanesHead.style.left = pct(ct) + '%';
      const txt = [tc(ct, 1), ' ', h('span', { class: 'faint' }, '/ ' + tc(duration, 1))];
      clear(tcEl).append(...txt);
      if (document.fullscreenElement === stage) {
        clear(fsTc).append(tc(ct, 1), ' ', h('span', { class: 'faint' }, '/ ' + tc(duration, 1)));
        seekFill.style.width = pct(ct) + '%';
        seekKnob.style.left = pct(ct) + '%';
        seekKeep.style.left = pct(tin) + '%'; seekKeep.style.width = pct(tout - tin) + '%';
      }
    }

    const timeIn = (el, clientX) => {
      const r = el.getBoundingClientRect();
      return Math.max(0, Math.min(duration, ((clientX - r.left) / r.width) * duration));
    };
    const timeAt = (clientX) => timeIn(timeline, clientX);

    // scrubbing: only one seek in flight, the latest target wins
    let seekWant = null, seeking = false;
    function scrubTo(tm) {
      seekWant = tm;
      if (seeking) return;
      seeking = true;
      video.currentTime = seekWant;
      seekWant = null;
    }
    video.addEventListener('seeked', () => {
      seeking = false;
      if (seekWant != null) scrubTo(seekWant);
      paintHead();
    });

    function dragHandle(which, e) {
      e.preventDefault(); e.stopPropagation();
      const el = which === 'in' ? hIn : hOut;
      el.setPointerCapture(e.pointerId);
      el.classList.add('drag');
      const wasPlaying = !video.paused;
      if (wasPlaying) video.pause();
      const move = (ev) => {
        const tm = timeAt(ev.clientX);
        if (which === 'in') tin = Math.min(tm, tout - MIN_SEL); else tout = Math.max(tm, tin + MIN_SEL);
        tin = Math.max(0, tin); tout = Math.min(duration, tout);
        paintTimeline();
        scrubTo(which === 'in' ? tin : tout);
        showHover(ev.clientX, which === 'in' ? tin : tout);
      };
      const up = () => {
        el.classList.remove('drag');
        el.removeEventListener('pointermove', move);
        el.removeEventListener('pointerup', up);
        hoverT.classList.add('hidden');
        saveTrim();
        if (which === 'in') scrubTo(tin);
      };
      el.addEventListener('pointermove', move);
      el.addEventListener('pointerup', up);
    }
    hIn.addEventListener('pointerdown', (e) => dragHandle('in', e));
    hOut.addEventListener('pointerdown', (e) => dragHandle('out', e));

    timeline.addEventListener('pointerdown', (e) => {
      if (e.target === hIn || e.target === hOut) return;
      timeline.setPointerCapture(e.pointerId);
      const wasPlaying = !video.paused;
      if (wasPlaying) video.pause();
      scrubTo(timeAt(e.clientX));
      const move = (ev) => { scrubTo(timeAt(ev.clientX)); showHover(ev.clientX, timeAt(ev.clientX)); };
      const up = () => {
        timeline.removeEventListener('pointermove', move);
        timeline.removeEventListener('pointerup', up);
        if (wasPlaying) video.play().catch(() => { });
      };
      timeline.addEventListener('pointermove', move);
      timeline.addEventListener('pointerup', up);
    });
    timeline.addEventListener('mousemove', (e) => showHover(e.clientX, timeAt(e.clientX)));
    timeline.addEventListener('mouseleave', () => hoverT.classList.add('hidden'));

    // full-screen seek bar: click or drag anywhere on it; the picture follows while dragging
    seek.addEventListener('pointerdown', (e) => {
      if (!duration) return;
      e.preventDefault();
      seek.setPointerCapture(e.pointerId);
      seek.classList.add('drag');
      const wasPlaying = !video.paused;
      if (wasPlaying) video.pause();
      const at = (ev) => { const tm = timeIn(seek, ev.clientX); scrubTo(tm); seekHoverAt(ev.clientX, tm); seekFill.style.width = pct(tm) + '%'; seekKnob.style.left = pct(tm) + '%'; };
      at(e);
      const up = () => {
        seek.classList.remove('drag');
        seek.removeEventListener('pointermove', at);
        seek.removeEventListener('pointerup', up);
        seek.removeEventListener('pointercancel', up);
        if (wasPlaying) video.play().catch(() => { });
      };
      seek.addEventListener('pointermove', at);
      seek.addEventListener('pointerup', up);
      seek.addEventListener('pointercancel', up);
    });
    seek.addEventListener('mousemove', (e) => seekHoverAt(e.clientX, timeIn(seek, e.clientX)));
    seek.addEventListener('mouseleave', () => { if (!seek.classList.contains('drag')) seekHover.classList.add('hidden'); });
    function seekHoverAt(clientX, tm) {
      const r = seek.getBoundingClientRect();
      seekHover.classList.remove('hidden');
      seekHover.style.left = Math.max(24, Math.min(r.width - 24, clientX - r.left)) + 'px';
      seekHover.textContent = tc(tm, 1);
    }
    function showHover(clientX, tm) {
      const r = timeline.getBoundingClientRect();
      hoverT.classList.remove('hidden');
      hoverT.style.left = (clientX - r.left) + 'px';
      hoverT.textContent = tc(tm, 1);
    }

    const saveTrim = debounce(() => call('item.update', { id, trimIn: tin, trimOut: tout >= duration - 0.01 ? 0 : tout }).catch(() => { }), 300);

    // ---------------------------------------------------------------- audio lanes + range edits
    // Each track gets a waveform lane on the timeline's time scale. Drag across a lane to select a range,
    // then turn that range down, up or mute it; the edit is a gain segment stored with the track's mix.
    const peaks = new Map();      // track id -> { rate, peak[] }
    let selRange = null;          // { T, start, end, idx } idx = segment index once it exists
    for (const T of tracks) {
      T.info.mix.segments = T.info.mix.segments || [];
      const cv = h('canvas');
      const label = h('span', { class: 'lane-name' }, T.info.kind === 'mic' ? ic('mic', 12) : null, h('span', null, T.info.kind === 'mic' ? t('e.mic') : T.info.name));
      const selEl = h('div', { class: 'lane-sel hidden' });
      const lane = h('div', { class: 'lane', title: t('e.laneHint') }, cv, selEl, label);
      T.lane = { el: lane, cv, selEl };
      lanes.append(lane);
      bindLane(T);
    }
    if (tracks.length) lanes.append(laneShadeL, laneShadeR, lanesHead);
    if (tracks.length) call('item.peaks', { id }).then((list) => { for (const p of list || []) peaks.set(p.id, p); drawLanes(); }).catch(() => { });

    const segGainAt = (segs, tm) => { for (const s of segs) if (tm >= s.start && tm < s.end) return s.gain; return 1; };

    function drawLanes() {
      for (const T of tracks) drawLane(T);
      paintSel();
    }

    function drawLane(T) {
      const { el, cv } = T.lane;
      const mix = T.info.mix;
      const r = el.getBoundingClientRect();
      if (!r.width) return;
      const dpr = window.devicePixelRatio || 1;
      cv.width = Math.max(1, Math.round(r.width * dpr));
      cv.height = Math.max(1, Math.round(r.height * dpr));
      const g = cv.getContext('2d');
      const W = cv.width, H = cv.height, mid = H / 2;
      const off = mix.muted || mix.volume <= 0.001;
      el.classList.toggle('off', off);
      g.clearRect(0, 0, W, H);
      if (!duration) return;
      // edited ranges: tinted backgrounds under the waveform
      for (const s of mix.segments) {
        const x0 = (s.start / duration) * W, x1 = (s.end / duration) * W;
        g.fillStyle = s.gain <= 0.001 ? 'rgba(255,91,69,.16)' : s.gain < 1 ? 'rgba(255,255,255,.035)' : 'rgba(255,255,255,.09)';
        g.fillRect(x0, 0, Math.max(1, x1 - x0), H);
      }
      const p = peaks.get(T.info.id);
      g.fillStyle = off ? '#3A3D44' : '#B9B4AC';
      if (!p || !p.peak.length) { g.fillRect(0, mid - dpr * 0.5, W, dpr); return; }
      const bins = p.peak, rate = p.rate;
      // scaled to the track's own loudest moment so quiet tracks still show where the sound is
      if (p.norm == null) { let m = 0; for (const v of bins) if (v > m) m = v; p.norm = Math.max(0.03, m); }
      const step = Math.max(1, Math.round(dpr * 2));   // one bar every 2 css px
      for (let x = 0; x < W; x += step) {
        const t0 = (x / W) * duration, t1 = ((x + step) / W) * duration;
        let i0 = Math.floor(t0 * rate), i1 = Math.max(i0 + 1, Math.ceil(t1 * rate));
        let pk = 0;
        for (let i = i0; i < i1 && i < bins.length; i++) if (bins[i] > pk) pk = bins[i];
        const gain = off ? 1 : mix.volume * segGainAt(mix.segments, (t0 + t1) / 2);
        const amp = Math.min(1, Math.pow((pk * gain) / p.norm, 0.7));
        const hh = Math.max(dpr, amp * (H - 4 * dpr));
        g.fillRect(x, mid - hh / 2, Math.max(1, step - dpr * 0.6), hh);
      }
      // range labels
      g.font = `${11 * dpr}px "Segoe UI Variable Text", "Segoe UI", sans-serif`;
      g.textBaseline = 'top';
      for (const s of mix.segments) {
        const x0 = (s.start / duration) * W, x1 = (s.end / duration) * W;
        if (x1 - x0 < 34 * dpr) continue;
        const txt = s.gain <= 0.001 ? t('e.rangeMute') : Math.round(s.gain * 100) + '%';
        g.fillStyle = s.gain <= 0.001 ? '#FF7A6B' : '#EDE9E3';
        g.fillText(txt, x0 + 5 * dpr, 3 * dpr);
      }
    }

    function laneTime(T, clientX) {
      const r = T.lane.el.getBoundingClientRect();
      return Math.max(0, Math.min(duration, ((clientX - r.left) / r.width) * duration));
    }

    function bindLane(T) {
      const el = T.lane.el;
      el.addEventListener('pointerdown', (e) => {
        if (e.button !== 0 || !duration) return;
        e.preventDefault();
        el.setPointerCapture(e.pointerId);
        const t0 = laneTime(T, e.clientX), sx = e.clientX;
        let dragging = false;
        const move = (ev) => {
          if (!dragging && Math.abs(ev.clientX - sx) < 4) return;
          dragging = true;
          const t1 = laneTime(T, ev.clientX);
          selRange = { T, start: Math.min(t0, t1), end: Math.max(t0, t1), idx: -1 };
          paintSel();
        };
        const up = (ev) => {
          el.removeEventListener('pointermove', move); el.removeEventListener('pointerup', up);
          if (!dragging) {
            // a click: pick the range under the pointer, or move the playhead
            const segs = T.info.mix.segments;
            const idx = segs.findIndex((s) => t0 >= s.start && t0 < s.end);
            if (idx >= 0) { selRange = { T, start: segs[idx].start, end: segs[idx].end, idx }; openRange(); }
            else { closeRange(); scrubTo(t0); }
            return;
          }
          if (selRange && selRange.end - selRange.start >= 0.1) openRange(); else closeRange();
        };
        el.addEventListener('pointermove', move); el.addEventListener('pointerup', up);
      });
    }

    function paintSel() {
      for (const T of tracks) {
        const on = selRange && selRange.T === T;
        T.lane.selEl.classList.toggle('hidden', !on);
        if (on) { T.lane.selEl.style.left = pct(selRange.start) + '%'; T.lane.selEl.style.width = pct(selRange.end - selRange.start) + '%'; }
      }
    }

    /** Cuts [a, b) out of the existing ranges (splitting where needed) and inserts the new one. Returns its index. */
    function putSegment(segs, a, b, gain) {
      const out = [];
      for (const s of segs) {
        if (s.end <= a || s.start >= b) { out.push(s); continue; }
        if (s.start < a) out.push({ start: s.start, end: a, gain: s.gain });
        if (s.end > b) out.push({ start: b, end: s.end, gain: s.gain });
      }
      const seg = { start: a, end: b, gain };
      out.push(seg);
      out.sort((x, y) => x.start - y.start);
      segs.splice(0, segs.length, ...out);
      return segs.indexOf(seg);
    }

    function setRangeGain(gain) {
      if (!selRange) return;
      const segs = selRange.T.info.mix.segments;
      if (selRange.idx < 0 || !segs[selRange.idx]) selRange.idx = putSegment(segs, selRange.start, selRange.end, gain);
      else segs[selRange.idx].gain = gain;
      selRange.T.push();
      drawLane(selRange.T);
      if (selRange.showReset) selRange.showReset();
    }

    function openRange() {
      const R = selRange;
      if (!R) return;
      paintSel();
      const segs = R.T.info.mix.segments;
      const cur = R.idx >= 0 && segs[R.idx] ? segs[R.idx].gain : 1;
      const pctLbl = h('span', { class: 'num', style: { width: '46px', textAlign: 'right' } }, Math.round(cur * 100) + '%');
      const vol = range({ min: 0, max: 2, step: 0.01, value: cur, label: t('e.rangeVol'),
        onInput: (v) => { pctLbl.textContent = Math.round(v * 100) + '%'; setRangeGain(v); muteB.classList.toggle('on', v <= 0.001); } });
      vol.reset = 1;
      const muteB = h('button', { type: 'button', class: 'chip' + (cur <= 0.001 ? ' on' : '') }, ic('mute', 14), t('e.rangeMute'));
      muteB.addEventListener('click', () => {
        const v = segs[selRange.idx] && segs[selRange.idx].gain <= 0.001 ? 1 : 0;
        setRangeGain(v); vol.set(v); pctLbl.textContent = Math.round(v * 100) + '%'; muteB.classList.toggle('on', v <= 0.001);
      });
      // Reset: the selected stretch plays at its normal level again (edits inside it are cut out, ones around it
      // keep their outside parts). Only shown when there is an edit there to undo; on a fresh selection it had
      // nothing to do (0.2.2 showed it anyway as "Remove" and it only closed the bar).
      const hasEdit = () => segs.some((s) => s.end > R.start && s.start < R.end);
      const removeB = btn(t('e.rangeRemove'), { cls: 'sm ghost', icon: 'replay', onClick: () => {
        putSegment(segs, R.start, R.end, 1);
        const keep = segs.filter((s) => Math.abs(s.gain - 1) > 0.001 && s.end - s.start > 0.01);
        segs.splice(0, segs.length, ...keep);
        selRange.T.push(); drawLane(selRange.T);
        closeRange();
      } });
      removeB.title = t('e.rangeRemoveHint');
      if (!hasEdit()) removeB.classList.add('hidden');
      R.showReset = () => removeB.classList.toggle('hidden', !hasEdit());
      const name = R.T.info.kind === 'mic' ? t('e.mic') : R.T.info.name;
      clear(rangeBar).append(
        h('span', { class: 'rb-name' }, name), h('span', { class: 'num faint' }, `${tc(R.start, 1)} – ${tc(R.end, 1)}`),
        h('span', { class: 'rb-label' }, t('e.rangeVol')), vol, pctLbl, muteB, removeB,
        iconBtn('x', t('e.rangeClose'), () => closeRange()));
      rangeBar.classList.remove('hidden');
    }

    function closeRange() {
      selRange = null;
      paintSel();
      rangeBar.classList.add('hidden');
    }

    // range edits run inside the audio worklet, which needs to know where in the clip each track is
    let lastTimePost = 0;
    function postTimes(jump) {
      const vt = video.currentTime || 0;
      for (const T of tracks) T.node.port.postMessage({ time: vt, jump: !!jump });
    }
    video.addEventListener('seeked', () => postTimes(true));
    video.addEventListener('play', () => postTimes(true));

    // playhead loop; playback stops at the out point
    let raf = 0;
    const loop = (now) => {
      if (!video.paused && video.currentTime >= tout - 0.01 && tout < duration - 0.01) { video.pause(); video.currentTime = tout; }
      paintHead();
      for (const T of tracks) if (T.ui) T.ui.level(T.level);
      if (tracks.length && now - lastTimePost > 120) { lastTimePost = now; postTimes(false); }
      raf = requestAnimationFrame(loop);
    };
    raf = requestAnimationFrame(loop);
    onDispose(() => cancelAnimationFrame(raf));

    // keyboard
    const onKey = (e) => {
      if (e.code === 'Escape' && document.fullscreenElement) { e.preventDefault(); fullscreen(); return; }
      if (e.target.closest('input, textarea, select') || document.getElementById('layer').childElementCount) return;
      if (cropping && e.code === 'Escape') { e.preventDefault(); endCrop(false); return; }
      if (cropping && e.code === 'Enter' && !e.target.closest('button')) { e.preventDefault(); endCrop(true); return; }
      if (e.code === 'Space' || e.code === 'KeyK') { e.preventDefault(); togglePlay(); wake(); }
      else if (e.code === 'ArrowLeft' || e.code === 'ArrowRight') {
        e.preventDefault();
        skip((e.shiftKey ? 5 : e.ctrlKey ? 1 / 30 : 1) * (e.code === 'ArrowLeft' ? -1 : 1));
      } else if (e.code === 'KeyJ' || e.code === 'KeyL') skip(e.code === 'KeyJ' ? -10 : 10);
      else if (e.code === 'KeyI') { tin = Math.min(video.currentTime, tout - MIN_SEL); tin = Math.max(0, tin); paintTimeline(); saveTrim(); }
      else if (e.code === 'KeyO') { tout = Math.max(video.currentTime, tin + MIN_SEL); tout = Math.min(duration, tout); paintTimeline(); saveTrim(); }
      else if (e.code === 'KeyF') fullscreen();
      else if (e.code === 'KeyC' && !e.ctrlKey) { if (cropping) endCrop(true); else startCrop(); }
      else if (e.code === 'Home') video.currentTime = tin;
      else if (e.code === 'End') video.currentTime = tout;
    };
    document.addEventListener('keydown', onKey);
    onDispose(() => document.removeEventListener('keydown', onKey));

    // ---------------------------------------------------------------- destructive trim
    function askTrim() {
      const box = h('div', { class: 'confirm' }, h('span', null, t('e.trimAsk')),
        btn(t('e.cancel'), { cls: 'sm ghost', onClick: () => box.replaceWith(trimRight) }),
        btn(t('e.trim'), { cls: 'sm danger', icon: 'scissors', onClick: () => { box.replaceWith(trimRight); runTrim(); } }));
      trimRight.replaceWith(box);
    }

    async function runTrim() {
      video.pause();
      releaseMedia();
      const bar = h('i', { style: { width: '0%' } });
      const busy = h('div', { class: 'busy' }, h('span', { class: 'muted' }, t('e.trimming')), h('div', { class: 'bar' }, bar));
      stage.append(busy);
      let jobId;
      try { jobId = await call('item.trim', { id, in: tin, out: tout }); }
      catch (e) { toast(e.message, { err: true }); go('editor', id); return; }
      store.watchedJobs.add(jobId);
      const off = bus.on('job', (j) => {
        if (j.id !== jobId) return;
        if (j.state === 'running') { bar.style.width = Math.round(j.progress * 100) + '%'; return; }
        off();
        if (j.state === 'done') toast(t('e.trimmed'));
        else if (j.state === 'error') toast(t('err.generic') + (j.error ? ': ' + j.error : ''), { err: true, ms: 7000 });
        go('editor', id);
      });
      onDispose(off);
    }

    let released = false;
    function releaseMedia() {
      if (released) return;
      released = true;
      const kill = (m) => { try { m.pause(); m.removeAttribute('src'); m.load(); } catch { } };
      kill(video);
      tracks.forEach((T) => kill(T.audio));
      if (cam) kill(cam.v);
    }
    onDispose(() => { releaseMedia(); if (ctx) ctx.close().catch(() => { }); if (document.fullscreenElement) document.exitFullscreen().catch(() => { }); });

    // ---------------------------------------------------------------- side panel
    const side = h('div', { class: 'ed-side' });
    body.append(side);
    // mix edits are saved shortly after the last change, and right away when the editor closes
    let mixDirty = false;
    const saveMixLater = debounce(() => { mixDirty = false; call('item.update', { id, tracks: tracks.map((T) => ({ id: T.info.id, mix: T.info.mix })) }).catch(() => { }); }, 400);
    const saveMix = () => { mixDirty = true; saveMixLater(); };
    onDispose(() => { if (mixDirty) saveMixLater.flush(); });

    if (isClip) {
      side.append(h('h4', null, t('e.audio')));
      if (!tracks.length) side.append(h('div', { class: 'faint', style: { fontSize: '13px' } }, t('e.noTracks')));
      for (const T of tracks) side.append(trackRow(T));
    } else {
      side.append(h('h4', null, t('e.preview')));
      const vol = range({ min: 0, max: 1, step: 0.01, value: video.volume, label: t('e.preview'), onInput: (v) => { video.volume = v; video.muted = v === 0; } });
      side.append(h('div', { class: 'volrow', style: { display: 'flex', gap: '10px', alignItems: 'center' } }, ic('volume', 17), vol));
      if (item.filePath) {
        side.append(h('h4', { style: { marginTop: '22px' } }, t('e.file')),
          h('div', { class: 'pathrow' }, h('span', { class: 'p', title: item.filePath }, item.filePath)),
          h('div', { class: 'faint num', style: { fontSize: '12.5px', marginTop: '8px' } }, bytes(item.bytes)));
      }
    }

    if (cam) {
      side.append(h('h4', { style: { marginTop: '18px' } }, ic('webcam', 16), t('e.camera')));
      const c = item.cam;
      const tg = toggle(c.enabled, (v) => { c.enabled = v; placeCam(); saveCam(); }, { label: t('e.showCam') });
      side.append(h('div', { class: 'field' }, h('div', { class: 'label' }, h('div', { class: 't' }, t('e.showCam'))), tg));
      side.append(seg([['rounded', t('shape.rounded')], ['circle', t('shape.circle')], ['rect', t('shape.rect')]], c.shape, (v) => { c.shape = v; placeCam(); saveCam(); }));
      const mir = h('button', { type: 'button', class: 'chip' + (c.mirror ? ' on' : ''), style: { marginTop: '10px', alignSelf: 'flex-start' } }, ic('flip', 14), t('e.mirror'));
      mir.addEventListener('click', () => { c.mirror = !c.mirror; mir.classList.toggle('on', c.mirror); placeCam(); saveCam(); });
      side.append(mir);
    }

    function trackRow(T) {
      const tr = T.info;
      const mix = tr.mix;
      if (tr.kind === 'mic') tr.name = t('e.mic');
      const isTarget = tr.kind === 'app' && !!item.appIcon && !!tr.exe && !!item.appExe && tr.exe.toLowerCase() === item.appExe.toLowerCase();
      const iconEl = tr.kind === 'mic' ? h('span', { class: 'micic' }, ic('mic', 15)) : appIcon(isTarget ? item.appIcon : null, tr.name, 24);
      const muteB = h('button', { type: 'button', class: 'btn sm icon ghost', title: mix.muted ? t('e.unmute') : t('e.mute') });
      const autoB = h('button', { type: 'button', class: 'chip' + (mix.auto !== false ? ' on' : ''), title: t('e.auto') }, ic('wand', 14), t('e.auto'));
      const row = h('div', { class: 'track' + (mix.muted ? ' muted' : '') });
      const pctLbl = h('span', { class: 'num' }, Math.round(mix.volume * 100) + '%');
      const vol = range({
        min: 0, max: 2, step: 0.01, value: mix.volume, meter: true, label: tr.name,
        onInput: (v) => { mix.volume = v; pctLbl.textContent = Math.round(v * 100) + '%'; push(); },
      });
      vol.reset = 1;
      T.ui = vol;
      const paintMute = () => { clear(muteB).append(ic(mix.muted ? 'mute' : 'volume', 17)); row.classList.toggle('muted', !!mix.muted); muteB.title = mix.muted ? t('e.unmute') : t('e.mute'); };
      paintMute();
      muteB.addEventListener('click', () => { mix.muted = !mix.muted; paintMute(); push(); });

      let fx = null;
      const fxHost = h('div', { class: tuneOpen ? '' : 'hidden' });
      const ensureFx = () => { if (!fx) { fx = fxPanel(mix, tr.kind, () => { autoB.classList.toggle('on', mix.auto !== false); push(); }); fxHost.append(fx); } };
      if (tuneOpen) ensureFx();
      const open = disclosure(t('e.tune'), tuneOpen, (o) => {
        tuneOpen = o;
        if (o) ensureFx();
        fxHost.classList.toggle('hidden', !o);
      });
      // one switch for the whole processing chain of this track
      const fxTg = toggle(mix.fx !== false, (v) => { mix.fx = v; paintFx(); push(); }, { label: t('e.fxSwitch') });
      fxTg.title = t('e.fxSwitch');
      const fxOffLbl = h('span', { class: 'fx-off faint' }, t('e.fxOff'));
      const paintFx = () => {
        const on = mix.fx !== false;
        row.classList.toggle('fx-disabled', !on);
        fxOffLbl.classList.toggle('hidden', on);
        autoB.classList.toggle('on', on && mix.auto !== false);
      };
      // Auto listens to this track in this clip (the part between the trim handles) and sets fine-tune from it.
      // It also switches fine-tune on, since that is what it is for.
      autoB.title = t('e.autoHint');
      autoB.addEventListener('click', async () => {
        if (autoB.classList.contains('busy')) return;
        autoB.classList.add('busy');
        try {
          const f = await call('item.autoTune', { id, trackId: tr.id, from: tin, to: tout });
          if (f) mix.filters = f;
          mix.auto = true;
          mix.fx = true;
          fxTg.set(true);
          paintFx();
          if (fx) fx.refresh();
          push();
          toast(t('e.autoDone', { name: tr.kind === 'mic' ? t('e.mic') : tr.name }));
        } catch (e) { toast(e.message, { err: true }); }
        finally { autoB.classList.remove('busy'); }
      });

      function push() {
        T.node.port.postMessage({ mix, kind: tr.kind });
        saveMix();
        rememberMix(tr, mix);
        if (T.lane) drawLane(T);
      }
      T.push = push;

      row.append(
        h('div', { class: 'track-head' }, iconEl, h('span', { class: 'name', title: tr.name }, tr.name), autoB, muteB),
        h('div', { class: 'volrow' }, vol, pctLbl),
        h('div', { class: 'tune-row' }, open, fxOffLbl, h('span', { class: 'grow' }), fxTg),
        fxHost);
      paintFx();
      return row;
    }

    // The last fine-tune used for a source becomes its default for new clips (and on the Audio page).
    const rememberMix = (() => {
      const pending = new Map();
      const flush = debounce(() => {
        const list = [...pending.values()];
        pending.clear();
        updateSettings((x) => {
          for (const { kind, exe, mix } of list) {
            const keep = { volume: mix.volume, muted: false, fx: mix.fx !== false, auto: mix.auto !== false, filters: mix.filters || null, segments: [] };
            if (kind === 'mic') x.audio.micMix = { ...x.audio.micMix, ...keep, filters: keep.filters || x.audio.micMix.filters };
            else if (exe) {
              const k = exe.toLowerCase();
              const base = x.audio.appMix[k] || {};
              x.audio.appMix[k] = { ...base, ...keep, filters: keep.filters || base.filters || null };
            }
          }
        });
      }, 700);
      onDispose(() => { if (pending.size) flush.flush(); });
      return (tr, mix) => { pending.set(tr.id, { kind: tr.kind, exe: tr.exe, mix: structuredClone(mix) }); flush(); };
    })();

    // ---------------------------------------------------------------- camera overlay
    function makeCam() {
      const v = h('video', { muted: true, playsinline: true, preload: 'auto' });
      v.muted = true;
      v.crossOrigin = 'anonymous';
      v.src = item.cam.url;
      const clip = h('div', { class: 'camclip' }, v);
      const el = h('div', { class: 'cam-ov vf vf-hover' }, clip, ...camHandles(), h('span', { class: 'vf2' }));
      stage.append(el);
      const camRatio = () => (item.cam.shape === 'circle' ? 1 : Math.max(0.3, item.cam.aspect || 16 / 9));
      bindCamDrag(el, {
        area: () => videoRect(),
        get: () => camSpot(),
        set: (p) => {
          if (item.crop) Object.assign(item.crop, { camX: p.x, camY: p.y, camW: p.w }); else Object.assign(item.cam, p);
          placeCam();
        },
        ratio: camRatio,
        onEnd: () => (item.crop ? saveCrop() : saveCam()),
      });
      return { el, v, clip };
    }

    /** The camera's place in the visible picture: a crop has its own. */
    function camSpot() {
      const k = item.crop, c = item.cam;
      return { x: k?.camX ?? c.x, y: k?.camY ?? c.y, w: k?.camW ?? c.w };
    }

    /** Where the picture sits on the stage: the cropped part, or all of it while the crop tool is open. */
    function videoRect() {
      const sw = stage.clientWidth, sh = stage.clientHeight;
      const ar = cropRatio(cropping ? null : item.crop, srcW(), srcH());
      let w = sw, hh = sw / ar;
      if (hh > sh) { hh = sh; w = sh * ar; }
      return { x: (sw - w) / 2, y: (sh - hh) / 2, w, h: hh };
    }

    /** Puts the video, the camera and the crop frame in place. A crop is shown by enlarging the video and clipping the rest. */
    function layout() {
      const r = videoRect(), k = cropping ? null : item.crop;
      if (k) {
        const w = r.w / k.w, hh = r.h / k.h;
        Object.assign(video.style, {
          position: 'absolute', maxWidth: 'none', maxHeight: 'none', objectFit: 'fill',
          left: r.x - k.x * w + 'px', top: r.y - k.y * hh + 'px', width: w + 'px', height: hh + 'px',
          clipPath: `inset(${k.y * 100}% ${(1 - k.x - k.w) * 100}% ${(1 - k.y - k.h) * 100}% ${k.x * 100}%)`,
        });
      } else Object.assign(video.style, { position: '', maxWidth: '', maxHeight: '', objectFit: '', left: '', top: '', width: '', height: '', clipPath: '' });
      if (cropping) Object.assign(cropEl.style, { left: r.x + cropping.x * r.w + 'px', top: r.y + cropping.y * r.h + 'px', width: cropping.w * r.w + 'px', height: cropping.h * r.h + 'px' });
      placeCam();
    }

    // ---------------------------------------------------------------- crop tool
    const cropEl = h('div', { class: 'crop-ov vf hidden' }, h('div', { class: 'thirds' }), ...camHandles(), h('span', { class: 'vf2' }));
    stage.append(cropEl);
    bindCamDrag(cropEl, {
      area: () => videoRect(),
      get: () => ({ x: cropping.x, y: cropping.y, w: cropping.w, h: cropping.h }),
      set: (p) => {
        const want = shapeRatio(cropping.aspect);
        Object.assign(cropping, p);
        if (want) cropping.h = Math.min(1, (cropping.w * srcW()) / want / srcH());
        layout(); paintCropSize();
      },
      ratio: () => shapeRatio(cropping.aspect),
      // a third of the largest frame this shape allows, so narrow shapes on very wide screens can still shrink
      min: () => (shapeRatio(cropping.aspect) ? centerCrop(cropping.aspect, srcW(), srcH()).w / 3 : 0.15),
      max: 1,
    });
    const cropSize = h('span', { class: 'num faint' });
    function paintCropSize() {
      const even = (v) => Math.round(v / 2) * 2;
      cropSize.textContent = `${even(cropping.w * srcW())}×${even(cropping.h * srcH())}`;
    }

    /** Opens the crop tool on the clip's crop, or on a new frame of the given shape. */
    function startCrop(shape) {
      if (cropping) return;
      if (document.fullscreenElement) document.exitFullscreen().catch(() => { });
      const cur = item.crop;
      cropping = cur && (!shape || cur.aspect === shape) ? { ...cur } : centerCrop(shape || '9:16', srcW(), srcH());
      const shapes = seg([['full', t('e.cropFull')], ...SHAPES.map(([id]) => [id, id]), ['free', t('e.cropFree')]], cropping.aspect, (v) => {
        if (v === 'full') cropping = { x: 0, y: 0, w: 1, h: 1, aspect: 'full' };
        else if (v === 'free') cropping = { ...cropping, aspect: 'free' };
        else cropping = centerCrop(v, srcW(), srcH());
        layout(); paintCropSize();
      });
      clear(cropBar).append(h('span', { class: 'cb-name' }, t('e.crop')), shapes, cropSize,
        h('div', { class: 'cb-acts' }, btn(t('e.cancel'), { cls: 'sm ghost', onClick: () => endCrop(false) }), btn(t('e.cropDone'), { cls: 'sm primary', icon: 'check', onClick: () => endCrop(true) })));
      cropBar.classList.remove('hidden');
      cropEl.classList.remove('hidden');
      stage.classList.add('cropping');
      paintCropSize(); layout(); paintCropB();
    }

    function endCrop(apply) {
      const next = cropping;
      cropping = null;
      cropBar.classList.add('hidden');
      cropEl.classList.add('hidden');
      stage.classList.remove('cropping');
      drawLanes();   // they were hidden, and may never have been drawn if the tool opened with the clip
      if (apply) {
        const old = item.crop;
        if (next.w > 0.999 && next.h > 0.999) item.crop = null;
        // a camera already placed in this shape stays where it was put; a new shape gets a fresh place for it
        else if (old && old.aspect === next.aspect && old.camW != null) item.crop = { ...next, camX: old.camX, camY: old.camY, camW: old.camW };
        else item.crop = withCam(next, item.cam, srcW(), srcH());
        saveCrop();
      }
      layout(); paintCropB();
    }

    function paintCropB() {
      const k = item.crop;
      cropB.lastChild.textContent = k ? `${t('e.crop')} ${k.aspect === 'free' ? t('e.cropFree') : k.aspect}` : t('e.crop');
      cropB.classList.toggle('ghost', !k && !cropping);
    }
    // saved at once: an export started right after reads it on the other side
    const saveCrop = () => call('item.update', { id, crop: item.crop || null }).catch((e) => toast(e.message, { err: true }));

    function placeCam() {
      if (!cam) return;
      const c = { ...item.cam, ...camSpot() }, r = videoRect();
      cam.el.classList.toggle('off', !c.enabled);
      cam.el.classList.remove('rounded', 'circle', 'rect');
      cam.el.classList.add(c.shape || 'rounded');
      cam.el.classList.toggle('mirror', !!c.mirror);
      const w = c.w * r.w;
      const hh = c.shape === 'circle' ? w : w / Math.max(0.3, c.aspect || 16 / 9);
      const x = Math.min(Math.max(0, c.x * r.w), r.w - w), y = Math.min(Math.max(0, c.y * r.h), r.h - hh);
      Object.assign(cam.el.style, { left: r.x + x + 'px', top: r.y + y + 'px', width: w + 'px', height: hh + 'px' });
      cam.clip.style.borderRadius = c.shape === 'rounded' ? Math.min(w, hh) * 0.08 + 'px' : '';
    }
    const saveCam = debounce(() => call('item.update', { id, cam: item.cam }).catch(() => { }), 300);

    paintTimeline();
    drawStrip();
    layout();
    paintCropB();
    if (store.cropFor === id) startCrop('9:16');
    store.cropFor = null;

    // reflect job state (export progress on the button)
    const offJob = bus.on('job', (j) => {
      if (j.itemId !== id || !exportB) return;
      if (j.kind === 'export') {
        exportB.disabled = j.state === 'running';
        exportB.lastChild.textContent = j.state === 'running' ? `${Math.round(j.progress * 100)}%` : t('e.export');
      }
      trimB.disabled = j.state === 'running' || !(tin > 0.05 || tout < duration - 0.05);
    });
    onDispose(offJob);
    const running = store.jobs.get(id);
    if (running && running.kind === 'export' && exportB) { exportB.disabled = true; exportB.lastChild.textContent = `${Math.round(running.progress * 100)}%`; }

    return () => disposers.forEach((f) => { try { f(); } catch { } });
  },
};
