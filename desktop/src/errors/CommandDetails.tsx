import { lazy, Suspense } from 'react';
import type { DescribedError } from './describe';

// Kept out of the sign-in bundle: only errors of a failed command need it.
const CommandOutput = lazy(() =>
  import('./CommandOutput').then((module) => ({ default: module.CommandOutput })),
);

/** What the failed command of an error said (`params.stderr`), if one failed. */
export function CommandDetails({ error }: { error: DescribedError }) {
  const output = error.params.stderr;
  return typeof output !== 'string' || output.trim() === '' ? null : (
    <Suspense fallback={null}>
      <CommandOutput code={error.code} output={output.trim()} />
    </Suspense>
  );
}
