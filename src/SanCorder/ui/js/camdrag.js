// Webcam overlay and crop frame: drag the body to move it, drag any corner to resize while the opposite corner stays put.
import { h } from './ui.js';

const CORNERS = ['tl', 'tr', 'bl', 'br'];

/** Four invisible grab areas that sit under the viewfinder corner marks. */
export function camHandles() {
  return CORNERS.map((c) => h('div', { class: 'cgrip ' + c, 'data-corner': c }));
}

/**
 * area():  the rectangle the overlay lives in, in px ({ w, h })
 * get():   current normalized position { x, y, w } (x, y: top-left as a fraction of the area; w: width fraction)
 * set(p):  apply a new normalized position (and redraw)
 * ratio(): overlay width / height in px; 0 = free, then get/set also carry h (height fraction)
 * min:     smallest width fraction, a number or a function
 * onEnd(): called once the pointer is released
 */
export function bindCamDrag(el, { area, get, set, ratio, onEnd, min = 0.06, max = 0.8 }) {
  el.addEventListener('pointerdown', (e) => {
    if (e.button !== 0) return;
    e.preventDefault(); e.stopPropagation();
    el.setPointerCapture(e.pointerId);
    el.classList.add('on');
    const corner = e.target && e.target.dataset ? e.target.dataset.corner : null;
    const r = area(), fixed = ratio(), k = fixed ? Math.max(0.3, fixed) : 0;
    const least = typeof min === 'function' ? min() : min;
    const o = { ...get() };
    const ow = o.w * r.w, oh = k ? ow / k : o.h * r.h;
    const ox = Math.min(Math.max(0, o.x * r.w), Math.max(0, r.w - ow));
    const oy = Math.min(Math.max(0, o.y * r.h), Math.max(0, r.h - oh));
    const sx = e.clientX, sy = e.clientY;

    const move = (ev) => {
      const dx = ev.clientX - sx, dy = ev.clientY - sy;
      if (!corner) {
        const nx = Math.max(0, Math.min(r.w - ow, ox + dx)), ny = Math.max(0, Math.min(r.h - oh, oy + dy));
        set({ ...o, x: nx / r.w, y: ny / r.h });
        return;
      }
      const right = corner[1] === 'r', bottom = corner[0] === 'b';
      if (!k) {
        const fw = Math.max(least * r.w, Math.min(right ? r.w - ox : ox + ow, ow + (right ? dx : -dx)));
        const fh = Math.max(least * r.h, Math.min(bottom ? r.h - oy : oy + oh, oh + (bottom ? dy : -dy)));
        set({ x: (right ? ox : ox + ow - fw) / r.w, y: (bottom ? oy : oy + oh - fh) / r.h, w: fw / r.w, h: fh / r.h });
        return;
      }
      // follow whichever direction the pointer moved more, measured in overlay width
      const gx = right ? dx : -dx, gy = (bottom ? dy : -dy) * k;
      const grow = Math.abs(gx) >= Math.abs(gy) ? gx : gy;
      const ax = right ? ox : ox + ow;   // the edge that stays fixed horizontally
      const ay = bottom ? oy : oy + oh;  // ...and vertically
      const roomW = right ? r.w - ax : ax;
      const roomH = (bottom ? r.h - ay : ay) * k;
      const w = Math.max(least * r.w, Math.min(max * r.w, roomW, roomH, ow + grow));
      const hh = w / k;
      set({ x: (right ? ax : ax - w) / r.w, y: (bottom ? ay : ay - hh) / r.h, w: w / r.w });
    };
    const up = () => {
      el.classList.remove('on');
      el.removeEventListener('pointermove', move);
      el.removeEventListener('pointerup', up);
      el.removeEventListener('pointercancel', up);
      onEnd && onEnd();
    };
    el.addEventListener('pointermove', move);
    el.addEventListener('pointerup', up);
    el.addEventListener('pointercancel', up);
  });
}
