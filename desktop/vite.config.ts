import optimizeLocales from '@react-aria/optimize-locales-plugin';
import babel from '@rolldown/plugin-babel';
import react, { reactCompilerPreset } from '@vitejs/plugin-react';
import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, readdirSync, readFileSync, statSync, writeFileSync } from 'node:fs';
import { dirname, join, relative, resolve } from 'node:path';
import { brotliCompressSync, constants, gzipSync } from 'node:zlib';
import { defaultClientConditions, defaultServerConditions, defineConfig, type Plugin } from 'vite';
import { compileMessages } from './scripts/compile-messages.ts';
import { generateAll, writeDeclaration } from '../tools/css-module-types.ts';
import { desktopNamespaces, signInErrorAreas, signInNamespaces } from './src/i18nNamespaces.ts';

const daemonUrl = process.env.PITHYX_DAEMON_URL ?? 'http://localhost:7484';

// The product version has one source, the daemon's build properties; the desktop ships with the daemon.
const pithyxVersion = /<Version>([^<]+)<\/Version>/.exec(
  readFileSync(join(import.meta.dirname, '../daemon/Directory.Build.props'), 'utf8'),
)?.[1];
if (pithyxVersion === undefined) {
  throw new Error('daemon/Directory.Build.props has no <Version>');
}

// Keeps the CSS Module declarations current while the dev server runs.
function cssModuleTypes(): Plugin {
  return {
    name: 'pithyx-css-module-types',
    apply: 'serve',
    buildStart() {
      generateAll();
    },
    handleHotUpdate({ file }) {
      if (file.endsWith('.module.css')) {
        writeDeclaration(file);
      }
    },
  };
}

// The design gallery has no daemon: icons of its sample apps that the desktop loads from /api/apps/<id>/icon (the
// Store's installed apps) come from src/design/icons/<id>.svg, only for pages of design.html.
function designIcons(): Plugin {
  return {
    name: 'pithyx-design-icons',
    apply: 'serve',
    configureServer(server) {
      server.middlewares.use((request, response, next) => {
        const match = /^\/api\/apps\/([a-z0-9.-]+)\/icon(?:\?|$)/.exec(request.url ?? '');
        const file =
          match === null
            ? null
            : resolve(import.meta.dirname, 'src/design/icons', `${match[1] ?? ''}.svg`);
        if (
          file === null ||
          !(request.headers.referer ?? '').includes('/design.html') ||
          !existsSync(file)
        ) {
          next();
          return;
        }
        response.setHeader('content-type', 'image/svg+xml');
        response.end(readFileSync(file));
      });
    },
  };
}

// The dev server sends modules uncompressed (react-dom alone is about 3 MB), which is slow over a VPN.
// Text responses are gzipped here; the daemon's API and WebSocket pass through untouched.
function devCompression(): Plugin {
  return {
    name: 'pithyx-dev-compression',
    apply: 'serve',
    configureServer(server) {
      server.middlewares.use((request, response, next) => {
        const url = request.url ?? '';
        if (
          !/\bgzip\b/.test(request.headers['accept-encoding'] ?? '') ||
          url.startsWith('/api') ||
          url.startsWith('/ws')
        ) {
          next();
          return;
        }
        const chunks: Buffer[] = [];
        const end = response.end.bind(response);
        const collect = (chunk: unknown) => {
          if (typeof chunk === 'string' || chunk instanceof Uint8Array) {
            chunks.push(Buffer.from(chunk));
          }
        };
        response.write = ((chunk: unknown) => {
          collect(chunk);
          return true;
        }) as typeof response.write;
        response.end = ((chunk?: unknown) => {
          collect(chunk);
          const body = Buffer.concat(chunks);
          const type = String(response.getHeader('content-type') ?? '');
          if (
            body.length < 1024 ||
            response.getHeader('content-encoding') !== undefined ||
            !/javascript|css|json|html|svg/.test(type)
          ) {
            return end(body);
          }
          const compressed = gzipSync(body, { level: 1 });
          response.setHeader('content-encoding', 'gzip');
          response.setHeader('content-length', compressed.length);
          response.setHeader('vary', 'Accept-Encoding');
          return end(compressed);
        }) as typeof response.end;
        next();
      });
    },
  };
}

const COMPILED_TRANSLATION = /[\\/]i18n[\\/]([a-z]+)[\\/]([a-z]+)\.json\?compiled(&later)?$/;

/**
 * Compiles the ICU messages of translation files imported with `?compiled` (src/i18n.ts). The production build then
 * leaves the ICU parser out: intl-messageformat gets the parser's no-parser entry, which only formats syntax trees.
 * The errors come in two parts: the areas the sign-in screen needs, and with `&later` the others.
 */
