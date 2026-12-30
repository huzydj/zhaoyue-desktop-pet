// Optional, offline Cubism 3+ -> static Bongo pose importer.
// Only explicitly selected local moc3 and PNG data enter the renderer.
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');

function readPackage(input) {
  let source = path.resolve(input);
  if (fs.statSync(source).isDirectory()) {
    const candidates = fs.readdirSync(source).filter(name => /\.model3\.json$/i.test(name));
    assert(candidates.length === 1, '请选择包含一个 model3.json 的文件夹，或直接指定模型文件。');
    source = path.join(source, candidates[0]);
  }
  const root = fs.realpathSync(path.dirname(source));
  let total = 0;
  function asset(name, ext, maxBytes) {
    assert(typeof name === 'string' && name.toLowerCase().endsWith(ext), '不支持的模型文件类型。');
    const parts = name.replaceAll('\\', '/').split('/').filter(p => p !== '.');
    assert(parts.every(p => p && p !== '..' && !/[:?#%\x00-\x1f]/.test(p)), '模型只允许使用当前目录内的相对路径。');
    let file = root;
    for (const part of parts) {
      file = path.join(file, part);
      assert(!fs.lstatSync(file).isSymbolicLink(), '禁止使用符号链接和目录联接。');
    }
    assert(fs.realpathSync(file).startsWith(root + path.sep), '检测到目录外的资源。');
    const stat = fs.statSync(file);
    assert(stat.isFile() && stat.size <= maxBytes && (total += stat.size) <= 160 * 1024 ** 2, '文件缺失或模型过大。');
    return fs.readFileSync(file);
  }
  const model = JSON.parse(asset(path.basename(source), '.model3.json', 2 * 1024 ** 2).toString('utf8').replace(/^\uFEFF/, ''));
  const refs = model.FileReferences;
  assert(model.Version === 3 && Array.isArray(refs?.Textures) && refs.Textures.length > 0 && refs.Textures.length <= 16,
         '需要 Version 3、moc3 和 1 至 16 张本地 PNG 纹理。');
  const moc = asset(refs.Moc, '.moc3', 48 * 1024 ** 2);
  assert(moc.toString('ascii', 0, 4) === 'MOC3', '无效的 moc3。');
  const files = new Map([['/shape.moc3', moc]]);
  let pixels = 0;
  const textures = refs.Textures.map((name, i) => {
    const bytes = asset(name, '.png', 64 * 1024 ** 2);
    assert(bytes.subarray(0, 8).equals(Buffer.from('89504e470d0a1a0a', 'hex')), '无效的 PNG。');
    const w = bytes.readUInt32BE(16), h = bytes.readUInt32BE(20);
    // Mver packs can use a single tall 8K x 16K sheet. Keep a total pixel
    // budget across all textures, regardless of the compressed file size.
    assert(w > 0 && h > 0 && w <= 16384 && h <= 16384 && (pixels += w * h) <= 8192 * 16384, '纹理过大。');
    const id = 'atlas-' + i + '.png';
    files.set('/' + id, bytes);
    return id;
  });
  files.set('/skin.model3.json', Buffer.from(JSON.stringify({
    Version: 3, FileReferences: { Moc: 'shape.moc3', Textures: textures }
  })));
  return files;
}

async function render(files, hands, profile = null) {
  const libs = ['live2dcubismcore.min.js', 'pixi-6.5.10.min.js', 'pixi-live2d-display-0.4.0.min.js'];
  const vendor = process.env.BONGO_VENDOR || path.resolve(__dirname, '../../../Chibi-Action-Lab-Q01/render/vendor');
  const playwright = process.env.PLAYWRIGHT_MODULE ||
    path.resolve(__dirname, '../../../AgentKit-Trial-20261203/browser-deps/node_modules/playwright');
  const { chromium } = require(playwright);
  const chrome = process.env.BONGO_CHROME || 'C:/Program Files/Google/Chrome/Application/chrome.exe';
  const browser = await chromium.launch({ executablePath: chrome, headless: true, chromiumSandbox: true });
  try {
    const page = await browser.newPage({ serviceWorkers: 'block' });
    // No HTTP server. Playwright fulfills only the in-memory allowlist.
    const origin = 'http://bongo-import.invalid';
    await page.route('**/*', async route => {
      const url = new URL(route.request().url());
      if (url.origin !== origin) return route.abort();
      if (url.pathname === '/') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><canvas></canvas>' });
      const body = files.get(url.pathname);
      if (!body) return route.abort();
      const type = { '.png': 'image/png', '.json': 'application/json' }[path.extname(url.pathname)];
      return route.fulfill({ contentType: type || 'application/octet-stream', body });
    });
    await page.goto(origin);
    for (const lib of libs) await page.addScriptTag({ path: path.join(vendor, lib) });
    const frames = await page.evaluate(async ({ hands: [left, right], mver }) => {
      const canvas = document.querySelector('canvas');
      const width = mver ? 480 : 640;
      const app = new PIXI.Application({ view: canvas, width, height: 480, backgroundAlpha: 0,
        antialias: true, preserveDrawingBuffer: true, resolution: 1, autoStart: false });
      const model = await PIXI.live2d.Live2DModel.from(location.origin + '/skin.model3.json', {
        autoUpdate: false, autoInteract: false, idleMotionGroup: '__none__'
      });
      app.stage.addChild(model);
      const im = model.internalModel, core = im.coreModel, p = core.getModel().parameters;
      const ids = Array.from(p.ids);
      const hands = [left, right].map(name => ids.indexOf(name));
      const eyes = ['ParamEyeLOpen', 'ParamEyeROpen'].map(name => ids.indexOf(name));
      function supported(pair) {
        return pair[0] !== pair[1] && pair.every(i => i >= 0 && p.minimumValues[i] <= 0 && p.maximumValues[i] >= 1);
      }
      if (!supported(hands)) throw Error('模型没有可用的左右手参数 ' + left + '、' + right + ' (0..1)。');
      if (mver && im.width !== im.height) throw Error('现支持方形 Mver 模型画布。');
      const scale = Math.min(width / im.width, 480 / im.height);
      model.scale.set(scale);
      model.position.set((width - im.width * scale) * .5, 480 - im.height * scale);
      im.update = () => core.update();
      const count = supported(eyes) ? 8 : 4;
      const frames = [];
      for (let index = 0; index < count; index++) {
        p.values.set(p.defaultValues);
        p.values[hands[0]] = index & 1;
        p.values[hands[1]] = (index >> 1) & 1;
        if (count === 8) for (const eye of eyes) p.values[eye] = index < 4 ? 1 : 0;
        core.update();
        app.render();
        frames.push(canvas.toDataURL('image/png').split(',')[1]);
      }
      if (mver) window.mverStage = { app, canvas, core, p, ids, hands, eyes };
      return frames;
    }, { hands, mver: !!profile });
    const extra = profile ? await page.evaluate(require('./mver.cjs').bake, profile) : {};
    return { frames, extra };
  } finally { await browser.close(); }
}

async function main(args) {
  assert(args.length === 2 || args.length === 4, 'node import.cjs <model3.json 或目录> <新输出目录> [左手参数 右手参数]');
  const [input, target, left = 'CatParamLeftHandDown', right = 'CatParamRightHandDown'] = args;
  assert(!fs.existsSync(target), '请指定尚不存在的输出目录，避免覆盖其他皮肤。');
  const mver = fs.existsSync(path.join(input, 'config.json')) && fs.existsSync(path.join(input, 'img'));
  const packs = [];
  for (const mode of mver ? require('./mver.cjs').modes(input) : [null]) {
    const root = mode ? path.join(input, 'img', mode, 'cat_model') : input;
    const files = readPackage(root);
    const profile = mode ? require('./mver.cjs').hands(input, mode, files) : null;
    const { frames, extra } = await render(files, [left, right], profile);
    assert(frames[0] !== frames[1] && frames[0] !== frames[2], '未观察到两手变化，无法导出可用的姿势包。');
    frames.forEach((data, i) => { extra['pose-' + i + '.png'] = data; });
    packs.push({ mode, files: extra, manifest: { format: mode ? 'bongo-mver-v1' : 'bongo-poses-v1',
      blink: frames.length === 8, ...profile } });
  }
  fs.mkdirSync(target);
  for (const { mode, files, manifest } of packs) {
    const folder = mode ? path.join(target, mode) : target;
    if (mode) fs.mkdirSync(folder);
    for (const [name, data] of Object.entries(files))
      fs.writeFileSync(path.join(folder, name), Buffer.from(data, 'base64'), { flag: 'wx' });
    fs.writeFileSync(path.join(folder, 'skin.json'), JSON.stringify(manifest), { flag: 'wx' });
    console.log('已导出 ' + Object.keys(files).length + ' 张图层。在桌宠中选择目录 ' + folder);
  }
}

if (require.main === module) main(process.argv.slice(2)).catch(e => { console.error(e.message); process.exitCode = 1; });
module.exports = { readPackage };
