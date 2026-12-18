// Picture crop: shapes, the starting frame for a shape, and where the webcam goes inside it.
// A crop is { x, y, w, h, aspect, camX, camY, camW }, with x..h as fractions of the full picture and the camera as
// fractions of the cropped one. null means the whole picture.

export const SHAPES = [['9:16', 9 / 16], ['1:1', 1], ['4:5', 4 / 5], ['16:9', 16 / 9]];
export const shapeRatio = (aspect) => (SHAPES.find(([id]) => id === aspect) || [])[1] || 0;

const clamp = (v, a, b) => Math.max(a, Math.min(b, v));

/** Width / height in pixels of what is left after the crop. */
export const cropRatio = (crop, W, H) => (crop ? (crop.w * W) / (crop.h * H) : W / H);

/** The largest frame of this shape in the middle of `base` (a crop, or the whole picture). */
export function centerCrop(aspect, W, H, base = null) {
  const b = base || { x: 0, y: 0, w: 1, h: 1 };
  const want = shapeRatio(aspect), have = cropRatio(b, W, H);
  const w = have > want ? b.w * (want / have) : b.w;
  const hh = have > want ? b.h : b.h * (have / want);
  return { x: b.x + (b.w - w) / 2, y: b.y + (b.h - hh) / 2, w, h: hh, aspect };
}

/**
 * A place for the webcam inside the crop: about as large as it was, on the same side. In upright frames it goes to
 * the top, because TikTok and others cover the lower part with the caption and buttons.
 */
export function withCam(crop, cam, W, H) {
  if (!crop || !cam) return crop;
  const aspect = cam.shape === 'circle' ? 1 : Math.max(0.3, cam.aspect || 16 / 9);
  const ratio = cropRatio(crop, W, H), upright = ratio < 1;
  const w = clamp(cam.w / crop.w, 0.12, 0.45);
  const hh = (w / aspect) * ratio;
  const right = cam.x + cam.w / 2 >= 0.5;
  const low = cam.y + (cam.w / aspect) * (W / H) / 2 >= 0.5;
  return {
    ...crop, camW: w,
    camX: right ? 1 - w - 0.04 : 0.04,
    camY: clamp(upright ? 0.1 : low ? 1 - hh - 0.04 : 0.04, 0, Math.max(0, 1 - hh)),
  };
}

/** The crop a TikTok export needs: the clip's own when it is already 9:16, else the middle of what is shown. */
export function tiktokCrop(item) {
  const W = item.width || 16, H = item.height || 9;
  if (Math.abs(cropRatio(item.crop, W, H) - 9 / 16) < 0.01) return { crop: item.crop || null, auto: false };
  return { crop: withCam(centerCrop('9:16', W, H, item.crop), item.cam, W, H), auto: true };
}
