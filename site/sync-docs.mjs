// Copies the pages that the site shares with ../docs, the sample program, and the table of the controls from ../README.md.
import { copyFileSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';

const github = 'https://github.com/movidiu64/CutSight/blob/main/';
const read = (file) => readFileSync(new URL(`../${file}`, import.meta.url), 'utf8').replaceAll('\r\n', '\n');
const write = (file, text) => {
  const url = new URL(file, import.meta.url);
  mkdirSync(new URL('.', url), { recursive: true });
  writeFileSync(url, text);
};

const controls = {
  'fanuc-mill': 'Fanuc milling',
  'haas-mill': 'Haas milling',
  'fanuc-lathe': 'Fanuc lathes',
  'haas-lathe': 'Haas lathes',
  'heidenhain-iso': 'Heidenhain TNC 640',
  'philips-432': 'MAHO / Philips 432',
  linuxcnc: 'LinuxCNC',
  'sodick-wire': 'Sodick wire EDM',
  'charmilles-wire': 'Charmilles wire EDM',
  'fanuc-wire': 'Fanuc wire EDM',
};
const legend =
  '✅ matches the source · ⚠️ simulated in part or simplified, with a message in the program · 🔸 known from how programs for the control are written · ' +
  '❔ simulated, not confirmed by a source yet · ❌ not simulated, left out with a message\n\n';

// `links` says where a link of the docs goes on the site; the others go to the file on GitHub.
function page(from, to, { title, description, before = '', links = {}, wide = false }) {
  const folder = from.slice(0, from.lastIndexOf('/') + 1);
  const body = read(from)
    .replace(/\[([\w-]+)\.md\](?=\()/g, (all, id) => (controls[id] ? `[${controls[id]}]` : all))
    .replace(/^# .*\n+/, '')
    .replace(/\]\((?!https?:|#)([^)#\s]+)(#[^)\s]*)?\)/g, (_, path, anchor = '') => {
      const target = links[path] ?? github + new URL(path, `file:///${folder}`).pathname.slice(1);
      return `](${target}${anchor})`;
    });
  const top = [
    '---',
    `title: ${JSON.stringify(title)}`,
    `description: ${JSON.stringify(description)}`,
    `editUrl: https://github.com/movidiu64/CutSight/edit/main/${from}`,
    ...(wide ? ['tableOfContents: false'] : []),
    '---',
    '',
    '',
  ].join('\n');
  write(to, top + before + body);
}

const between = Object.fromEntries(Object.keys(controls).map((id) => [`${id}.md`, `../${id}/`]));
for (const [id, title] of Object.entries(controls))
  page(`docs/controls/${id}.md`, `src/content/docs/controls/${id}.md`, {
    title,
    description: `What each code does on the control and in CutSight: ${title}.`,
    before: legend,
    links: between,
    wide: true,
  });

page('docs/settings-in-comments.md', 'src/content/docs/reference/settings-in-comments.md', {
  title: 'Settings in the program',
  description: 'Stock, tools, work offsets, wire and control written in CUTSIGHT comments.',
});
page('docs/ai-tools.md', 'src/content/docs/reference/ai-programs.md', {
  title: 'Claude and other AI programs',
  description: 'How an AI program on the same computer can use the open CutSight window (MCP).',
});

// The sample that the guide works with.
mkdirSync(new URL('public/samples/', import.meta.url), { recursive: true });
copyFileSync(new URL('../samples/guide-plate.nc', import.meta.url), new URL('public/samples/guide-plate.nc', import.meta.url));

const rows = [...read('README.md').matchAll(/^\| \[([^\]]+)\]\(docs\/controls\/([\w-]+)\.md\) \| \*\*(\d+) %\*\* \| (\d+) % \|/gm)];
if (rows.length !== Object.keys(controls).length)
  throw new Error(`README.md: ${rows.length} controls in the table, ${Object.keys(controls).length} on the site`);
write('src/data/controls.json', JSON.stringify(rows.map(([, name, id, confirmed, simulated]) => ({ name, id, confirmed: +confirmed, simulated: +simulated })), null, 2) + '\n');
console.log(`docs: ${rows.length} controls and 2 pages`);
