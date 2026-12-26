import { useQuery } from '@tanstack/react-query';
import { lazy, Suspense, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { TextContent } from '../sdk/viewerInternal';
import type { ViewKind } from './kinds';
import styles from './Viewer.module.css';

// pdf.js is large; it loads only when a PDF is opened.
const PdfView = lazy(() => import('./PdfView'));

/**
 * One file as the viewer shows it, from a URL that serves it with the sandbox policy. Nothing in a file is ever run:
 * HTML and SVG sources are text, SVG pictures are images. Give it the URL as its key, so another file starts over
 * and the read of the one before ends.
 */
export function FileContent({
  kind,
  url,
  name,
  zoom = 'fit',
  textKey,
  readText,
}: {
  kind: ViewKind | null;
  url: string;
  name: string;
  zoom?: number | 'fit';
  textKey: readonly unknown[];
  readText: (signal: AbortSignal) => Promise<TextContent>;
}) {
  const { t } = useTranslation('viewer');
  const [failed, setFailed] = useState(false);
  if (failed) {
    return <p className={styles.message}>{t('failed')}</p>;
  }
  switch (kind) {
    case 'image':
      return (
        <img
          // An image taken out of the page goes on loading; without its source it stops.
          ref={(image) => {
            if (image === null) {
              return;
            }
            image.src = url;
            return () => {
              image.removeAttribute('src');
            };
          }}
          alt={name}
          className={zoom === 'fit' ? styles.imageFit : styles.image}
          style={zoom === 'fit' ? undefined : { width: `${String(zoom * 100)}%` }}
          onError={() => {
            setFailed(true);
          }}
        />
      );
    case 'pdf':
      return (
        <Suspense fallback={<p className={styles.message}>{t('loading')}</p>}>
          <PdfView
            url={url}
            onFailed={() => {
              setFailed(true);
            }}
          />
        </Suspense>
      );
    case 'text':
      return <TextView textKey={textKey} readText={readText} />;
    case 'audio':
      return <audio src={url} controls className={styles.audio} aria-label={name} />;
    case 'video':
      return <video src={url} controls className={styles.video} aria-label={name} />;
    case null:
      return <p className={styles.message}>{t('unsupported')}</p>;
  }
}

function TextView({
  textKey,
  readText,
}: {
  textKey: readonly unknown[];
  readText: (signal: AbortSignal) => Promise<TextContent>;
}) {
  const { t } = useTranslation('viewer');
  const text = useQuery({ queryKey: textKey, queryFn: ({ signal }) => readText(signal) });
  if (text.isError) {
    return <p className={styles.message}>{t('failed')}</p>;
  }
  if (text.data === undefined) {
    return <p className={styles.message}>{t('loading')}</p>;
  }
  return (
    <>
      {text.data.truncated && <p className={styles.note}>{t('truncated')}</p>}
      {/* Only ever a text node: markup in the file is shown, never parsed. */}
      <pre className={styles.text}>{text.data.text}</pre>
    </>
  );
}
