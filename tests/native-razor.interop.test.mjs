import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { webcrypto } from 'node:crypto';

globalThis.crypto ??= webcrypto;
const source = await readFile(new URL('../src/BlazorStudio.Core/wwwroot/native-razor-designer.js', import.meta.url), 'utf8');
const { mount, render, select, dispose, snapValue, alignBox, arrange } = await import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));
class ElementStub extends EventTarget {
    constructor(dataset = {}, parent = null) { super(); this.dataset = dataset; this.parentElement = parent; this.disabled = false; this.attributes = new Set(); }
    closest(selector) {
        const keys = selector.includes('data-native-resize') ? ['nativeResize', 'nativeMove'] : selector.includes('data-native-move') ? ['nativeMove'] : selector === '[data-native-tag]' ? ['nativeTag'] : ['nativeId'];
        return keys.some(key => this.dataset[key]) ? this : this.parentElement?.closest(selector) ?? null;
    }
    toggleAttribute(name, value) { if (value) this.attributes.add(name); else this.attributes.delete(name); }
    getBoundingClientRect() { return { top: 100, height: 80 }; }
}
function instance() {
    const root = new ElementStub(), frame = new ElementStub(), doc = new ElementStub();
    const container = new ElementStub({ nativeId: '10', nativeContainer: 'true' }), child = new ElementStub({ nativeId: '30' }, container);
    const tool = new ElementStub({ nativeTag: 'button' });
    doc.querySelectorAll = () => [container, child]; frame.contentDocument = doc;
    const calls = [];
    mount(root, frame, { invokeMethodAsync: async (...args) => { calls.push(args); } });
    render(root, '<section></section>', null); event(frame, frame, 'load');
    return { root, frame, doc, container, child, tool, calls };
}
function event(root, target, name, values = {}) {
    const event = new Event(name, { cancelable: true }); Object.defineProperty(event, 'target', { value: target }); Object.assign(event, values); root.dispatchEvent(event); return event;
}
function transfer() { const data = new Map(); return { types: [], setData(key, value) { data.set(key, value); this.types.push(key); }, getData(key) { return data.get(key) ?? ''; } }; }

test('native selection, double-click and keyboard actions belong to the frame owner', () => {
    const a = instance(), b = instance();
    event(a.doc, a.child, 'click'); event(a.doc, a.child, 'dblclick'); event(a.doc, a.child, 'keydown', { key: 'Delete' });
    assert.deepEqual(a.calls, [['SelectNative', '30'], ['DoubleClickNative', '30'], ['DeleteNative']]); assert.equal(b.calls.length, 0);
    select(a.root, '10'); assert.equal(a.container.attributes.has('data-native-selected'), true); assert.equal(a.child.attributes.has('data-native-selected'), false);
    dispose(a.root); dispose(b.root);
});
test('toolbox drops nest into compiler-identified elements and reject other designers', () => {
    const a = instance(), b = instance(), dataTransfer = transfer();
    event(a.root, a.tool, 'dragstart', { dataTransfer });
    assert.equal(event(a.doc, a.container, 'dragover', { dataTransfer }).defaultPrevented, true);
    event(b.doc, b.container, 'drop', { dataTransfer }); assert.equal(b.calls.length, 0);
    event(a.doc, a.container, 'drop', { dataTransfer }); assert.deepEqual(a.calls, [['DropNative', null, '10', null, 'button']]);
    dispose(a.root); dispose(b.root);
});
test('existing source elements carry move and sibling order requests', () => {
    const a = instance(), dataTransfer = transfer();
    event(a.doc, a.child, 'dragstart', { dataTransfer }); event(a.doc, a.child, 'drop', { dataTransfer, shiftKey: true });
    assert.deepEqual(a.calls, [['DropNative', '30', '10', '30', null]]);
    dispose(a.root);
});

test('ordinary drops on content reorder before it and clear their indicator', () => {
    const a = instance(), dataTransfer = transfer();
    event(a.root, a.tool, 'dragstart', { dataTransfer });
    event(a.doc, a.child, 'dragover', { dataTransfer, clientY: 140 });
    assert.equal(a.child.dataset.nativeDrop, 'before');
    event(a.doc, a.child, 'drop', { dataTransfer, clientY: 140 });
    assert.deepEqual(a.calls, [['DropNative', null, '10', '30', 'button']]);
    assert.equal(a.child.dataset.nativeDrop, undefined);
    dispose(a.root);
});

