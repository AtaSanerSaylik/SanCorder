// Bridge to the native side over WebView2 messaging.
const wv = window.chrome && window.chrome.webview;
const pending = new Map();
const listeners = new Map();
let seq = 0;
let mock = null;

export const native = !!wv;

if (wv) {
  wv.addEventListener('message', (e) => {
    let msg;
    try { msg = typeof e.data === 'string' ? JSON.parse(e.data) : e.data; } catch { return; }
    if (msg.t === 'res') {
      const p = pending.get(msg.id);
      if (!p) return;
      pending.delete(msg.id);
      msg.ok ? p.resolve(msg.r) : p.reject(new Error(msg.e || 'error'));
    } else if (msg.t === 'evt') {
      emit(msg.n, msg.d);
    }
  });
}

function emit(name, data) {
  const set = listeners.get(name);
  if (set) for (const fn of [...set]) { try { fn(data); } catch (err) { console.error(err); } }
}

export async function call(m, p = {}) {
  if (!wv) {
    if (!mock) mock = await import('./mock.js').then((x) => x.createMock(emit));
    return mock(m, p);
  }
  const id = String(++seq);
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject });
    wv.postMessage(JSON.stringify({ id, m, p }));
  });
}

export function on(name, fn) {
  if (!listeners.has(name)) listeners.set(name, new Set());
  listeners.get(name).add(fn);
  return () => listeners.get(name).delete(fn);
}
