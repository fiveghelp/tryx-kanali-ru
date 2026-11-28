'use strict';
// Usage: node build-installer.cjs <original app.asar> <output directory>
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const zlib = require('node:zlib');
const crypto = require('node:crypto');
const { execFileSync } = require('node:child_process');

const [input, outdir] = process.argv.slice(2);
if (!input || !outdir) throw Error('Expected original archive and output directory');
const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'kanali-build-'));
try {
  const target = path.join(tmp, 'ru.asar');
  execFileSync(process.execPath, [path.join(__dirname, 'localize.cjs'), input, target]);
  const old = fs.readFileSync(input), next = fs.readFileSync(target);
  if (crypto.createHash('sha256').update(next).digest('hex') !==
      '511f4be4507a19e7420fda34d6441cfb48ca78be0d804b368a6e4f9397e286eb') throw Error('Unexpected output');
  // Each edit contains an original offset, bytes to skip and replacement bytes.
  // Equal-length ASAR headers mostly differ in offset digits and integrity hashes.
  const parts = [];
  function edit(at, skip, bytes) {
    const record = Buffer.alloc(12);
    record.writeInt32LE(at); record.writeInt32LE(skip, 4); record.writeInt32LE(bytes.length, 8);
    parts.push(record, bytes);
  }
  let i = 0, j = 0;
  const headerEnd = 8 + old.readUInt32LE(4);
  if (headerEnd !== 8 + next.readUInt32LE(4)) throw Error('Unexpected header size');
  while (i < headerEnd) {
    if (old[i] === next[i]) { i++; continue; }
    const at = i++;
    while (i < headerEnd && old[i] !== next[i]) i++;
    edit(at, i - at, next.subarray(at, i));
  }
  j = i;
  while (i < old.length && j < next.length) {
    if (old[i] === next[j]) { i++; j++; continue; }
    // The three localized scripts contain short replacements and translation insertions.
    // Resynchronize within the changed script, never across a distant archive entry.
    const window = next.subarray(j, j + 128 * 1024);
    let found = false;
    for (let skip = 0; skip <= 256; skip++) {
      const anchor = old.subarray(i + skip, i + skip + 64);
      if (anchor.length !== 64) break;
      const pos = window.indexOf(anchor);
      if (pos < 0) continue;
      edit(i, skip, window.subarray(0, pos)); i += skip; j += pos;
      found = true; break;
    }
    if (!found) throw Error('Unexpected script difference at ' + i);
  }
  if (i !== old.length || j !== next.length) throw Error('Unexpected archive tail');
  edit(-1, 0, Buffer.alloc(0));
  const patch = path.join(tmp, 'translation.gz');
  fs.writeFileSync(patch, zlib.gzipSync(Buffer.concat(parts), {level: 9}));
  fs.mkdirSync(outdir, {recursive: true});
  const compiler = path.join(process.env.WINDIR, 'Microsoft.NET', 'Framework64', 'v4.0.30319', 'csc.exe');
  execFileSync(compiler, ['/nologo','/target:winexe','/platform:x64','/optimize+','/codepage:65001',
    '/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/resource:' + patch + ',translation.gz',
    '/out:' + path.resolve(outdir, 'KANALI-RU-2.7.0-Setup.exe'), path.join(__dirname, 'Installer.cs')], {stdio:'inherit'});
} finally {
  fs.rmSync(tmp, {recursive:true, force:true});
}