test('container top edges insert before while the middle accepts children', () => {
    const a = instance(), dataTransfer = transfer();
    event(a.root, a.tool, 'dragstart', { dataTransfer });
    event(a.doc, a.container, 'drop', { dataTransfer, clientY: 102 });
    event(a.doc, a.container, 'drop', { dataTransfer, clientY: 140 });
    assert.deepEqual(a.calls, [['DropNative', null, null, '10', 'button'], ['DropNative', null, '10', null, 'button']]);
    dispose(a.root);
});
test('the lower half of a control drops before the next control', () => {
    const a = instance(), dataTransfer = transfer(), next = new ElementStub({ nativeId: '40' }, a.container);
    a.child.nextElementSibling = next;
    event(a.root, a.tool, 'dragstart', { dataTransfer });
    event(a.doc, a.child, 'dragover', { dataTransfer, clientY: 170 });
    assert.equal(a.child.dataset.nativeDrop, 'after');
    event(a.doc, a.child, 'drop', { dataTransfer, clientY: 170 });
    assert.deepEqual(a.calls, [['DropNative', null, '10', '40', 'button']]);
    dispose(a.root);
});
test('pressing a built-in input component acts on the element that holds it', () => {
    const a = instance(), input = new ElementStub({ nativeBoundary: '', nativeFormControl: 'InputText' }, a.child);
    event(a.doc, input, 'click');
    assert.deepEqual(a.calls, [['SelectNative', '30']]);
    dispose(a.root);
});

test('a press reports its selection on release so a drag never waits for the property panel', () => {
    const a = instance(), pointer = { button: 0, isPrimary: true, pointerId: 1, clientX: 5, clientY: 5 };
    a.child.style = {}; a.doc.defaultView = { getComputedStyle: () => ({ position: 'static' }) };
    event(a.doc, a.child, 'pointerdown', pointer);
    assert.equal(a.child.attributes.has('data-native-selected'), true);
    assert.equal(a.calls.length, 0);
    event(a.doc, a.child, 'pointerup', pointer);
    assert.deepEqual(a.calls, [['SelectNative', '30']]);
    dispose(a.root);
});

test('dragging a control in page flow moves it freely and Shift reorders it instead', async () => {
    const saved = () => new Promise(resolve => setTimeout(resolve));
    const a = instance(), pointer = { button: 0, buttons: 1, isPrimary: true, pointerId: 1, clientX: 5, clientY: 5 };
    a.child.style = { cssText: 'color:red' };
    a.child.hasAttribute = () => false;
    a.doc.documentElement = Object.assign(new ElementStub(), { setPointerCapture() {}, hasPointerCapture: () => false });
    a.doc.elementFromPoint = () => a.container;
    // A static control can carry a left value that has no effect yet.
    a.doc.defaultView = { getComputedStyle: () => ({ position: 'static', left: '10px' }) };
    event(a.doc, a.child, 'pointerdown', pointer);
    event(a.doc, a.child, 'pointermove', { ...pointer, clientX: 25, clientY: -35 });
    assert.deepEqual([a.child.style.position, a.child.style.left, a.child.style.top], ['relative', '20px', '-40px']);
    assert.equal(a.container.dataset.nativeDrop, undefined);
    event(a.doc, a.child, 'pointerup', { ...pointer, clientX: 25, clientY: -35 });
    assert.deepEqual(a.calls, [['SelectNative', '30'],
        ['MoveFreeNative', [{ id: '30', left: 20, top: -40, translate: false, inline: false }]]]);
    assert.equal(a.child.style.left, '20px', 'The control stays where it was dropped while it is saved.');
    event(a.doc, a.child, 'click');
    event(a.doc, a.child, 'click');
    assert.equal(a.calls.length, 2, 'Later actions wait for the save.');
    await saved();
    assert.deepEqual(a.calls.at(-1), ['SelectNative', '30']);
    assert.equal(a.child.style.cssText, 'color:red', 'A refused save puts the control back.');
    a.calls.length = 0;
    event(a.doc, a.child, 'pointerdown', pointer);
    event(a.doc, a.child, 'pointermove', { ...pointer, clientX: 25 });
    event(a.doc, a.child, 'pointerup', pointer);
    assert.equal(a.calls.some(call => call[0] === 'MoveFreeNative'), false, 'A control dropped where it started changes nothing.');
    event(a.doc, a.child, 'pointerdown', pointer);
    // Skip the drawn copy; only the drop is under test.
    a.child.getBoundingClientRect = () => ({ left: 0, top: 0, width: 10, height: 10 });
    a.child.cloneNode = () => Object.assign(new ElementStub(), { style: { setProperty() {} }, querySelectorAll: () => [], getAttributeNames: () => [] });
    a.child.querySelectorAll = () => [];
    a.doc.defaultView.getComputedStyle = () => ({ position: 'static', getPropertyValue: () => '' });
    a.doc.createElement = () => ({ style: {}, setAttribute() {}, appendChild() {}, remove() {} });
    a.doc.body = { appendChild() {} };
    event(a.doc, a.child, 'pointermove', { ...pointer, clientX: 25, clientY: 140, shiftKey: true });
    assert.equal(a.container.dataset.nativeDrop, 'inside');
    event(a.doc, a.child, 'pointerup', { ...pointer, clientX: 25, clientY: 140, shiftKey: true });
    assert.deepEqual(a.calls.at(-1), ['DropNative', '30', '10', null, null]);
    dispose(a.root);
});