function compiledTranslations(): Plugin {
  let build = false;
  return {
    name: 'pithyx-compiled-translations',
    enforce: 'pre',
    configResolved(config) {
      build = config.command === 'build';
    },
    async resolveId(source, importer) {
      if (build && source === '@formatjs/icu-messageformat-parser') {
        return this.resolve('@formatjs/icu-messageformat-parser/no-parser.js', importer);
      }
      return null;
    },
    transform(code, id) {
      const match = COMPILED_TRANSLATION.exec(id);
      if (match === null) {
        return null;
      }
      const [, language = 'en', namespace, later] = match;
      const texts = JSON.parse(code) as Record<string, unknown>;
      const wanted =
        namespace === 'errors'
          ? Object.fromEntries(
              Object.entries(texts).filter(
                ([area]) => signInErrorAreas.includes(area) === (later === undefined),
              ),
            )
          : texts;
      const compiled = compileMessages(wanted, language);
      return { code: `export default ${JSON.stringify(compiled)};`, moduleType: 'js', map: null };
    },
  };
}

// React Aria ships its own strings for about 30 locales; keep only the languages in src/i18n.ts.
const ariaLocales = ['en-US', 'de-DE'];

// Text files the daemon serves precompressed. Fonts (woff2) and images are compressed already.
const COMPRESSIBLE = /\.(js|css|html|svg|json|txt|map)$/;

/** Writes Brotli and gzip copies of every text file in the build, served by the daemon by Accept-Encoding. */
function precompress(): Plugin {
  let outDir = 'dist';
  const walk = (directory: string): string[] =>
    readdirSync(directory).flatMap((name) => {
      const path = join(directory, name);
      return statSync(path).isDirectory() ? walk(path) : [path];
    });
  return {
    name: 'pithyx-precompress',
    apply: 'build',
    configResolved(config) {
      outDir = config.build.outDir;
    },
    closeBundle() {
      for (const file of walk(outDir).filter((path) => COMPRESSIBLE.test(path))) {
        const content = readFileSync(file);
        if (content.length < 1024) {
          continue;
        }
        writeFileSync(
          `${file}.br`,
          brotliCompressSync(content, { params: { [constants.BROTLI_PARAM_QUALITY]: 11 } }),
        );
        writeFileSync(`${file}.gz`, gzipSync(content, { level: 9 }));
      }
    },
  };
}

/**
 * Writes the service worker (service-worker.js, D380) as sw.js with a cache name of its own for this build, made from
 * the names of the hashed assets: a new build is a new worker, which drops the old build's cache.
 */
function serviceWorker(): Plugin {
  return {
    name: 'pithyx-service-worker',
    apply: 'build',
    generateBundle(_, bundle) {
      const assets = Object.keys(bundle)
        .filter((name) => name.startsWith('assets/'))
        .sort();
      const hash = createHash('sha256').update(assets.join('\n')).digest('hex').slice(0, 16);
      const source = readFileSync(join(import.meta.dirname, 'service-worker.js'), 'utf8');
      this.emitFile({
        type: 'asset',
        fileName: 'sw.js',
        source: source.replace('__PITHYX_ASSET_CACHE__', `pithyx-assets-${hash}`),
      });
    },
  };
}

// Where the bundle budgets (tools/checks/bundle-budget.ts) find the chunk graph; outside dist, which the daemon serves.
export const bundleGraphFile = join(
  import.meta.dirname,
  'node_modules',
  '.cache',
  'bundle-graph.json',
);

/** Records every chunk with its static imports and CSS, keyed by the module it was built from. */
function bundleGraph(): Plugin {
  return {
    name: 'pithyx-bundle-graph',
    apply: 'build',
    writeBundle(_, bundle) {
      const chunks = Object.values(bundle).flatMap((output) =>
        output.type === 'chunk'
          ? [
              {
                file: output.fileName,
                module:
                  output.facadeModuleId === null
                    ? null
                    : relative(import.meta.dirname, output.facadeModuleId),
                isEntry: output.isEntry,
                imports: output.imports,
                css: [...(output.viteMetadata?.importedCss ?? [])],
                name: output.name,
              },
            ]
          : [],
      );
      mkdirSync(dirname(bundleGraphFile), { recursive: true });
      writeFileSync(bundleGraphFile, `${JSON.stringify(chunks, null, 2)}\n`);
    },
  };
}

