/** Why a command failed, as far as its message says so in words the desktop knows. */
export type CommandReason = 'busy' | 'noSpace' | 'readOnly' | 'disk';

const reasons: readonly [CommandReason, RegExp][] = [
  ['busy', /(device or resource|pool|dataset|target) is busy|resource busy/i],
  ['noSpace', /no space left|out of space|disk quota exceeded/i],
  ['readOnly', /read-only|readonly/i],
  ['disk', /input\/output error|i\/o error/i],
];

export function commandReason(output: string): CommandReason | undefined {
  return reasons.find(([, pattern]) => pattern.test(output))?.[0];
}

/** What the failed command of an error said (`params.stderr`), English as the program wrote it. */
export function commandOutput(params: Record<string, unknown>): string {
  return typeof params.stderr === 'string' ? params.stderr.trim() : '';
}