test('reloading a frame aborts its old listeners and disposing leaves peers usable', () => {
    const a = instance(), b = instance(), oldDoc = a.doc;
    const nextDoc = new ElementStub(); nextDoc.querySelectorAll = () => []; a.frame.contentDocument = nextDoc;
    event(a.frame, a.frame, 'load'); event(oldDoc, a.child, 'click'); assert.equal(a.calls.length, 0);
    dispose(a.root); event(nextDoc, a.child, 'click'); event(b.doc, b.child, 'click');
    assert.equal(a.calls.length, 0); assert.deepEqual(b.calls, [['SelectNative', '30']]); dispose(b.root);
});
test('remounting cannot duplicate root drag listeners', () => {
    const a = instance(), next = [];
    mount(a.root, a.frame, { invokeMethodAsync: async (...args) => { next.push(args); } }); event(a.frame, a.frame, 'load');
    event(a.doc, a.child, 'click'); assert.equal(a.calls.length, 0); assert.deepEqual(next, [['SelectNative', '30']]); dispose(a.root);
});

test('starting a frame replacement immediately disconnects old document listeners', () => {
    const a = instance();
    render(a.root, '<p>Replacement</p>', '30');
    event(a.doc, a.child, 'click');
    event(a.doc, a.child, 'keydown', { key: 'Delete' });
    assert.equal(a.calls.length, 0);
    select(a.root, '30');
    event(a.frame, a.frame, 'load');
    event(a.doc, a.child, 'click');
    assert.deepEqual(a.calls, [['SelectNative', '30']]);
    dispose(a.root);
});

test('modifier selection, Delete and Escape stay inside the selected designer', () => {
    const a = instance(), b = instance();
    event(a.doc, a.container, 'click');
    event(a.doc, a.child, 'click', { ctrlKey: true });
    assert.deepEqual(a.calls.at(-1), ['SelectManyNative', ['10', '30']]);
    assert.ok(a.container.attributes.has('data-native-selected') && a.child.attributes.has('data-native-selected'));
    event(a.root, a.tool, 'keydown', { key: 'Delete' });
    assert.equal(a.calls.length, 2);
    event(a.doc, a.child, 'keydown', { key: 'Delete' });
    assert.deepEqual(a.calls.at(-1), ['DeleteNative']);
    event(a.doc, a.child, 'keydown', { key: 'Escape' });
    assert.deepEqual(a.calls.at(-1), ['SelectNative', null]);
    assert.equal(b.calls.length, 0);
    dispose(a.root); dispose(b.root);
});

test('snap keeps free movement when disabled and rounds coordinates when enabled', () => {
    assert.equal(snapValue(19, 0), 19);
    assert.equal(snapValue(19, 8), 16);
    assert.equal(snapValue(-19, 8), -16);
    assert.equal(snapValue(25, 8), 24);
});

test('a dragged control lines up with nearby edges and centers', () => {
    const box = { left: 0, top: 0, right: 40, bottom: 20 }, other = { left: 100, top: 200, right: 200, bottom: 300 };
    assert.equal(alignBox(box, [other], 97, 50).x.delta, 100);
    assert.equal(alignBox(box, [other], 97, 50).y, null);
    assert.deepEqual([alignBox(box, [other], 128, 242).x.delta, alignBox(box, [other], 128, 242).y.delta], [130, 240]);
    assert.equal(alignBox(box, [other], 157, 0).x.delta, 160);
    // Only the edge under the resize handle lines up.
    assert.deepEqual([alignBox(box, [other], 62, 198, [1, 0]).x.delta, alignBox(box, [other], 62, 198, [1, 0]).y], [60, null]);
    assert.equal(alignBox(box, [other], 98, 0, [1, 0]).x, null);
});

test('alignment anchors the first selection and distribution equalizes gaps', () => {
    const a = instance();
    const parent = { parentElement: null };
    const items = [0, 40, 200].map((left, index) => ({
        id: String(index), parentElement: parent, offsetParent: parent, style: { transform: '' },
        hasAttribute: () => false, classList: { contains: () => false },
        getBoundingClientRect: () => ({ left, right: left + 20, top: 10, bottom: 30, width: 20, height: 20 }),
        computed: { position: 'absolute', transform: 'none', left: left + 'px', top: '10px', right: 'auto', bottom: 'auto' }
    }));
    a.doc.querySelector = selector => items.find(item => selector.includes('"' + item.id + '"'));
    a.doc.defaultView = { getComputedStyle: item => item.computed ?? { transform: 'none' } };
    assert.deepEqual(arrange(a.root, ['0', '1', '2'], 'distribute-x').map(p => p.left), [0, 100, 200]);
    assert.deepEqual(arrange(a.root, ['1', '0', '2'], 'left').map(p => p.left), [40, 40, 40]);
    assert.throws(() => arrange(a.root, ['0', '1'], 'distribute-y'), /three/);
    items[1].computed.position = 'static';
    assert.throws(() => arrange(a.root, ['0', '1'], 'left'), /Absolute or Fixed/);
    items[1].computed.position = 'absolute'; items[1].computed.transform = 'scale(2)';
    assert.throws(() => arrange(a.root, ['0', '1'], 'left'), /transformed/);
    dispose(a.root);
});
