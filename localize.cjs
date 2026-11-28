'use strict';
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');

const originalHash = '4a37478091ce1d28e98371649ed1a88142bebf00dcbdb8da202108352bdd43bf';
const digest = data => crypto.createHash('sha256').update(data).digest('hex');
const dictionary = JSON.parse(fs.readFileSync(path.join(__dirname, 'ru.json'), 'utf8'));
const faq = [
  ['Подключение', 'Подключите устройство к материнской плате. KANALI обнаружит его и покажет на главной странице.'],
  ['PANORAMA · Трёхмерное видео', 'Такие ролики рассчитаны на определённый угол обзора. Эффект зависит от положения зрителя.'],
  ['PANORAMA · Свои обои', 'В полноэкранном режиме доступны разные пропорции. Правая часть изображения может затемняться с учётом расположения оперативной памяти. Раздельный режим поддерживает квадратные файлы.'],
  ['PANORAMA · Медиатека', 'Можно добавить до десяти изображений, GIF или видеороликов размером до 500 МБ каждый. При переполнении новый файл заменяет самый старый. Порядок зависит от пропорций и времени добавления.'],
  ['PANORAMA · Системные показатели', 'На левой стороне экрана можно вывести до трёх показателей.'],
  ['PANORAMA · Спящий режим', 'Для отображения текущих показателей требуется связь с KANALI. Если включён спящий режим, после выключения компьютера или выхода из программы появится анимация ожидания. Если режим выключен, экран погаснет.'],
  ['PANORAMA · Прошивка', 'Сначала программа скачивает пакет, затем передаёт его на экран и устанавливает. Оставьте питание и программу включёнными до окончания передачи и установки.'],
  ['PANORAMA · Скорость вентилятора', 'В программе можно настроить малый вентилятор. Помпа работает на штатных оборотах.'],
  ['ROTA · Прошивка', 'Для первого обновления прошивки требуется отдельная утилита.'],
  ['ROTA · Подсветка и обороты', 'Подключите ARGB-вентилятор к контроллеру, затем контроллер к материнской плате. Две группы разъёмов контроллера настраиваются независимо.']
].map(([title, content]) => ({ title, content }));

function replaceOnce(source, from, to) {
  const pos = source.indexOf(from);
  if (pos < 0 || source.indexOf(from, pos + from.length) >= 0) throw Error('Unexpected localization anchor: ' + from);
  return source.slice(0, pos) + to + source.slice(pos + from.length);
}

function build(sourcePath, destination) {
  const archive = fs.readFileSync(sourcePath);
  if (digest(archive) !== originalHash) throw Error('Required: original KANALI 2.7.0 archive.');
  const oldBase = 8 + archive.readUInt32LE(4);
  const header = JSON.parse(archive.toString('utf8', 16, 16 + archive.readUInt32LE(12)));
  const entries = [];
  function walk(files, directory) {
    for (const [name, entry] of Object.entries(files)) {
      const filename = directory + name;
      if (entry.files) walk(entry.files, filename + '/');
      else if (entry.offset !== undefined) entries.push({ filename, entry, offset: Number(entry.offset), size: entry.size });
    }
  }
  walk(header.files, '');
  entries.sort((a, b) => a.offset - b.offset || a.size - b.size);
  const parts = [];
  let readAt = 0, growth = 0, edited = 0;
  for (const { filename, entry, offset, size } of entries) {
    if (offset < readAt) throw Error('Unexpected archive layout');
    const bytes = archive.subarray(oldBase + offset, oldBase + offset + size);
    entry.offset = String(offset + growth);
    if (!filename.endsWith('.js') || !filename.startsWith('out/')) continue;
    let source = bytes.toString('utf8');
    if (filename === 'out/renderer/assets/main-54616530.js') {
      source = replaceOnce(source, 'iJ={en:{...jX,...HX}', 'iJ={ru:' + JSON.stringify(dictionary) + ',en:{...jX,...HX}');
      source = replaceOnce(source, 'lJ=_([{lang:"en"', 'lJ=_([{lang:"ru",label:"Русский"},{lang:"en"');
    } else if (filename === 'out/main/index-1d923964.js') {
      source = replaceOnce(source, 'Cb={en:"English"', 'Cb={ru:"Русский",en:"English"');
      source = replaceOnce(source, 'Q4={English:"en"', 'Q4={"Русский":"ru",English:"en"');
      source = replaceOnce(source, 'return Bt.get(Xt.languageOptions)', 'return [...new Set([...Bt.get(Xt.languageOptions),"Русский"])]');
      source = replaceOnce(source, 'case"English":i=`Open', 'case"Русский":i=`Открыть ${Hi}`,r="Выход";break;case"English":i=`Open');
      source = replaceOnce(source, 'function lO(t,e){if(e==="en")', 'function lO(t,e){if(e==="ru")return ' + JSON.stringify(faq) + ';if(e==="en")');
    } else if (source.includes('window.settings.faqs(s.value)')) {
      source = replaceOnce(source, '(s.value==="en"||s.value==="zhCn"', '(s.value==="ru"||s.value==="en"||s.value==="zhCn"');
    } else continue;
    const localized = Buffer.from(source);
    if (entry.integrity) {
      const { algorithm, blockSize } = entry.integrity;
      if (algorithm !== 'SHA256' || !(blockSize > 0)) throw Error('Unknown integrity format');
      const blocks = [];
      for (let start = 0; start < localized.length; start += blockSize) blocks.push(digest(localized.subarray(start, start + blockSize)));
      entry.integrity = { algorithm, hash: digest(localized), blockSize, blocks };
    }
    parts.push(archive.subarray(oldBase + readAt, oldBase + offset), localized);
    growth += localized.length - size;
    entry.size = localized.length;
    readAt = offset + size;
    edited++;
  }
  if (edited !== 3) throw Error('Expected three localized resources, found ' + edited);
  parts.push(archive.subarray(oldBase + readAt));
  const json = Buffer.from(JSON.stringify(header));
  const padded = Math.ceil((4 + json.length) / 4) * 4;
  const prefix = Buffer.alloc(12 + padded);
  prefix.writeUInt32LE(4, 0);
  prefix.writeUInt32LE(padded + 4, 4);
  prefix.writeUInt32LE(padded, 8);
  prefix.writeUInt32LE(json.length, 12);
  json.copy(prefix, 16);
  const fd = fs.openSync(destination, 'wx');
  try {
    for (const part of [prefix, ...parts]) {
      let cursor = 0;
      while (cursor < part.length) cursor += fs.writeSync(fd, part, cursor, part.length - cursor);
    }
    fs.fsyncSync(fd);
  } finally { fs.closeSync(fd); }
}

build(process.argv[2], process.argv[3]);
