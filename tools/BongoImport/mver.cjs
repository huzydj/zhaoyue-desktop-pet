// Read only Mver's physical button -> hand sprite tables. Code, hotkeys,
// network paths, sounds and key labels are never loaded from the package.
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');

function local(root, ...parts) {
  let file = root;
  for (const name of parts) {
    file = path.join(file, name);
    assert(!fs.lstatSync(file).isSymbolicLink(), '禁止使用符号链接和目录联接。');
  }
  return file;
}

function modes(root) {
  const found = ['standard', 'keyboard', 'gamepad'].filter(mode => {
    if (!fs.existsSync(path.join(root, 'img', mode, 'cat_model'))) return false;
    return fs.statSync(local(root, 'img', mode, 'cat_model')).isDirectory();
  });
  assert(found.length, '未找到 Mver 的 img/<模式>/cat_model，请选择模型根目录。');
  return found;
}

function hands(root, mode, files) {
  const config = local(root, 'config.json');
  assert(fs.statSync(config).size <= 2 * 1024 ** 2, 'Mver 配置过大。');
  // Mver emits // comments including after values. Preserve quoted URLs.
  const text = fs.readFileSync(config, 'utf8').replace(/^\uFEFF/, '')
    .replace(/"(?:[^"\\]|\\.)*"|\/\/[^\r\n]*/g, part => part.startsWith('//') ? '' : part);
  const section = JSON.parse(text)[mode];
  let bytes = 0, pixels = 0;
  function side(name, target) {
    const table = section?.[name];
    assert(Array.isArray(table) && table.length > 0 && table.length <= 64, '无效的手部映射表 ' + name);
    const codes = [];
    for (const [i, row] of table.entries()) {
      assert(Array.isArray(row) && row.length === 1 && Number.isInteger(row[0]) &&
        row[0] >= 0 && row[0] <= (mode === 'gamepad' ? 13 : 255), '仅支持每张手部图绑定一个键。');
      const file = local(root, 'img', mode, name, i + '.png');
      const stat = fs.statSync(file);
      assert(stat.isFile() && stat.size <= 16 * 1024 ** 2 && (bytes += stat.size) <= 96 * 1024 ** 2, '手部文件过大。');
      const png = fs.readFileSync(file);
      assert(png.subarray(0, 8).equals(Buffer.from('89504e470d0a1a0a', 'hex')) &&
        png.toString('ascii', 12, 16) === 'IHDR', '无效的手部 PNG。');
      const w = png.readUInt32BE(16), h = png.readUInt32BE(20);
      assert(w > 0 && w === h && w <= 4096 && (pixels += w * h) <= 256 * 1024 ** 2, '请使用方形全画布手部 PNG。');
      files.set('/' + target + '-' + i + '.png', png);
      codes.push(row[0]);
    }
    return codes;
  }
  return { mode, left: side(mode === 'standard' ? 'hand' : 'lefthand', 'left'),
    right: mode === 'standard' ? [] : side('righthand', 'right') };
}

// Executed in the same offline renderer as the pose converter. Each analog
// layer contains only the pixels changed by that hand, so the two sticks,
// other button overlays and eyelids can be composited independently.
async function bake(profile) {
  const { app, canvas, core, p, ids, hands, eyes } = window.mverStage;
  const out = {}, size = canvas.width;
  const buffer = document.createElement('canvas');
  buffer.width = buffer.height = size;
  const ctx = buffer.getContext('2d', { willReadFrequently: true });
  ctx.imageSmoothingQuality = 'high';
  const save = name => { out[name] = buffer.toDataURL('image/png').split(',')[1]; };
  for (const side of ['left', 'right']) {
    for (let i = 0; i < profile[side].length; i++) {
      const name = side + '-' + i + '.png';
      const image = await createImageBitmap(await (await fetch('/' + name)).blob());
      ctx.clearRect(0, 0, size, size);
      ctx.drawImage(image, 0, 0, size, size);
      image.close();
      save(name);
    }
  }
  function sample(params) {
    p.values.set(p.defaultValues);
    for (const hand of hands) p.values[hand] = 0;
    for (const eye of eyes) if (eye >= 0) p.values[eye] = 1;
    for (const [name, value] of Object.entries(params)) {
      const i = ids.indexOf(name);
      if (i < 0) throw Error('模型缺少参数 ' + name);
      p.values[i] = value < 0 ? -value * p.minimumValues[i] : value * p.maximumValues[i];
    }
    core.update();
    app.render();
    ctx.clearRect(0, 0, size, size);
    ctx.drawImage(canvas, 0, 0);
    return ctx.getImageData(0, 0, size, size);
  }
  if (profile.mode === 'keyboard') return out;
  const base = sample({}).data;
  function axis(prefix, xy, buttons) {
    let index = 0;
    for (let state = 0; state <= buttons.length; state++) {
      for (let y = -2; y <= 2; y++) for (let x = -2; x <= 2; x++) {
        const params = { [xy + 'X']: x / 2, [xy + 'Y']: y / 2 };
        buttons.forEach((name, i) => { params[name] = Number(i + 1 === state); });
        const image = sample(params), a = image.data;
        for (let i = 0; i < a.length; i += 4) {
          // Discard subpixel rounding noise on unchanged, translucent edges.
          const alpha = a[i + 3], prev = base[i + 3];
          if (Math.abs(alpha - prev) < 4 &&
              Math.abs(a[i] * alpha - base[i] * prev) < 1020 &&
              Math.abs(a[i + 1] * alpha - base[i + 1] * prev) < 1020 &&
              Math.abs(a[i + 2] * alpha - base[i + 2] * prev) < 1020)
            a[i] = a[i + 1] = a[i + 2] = a[i + 3] = 0;
        }
        ctx.putImageData(image, 0, 0);
        save(prefix + '-' + index++ + '.png');
      }
    }
  }
  if (profile.mode === 'standard') axis('mouse', 'ParamMouse', ['ParamMouseLeftDown', 'ParamMouseRightDown']);
  else {
    axis('stickL', 'CatParamStickL', ['CatParamStickLeftDown']);
    axis('stickR', 'CatParamStickR', ['CatParamStickRightDown']);
  }
  return out;
}

module.exports = { modes, hands, bake };
