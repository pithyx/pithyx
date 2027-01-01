// Checks the built site (dist/) for what language models rely on: the llms files, a Markdown twin for every docs
// page, and twins that are plain Markdown without leftover MDX components and with every code line of the page.
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative } from 'node:path';

const dist = join(import.meta.dirname, '..', 'dist');
const problems: string[] = [];

function walk(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    return statSync(path).isDirectory() ? walk(path) : [path];
  });
}

function decode(html: string): string {
  return html
    .replace(/<[^>]*>/g, '')
    .replace(/&#x([0-9a-f]+);/gi, (_, hex: string) => String.fromCodePoint(parseInt(hex, 16)))
    .replace(/&#(\d+);/g, (_, decimal: string) => String.fromCodePoint(Number(decimal)))
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&quot;/g, '"')
    .replace(/&amp;/g, '&');
}

/** The text of every line in the page's code blocks, as Expressive Code renders them. */
function codeLines(html: string): string[] {
  return [...html.matchAll(/<div class="ec-line[^"]*"><div class="code">(.*?)<\/div><\/div>/g)]
    .map(([, line]) => decode(line ?? '').trim())
    .filter((line) => line !== '');
}

const files = walk(dist).map((path) => relative(dist, path));

for (const required of [
  'llms.txt',
  'llms-full.txt',
  'llms/faq.txt',
  'llms/developers-index.txt',
  'llms/reference-index.txt',
  'de/llms.txt',
  'de/llms-full.txt',
  'de/llms/developers-index.txt',
  'de/llms/reference-index.txt',
  'robots.txt',
  'CNAME',
  'sitemap-index.xml',
]) {
  if (!files.includes(required)) {
    problems.push(`missing ${required}`);
  }
}

let pages = 0;
let placeholders = 0;
for (const file of files) {
  const match = /^((?:de\/)?docs(?:\/.*)?)\/index\.html$/.exec(file);
  if (!match) {
    continue;
  }
  const html = readFileSync(join(dist, file), 'utf8');
  if (html.includes('http-equiv="refresh"')) {
    // The old address of a page that moved.
    continue;
  }
  pages++;
  const twin = `${match[1] ?? ''}.md`;
  if (!existsSync(join(dist, twin))) {
    problems.push(`${file} has no Markdown twin ${twin}`);
    continue;
  }
  const markdown = readFileSync(join(dist, twin), 'utf8');
  // Code blocks may show JSX or imports on purpose; only the prose around them must be plain Markdown.
  const prose = markdown.replace(/^(```|~~~)[^\n]*\n[\s\S]*?^\1\s*$/gm, '');
  if (/^\s*<\/?[A-Z][A-Za-z]*[\s/>]/m.test(prose) || /^import\s/m.test(prose)) {
    problems.push(`${twin} still contains an MDX component or import`);
  }
  const missing = codeLines(html).filter((line) => !markdown.includes(line));
  if (missing.length > 0) {
    problems.push(`${twin} lacks code lines of the page: ${missing.slice(0, 3).join(' | ')}`);
  }
  if (/^Status: placeholder$/m.test(markdown)) {
    placeholders++;
  }
}

// What a model reads links only to pages that exist, with full addresses it can fetch.
for (const file of files.filter((name) =>
  /^(de\/)?(llms\.txt$|llms\/|docs(\/|\.md$))/.test(name),
)) {
  if (!/\.(txt|md)$/.test(file)) {
    continue;
  }
  const prose = readFileSync(join(dist, file), 'utf8').replace(
    /^(\s*(?:```|~~~))[^\n]*\n[\s\S]*?^\1\s*$/gm,
    '',
  );
  for (const [, url = ''] of prose.matchAll(/\]\(([^)\s]+)\)/g)) {
    if (url.startsWith('/')) {
      problems.push(`${file} links to ${url} without the site's address`);
    } else if (url.startsWith('https://pithyx.org/')) {
      const path = decodeURI(new URL(url).pathname).replace(/^\//, '');
      if (!files.includes(path) && !files.includes(join(path, 'index.html'))) {
        problems.push(`${file} links to ${path}, which is not built`);
      }
    }
  }
}

if (problems.length > 0) {
  console.error(problems.join('\n'));
  process.exit(1);
}
console.log(
  `website: ${String(pages)} docs pages with Markdown twins, ${String(placeholders)} still placeholders`,
);
