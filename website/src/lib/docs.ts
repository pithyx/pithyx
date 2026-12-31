import { getCollection, type CollectionEntry } from 'astro:content';
import changelog from '../../../CHANGELOG.md?raw';
import { errorCodesMarkdown } from './errorCodes.ts';
import { faqCategories } from './faqCategories.ts';
import { t, type Key, type Locale } from './i18n.ts';
import { allSections, sections, type Section } from './sections.ts';

export type { Locale };
export type DocEntry = CollectionEntry<'docs'>;
export type FaqEntry = CollectionEntry<'faq'>;

export function sectionLabel(locale: Locale, section: Section): string {
  return t(locale, `section.${section.id}.label` as Key);
}

export function sectionSummary(locale: Locale, section: Section): string {
  return t(locale, `section.${section.id}.summary` as Key);
}

export function localeOf(id: string): Locale {
  return id === 'de' || id.startsWith('de/') ? 'de' : 'en';
}

/** The entry id without its locale folder: "de/docs/admin/storage" becomes "docs/admin/storage". */
export function baseId(id: string): string {
  return localeOf(id) === 'de' ? id.replace(/^de\/?/, '') : id;
}

export function localePrefix(locale: Locale): string {
  return locale === 'en' ? '' : `/${locale}`;
}

export function pageUrl(id: string): string {
  return `/${id}/`;
}

/** The Markdown twin of a page: /docs/admin/storage/ is also /docs/admin/storage.md. */
export function markdownUrl(id: string): string {
  return `/${id}.md`;
}

export function isDocsPage(id: string): boolean {
  const base = baseId(id);
  return base === 'docs' || base.startsWith('docs/');
}

/** The deepest section whose folder holds the page, or undefined for the docs index and the FAQ. */
export function sectionOf(id: string): Section | undefined {
  const path = baseId(id).replace(/^docs\/?/, '');
  return allSections
    .filter((section) => path.startsWith(`${section.directory}/`))
    .sort((a, b) => b.directory.length - a.directory.length)[0];
}

function sectionRank(id: string): number {
  const base = baseId(id);
  if (base === 'docs') {
    return -1;
  }
  const section = sectionOf(id);
  return section ? allSections.indexOf(section) : allSections.length;
}

/**
 * Compares pages as the sidebar shows them: folder by folder, each folder where its index page puts it, or after the
 * pages beside it when it has none.
 */
function sidebarComparer(entries: DocEntry[]): (a: DocEntry, b: DocEntry) => number {
  const byId = new Map(entries.map((entry) => [entry.id, entry]));
  const steps = (entry: DocEntry) => {
    const segments = entry.id.split('/');
    return segments.map((segment, index) => {
      const page = byId.get(segments.slice(0, index + 1).join('/'));
      return {
        order: page?.data.sidebar.order ?? Number.MAX_SAFE_INTEGER,
        name: page?.data.title ?? segment,
      };
    });
  };
  return (a, b) => {
    const [left, right] = [steps(a), steps(b)];
    for (const [index, step] of left.entries()) {
      const other = right[index];
      if (!other) {
        return 1;
      }
      const difference = step.order - other.order || step.name.localeCompare(other.name);
      if (difference !== 0) {
        return difference;
      }
    }
    return left.length - right.length;
  };
}

/** Docs pages of one locale in sidebar order: the index, the sections in order, then the FAQ. */
export async function docsInOrder(locale: Locale, section?: Section): Promise<DocEntry[]> {
  const entries = await getCollection(
    'docs',
    (entry) => localeOf(entry.id) === locale && isDocsPage(entry.id),
  );
  const wanted = section ? [section, ...(section.children ?? [])] : undefined;
  const compare = sidebarComparer(entries);
  return entries
    .filter((entry) => {
      if (!wanted) {
        return true;
      }
      const own = sectionOf(entry.id);
      return own !== undefined && wanted.includes(own);
    })
    .sort((a, b) => sectionRank(a.id) - sectionRank(b.id) || compare(a, b));
}

export async function faqInOrder(locale: Locale): Promise<FaqEntry[]> {
  const entries = await getCollection('faq', (entry) => entry.id.startsWith(`${locale}/`));
  const rank = (entry: FaqEntry) => faqCategories.indexOf(entry.data.category);
  return entries.sort(
    (a, b) =>
      rank(a) - rank(b) ||
      a.data.order - b.data.order ||
      a.data.question.localeCompare(b.data.question),
  );
}

export function faqMarkdown(entries: FaqEntry[], site: URL): string {
  return entries
    .map((entry) => `## ${entry.data.question}\n\n${toPlainMarkdown(entry.body ?? '', site)}\n`)
    .join('\n');
}

