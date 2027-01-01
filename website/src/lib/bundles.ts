import {
  faqBundle,
  llmsAreaIndex,
  llmsBundle,
  llmsIndexes,
  textHeaders,
  type LlmsIndex,
  type Locale,
} from './docs.ts';
import { allSections } from './sections.ts';

const isIndex = (id: string): id is LlmsIndex => id in llmsIndexes;

/** /llms/<id>.txt for every section and its children, /llms/faq.txt and the indexes with links only. */
export function sectionBundlePaths() {
  return [...allSections.map((section) => section.id), 'faq', ...Object.keys(llmsIndexes)].map(
    (section) => ({ params: { section } }),
  );
}

export async function sectionBundleResponse(
  locale: Locale,
  id: string,
  site: URL,
): Promise<Response> {
  const section = allSections.find((candidate) => candidate.id === id);
  const text = section
    ? await llmsBundle(locale, site, section)
    : isIndex(id)
      ? await llmsAreaIndex(locale, site, id)
      : await faqBundle(locale, site);
  return new Response(text, { headers: textHeaders });
}
