import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import { build } from 'esbuild';

/** Reads the two plain-text Editor resources that the Region cover action shares. */
async function coverMessages(suffix) {
  const catalog = await readFile(new URL(`../../Resources/Editor${suffix}.resx`, import.meta.url), 'utf8');
  return Object.fromEntries([...catalog.matchAll(
    /<data name="(Editor\.(?:RegionCoverActionRequired|SaveUrlCover))"[^>]*>\s*<value>([^<]+)<\/value>/g
  )].map(([, key, value]) => [key, value]));
}

const english = await coverMessages('');
const greek = await coverMessages('.el-GR');
const bundled = await build({ stdin: { contents: `
  export { editorErrorText } from './components/editorFeedbackText';
  export { StructureRefused } from './recovery/structureMutation';
  export { message } from '../../../wwwroot/js/localization/messages.js';
`, resolveDir: 'ClientApps/trip-editor/src' }, bundle: true, write: false, format: 'esm', platform: 'node' });

for (const [locale, messages, label, unsavedText] of [
  ['en-US', english, 'Save URL cover', 'Your other Region edits are still unsaved.'],
  ['el-GR', greek, 'Αποθήκευση εξωφύλλου από URL', 'Οι υπόλοιπες αλλαγές στην περιοχή δεν έχουν αποθηκευτεί.'],
]) {
  test(`the ${locale} Region cover refusal names the translated action and preserves the unsaved-edits guidance`, async () => {
    const previousDocument = globalThis.document;
    try {
      globalThis.document = { getElementById: id => id === 'wayfarer-locale'
        ? { textContent: JSON.stringify({ locale, fallback: 'en-US', messages, english }) } : null };
      // Reload the resolver for each document's locale snapshot.
      const code = bundled.outputFiles[0].text + `\n//# sourceURL=cover-guidance-${locale}.mjs`;
      const { editorErrorText, StructureRefused, message } = await import(`data:text/javascript;base64,${Buffer.from(code).toString('base64')}`);
      const result = editorErrorText(new StructureRefused('region-cover-action-required', 'terminalUnapplied'), 'Unexpected fallback');
      assert.equal(message('Editor.SaveUrlCover', 'Missing action'), label);
      assert.ok(result.includes(label), result);
      assert.ok(result.endsWith(unsavedText), result);
    } finally { globalThis.document = previousDocument; }
  });
}
