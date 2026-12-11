import { call } from '../rpc.js';
import { store, bus, updateSettings } from '../app.js';
import { t } from '../i18n.js';
import { h, ic, btn, clear, toggle, select, range, field, section, disclosure, appIcon, meterBar, toast } from '../ui.js';
import { fxPanel } from '../fx.js';

let tuneOpen = false;

export default {
  mount(root) {
    const inner = h('div', { class: 'page-inner' });
    root.append(inner);
    inner.append(h('div', { class: 'page-head' }, h('h1', null, t('nav.audio'))));
    const offs = [];
    let sources = { mics: [], apps: [], levels: [] };
    const meters = new Map();  // track id -> meter element (has .level)

    const micBox = h('div', { class: 'fields' });
    const appsBox = h('div', { class: 'fields' });
    inner.append(section(t('a.mic'), null, micBox), section(t('a.apps'), t('a.appsLead'), appsBox));

    // ---------------------------------------------------------------- mic
    function renderMic() {
      const s = store.settings, a = s.audio;
      clear(micBox);
      meters.delete('mic');
      micBox.append(field(t('a.micOn'), null, toggle(a.micEnabled, (v) => updateSettings((x) => { x.audio.micEnabled = v; }), { label: t('a.micOn') })));
      if (!a.micEnabled) return;
      const def = sources.mics.find((m) => m.isDefault);
      const opts = [['', t('a.default') + (def ? ` (${def.name})` : '')], ...sources.mics.map((m) => [m.id, m.name])];
      const meter = meterBar();
      meters.set('mic', meter);
      micBox.append(
        field(t('a.device'), null, select(opts, a.micDeviceId || '', (v) => updateSettings((x) => { x.audio.micDeviceId = v || null; }))),
        h('div', { class: 'field' }, h('div', { class: 'label' }, meter)));

      const mix = structuredClone(a.micMix);
      const fxHost = h('div', { class: tuneOpen ? 'sub' : 'sub hidden' });
      let fx = null;
      const autoTg = toggle(mix.auto !== false, (v) => { mix.auto = v; if (fx) fx.refresh(); save(); }, { label: t('a.autoFx') });
      const save = () => { updateSettings((x) => { x.audio.micMix = structuredClone(mix); }); if (tester) tester.update(mix); };
      const ensureFx = () => { if (!fx) { fx = fxPanel(mix, 'mic', () => { autoTg.set(mix.auto !== false); save(); }); fxHost.append(fx); } };
      if (tuneOpen) ensureFx();
      micBox.append(
        field(t('a.autoFx'), t('a.autoFxHint'), autoTg),
        h('div', null, disclosure(t('e.tune'), tuneOpen, (o) => { tuneOpen = o; if (o) ensureFx(); fxHost.classList.toggle('hidden', !o); })),
        fxHost);

      const testB = btn(t('a.test'), { icon: 'headphones', onClick: () => runTest(testB, mix) });
      micBox.append(h('div', { class: 'field' }, h('div', { class: 'label' }, h('div', { class: 'd' }, t('a.testHint'))), testB));
    }

    // ---------------------------------------------------------------- mic test: record 5 s, play back through the export DSP
    let tester = null;
    async function runTest(b, mix) {
      if (tester) return;
      const a = store.settings.audio;
      const want = sources.mics.find((m) => m.id === a.micDeviceId) || sources.mics.find((m) => m.isDefault);
      let stream;
      try {
        const devs = await navigator.mediaDevices.enumerateDevices();
        const dev = want && devs.find((d) => d.kind === 'audioinput' && d.label && (d.label === want.name || d.label.includes(want.name) || want.name.includes(d.label)));
        stream = await navigator.mediaDevices.getUserMedia({ audio: { deviceId: dev ? { exact: dev.deviceId } : undefined, echoCancellation: false, noiseSuppression: false, autoGainControl: false, channelCount: 1 } });
      } catch { toast(t('a.micBlocked'), { err: true }); return; }

      const ctx = new AudioContext({ sampleRate: 48000 });
      await ctx.audioWorklet.addModule('js/dsp-worklet.js');
      const srcNode = ctx.createMediaStreamSource(stream);
      const rec = new AudioWorkletNode(ctx, 'sc-rec');
      const chunks = [];
      rec.port.onmessage = (e) => chunks.push(e.data);
      srcNode.connect(rec);
      const label = b.lastChild;
      b.disabled = true;
      tester = { update: () => { } };
      for (let n = 5; n > 0; n--) { label.textContent = t('a.testing', { n }); await new Promise((r) => setTimeout(r, 1000)); }
      rec.port.postMessage('stop');
      srcNode.disconnect();
      stream.getTracks().forEach((tr) => tr.stop());

      const total = chunks.reduce((s, c) => s + c.length, 0);
      const buf = ctx.createBuffer(2, Math.max(1, total), 48000);
      let off = 0;
      for (const c of chunks) { buf.getChannelData(0).set(c, off); buf.getChannelData(1).set(c, off); off += c.length; }
      const play = ctx.createBufferSource();
      play.buffer = buf;
      const node = new AudioWorkletNode(ctx, 'sc-track', { outputChannelCount: [2], processorOptions: { mix, kind: 'mic' } });
      const master = new AudioWorkletNode(ctx, 'sc-master', { outputChannelCount: [2] });
      node.port.onmessage = (e) => { const m = meters.get('mic'); if (m) m.level(e.data); };
      play.connect(node).connect(master).connect(ctx.destination);
      tester.update = (m) => node.port.postMessage({ mix: m, kind: 'mic' });
      label.textContent = t('a.playing');
      play.start();
      play.onended = () => { ctx.close(); tester = null; b.disabled = false; label.textContent = t('a.test'); };
    }

    // ---------------------------------------------------------------- apps
    function renderApps() {
      const s = store.settings, a = s.audio;
      clear(appsBox);
      for (const k of [...meters.keys()]) if (k !== 'mic') meters.delete(k);
      appsBox.append(field(t('a.appsOn'), null, toggle(a.appsEnabled, (v) => updateSettings((x) => { x.audio.appsEnabled = v; }), { label: t('a.appsOn') })));
      if (!a.appsEnabled) return;
      const list = h('div');
      if (!sources.apps.length) list.append(h('div', { class: 'faint', style: { padding: '10px 0' } }, t('a.noApps')));
      for (const app of sources.apps) {
        const key = app.exe.toLowerCase();
        const excluded = app.excluded;
        const mix = a.appMix[key] || { volume: 1, muted: false, auto: true, filters: null };
        const status = excluded ? t('a.excluded') : app.active ? t('a.playingNow') : t('a.silent');
        const pct = h('span', { class: 'num faint', style: { width: '42px', textAlign: 'right', fontSize: '12.5px' } }, Math.round(mix.volume * 100) + '%');
        const vol = range({
          min: 0, max: 2, step: 0.01, value: mix.volume, meter: true, disabled: excluded, label: app.name,
          onInput: (v) => { pct.textContent = Math.round(v * 100) + '%'; },
          onChange: (v) => updateSettings((x) => {
            const m = x.audio.appMix[key] || { volume: 1, muted: false, auto: true, filters: { comp: true, threshold: -18, ratio: 2, attack: 10, release: 220, makeup: 3, limiter: true, ceiling: -1, leveler: false, levelerTarget: -20, gate: false, gateThreshold: -52 } };
            m.volume = v; x.audio.appMix[key] = m;
          }),
        });
        vol.reset = 1;
        meters.set('app:' + key, vol);
        const tg = toggle(!excluded, (v) => updateSettings((x) => {
          const ex = x.audio.excludedApps.filter((e) => e.toLowerCase() !== key);
          if (!v) ex.push(app.exe);
          x.audio.excludedApps = ex;
        }), { label: app.name });
        list.append(h('div', { class: 'srcrow' + (excluded ? ' off' : '') }, appIcon(app.icon, app.name, 30),
          h('div', { class: 'nm' }, h('div', { class: 't1' }, app.name), h('div', { class: 't2' }, status)),
          vol, pct, h('span', { class: 'grow' }), tg));
      }
      appsBox.append(list);
    }

    // ---------------------------------------------------------------- data
    let appsKey = '';
    async function loadSources(force) {
      try { sources = await call('audio.sources'); } catch { return; }
      const key = JSON.stringify(sources.apps.map((x) => [x.exe, x.active, x.excluded])) + JSON.stringify(sources.mics);
      if (force || key !== appsKey) {
        const micKey = JSON.stringify(sources.mics);
        if (force || !appsKey || !appsKey.endsWith(micKey)) renderMic();
        appsKey = key;
        renderApps();
      }
    }

    renderMic(); renderApps();
    loadSources(true);
    const srcTimer = setInterval(() => loadSources(false), 3000);
    const lvlTimer = setInterval(async () => {
      if (document.hidden || tester) return;
      let lv;
      try { lv = await call('audio.levels'); } catch { return; }
      const seen = new Set();
      for (const l of lv) {
        const m = meters.get(l.id);
        if (m) { m.level(l.level); seen.add(l.id); }
      }
      for (const [k, m] of meters) if (!seen.has(k)) m.level(0);
    }, 90);

    let prev = JSON.stringify(store.settings.audio);
    offs.push(bus.on('settings', (s) => {
      const p = JSON.parse(prev);
      prev = JSON.stringify(s.audio);
      if (p.micEnabled !== s.audio.micEnabled || p.micDeviceId !== s.audio.micDeviceId) renderMic();
      if (p.appsEnabled !== s.audio.appsEnabled || JSON.stringify(p.excludedApps) !== JSON.stringify(s.audio.excludedApps)) loadSources(true);
    }));

    return () => { clearInterval(srcTimer); clearInterval(lvlTimer); offs.forEach((f) => f()); };
  },
};
