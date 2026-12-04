import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';

const source = await readFile(new URL('../src/BlazorStudio.Core/wwwroot/designer-preferences.js', import.meta.url), 'utf8');
const { readStyles, writeStyles } = await import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));

test('stylesheet preferences are versioned, isolated by page and removable', () => {
    const values = new Map();
    globalThis.localStorage = { getItem: key => values.get(key) ?? null, setItem: (key, value) => values.set(key, value), removeItem: key => values.delete(key) };
    assert.equal(writeStyles('one', ['wwwroot/theme.css']), null);
    assert.deepEqual(readStyles('one').paths, ['wwwroot/theme.css']);
    assert.deepEqual(readStyles('two').paths, []);
    assert.equal(writeStyles('one', []), null);
    assert.deepEqual(readStyles('one').paths, []);
    for (const value of ['broken json', '{"version":2,"paths":[]}', '{"version":1,"paths":["script.js"]}']) {
        values.set('blazorstudio.design-styles.v1:one', value);
        assert.ok(readStyles('one').error);
        assert.deepEqual(readStyles('one').paths, []);
    }
    assert.ok(writeStyles('one', Array(33).fill('theme.css')));
});

test('blocked browser storage returns a usable warning instead of crashing', () => {
    globalThis.localStorage = { getItem() { throw Error('blocked'); }, setItem() { throw Error('blocked'); } };
    assert.ok(readStyles('one').error);
    assert.ok(writeStyles('one', ['theme.css']));
});