/** The site's address from astro.config.ts, which every endpoint needs for absolute links. */
export function siteOf(site: URL | undefined): URL {
  if (!site) {
    throw new Error('site is not set in astro.config.ts');
  }
  return site;
}

function absolute(site: URL, path: string): string {
  return new URL(path, site).href;
}

/** Links between docs pages lead to the Markdown twins, so whoever follows one stays in plain text. */
function textLink(site: URL, path: string): string {
  const page = /^((?:\/de)?\/docs(?:\/[^#.]+?)?)\/?(#.*)?$/.exec(path);
  return absolute(site, page ? `${page[1] ?? ''}.md${page[2] ?? ''}` : path);
}

/**
 * MDX bodies turned into plain Markdown for the twins and bundles: imports go, Starlight components become lists and
 * bold labels, asides become quotes, source comments go, and site links become absolute links to the twins. Fenced code stays exactly as
 * written. Authors write plain Markdown where they can; scripts/check-build.ts fails when a component survives or a
 * code line of the page is missing.
 */
export function toPlainMarkdown(body: string, site: URL): string {
  const lines: string[] = [];
  const code = (line: string) => {
    lines.push(line);
  };
  const prose = (...added: string[]) => {
    for (const line of added) {
      const blank = line.trim() === '' || line.trim() === '>';
      if (blank && (lines.length === 0 || lines.at(-1) === line)) {
        continue;
      }
      lines.push(
        line.replace(/\]\((\/[^)\s]*)\)/g, (_, path: string) => `](${textLink(site, path)})`),
      );
    }
  };
  let inAside = false;
  let fence: string | undefined;
  for (const line of body.split('\n')) {
    const marker = /^\s*(`{3,}|~{3,})/.exec(line)?.[1];
    if (fence !== undefined || marker !== undefined) {
      if (fence === undefined) {
        fence = marker;
      } else if (
        marker !== undefined &&
        marker.startsWith(fence.charAt(0)) &&
        marker.length >= fence.length
      ) {
        fence = undefined;
      }
      code(inAside ? `> ${line}` : line);
      continue;
    }
    if (/^(import|export)\s.+$/.test(line) || /^\s*<!--.*-->\s*$/.test(line)) {
      continue;
    }
    const asideStart = /^:::(note|tip|caution|danger)(?:\[(.*)\])?\s*$/.exec(line);
    if (asideStart) {
      inAside = true;
      const kind = asideStart[1] ?? '';
      const label = asideStart[2] ?? kind.charAt(0).toUpperCase() + kind.slice(1);
      prose(`> **${label}:**`, '>');
      continue;
    }
    if (inAside && /^:::\s*$/.test(line)) {
      inAside = false;
      continue;
    }
    if (inAside) {
      prose(line.trim() === '' ? '>' : `> ${line}`);
      continue;
    }
    const linkCard = /^\s*<LinkCard\s+(.*?)\/>\s*$/.exec(line);
    if (linkCard) {
      const attributes = linkCard[1] ?? '';
      const attr = (name: string) => new RegExp(`${name}="([^"]*)"`).exec(attributes)?.[1];
      const description = attr('description');
      prose(
        `- [${attr('title') ?? ''}](${attr('href') ?? ''})${description ? `: ${description}` : ''}`,
      );
      continue;
    }
    const titled = /^\s*<(Card|TabItem)\s+(?:title|label)="([^"]*)"[^>]*>\s*$/.exec(line);
    if (titled) {
      prose(`**${titled[2] ?? ''}**`, '');
      continue;
    }
    if (/^\s*<\/?(CardGrid|Card|Steps|Tabs|TabItem)\b[^>]*>\s*$/.test(line)) {
      continue;
    }
    // A component whose output the page appends itself (frontmatter `generated`).
    if (/^\s*<[A-Z]\w*\b[^>]*\/>\s*$/.test(line)) {
      continue;
    }
    prose(line);
  }
  return lines.join('\n').trim();
}

async function overviewMarkdown(locale: Locale, site: URL): Promise<string> {
  const lines = await Promise.all(
    allSections
      .filter((section) => !section.children)
      .map(async (section) => {
        const first = (await docsInOrder(locale, section))[0];
        const href = first ? markdownUrl(first.id) : bundleUrl(locale, section);
        return `- [${sectionLabel(locale, section)}](${absolute(site, href)}): ${sectionSummary(locale, section)}`;
      }),
  );
  return lines.join('\n');
}

