// No browser, downloaded models, images or connections required.
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const assert = require('node:assert/strict');
const { readPackage } = require('./import.cjs');
const mver = require('./mver.cjs');

const root = fs.mkdtempSync(path.join(os.tmpdir(), 'bongo-parse-'));
try {
  const refs = {
    Moc: 'base.moc3', Textures: ['./textures/My atlas.png'],
    Motions: { idle: [{ File: 'https://example.invalid/idle.motion3.json' }] },
    Physics: '../phys.json'
  };
  const run = () => {
    fs.writeFileSync(path.join(root, 'demo.model3.json'), JSON.stringify({ Version: 3, FileReferences: refs }));
    return readPackage(root);
  };
  fs.writeFileSync(path.join(root, 'base.moc3'), 'MOC3');
  fs.mkdirSync(path.join(root, 'textures'));
  // Only headers are needed to test file dispatch, not image rendering.
  const pngHeader = Buffer.from('89504e470d0a1a0a0000000d494844520000002000000020', 'hex');
  fs.writeFileSync(path.join(root, 'textures', 'My atlas.png'), pngHeader);
  const files = run();
  assert.deepEqual([...files.keys()], ['/shape.moc3', '/atlas-0.png', '/skin.model3.json']);
  assert.deepEqual(JSON.parse(files.get('/skin.model3.json')), {
    Version: 3, FileReferences: { Moc: 'shape.moc3', Textures: ['atlas-0.png'] }
  });
  for (const ref of ['../x.png', '..\\x.png', 'https://example.invalid/x.png', 'C:/x.png', '/x.png', '%2e%2e/x.png'])
  {
    refs.Textures = [ref];
    assert.throws(run, /相对路径/);
  }
  refs.Textures = ['textures/My atlas.png'];
  pngHeader.writeUInt32BE(8192, 16);
  pngHeader.writeUInt32BE(16384, 20);
  fs.writeFileSync(path.join(root, 'textures', 'My atlas.png'), pngHeader);
  assert(run().has('/atlas-0.png'));
  refs.Textures.push(refs.Textures[0]);
  assert.throws(run, /纹理过大/);
  refs.Textures.pop();
  pngHeader.writeUInt32BE(65535, 16);
  fs.writeFileSync(path.join(root, 'textures', 'My atlas.png'), pngHeader);
  assert.throws(run, /纹理过大/);
  const standard = path.join(root, 'img', 'standard');
  fs.mkdirSync(path.join(standard, 'cat_model'), { recursive: true });
  fs.mkdirSync(path.join(standard, 'hand'));
  pngHeader.writeUInt32BE(1400, 16);
  pngHeader.writeUInt32BE(1400, 20);
  fs.writeFileSync(path.join(standard, 'hand', '0.png'), pngHeader);
  const config = path.join(root, 'config.json');
  fs.writeFileSync(config, '{"ignored":"https://example.invalid",// comment\n"standard":{"hand":[[87]]}}');
  const overlays = new Map();
  assert.deepEqual(mver.modes(root), ['standard']);
  assert.deepEqual(mver.hands(root, 'standard', overlays), { mode: 'standard', left: [87], right: [] });
  assert.deepEqual([...overlays.keys()], ['/left-0.png']);
  fs.writeFileSync(config, '{"standard":{"hand":[["../../other.png"]]}}');
  assert.throws(() => mver.hands(root, 'standard', overlays), /绑定一个键/);
  console.log('PASS local Bongo import resource boundaries');
} finally {
  fs.rmSync(root, { recursive: true, force: true });
}