// The modules only apps use, never the shell: tables and virtualized lists (D400), and the app frame, toolbars, tabs,
// form sections with selects and radios of D394 (D401), and the details pane of Files and the Log Center. Status.tsx
// stays shared: the Pithyx menu shows StatusBadge.
const appOnlyModules =
  /[\\/](packages[\\/]ui[\\/]src[\\/](DataTable|DetailsPane|Frame|Toolbar|Form)[.]|react-aria-components[\\/]dist[\\/]private[\\/](Table|TableLayout|Virtualizer|Tabs|Select|RadioGroup|Toolbar)\.mjs|react-stately[\\/]dist[\\/]private[\\/](layout|table|virtualizer|select|radio|tabs)[\\/]|react-aria[\\/]dist[\\/]private[\\/](table|virtualizer|select|radio|tabs|toolbar)[\\/]|@tanstack[\\/](virtual-core|react-virtual)[\\/])/;

const signIn: readonly string[] = signInNamespaces;
const desktopShell: readonly string[] = desktopNamespaces;

/** The chunk for a translation file, by when its namespace is needed (src/i18nNamespaces.ts). */
function translationChunk(id: string): string | null {
  const match = /[\\/]i18n[\\/]([a-z]+)[\\/]([a-z]+)\.json(?:\?compiled(&later)?)?$/.exec(id);
  if (match === null) {
    return null;
  }
  const [, language = '', namespace = '', later] = match;
  // @pithyx/ui bundles its few texts in every language with its components.
  if (namespace === 'ui') {
    return null;
  }
  if (later === undefined && signIn.includes(namespace)) {
    return `i18n-${language}`;
  }
  return `i18n-${language}-${desktopShell.includes(namespace) ? 'desktop' : namespace}`;
}

export default defineConfig({
  plugins: [
    { ...optimizeLocales.vite({ locales: ariaLocales }), enforce: 'pre' },
    compiledTranslations(),
    react(),
    babel({ presets: [reactCompilerPreset()] }),
    cssModuleTypes(),
    serviceWorker(),
    precompress(),
    bundleGraph(),
    devCompression(),
    designIcons(),
  ],
  define: { __PITHYX_VERSION__: JSON.stringify(pithyxVersion) },
  // Workspace packages (the SDK, @pithyx/ui) are compiled from source.
  resolve: { conditions: ['pithyx-source', ...defaultClientConditions] },
  // Unit tests run through the server resolver; they compile the packages from source too, without a package build.
  ssr: { resolve: { conditions: ['pithyx-source', ...defaultServerConditions] } },
  build: {
    rollupOptions: {
      // Only the desktop ships. design.html is the developer-only design gallery served by `pnpm design`.
      input: 'index.html',
      output: {
        // Over HTTP/1.1 (no TLS yet) every extra request on the sign-in path costs a round trip. Everything the entry
        // needs goes into one chunk; the desktop and its shared code into another, prefetched by the sign-in screen.
        codeSplitting: {
          groups: [
            // Each language's texts in chunks by when they are needed; only the active language is ever loaded.
            {
              name: translationChunk,
              test: /[\\/]i18n[\\/][a-z]+[\\/][a-z]+\.json(?:\?compiled(?:&later)?)?$/,
              priority: 3,
            },
            { name: 'index', tags: ['$initial'], priority: 2 },
            // Code the desktop shares with apps goes into one chunk: split by which apps also use it, every new app
            // would add requests to the desktop and compress worse. The SDK and each app's own folder stay with the
            // apps.
            {
              name: 'shared',
              test: (id) =>
                !/[\\/](sdk[\\/]src|desktop[\\/]src[\\/]apps[\\/][^\\/]+)[\\/]/.test(id) &&
                !appOnlyModules.test(id),
              minShareCount: 2,
              priority: 1,
            },
            // Tables, virtualized lists and the app patterns of D394 are code of apps only: in the shared chunk they
            // would count toward the desktop as soon as two apps use them (D400, D401). This group comes after the
            // shared one, so it keeps only what the desktop itself never loads.
            { name: 'patterns', test: appOnlyModules, minShareCount: 2, priority: 0 },
          ],
        },
      },
    },
  },
  server: {
    // Transforms the sign-in path and the desktop before the first request, not while the browser waits.
    warmup: { clientFiles: ['./src/main.tsx', './src/desktop/Desktop.tsx'] },
    proxy: {
      '/api': { target: daemonUrl, changeOrigin: true },
      '/ws': {
        target: daemonUrl,
        changeOrigin: true,
        ws: true,
        // The daemon only accepts WebSocket connections from its own origin. In development the page comes from
        // the Vite server, so the proxy presents the daemon's origin instead.
        configure: (proxy) => {
          proxy.on('proxyReqWs', (proxyRequest) => {
            proxyRequest.setHeader('origin', new URL(daemonUrl).origin);
          });
        },
      },
    },
  },
});
