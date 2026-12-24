/** A name nobody uses yet: the wanted one, or with the next free number behind it. Case does not tell names apart. */
export function freeName(wanted: string, taken: readonly string[]): string {
  const used = new Set(taken.map((name) => name.toLowerCase()));
  let name = wanted;
  for (let number = 2; used.has(name.toLowerCase()); number++) {
    name = `${wanted} ${String(number)}`;
  }
  return name;
}

/** What a target set up by the guide is called: its address, which a name may not exceed. */
export function targetNameOf(host: string): string {
  return host.trim().toLowerCase().slice(0, 60);
}
