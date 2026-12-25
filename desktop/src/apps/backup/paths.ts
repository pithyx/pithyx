/** The app a version's entry belongs to and whether the entry is all of it, or undefined for a folder's (#468, D436). */
export function appOf(path: string): { id: string; whole: boolean } | undefined {
  const match = /^Apps\/([a-z][a-z0-9-]*(?:\.[a-z0-9-]+){2,4})(\/|$)/.exec(path);
  return match?.[1] === undefined ? undefined : { id: match[1], whole: match[2] === '' };
}
