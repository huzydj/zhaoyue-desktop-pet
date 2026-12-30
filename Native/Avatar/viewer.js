import { createPerformance, modelChannels, presentationAxes } from "./performance.js";

const host = window.chrome.webview;
const canvas = document.querySelector("canvas");
const clamp = (value, min, max, fallback) =>
  Number.isFinite(value) ? Math.min(max, Math.max(min, value)) : fallback;
const fail = () => host.postMessage({ error: true });
window.addEventListener("error", fail);
canvas.addEventListener("webglcontextlost", fail);

async function start() {
  const app = new PIXI.Application({
    view: canvas, width: 480, height: 640, backgroundAlpha: 0, antialias: false,
    resolution: 1, autoStart: false, powerPreference: "low-power",
  });
  const gl = app.renderer.gl;
  const limit = gl.getParameter(gl.MAX_TEXTURE_SIZE);
  const raw = await (await fetch("profile.json")).json();
  if (raw.version !== undefined && raw.version !== 1) throw new Error("profile");
  const profile = {
    ...raw, mouthMax: clamp(raw.mouthMax, 0, 1, 1), speechNod: clamp(raw.speechNod, 0, 2, .35),
  };
  const model = await PIXI.live2d.Live2DModel.from("model/avatar.model3.json", {
    autoUpdate: false, autoInteract: false, motionPreload: "NONE",
  });
  if (model.textures.some(t => t.width > limit || t.height > limit)) throw new Error("texture");
  const internal = model.internalModel, core = internal.coreModel;
  const { available, mouthIds, tailSegments } = modelChannels(core.getModel().parameters.ids, internal.settings.groups, profile);
  // The model owns its own blink, costume and dynamics. A profile can add
  // bounded pose offsets, never arbitrary properties or script.
  const physics = internal.settings.physics;
  const spec = typeof physics === "string" && physics
    ? await (await fetch(new URL(physics, new URL("model/", location.href)))).json()
    : null;
  const axes = presentationAxes(available, spec);
  for (const field of ["moods", "phases"]) {
    for (const map of Object.values(profile[field] ?? {})) {
      for (const [id, value] of Object.entries(map)) {
        if (!axes.has(id) || !Number.isFinite(value) || Math.abs(value) > 10) delete map[id];
      }
    }
  }
  if (profile.maskSize) {
    const size = [256,512,1024,2048].includes(profile.maskSize) ? profile.maskSize : 512;
    internal.renderer?.setClippingMaskBufferSize?.(Math.min(limit, size));
  }
  internal.breath?.setParameters(internal.breath.getParameters().filter(
    p => profile.idleBreath !== false && p.parameterId === "ParamBreath"));
  const manager = internal.motionManager;
  if (internal.settings.motions?.Idle?.length) {
    const idle = await manager.loadMotion("Idle", 0);
    idle?.setIsLoop(true);
    idle?.setIsLoopFadeIn(false);
  }

  const frame = profile.desktop ?? {};
  const scale = Math.min(466 / model.width, 618 / model.height);
  const zoom = clamp(frame.zoom, .65, 4, 1);
  model.scale.set(scale * zoom);
  model.anchor.set(.5, 0);
  model.position.set(240 + clamp(frame.x, -.5, .5, 0) * 480, 10 + clamp(frame.y, -1, 1, 0) * 640);
  app.stage.addChild(model);

  const perform = createPerformance(profile, axes);
  let scene = { phase: "idle", mouth: 0, active: false };
  let tail, elapsed = 0, mouth = 0, yaw = 0;
  function pose() {
    tail = perform(core, elapsed, { ...scene, preset: "natural" });
  }
  if (internal.physics) {
    const evaluate = internal.physics.evaluate.bind(internal.physics);
    internal.physics.evaluate = (target, delta) => { pose(); evaluate(target, delta); };
  } else internal.on("beforeModelUpdate", pose);
  internal.on("beforeModelUpdate", () => {
    if (tail) {
      for (const [n, id] of tailSegments.entries()) {
        if (axes.has(id)) core.addParameterValueById(id, tail.strength * Math.sin(Math.PI * tail.progress)
          * Math.sin(4 * Math.PI * tail.progress - n * .46));
      }
    }
    for (const id of mouthIds) core.setParameterValueById(id,
      scene.phase === "speaking" ? clamp(scene.mouth, 0, 1, 0) * profile.mouthMax : 0);
    // The adapter restores the motion baseline immediately after core.update().
    // Sample only the pose actually consumed by that update.
    mouth = mouthIds.length ? core.getParameterValueById(mouthIds[0]) : 0;
    yaw = available.has("ParamAngleX") ? core.getParameterValueById("ParamAngleX") : 0;
  });

  // Report a small silhouette for hit testing. No snapshots or screen input.
  const hit = document.createElement("canvas");
  hit.width = 60;
  hit.height = 80;
  const ctx = hit.getContext("2d", { willReadFrequently: true });
  let lastMask, lastPhase, last, lastStat = -1000, handle, frames = 0;
  function publish() {
    ctx.clearRect(0, 0, 60, 80);
    ctx.drawImage(canvas, 0, 0, 60, 80);
    const pixels = ctx.getImageData(0, 0, 60, 80).data;
    const bits = new Uint8Array(600);
    for (let i = 0; i < 4800; ++i) if (pixels[4 * i + 3] > 24) bits[i >> 3] |= 1 << (i & 7);
    const mask = btoa(String.fromCharCode(...bits));
    host.postMessage({ frames, mask: lastMask === mask ? null : mask,
      phase: scene.phase, closeUp: !!scene.closeUp, mood: scene.mood, mouth, yaw });
    lastMask = mask;
    lastPhase = scene.phase;
  }
  function draw(now) {
    handle = undefined;
    const interval = scene.phase === "idle" ? 1000 / 18 : 1000 / 40;
    if (last === undefined || now - last >= interval - 1 || scene.phase !== lastPhase || !scene.active) {
      elapsed = last === undefined ? 16 : Math.min(100, now - last);
      last = now;
      model.update(elapsed);
      app.render();
      if (++frames === 1 || now - lastStat >= 280 || scene.phase !== lastPhase || !scene.active) {
        publish();
        lastStat = now;
      }
    }
    if (scene.active && !document.hidden) handle = requestAnimationFrame(draw);
  }
  function schedule() {
    if (!handle && !document.hidden) handle = requestAnimationFrame(draw);
  }
  document.addEventListener("visibilitychange", schedule);
  host.addEventListener("message", event => {
    const next = event.data;
    if (!!scene.closeUp !== !!next.closeUp) {
      model.scale.set(scale * (next.closeUp ? Math.min(4, zoom * 1.9) : zoom));
      lastStat = -1000;
    }
    scene = next;
    schedule();
  });
  draw(performance.now());
}

start().catch(fail);
