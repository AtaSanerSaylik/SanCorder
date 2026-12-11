// Design-time stand-in for the native side, used only when the page is opened outside the app.
export function createMock(emit) {
  const AUTO_APP = { leveler: false, levelerTarget: -20, gate: false, gateThreshold: -52, comp: true, threshold: -18, ratio: 2, attack: 10, release: 220, makeup: 3, limiter: true, ceiling: -1 };
  const AUTO_MIC = { leveler: true, levelerTarget: -20, gate: true, gateThreshold: -55, comp: true, threshold: -24, ratio: 3.5, attack: 5, release: 140, makeup: 7, limiter: true, ceiling: -1 };
  const settings = {
    version: 2, language: 'en',
    target: { mode: 'window', exe: 'starfall.exe', title: 'Starfall', className: 'StarfallWindow', exePath: null, monitor: 0, apps: [{ exe: 'starfall.exe', name: 'Starfall' }, { exe: 'riftracers.exe', name: 'Rift Racers' }] },
    replay: { enabled: true, seconds: 120, autoStart: true },
    quality: { preset: 4, codec: 'h264', encoder: 'auto', resolution: '1080', fps: 60, rateControl: 'vbr', bitrateKbps: 16000, qualityLevel: 22, captureCursor: true },
    audio: { micEnabled: true, micDeviceId: null, appsEnabled: true, excludedApps: ['tunebox.exe'], micMix: { volume: 1, muted: false, fx: true, auto: true, filters: AUTO_MIC }, appMix: {} },
    webcam: { enabled: false, device: null, width: 1280, height: 720, fps: 30, x: 0.77, y: 0.66, w: 0.2, shape: 'rounded', mirror: false },
    hotkeys: { saveReplay: 'Alt+F10', toggleRecord: 'Alt+F9', screenshot: 'Alt+F1', toggleReplay: 'Alt+Shift+F10' },
    output: { videoFolder: null, screenshotFolder: null, screenshotToClipboard: true },
    general: { startWithWindows: false, startMinimized: true, closeToTray: true, notifications: true, sounds: true, indicator: true, indicatorCorner: 'top-right', firstRunDone: true },
  };
  const icon = (c, ch) => 'data:image/svg+xml,' + encodeURIComponent(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32"><rect width="32" height="32" rx="7" fill="${c}"/><text x="16" y="21.5" font-family="Segoe UI" font-weight="700" font-size="15" text-anchor="middle" fill="#fff">${ch}</text></svg>`);
  // fictional apps for screenshots and design work
  const lol = 'data:image/png;base64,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', val = icon('#c2353f', 'R'), disc = 'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAEAAAABACAYAAACqaXHeAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAN5SURBVHhe7Zu/axRBFMe3tLS09E+wlOzKiZWVWFgINlppIwhKdk+EXBNEUIIWKhYRtLjCIoUgFoGAjRaiFlooSBTvdvPD5DQHOZMYR76nexxv7sfezNvduZ184UNg97L73nfezM7c3jhOQn2bdA9Hvnu05h85W/fdiqkgPsQJaA4jC0mHgfcwDNxGGHhi7PDdVhi41XrZO0lzG6jlK6UDYeDOSRccbxZqVycO0VwlodXrgRv1uMD447ut2qR3mubcEfqN9E8FpKcJkV86WNiWp6ASaHcoYJ8fxtuu1rej9Cl4ZMatX6UnLeGlszhV2vfveSmdtIJ4siOdsAUHsyR60CaceuBeogdtwsECgh60iT0D9gzIwYCl6RPi+4OLEss3TkmfTZtMDFi9fU5sPL8vfn18Jf7sbIlh2vr8RjTnZ9um0Gtxk5oBS5Xj4sfcTbGz8oXmN5J+r0dt81A19B4cpGJA48m02G01aS5aQuXACHovXVgNQCuhzNPU9tf3YuXWGeneqrAZgAEM5ZqFUF0YV2gMKrAYkGXysbhM0DYgunZMbIefaHyZaHdjTXtw1DagufCYxpWpWh9eSDGNgpYBKH0TtP6oLMWWFC0D8m79WDpVoGwA+j76oAnCHEF1LFA2AM9ik7Q2e1mKMQnKBuCGJgnTbhpjEpQNwA1NEhZPNMYkKBuAkdck/Xx6R4oxCcoGYBZmklQfhcoGYLmbZG2flVQXSMoGgM3Xz2gcuQgrRBpbUrQMWL17nsaSi1SfAEDLAJD2+n+Y8I0TJmU0rqRoG4AZWF4zQoxBuktibQMAJkV5DIj46o3GMiosBoCsTeBIHrAZABrVCo2TXTCZK3nAakDa02MMuKqrvn6wGoAXGmkIiavO9IbBZgBahlPx26G0X5exGTCs/PGobFSn2pMn/EVyFPTtLF6HdcNmQL/yx6CF5HQmK2nCYkC/8t98N88+aHHDYgAtfyxOUOr0cybCYkBc/nE/p+dNRtsAlLjp/XwQ2gbgiwjT+/kgtA0Yd2BAQA/ahIPNA/SgTVj7U/kY/Fp8Pz1oE//3C3gL9IQN1ANvsW1ALZi4QE9awvXOthnsoenxgcKCDWLYLNIxwLbBsLNfqFvW7B0oezM0946KPjGKfO8ezVkSukPxNlG6DQz2NNe+wgCBasCjQr7Y+NBuyLI3g/kOzRH6CxggxWI3aWtfAAAAAElFTkSuQmCC';
  const shot = (a, b, c) => 'data:image/svg+xml,' + encodeURIComponent(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 320 180"><defs><linearGradient id="g" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="${a}"/><stop offset="1" stop-color="${b}"/></linearGradient><radialGradient id="r" cx=".7" cy=".35" r=".5"><stop offset="0" stop-color="${c}" stop-opacity=".8"/><stop offset="1" stop-color="${c}" stop-opacity="0"/></radialGradient></defs><rect width="320" height="180" fill="url(#g)"/><rect width="320" height="180" fill="url(#r)"/><path d="M0 150 L60 120 L110 135 L170 95 L230 125 L320 100 L320 180 L0 180Z" fill="#000" opacity=".35"/></svg>`);
  const now = Date.now();
  const mk = (i, o) => Object.assign({ id: 'm' + i, type: 'clip', origin: 'replay', duration: 120, width: 1920, height: 1080, fps: 60, app: 'Starfall', appExe: 'starfall.exe', appIcon: lol, bytes: 240e6, exports: [], thumb: shot('#1b2b3a', '#0f1418', '#3fa7d6'), strip: null, video: null, image: null, tracks: [], cam: null, trimIn: 0, trimOut: 0, baseName: 'Sancorder_clip_09.12.2026_21.14' }, o);
  const library = [
    mk(1, { created: new Date(now - 6 * 60e3).toISOString(), tracks: [
      { id: 'mic', kind: 'mic', name: 'mic', url: '', mix: { volume: 1, muted: false, auto: true, filters: AUTO_MIC } },
      { id: 'app:starfall.exe', kind: 'app', name: 'Starfall', exe: 'starfall.exe', url: '', mix: { volume: 1, muted: false, auto: true, filters: AUTO_APP } },
      { id: 'app:huddle.exe', kind: 'app', name: 'Huddle', exe: 'huddle.exe', url: '', mix: { volume: 0.8, muted: false, auto: true, filters: AUTO_APP } }] }),
    mk(2, { created: new Date(now - 48 * 60e3).toISOString(), duration: 30, thumb: shot('#2a1f1a', '#120d0b', '#ff8a4c'), exports: [{ path: 'x', at: '', bytes: 9e6 }] }),
    mk(3, { created: new Date(now - 70 * 60e3).toISOString(), origin: 'recording', duration: 1543, app: 'Rift Racers', appIcon: val, thumb: shot('#2a1420', '#0e0a0d', '#ff4655') }),
    mk(4, { created: new Date(now - 75 * 60e3).toISOString(), type: 'image', origin: 'screenshot', duration: 0, app: 'Rift Racers', appIcon: val, thumb: null, image: shot('#16202a', '#0b0f13', '#7ad3ff') }),
    mk(5, { created: new Date(now - 26 * 3600e3).toISOString(), duration: 60, thumb: shot('#1d2a1c', '#0c110b', '#8bd46e') }),
    mk(6, { created: new Date(now - 27 * 3600e3).toISOString(), duration: 120, app: 'Huddle', appIcon: disc, thumb: shot('#1c1f33', '#0c0d16', '#7c86ff') }),
    mk(7, { created: new Date(now - 4 * 86400e3).toISOString(), duration: 45, thumb: shot('#2b2a1a', '#11100a', '#e8cf5b') }),
  ];
  const state = { phase: 'buffering', recording: false, recordSeconds: 0, saving: false, targetMode: 'window', targetName: 'Starfall', targetExe: 'starfall.exe', targetIcon: lol, targetFound: true, bufferSeconds: 74, bufferTarget: 120, bufferBytes: 1.4e8, audioBytes: 0, encoder: 'h264_qsv', codec: 'h264', width: 1920, height: 1080, fps: 60, camActive: false, error: null, hotkeys: { saveReplay: true, toggleRecord: true, screenshot: false, toggleReplay: true } };
  setInterval(() => { if (state.bufferSeconds < 120) state.bufferSeconds += 1.5; if (state.recording) state.recordSeconds += 1.5; emit('state', { ...state }); }, 1500);
  const levels = () => [{ id: 'mic', level: Math.random() * 0.5 }, { id: 'app:starfall.exe', level: 0.3 + Math.random() * 0.4 }, { id: 'app:huddle.exe', level: Math.random() * 0.2 }];

  return async (m, p) => {
    await new Promise((r) => setTimeout(r, 30));
    switch (m) {
      case 'app.init': return { version: '0.2.4', settings: structuredClone(settings), state: { ...state }, presets: [
        { id: 1, resolution: '480', fps: 30, rateControl: 'vbr', bitrateKbps: 2500, quality: 28 },
        { id: 2, resolution: '720', fps: 30, rateControl: 'vbr', bitrateKbps: 5000, quality: 26 },
        { id: 3, resolution: '1080', fps: 30, rateControl: 'vbr', bitrateKbps: 9000, quality: 24 },
        { id: 4, resolution: '1080', fps: 60, rateControl: 'vbr', bitrateKbps: 16000, quality: 22 },
        { id: 5, resolution: 'native', fps: 60, rateControl: 'vbr', bitrateKbps: 35000, quality: 20 },
        { id: 6, resolution: 'native', fps: 0, rateControl: 'quality', bitrateKbps: 90000, quality: 18 }],
        encoders: ['h264_qsv', 'hevc_qsv', 'av1_qsv'], monitors: [{ index: 0, width: 2560, height: 1440, refresh: 144, primary: true }, { index: 1, width: 1920, height: 1080, refresh: 60, primary: false }],
        totalRamMB: 32768, cpuCores: 16, defaults: { videoFolder: 'C:\\Users\\you\\Videos\\SanCorder', screenshotFolder: 'C:\\Users\\you\\Pictures\\SanCorder', library: 'C:\\Users\\you\\AppData\\Local\\SanCorder\\Library' }, hotkeys: state.hotkeys };
      case 'settings.save': Object.assign(settings, structuredClone(p)); return structuredClone(settings);
      case 'library.list': return structuredClone(library);
      case 'item.get': return structuredClone(library.find((x) => x.id === p.id));
      case 'item.estimate': { const it = library.find((x) => x.id === p.id); const d = it.duration; if (!p.targetMB) return { duration: d, width: 1920, height: 1080, fps: 60, estimatedBytes: it.bytes }; const kb = p.targetMB * 8000 / d; const hh = kb > 6000 ? 1080 : kb > 2500 ? 720 : kb > 1000 ? 540 : 360; return { duration: d, width: Math.round(hh * 16 / 9), height: hh, fps: kb > 3000 ? 60 : 30, estimatedBytes: p.targetMB * 1e6, tooSmall: kb < 300 }; }
      case 'audio.sources': return { mics: [{ id: 'a', name: 'Headset Microphone (USB Audio)', isDefault: true }, { id: 'b', name: 'Microphone Array (Built-in)', isDefault: false }], apps: [{ exe: 'starfall.exe', name: 'Starfall', icon: lol, active: true, excluded: false }, { exe: 'huddle.exe', name: 'Huddle', icon: disc, active: true, excluded: false }, { exe: 'tunebox.exe', name: 'Tunebox', icon: icon('#2f9e6a', 'T'), active: false, excluded: true }], levels: levels() };
      case 'audio.levels': return levels();
      case 'windows.list': return [{ hwnd: 1, title: 'Starfall', exe: 'starfall.exe', name: 'Starfall', icon: lol }, { hwnd: 2, title: 'Squad - Huddle', exe: 'huddle.exe', name: 'Huddle', icon: disc }, { hwnd: 3, title: 'Rift Racers', exe: 'riftracers.exe', name: 'Rift Racers', icon: val }];
      case 'monitors.list': return [{ index: 0, width: 2560, height: 1440, refresh: 144, primary: true }, { index: 1, width: 1920, height: 1080, refresh: 60, primary: false }];
      case 'target.frame': return shot('#1b2b3a', '#0f1418', '#3fa7d6');
      case 'target.apps': return settings.target.apps.map((a, i) => ({ exe: a.exe, name: a.name, icon: i ? val : lol, open: !i, active: !i }));
      case 'target.forget': settings.target.apps = settings.target.apps.filter((a) => a.exe !== p.exe); emit('settings', structuredClone(settings)); return { ...state };
      case 'item.peaks': { const it = library.find((x) => x.id === p.id); return (it.tracks || []).map((t, k) => ({ id: t.id, rate: 50, peak: Array.from({ length: Math.round(it.duration * 50) }, (_, i) => Math.abs(Math.sin(i / (17 + k * 9))) * (0.25 + 0.6 * Math.random()) * (k === 2 && i % 900 > 500 ? 0 : 1)) })); }
      case 'item.deleteMany': for (const id of p.ids) { const i = library.findIndex((x) => x.id === id); if (i >= 0) library.splice(i, 1); } emit('library', structuredClone(library)); return p.ids.length;
      case 'item.delete': { const i = library.findIndex((x) => x.id === p.id); if (i >= 0) library.splice(i, 1); emit('library', structuredClone(library)); return true; }
      case 'webcam.list': return ['USB Camera'];
      case 'library.stats': return { draftBytes: 3.4e9, count: library.length };
      case 'engine.toggleRecord': state.recording = !state.recording; state.recordSeconds = 0; emit('state', { ...state }); return true;
      default: return true;
    }
  };
}
