// Line-for-line port of Media/AudioDsp.cs (TrackDsp + MasterLimiter) so the editor sounds exactly like the export.
const AUTO = {
  mic: { leveler: true, levelerTarget: -20, gate: true, gateThreshold: -55, comp: true, threshold: -24, ratio: 3.5, attack: 5, release: 140, makeup: 7, limiter: true, ceiling: -1 },
  app: { leveler: false, levelerTarget: -20, gate: false, gateThreshold: -52, comp: true, threshold: -18, ratio: 2, attack: 10, release: 220, makeup: 3, limiter: true, ceiling: -1 },
};

const SR = sampleRate;
const db2lin = (db) => Math.pow(10, db / 20);
const coef = (ms) => Math.exp(-1.0 / (Math.max(0.05, ms) * 0.001 * SR));
const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);

class TrackProcessor extends AudioWorkletProcessor {
  constructor(options) {
    super();
    this.gEnv = 0; this.gGain = 1; this.gHold = 0;
    this.lMs = 0; this.lGainDb = 0;
    this.cEnv = 0;
    this.limGain = 1;
    this.peak = 0; this.peakFrames = 0;
    this.t = 0; this.segGain = 1; this.segInit = false;
    const o = (options && options.processorOptions) || {};
    this.configure(o.mix || {}, o.kind || 'app');
    this.port.onmessage = (e) => {
      const d = e.data || {};
      if (d.mix) this.configure(d.mix, d.kind || this.kind);
      if (typeof d.time === 'number') { this.t = d.time; if (d.jump) this.segInit = false; }
      if (d.reset) { this.gEnv = 0; this.gGain = 1; this.gHold = 0; this.lMs = 0; this.lGainDb = 0; this.cEnv = 0; this.limGain = 1; }
    };
  }

  configure(mix, kind) {
    this.kind = kind;
    const base = AUTO[kind === 'mic' ? 'mic' : 'app'];
    this.fx = mix.fx !== false;
    // auto or not, the track's own values apply ("auto" = worked out from this clip's sound)
    this.f = Object.assign({}, base, mix.filters || {});
    this.vol = mix.volume == null ? 1 : mix.volume;
    this.mute = !!mix.muted;
    this.segs = (mix.segments || []).filter((s) => s.end > s.start).sort((a, b) => a.start - b.start);
  }

  segAt(t) {
    for (const s of this.segs) if (t >= s.start && t < s.end) return s.gain;
    return 1;
  }

