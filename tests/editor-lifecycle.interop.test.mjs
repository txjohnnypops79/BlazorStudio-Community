import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { runInNewContext } from 'node:vm';

const source = await readFile(new URL('../src/BlazorStudio.Core/wwwroot/designer.js', import.meta.url), 'utf8');
function editorHost() {
  let completeLoad;
  const instances = [];
  const require = (_, resolve) => { completeLoad = resolve; };
  require.config = () => {};
  const window = {};
  const monaco = { editor: {
    defineTheme() {},
    create() {
      const editor = {
        disposed: false,
        onDidChangeModelContent(callback) { this.changed = callback; },
        getValue: () => 'edited',
        dispose() { this.disposed = true; }
      };
      instances.push(editor); return editor;
    }
  } };
  runInNewContext(source, { window, monaco, require, URL, AbortController,
    document: { baseURI: 'http://localhost/', getElementById: () => ({}) } });
  return { api: window.fsEditor, instances, ready: () => completeLoad() };
}

test('closing an editor during Monaco loading prevents late creation', async () => {
  const host = editorHost();
  const creating = host.api.create('code', 'csharp', '', false, {});
  host.api.dispose('code'); host.ready(); await creating;
  assert.equal(host.instances.length, 0);
});

test('a replacement editor receives its own reference after the old tab closes', async () => {
  const host = editorHost(), oldCalls = [], newCalls = [];
  const first = host.api.create('code', 'csharp', '', false, { invokeMethodAsync: (...args) => oldCalls.push(args) });
  host.api.dispose('code');
  const second = host.api.create('code', 'csharp', '', false, { invokeMethodAsync: (...args) => newCalls.push(args) });
  host.ready(); await Promise.all([first, second]);
  assert.equal(host.instances.length, 1);
  host.instances[0].changed();
  assert.equal(oldCalls.length, 0); assert.equal(newCalls.length, 1);
  host.api.dispose('code'); host.api.dispose('code');
  assert.equal(host.instances[0].disposed, true);
});
