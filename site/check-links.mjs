// Every link and picture of the built site that stays on the site must exist, with its heading.
import { existsSync, readFileSync, readdirSync } from 'node:fs';

const dist = new URL('dist/', import.meta.url);
const site = 'https://site/CutSight/';
const files = readdirSync(dist, { recursive: true }).map((f) => f.replaceAll('\\', '/')).filter((f) => f.endsWith('.html'));
const html = Object.fromEntries(files.map((f) => [f, readFileSync(new URL(f, dist), 'utf8')]));
const wrong = new Set();
for (const [file, text] of Object.entries(html)) {
  for (const [, link] of text.matchAll(/\s(?:href|src)="([^"]+)"/g)) {
    const url = new URL(link.replaceAll('&amp;', '&'), site + file.replace(/index\.html$/, ''));
    if (url.origin !== 'https://site') continue;
    let path = decodeURIComponent(url.pathname);
    if (!path.startsWith('/CutSight/')) { wrong.add(`${file}: ${link} leaves the site`); continue; }
    path = path.slice('/CutSight/'.length);
    if (path === '' || path.endsWith('/')) path += 'index.html';
    if (!existsSync(new URL(encodeURI(path), dist))) wrong.add(`${file}: ${link}`);
    else if (url.hash && html[path] && !html[path].includes(`id="${decodeURIComponent(url.hash.slice(1))}"`)) wrong.add(`${file}: no heading for ${link}`);
  }
}
for (const w of wrong) console.log(w);
console.log(`${files.length} pages, ${wrong.size} broken links`);
process.exit(wrong.size ? 1 : 0);
