import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, resolve } from 'node:path';
import { compile } from 'tailwindcss';

const require = createRequire(import.meta.url);
const stylesheet = resolve(__dirname, '../styles/globals.css');

/**
 * Compiles the app's real global stylesheet with Tailwind.
 *
 * @param candidates Utility class names to generate rules for.
 * @returns The generated CSS text.
 */
export async function compileGlobals(candidates: string[]) {
  const compiler = await compile(readFileSync(stylesheet, 'utf8'), {
    base: dirname(stylesheet),
    loadStylesheet: async (id, base) => {
      const path = require.resolve(id === 'tailwindcss' ? 'tailwindcss/index.css' : id);
      return { path, base, content: readFileSync(path, 'utf8') };
    },
    loadModule: async (id, base) => ({ path: id, base, module: require(id) }),
  });
  return compiler.build(candidates);
}