async function generatedMarkdown(entry: DocEntry, site: URL): Promise<string> {
  const locale = localeOf(entry.id);
  switch (entry.data.generated) {
    case 'overview':
      return overviewMarkdown(locale, site);
    case 'faq':
      return faqMarkdown(await faqInOrder(locale), site);
    case 'error-codes':
      return errorCodesMarkdown(locale);
    case undefined:
      return '';
  }
}

/** One page as Markdown: title, summary, where it lives, its status when not checked yet, then the body. */
export async function pageMarkdown(
  entry: DocEntry,
  site: URL,
  headingLevel: 1 | 2 = 1,
): Promise<string> {
  const hashes = '#'.repeat(headingLevel);
  const meta = [
    `Source: ${absolute(site, pageUrl(entry.id))}`,
    `Markdown: ${absolute(site, markdownUrl(entry.id))}`,
    ...(entry.data.status === 'ready' ? [] : [`Status: ${entry.data.status}`]),
  ];
  let body = toPlainMarkdown(entry.body ?? '', site);
  if (headingLevel === 2) {
    body = body.replace(/^(#{1,5}) /gm, '#$1 ');
  }
  const generated = await generatedMarkdown(entry, site);
  return [
    `${hashes} ${entry.data.title}`,
    `> ${entry.data.description}`,
    meta.join('\n'),
    body,
    headingLevel === 2 ? generated.replace(/^(#{1,5}) /gm, '#$1 ') : generated,
  ]
    .filter((part) => part.trim() !== '')
    .join('\n\n')
    .concat('\n');
}

export const textHeaders = { 'Content-Type': 'text/plain; charset=utf-8' };
export const markdownHeaders = { 'Content-Type': 'text/markdown; charset=utf-8' };

export function bundleUrl(locale: Locale, section?: Section): string {
  return section
    ? `${localePrefix(locale)}/llms/${section.id}.txt`
    : `${localePrefix(locale)}/llms-full.txt`;
}

/** The newest release in the changelog, which the published docs describe. */
function releasedVersion(): string {
  const version = /^## \[(\d[^\]]*)\]/m.exec(changelog)?.[1];
  if (version === undefined) {
    throw new Error('CHANGELOG.md names no release');
  }
  return version;
}

/** What people ask assistants for most, with the page that answers it. */
const commonTasks: { key: Key; page: string }[] = [
  { key: 'llms.task.virtualMachine', page: 'docs/install/virtual-machine' },
  { key: 'llms.task.requirements', page: 'docs/getting-started/requirements' },
  { key: 'llms.task.pool', page: 'docs/admin/storage' },
  { key: 'llms.task.user', page: 'docs/admin/users-and-groups' },
  { key: 'llms.task.ssh', page: 'docs/admin/security' },
  { key: 'llms.task.password', page: 'docs/install/recovery' },
  { key: 'llms.task.error', page: 'docs/admin/troubleshooting' },
];

/** The areas whose pages /llms.txt leaves to an index of their own, so that it stays short. */
export const llmsIndexes = {
  'developers-index': ['developers', 'sdk', 'project'],
  'reference-index': ['reference'],
} as const;

export type LlmsIndex = keyof typeof llmsIndexes;

function listItem(site: URL, title: string, path: string, description: string): string {
  return `- [${title}](${absolute(site, path)}): ${description}`;
}

/** One heading with links per area, children after their parent. */
async function areaLinks(locale: Locale, site: URL, areas: Section[]): Promise<string[]> {
  const entries = await docsInOrder(locale);
  return areas
    .flatMap((area) => [area, ...(area.children ?? [])])
    .flatMap((area) => {
      const pages = entries.filter((entry) => sectionOf(entry.id)?.id === area.id);
      return pages.length === 0
        ? []
        : [
            `## ${sectionLabel(locale, area)}`,
            pages
              .map((page) =>
                listItem(site, page.data.title, markdownUrl(page.id), page.data.description),
              )
              .join('\n'),
          ];
    });
}

function indexUrl(locale: Locale, index: LlmsIndex): string {
  return `${localePrefix(locale)}/llms/${index}.txt`;
}

function size(locale: Locale, text: string): string {
  const kilobytes = Math.ceil(Buffer.byteLength(text) / 1000);
  return kilobytes < 1000
    ? `${String(kilobytes)} KB`
    : `${(kilobytes / 1000).toLocaleString(locale, { maximumFractionDigits: 1 })} MB`;
}

/**
 * /llms.txt in the llmstxt.org format: a title, a summary, common tasks, then every page for people who use or run a
 * box, the indexes of the other areas and, last, the bundles with their size.
 */
export async function llmsIndex(locale: Locale, site: URL): Promise<string> {
  const entries = await docsInOrder(locale);
  const item = (title: string, path: string, description: string) =>
    listItem(site, title, path, description);
  const indexed: readonly string[] = Object.values(llmsIndexes).flat();
  const top = entries.filter((entry) => sectionOf(entry.id) === undefined);
  const faq = await faqBundle(locale, site);
  const bundles = await Promise.all(
    [undefined, ...allSections].map(async (section) =>
      item(
        section ? sectionLabel(locale, section) : 'llms-full.txt',
        bundleUrl(locale, section),
        `${size(locale, await llmsBundle(locale, site, section))}. ${section ? sectionSummary(locale, section) : t(locale, 'llms.everything')}`,
      ),
    ),
  );
  const other: Locale = locale === 'en' ? 'de' : 'en';
  return [
    `# Pithyx`,
    `> ${t(locale, 'llms.summary')}`,
    t(locale, 'llms.version', {
      version: releasedVersion(),
      date: new Date().toISOString().slice(0, 10),
    }),
    t(locale, 'llms.usage'),
    ...(entries.every((entry) => entry.data.status === 'ready')
      ? []
      : [t(locale, 'llms.unchecked')]),
    `## ${t(locale, 'llms.tasks')}`,
    commonTasks
      .map(({ key, page }) => {
        const entry = entries.find((candidate) => baseId(candidate.id) === page);
        if (!entry) {
          throw new Error(`${page} is missing for ${locale}`);
        }
        return item(t(locale, key), markdownUrl(entry.id), entry.data.title);
      })
      .join('\n'),
    '## Pithyx',
    top
      .map((page) => item(page.data.title, markdownUrl(page.id), page.data.description))
      .join('\n'),
    ...(await areaLinks(
      locale,
      site,
      sections.filter((section) => !indexed.includes(section.id)),
    )),
    `## ${t(locale, 'llms.indexes')}`,
    [
      item(
        t(locale, 'llms.index.developers'),
        indexUrl(locale, 'developers-index'),
        t(locale, 'llms.index.developers.summary'),
      ),
      item(
        t(locale, 'llms.index.reference'),
        indexUrl(locale, 'reference-index'),
        t(locale, 'llms.index.reference.summary'),
      ),
    ].join('\n'),
    `## ${t(locale, 'llms.bundles')}`,
    t(locale, 'llms.bundles.usage'),
    [
      ...bundles,
      item(
        'FAQ',
        `${localePrefix(locale)}/llms/faq.txt`,
        `${size(locale, faq)}. ${t(locale, 'llms.faq')}`,
      ),
    ].join('\n'),
    `## ${t(locale, 'llms.optional')}`,
    item(
      t(locale, 'llms.otherLanguageName'),
      `${localePrefix(other)}/llms.txt`,
      t(locale, 'llms.otherLanguage'),
    ),
  ]
    .join('\n\n')
    .concat('\n');
}

/** The second level: links only, for the areas /llms.txt does not list page by page. */
export async function llmsAreaIndex(locale: Locale, site: URL, index: LlmsIndex): Promise<string> {
  const areas: readonly string[] = llmsIndexes[index];
  const name = index === 'developers-index' ? 'developers' : 'reference';
  return [
    `# Pithyx: ${t(locale, `llms.index.${name}`)}`,
    `> ${t(locale, `llms.index.${name}.summary`)}`,
    ...(await areaLinks(
      locale,
      site,
      sections.filter((section) => areas.includes(section.id)),
    )),
  ]
    .join('\n\n')
    .concat('\n');
}

/** A bundle: every page of one section (or of all of them, plus the FAQ entries) as one Markdown text. */
export async function llmsBundle(locale: Locale, site: URL, section?: Section): Promise<string> {
  const entries = await docsInOrder(locale, section);
  const title = section ? `Pithyx: ${sectionLabel(locale, section)}` : 'Pithyx';
  const summary = section ? sectionSummary(locale, section) : t(locale, 'llms.summary');
  const pages = await Promise.all(entries.map((entry) => pageMarkdown(entry, site, 2)));
  return [`# ${title}`, `> ${summary}`, ...pages].join('\n\n');
}

export async function faqBundle(locale: Locale, site: URL): Promise<string> {
  const entries = await getCollection(
    'docs',
    (entry) => baseId(entry.id) === 'docs/faq' && localeOf(entry.id) === locale,
  );
  const page = entries[0];
  if (!page) {
    throw new Error(`docs/faq is missing for ${locale}`);
  }
  return pageMarkdown(page, site);
}
