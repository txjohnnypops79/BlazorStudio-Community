import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';

// No browser dependency is installed: these tests exercise event ownership and teardown.
// Actual native drag/drop is additionally checked against /designer-sample in the browser.
class ElementStub extends EventTarget {
    constructor(kind, parent = null, dataset = {}) {
        super(); this.kind = kind; this.parent = parent; this.parentElement = parent; this.dataset = dataset; this.style = {};
        this.children = []; this.classList = { add() {}, remove() {} };
        this.box = { top: 0, bottom: 0, left: 0, right: 0, width: 0, height: 0 };
        if (parent?.children) parent.children.push(this);
    }
    getBoundingClientRect() { return this.box; }
    querySelectorAll(selector) {
        const found = [];
        const walk = node => {
            for (const child of node.children || []) {
                if (selector === '.dc-responsive' && child.kind === 'control') found.push(child);
                walk(child);
            }
        };
        walk(this);
        return found;
    }
    contains(other) { for (let node = other; node; node = node.parent) if (node === this) return true; return false; }
    closest(selector) {
        const atom = selector.split(' ').at(-1);
        for (let node = this; node; node = node.parent) {
            if (atom === '[data-tool]' && node.dataset.tool) return node;
            if (atom === '[data-designer-surface]' && node.kind === 'surface') return node;
            if (atom === '[data-drop-parent]' && node.dataset.dropParent) return node;
            if (atom === '[data-move-tag]' && node.dataset.moveTag) return node;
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
    assert.deepEqual(a.calls, []);
    event(a.root, a.control, 'pointerup', { button: 0 });
    event(b.root, b.control, 'pointerup', { button: 0 });
    assert.deepEqual(a.calls, [['Select', 'a-button']]);
    assert.deepEqual(b.calls, [['Select', 'b-button']]);
    dispose(a.root);
    event(a.root, a.control, 'pointerdown', { button: 0 });
    event(a.root, a.control, 'pointerup', { button: 0 });
    event(b.root, b.control, 'pointerdown', { button: 0 });
    event(b.root, b.control, 'pointerup', { button: 0 });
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
    event(a.root, a.control, 'pointerup', { button: 0 });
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

test('dragover does not hit-test with elementsFromPoint and a drag does not select', () => {
    const a = designer('a');
    let hits = 0;
    globalThis.document = { elementsFromPoint() { hits++; return []; } };
    const dataTransfer = transfer();
    event(a.root, a.control, 'pointerdown', { button: 0 });
    event(a.root, a.control, 'dragstart', { dataTransfer });
    event(a.root, a.control, 'dragover', { dataTransfer, clientX: 10, clientY: 10 });
    event(a.root, a.control, 'pointerup', { button: 0 });
    assert.equal(hits, 0);
    assert.deepEqual(a.calls, []);
    dispose(a.root);
    delete globalThis.document;
});

test('a downward drop inside a card lands after the control under the pointer', () => {
    const a = designer('card');
    const card = new ElementStub('control', a.root.surface, { id: 'card', dropParent: 'card', parentId: '' });
    card.box = { top: 0, bottom: 200, left: 0, right: 400, width: 400, height: 200 };
    const upper = new ElementStub('control', card, { id: 'upper', parentId: 'card' });
    upper.box = { top: 10, bottom: 40, left: 8, right: 200, width: 192, height: 30 };
    const lower = new ElementStub('control', card, { id: 'lower', parentId: 'card' });
    lower.box = { top: 50, bottom: 80, left: 8, right: 200, width: 192, height: 30 };
    const dataTransfer = transfer();
    event(a.root, upper, 'dragstart', { dataTransfer });
    event(a.root, lower, 'drop', { dataTransfer, clientX: 40, clientY: 70 });
    assert.deepEqual(a.calls, [['PlacePageControl', null, 'upper', 'card', null]]);
    dispose(a.root);
});

test('dropping onto a card nests the control inside that card', () => {
    const a = designer('nest');
    const card = new ElementStub('control', a.root.surface, { id: 'card', dropParent: 'card', parentId: '' });
    card.box = { top: 0, bottom: 180, left: 0, right: 300, width: 300, height: 180 };
    const dataTransfer = transfer();
    event(a.root, a.tool, 'dragstart', { dataTransfer });
    event(a.root, card, 'drop', { dataTransfer, clientX: 40, clientY: 90 });
    assert.deepEqual(a.calls, [['PlacePageControl', 'Button', null, 'card', null]]);
    dispose(a.root);
});

test('a layout box moves only by its name tag', () => {
    const a = designer('a');
    const box = new ElementStub('control', a.root.surface, { id: 'row', layoutBox: 'true' });
    const tag = new ElementStub('tag', box, { moveTag: 'true' });
    const body = transfer(), grip = transfer();
    assert.equal(event(a.root, box, 'dragstart', { dataTransfer: body }).defaultPrevented, true);
    assert.deepEqual(body.types, []);
    assert.equal(event(a.root, tag, 'dragstart', { dataTransfer: grip }).defaultPrevented, false);
    assert.equal(grip.getData('application/x-blazorstudio-control'), 'row');
    dispose(a.root);
});

test('a drop in a Row goes before or after a child by pointer position', () => {
    const a = designer('a');
    const row = new ElementStub('control', a.root.surface, { id: 'row', dropParent: 'row', flow: 'row' });
    const child = (id, left) => Object.assign(new ElementStub('control', row, { id, parentId: 'row' }),
        { parentElement: row, getBoundingClientRect: () => ({ left, width: 100, top: 0, height: 40 }) });
    const children = [child('one', 0), child('two', 100)];
    row.querySelectorAll = () => children;
    globalThis.getComputedStyle = () => ({ flexDirection: 'row' });
    const dataTransfer = transfer();
    event(a.root, a.tool, 'dragstart', { dataTransfer });
    event(a.root, children[0], 'drop', { dataTransfer, clientX: 80, clientY: 10 });
    event(a.root, children[1], 'drop', { dataTransfer, clientX: 180, clientY: 10 });
    assert.deepEqual(a.calls, [['PlacePageControl', 'Button', null, 'row', 'two'], ['PlacePageControl', 'Button', null, 'row', null]]);
    // Dropping a child back into its own place is not an edit.
    const own = transfer();
    event(a.root, children[0], 'dragstart', { dataTransfer: own });
    event(a.root, children[0], 'drop', { dataTransfer: own, clientX: 20, clientY: 10 });
    assert.equal(a.calls.length, 2);
    delete globalThis.getComputedStyle;
    dispose(a.root);
});
