import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';

// No browser dependency is installed: these tests exercise event ownership and teardown.
// Actual native drag/drop is additionally checked against /designer-sample in the browser.
class ElementStub extends EventTarget {
    constructor(kind, parent = null, dataset = {}) { super(); this.kind = kind; this.parent = parent; this.dataset = dataset; this.style = {}; }
    contains(other) { for (let node = other; node; node = node.parent) if (node === this) return true; return false; }
    closest(selector) {
        const atom = selector.split(' ').at(-1);
        for (let node = this; node; node = node.parent) {
            if (atom === '[data-tool]' && node.dataset.tool) return node;
            if (atom === '[data-designer-surface]' && node.kind === 'surface') return node;
            if (atom === '[data-drop-parent]' && node.dataset.dropParent) return node;
            if (atom === '[data-select-id]' && node.dataset.selectId) return node;
            if ((atom === '.dc' || atom === '.dc-responsive') && node.kind === 'control') return node;
            if (selector.includes(',') && selector.split(',').includes(node.kind)) return node;
        }
        return null;
    }
    querySelector(selector) { return selector === '[data-designer-surface]' ? this.surface : null; }
    getClientRects() { return [{}]; }
    focus() {}
    hasPointerCapture() { return false; }
}
globalThis.Element = ElementStub;
const source = await readFile(new URL('../src/BlazorStudio.Designer/wwwroot/designer.js', import.meta.url), 'utf8');
const { mount, update, dispose } = await import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));
const settings = { readOnly: false, shortcuts: true, snap: 8, minimum: 16 };
function designer(id) {
    const root = new ElementStub('root', null, { designerScope: id });
    root.surface = new ElementStub('surface', root, { layout: 'responsive' });
    const tool = new ElementStub('tool', root, { tool: 'Button' });
    const control = new ElementStub('control', root.surface, { id: id + '-button' });
    const calls = [];
    mount(root, { invokeMethodAsync: async (...args) => { calls.push(args); } }, settings);
    return { root, tool, control, calls };
}
function event(root, target, type, values = {}) {
    const e = new Event(type, { cancelable: true });
    Object.defineProperty(e, 'target', { value: target });
    Object.assign(e, values);
    root.dispatchEvent(e);
    return e;
}
function transfer() {
    const data = new Map();
    return { types: [], setData(key, value) { data.set(key, value); this.types.push(key); }, getData(key) { return data.get(key) || ''; } };
}

test('selection and disposal belong to the owning root', () => {
    const a = designer('a'), b = designer('b');
    event(a.root, a.control, 'pointerdown', { button: 0 });
    event(b.root, b.control, 'pointerdown', { button: 0 });
    assert.deepEqual(a.calls, [['Select', 'a-button']]);
    assert.deepEqual(b.calls, [['Select', 'b-button']]);
    dispose(a.root);
    event(a.root, a.control, 'pointerdown', { button: 0 });
    event(b.root, b.control, 'pointerdown', { button: 0 });
    assert.equal(a.calls.length, 1);
    assert.equal(b.calls.length, 2);
    dispose(b.root);
});

test('drag/drop carries instance ownership and refuses cross-document drops', () => {
    const a = designer('a'), b = designer('b'), dataTransfer = transfer();
    event(a.root, a.tool, 'dragstart', { dataTransfer });
    event(b.root, b.root.surface, 'drop', { dataTransfer });
    assert.equal(b.calls.length, 0);
    event(a.root, a.root.surface, 'drop', { dataTransfer });
    assert.deepEqual(a.calls, [['PlacePageControl', 'Button', null, null, null]]);
    dispose(a.root); dispose(b.root);
});

test('readonly updates reject creation/deletion but keep inspection selection', () => {
    const a = designer('a'), dataTransfer = transfer();
    dataTransfer.setData('text/plain', 'Button');
    update(a.root, { ...settings, readOnly: true });
    event(a.root, a.root.surface, 'drop', { dataTransfer });
    event(a.root, a.root, 'keydown', { key: 'Delete' });
    event(a.root, a.control, 'pointerdown', { button: 0 });
    assert.deepEqual(a.calls, [['Select', 'a-button']]);
    dispose(a.root);
});

test('remount replaces listeners instead of multiplying callbacks', () => {
    const a = designer('a');
    const next = [];
    mount(a.root, { invokeMethodAsync: async (...args) => { next.push(args); } }, settings);
    event(a.root, a.root, 'keydown', { key: 's', ctrlKey: true });
    assert.equal(a.calls.length, 0);
    assert.deepEqual(next, [['KeyAction', 'save', undefined]]);
    dispose(a.root);
    event(a.root, a.root, 'keydown', { key: 's', ctrlKey: true });
    assert.equal(next.length, 1);
});

test('embedded hosts capture only supported shortcuts and leave outside inputs alone', () => {
    const a = designer('embedded');
    update(a.root, { ...settings, actions: ['save', 'undo', 'redo', 'delete', 'escape'] });
    assert.equal(event(a.root, a.root, 'keydown', { key: 'F5' }).defaultPrevented, false);
    assert.equal(event(a.root, a.root, 'keydown', { key: 'd', ctrlKey: true }).defaultPrevented, false);
    assert.equal(event(a.root, a.root, 'keydown', { key: 'ArrowDown' }).defaultPrevented, false);
    const input = new ElementStub('input', a.root);
    assert.equal(event(a.root, input, 'keydown', { key: 'Delete' }).defaultPrevented, false);
    assert.equal(a.calls.length, 0);
    assert.equal(event(a.root, a.root, 'keydown', { key: 'z', ctrlKey: true }).defaultPrevented, true);
    assert.deepEqual(a.calls, [['KeyAction', 'undo', undefined]]);
    dispose(a.root);
});