  process(inputs, outputs) {
    const input = inputs[0], output = outputs[0];
    const outL = output[0], outR = output[1] || output[0];
    const n = outL.length;
    if (!input || input.length === 0) { outL.fill(0); if (outR !== outL) outR.fill(0); return true; }
    const inL = input[0], inR = input[1] || input[0];
    const t0 = this.t;
    this.t += n / SR;
    if (this.mute) { outL.fill(0); if (outR !== outL) outR.fill(0); return true; }

    const f = this.f, fx = this.fx, segs = this.segs.length > 0;
    const segCoef = coef(12);
    if (!this.segInit) { this.segGain = this.segAt(t0); this.segInit = true; }
    const gThr = db2lin(f.gateThreshold), gAtk = coef(1), gRel = coef(60), gOpen = coef(2), gClose = coef(90);
    const holdN = Math.floor(0.12 * SR);
    const lCoef = coef(400), lUp = coef(2500), lDown = coef(500);
    const cAtk = coef(f.attack), cRel = coef(f.release), thr = f.threshold, ratio = Math.max(1, f.ratio), knee = 6, makeup = db2lin(f.makeup);
    const ceil = db2lin(f.ceiling), limRel = coef(80);
    let pk = 0;

    for (let i = 0; i < n; i++) {
      let l = inL[i], r = inR[i];
      const a = Math.max(Math.abs(l), Math.abs(r));

      if (fx && f.gate) {
        this.gEnv = a > this.gEnv ? gAtk * this.gEnv + (1 - gAtk) * a : gRel * this.gEnv + (1 - gRel) * a;
        if (this.gEnv > gThr) this.gHold = holdN; else if (this.gHold > 0) this.gHold--;
        const target = this.gHold > 0 ? 1 : 0.02;
        this.gGain = target > this.gGain ? gOpen * this.gGain + (1 - gOpen) * target : gClose * this.gGain + (1 - gClose) * target;
        l *= this.gGain; r *= this.gGain;
      }

      if (fx && f.leveler) {
        const p = (l * l + r * r) * 0.5;
        this.lMs = lCoef * this.lMs + (1 - lCoef) * p;
        const lev = 10 * Math.log10(this.lMs + 1e-12);
        if (lev > -50) {
          const want = clamp(f.levelerTarget - lev, -12, 12);
          const k = want < this.lGainDb ? lDown : lUp;
          this.lGainDb = k * this.lGainDb + (1 - k) * want;
        }
        const g = db2lin(this.lGainDb);
        l *= g; r *= g;
      }

      if (fx && f.comp) {
        const x = Math.max(Math.abs(l), Math.abs(r));
        this.cEnv = x > this.cEnv ? cAtk * this.cEnv + (1 - cAtk) * x : cRel * this.cEnv + (1 - cRel) * x;
        const xDb = 20 * Math.log10(this.cEnv + 1e-9);
        const over = xDb - thr;
        let yDb;
        if (2 * over < -knee) yDb = xDb;
        else if (2 * Math.abs(over) <= knee) yDb = xDb + (1 / ratio - 1) * (over + knee / 2) * (over + knee / 2) / (2 * knee);
        else yDb = thr + over / ratio;
        const g = db2lin(yDb - xDb) * makeup;
        l *= g; r *= g;
      }

      const segWant = segs ? this.segAt(t0 + i / SR) : 1;
      this.segGain = segCoef * this.segGain + (1 - segCoef) * segWant;
      const gv = this.vol * this.segGain;
      l *= gv; r *= gv;

      if (fx && f.limiter) {
        const p2 = Math.max(Math.abs(l), Math.abs(r));
        const want = p2 > ceil ? ceil / p2 : 1;
        this.limGain = want < this.limGain ? want : limRel * this.limGain + (1 - limRel) * want;
        l *= this.limGain; r *= this.limGain;
        if (l > ceil) l = ceil; else if (l < -ceil) l = -ceil;
        if (r > ceil) r = ceil; else if (r < -ceil) r = -ceil;
      }

      outL[i] = l; if (outR !== outL) outR[i] = r;
      const m = Math.max(Math.abs(l), Math.abs(r));
      if (m > pk) pk = m;
    }

    // peak meter, ~30 updates per second
    if (pk > this.peak) this.peak = pk;
    this.peakFrames += n;
    if (this.peakFrames >= SR / 30) { this.port.postMessage(this.peak); this.peak = 0; this.peakFrames = 0; }
    return true;
  }
}

class MasterProcessor extends AudioWorkletProcessor {
  constructor() {
    super();
    this.g = 1;
    this.ceil = Math.pow(10, -0.5 / 20);
    this.rel = Math.exp(-1.0 / (0.1 * SR));
  }

  process(inputs, outputs) {
    const input = inputs[0], output = outputs[0];
    const outL = output[0], outR = output[1] || output[0];
    if (!input || input.length === 0) { outL.fill(0); if (outR !== outL) outR.fill(0); return true; }
    const inL = input[0], inR = input[1] || input[0];
    const c = this.ceil;
    for (let i = 0; i < outL.length; i++) {
      let l = inL[i], r = inR[i];
      const pk = Math.max(Math.abs(l), Math.abs(r));
      const want = pk > c ? c / pk : 1;
      this.g = want < this.g ? want : this.rel * this.g + (1 - this.rel) * want;
      l *= this.g; r *= this.g;
      outL[i] = clamp(l, -c, c);
      if (outR !== outL) outR[i] = clamp(r, -c, c);
    }
    return true;
  }
}

/** Collects mono input for the microphone test. */
class RecorderProcessor extends AudioWorkletProcessor {
  constructor() { super(); this.on = true; this.port.onmessage = (e) => { if (e.data === 'stop') this.on = false; }; }
  process(inputs) {
    const ch = inputs[0] && inputs[0][0];
    if (this.on && ch) this.port.postMessage(ch.slice(0));
    return this.on;
  }
}

registerProcessor('sc-track', TrackProcessor);
registerProcessor('sc-master', MasterProcessor);
registerProcessor('sc-rec', RecorderProcessor);
