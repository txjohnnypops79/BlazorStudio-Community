// Shared designer interaction: each root owns listeners, drag state and its .NET reference.
const instances = new WeakMap();

export function mount(root, reference, options) {
    dispose(root);
    let settings = options;
    let drag = null;
    let stopped = false;
    const abort = new AbortController();
    const surface = () => root.querySelector('[data-designer-surface]');
    const inside = (element, selector) => {
        const match = element instanceof Element ? element.closest(selector) : null;
        return match && root.contains(match) ? match : null;
    };
    const call = (method, ...args) => {
        if (!stopped) reference.invokeMethodAsync(method, ...args).catch(error => {
            if (!stopped) console.error('Designer action failed:', error);
        });
    };
    const snap = (value, free) => free ? Math.round(value) : Math.round(value / settings.snap) * settings.snap;
    function cancelDrag(commit) {
        const current = drag;
        drag = null;
        if (!current) return;
        if (root.hasPointerCapture(current.pointerId)) root.releasePointerCapture(current.pointerId);
        if (commit && current.current && !settings.readOnly)
            call('SetBounds', current.id, current.current.x, current.current.y, current.current.w, current.current.h);
        else Object.assign(current.el.style, { left: current.x + 'px', top: current.y + 'px', width: current.w + 'px', height: current.h + 'px' });
    }
    function dragStart(event) {
        if (settings.readOnly) { event.preventDefault(); return; }
        const tool = inside(event.target, '[data-tool]');
        const component = inside(event.target, '[data-designer-surface] .dc-responsive');
        if (!tool && !component) return;
        event.dataTransfer.setData('application/x-blazorstudio-designer', root.dataset.designerScope);
        if (tool) {
            event.dataTransfer.setData('text/plain', tool.dataset.tool);
            event.dataTransfer.effectAllowed = 'copy';
        } else {
            event.dataTransfer.setData('application/x-blazorstudio-control', component.dataset.id);
            event.dataTransfer.effectAllowed = 'move';
        }
        event.stopPropagation();
    }
    function dragOver(event) {
        if (!settings.readOnly && inside(event.target, '[data-designer-surface]')) {
            event.preventDefault();
            event.dataTransfer.dropEffect = event.dataTransfer.types.includes('application/x-blazorstudio-control') ? 'move' : 'copy';
        }
    }
    function drop(event) {
        const targetSurface = inside(event.target, '[data-designer-surface]');
        if (!targetSurface) return;
        event.preventDefault();
        event.stopPropagation();
        if (settings.readOnly) return;
        const owner = event.dataTransfer.getData('application/x-blazorstudio-designer');
        if (owner && owner !== root.dataset.designerScope) return; // Never move IDs between documents.
        const kind = event.dataTransfer.getData('text/plain');
        if (targetSurface.dataset.layout === 'responsive') {
            const moved = event.dataTransfer.getData('application/x-blazorstudio-control');
            const target = inside(event.target, '.dc-responsive');
            const container = inside(event.target, '[data-drop-parent]');
            const parent = container?.dataset.dropParent || null;
            const before = target && (target.dataset.parentId || null) === parent && target.dataset.id !== parent ? target.dataset.id : null;
            call('PlacePageControl', kind || null, moved || null, parent, before);
        } else if (kind) {
            const bounds = targetSurface.getBoundingClientRect();
            call('AddControl', kind, snap(event.clientX - bounds.left, event.altKey), snap(event.clientY - bounds.top, event.altKey));
        }
    }
    function pointerDown(event) {
        if (event.button !== 0 || !inside(event.target, '[data-designer-surface]')) return;
        root.focus({ preventScroll: true });
        const tab = inside(event.target, '[data-select-id]');
        if (tab) { call('Select', tab.dataset.selectId); return; }
        const control = inside(event.target, '.dc');
        call('Select', control?.dataset.id || null);
        if (!control || settings.readOnly || surface()?.dataset.layout === 'responsive') return;
        const handle = inside(event.target, '.fs-handle');
        drag = {
            el: control, id: control.dataset.id, dir: handle?.dataset.dir || 'move', pointerId: event.pointerId,
            sx: event.clientX, sy: event.clientY,
            x: control.offsetLeft, y: control.offsetTop, w: control.offsetWidth, h: control.offsetHeight, current: null
        };
        root.setPointerCapture(event.pointerId);
        event.preventDefault();
    }
    function pointerMove(event) {
        const current = drag;
        if (!current || settings.readOnly) return;
        const dx = event.clientX - current.sx, dy = event.clientY - current.sy;
        if (!current.current && Math.abs(dx) + Math.abs(dy) < 3) return;
        let { x, y, w, h } = current;
        if (current.dir === 'move') {
            x = snap(current.x + dx, event.altKey); y = snap(current.y + dy, event.altKey);
        } else {
            if (current.dir.includes('e')) w = Math.max(settings.minimum, snap(current.x + current.w + dx, event.altKey) - current.x);
            if (current.dir.includes('s')) h = Math.max(settings.minimum, snap(current.y + current.h + dy, event.altKey) - current.y);
            if (current.dir.includes('w')) { x = Math.min(snap(current.x + dx, event.altKey), current.x + current.w - settings.minimum); w = current.x + current.w - x; }
            if (current.dir.includes('n')) { y = Math.min(snap(current.y + dy, event.altKey), current.y + current.h - settings.minimum); h = current.y + current.h - y; }
        }
        current.current = { x, y, w, h };
        Object.assign(current.el.style, { left: x + 'px', top: y + 'px', width: w + 'px', height: h + 'px' });
    }
    function doubleClick(event) {
        const tab = inside(event.target, '[data-designer-surface] [data-select-id]');
        const control = inside(event.target, '[data-designer-surface] .dc');
        if (tab) call('Select', tab.dataset.selectId);
        else if (control && !settings.readOnly) call('ControlDoubleClick', control.dataset.id);
    }
    function click(event) {
        // Built-in preview inputs must not mutate the document outside designer history.
        if (inside(event.target, '[data-designer-surface]') &&
            inside(event.target, 'a,button,input,textarea,select,label') && !inside(event.target, '[data-select-id]')) {
            event.preventDefault(); event.stopPropagation();
        }
    }
    function keyDown(event) {
        if (!settings.shortcuts || root.querySelector('.st-command-backdrop,dialog[open],.ws-welcome')) return;
        if (inside(event.target, '[data-tool]') && ['Enter', ' '].includes(event.key)) { event.preventDefault(); return; }
        const mod = event.ctrlKey || event.metaKey;
        let action = mod && event.key.toLowerCase() === 's' ? 'save' : event.key === 'F5' ? 'run' : null;
        if (!action) {
            if (!surface()?.getClientRects().length || inside(event.target, 'input,textarea,select,[contenteditable]')) return;
            if (inside(event.target, '[role="tablist"]') && ['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return;
            if (event.key === 'Escape') action = 'escape';
            if (!settings.readOnly) {
                if (mod && event.key.toLowerCase() === 'z') action = event.shiftKey ? 'redo' : 'undo';
                else if (mod && event.key.toLowerCase() === 'y') action = 'redo';
                else if (mod && event.key.toLowerCase() === 'd') action = 'duplicate';
                else if (!mod) action = ({ Delete: 'delete', Backspace: 'delete', ArrowLeft: 'left', ArrowRight: 'right', ArrowUp: 'up', ArrowDown: 'down' })[event.key] || action;
            }
        }
        if (action && (!settings.actions || settings.actions.includes(action))) { event.preventDefault(); event.stopPropagation(); call('KeyAction', action, event.shiftKey); }
    }
    const listen = (name, handler, capture = false) => root.addEventListener(name, handler, { signal: abort.signal, capture });
    listen('dragstart', dragStart); listen('dragover', dragOver); listen('drop', drop);
    listen('pointerdown', pointerDown); listen('pointermove', pointerMove);
    listen('pointerup', () => cancelDrag(true)); listen('pointercancel', () => cancelDrag(false));
    listen('dblclick', doubleClick); listen('click', click, true); listen('keydown', keyDown, true);
    instances.set(root, {
        update(next) { if (next.readOnly) cancelDrag(false); settings = next; },
        dispose() { stopped = true; cancelDrag(false); abort.abort(); reference = null; }
    });
}

export function update(root, settings) { instances.get(root)?.update(settings); }
export function dispose(root) { instances.get(root)?.dispose(); instances.delete(root); }
