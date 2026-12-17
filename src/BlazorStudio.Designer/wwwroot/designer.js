// Shared designer interaction: each root owns listeners, drag state and its .NET reference.
const instances = new WeakMap();

export function mount(root, reference, options) {
    dispose(root);
    let settings = options;
    let drag = null;
    let draggingId = null;
    let dropMarker = null;
    let press = null;
    let sawDrag = false;
    let placing = false;
    let sourceEl = null;
    let sourceTimer = 0;
    let stopped = false;
    let lineMarker = null; // The drop line in a layout box with a direction.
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
    const pageControls = () => [...(surface()?.querySelectorAll?.('.dc-responsive') || [])];
    const controlById = id => id ? pageControls().find(node => node.dataset.id === id) || null : null;
    function clearDropMarker() {
        if (dropMarker) delete dropMarker.dataset.pageDrop;
        dropMarker = null;
    }
    function showDropMarker(place) {
        const node = place?.node && root.contains(place.node) ? place.node : null;
        if (node === dropMarker && node?.dataset.pageDrop === place.where) return;
        clearDropMarker();
        if (!node || !place.where) return;
        dropMarker = node;
        node.dataset.pageDrop = place.where;
    }
    // The dragover target is already the element under the pointer. elementsFromPoint
    // during dragover asks the browser to hit-test again, and Chromium can re-enter
    // dragover from that hit-test until the page stops painting. Walk from the event
    // target instead, skipping the control that is being dragged.
    function controlUnder(event) {
        let node = event.target instanceof Element ? event.target : null;
        while (node && root.contains(node)) {
            const control = inside(node, '.dc-responsive');
            if (!control) return null;
            if (control.dataset.id !== draggingId) return control;
            node = control.parentElement;
        }
        return null;
    }
    function armSource(el) {
        sourceEl = el;
        const id = draggingId;
        clearTimeout(sourceTimer);
        // Apply after dragstart returns so the browser keeps the drag session.
        sourceTimer = setTimeout(() => {
            sourceTimer = 0;
            if (draggingId === id && sourceEl === el) el.classList?.add('dc-drag-source');
        }, 0);
    }
    function clearSource() {
        clearTimeout(sourceTimer);
        sourceTimer = 0;
        sourceEl?.classList?.remove('dc-drag-source');
        sourceEl = null;
    }
    function boxOf(node) {
        return node.getBoundingClientRect?.() || { top: 0, bottom: 0, left: 0, right: 0, width: 0, height: 0 };
    }
    function siblingsOf(parentId, exceptId) {
        const parent = parentId || '';
        return pageControls().filter(node => (node.dataset.parentId || '') === parent && node.dataset.id !== exceptId);
    }
    function nextSiblingId(node) {
        const siblings = siblingsOf(node.dataset.parentId, draggingId);
        const index = siblings.findIndex(item => item.dataset.id === node.dataset.id);
        return index < 0 ? null : siblings[index + 1]?.dataset.id || null;
    }
    function placeInside(parent, node, clientX, clientY) {
        let before = null;
        for (const child of siblingsOf(parent, draggingId)) {
            const box = boxOf(child);
            const sameRow = clientY >= box.top - 2 && clientY <= box.bottom + 2;
            // On one row, the pointer's side picks the order. Below a row, the control follows that row.
            if (sameRow ? clientX < box.left + box.width / 2 : clientY < box.top + box.height / 2) { before = child.dataset.id; break; }
        }
        return { parent, before, node, where: 'inside' };
    }
    // Downward drag lands below the control under the pointer. An upward drag lands above it.
    // The whole card, including its edges, accepts the control inside that card.
    function placeFromPointer(event) {
        const point = event.target instanceof Element ? event.target : null;
        const host = point ? inside(point, '[data-drop-parent]') : null;
        if (host?.dataset.flow && host.dataset.dropParent !== draggingId) return flowDrop(host, event);
        const hit = controlUnder(event);
        if (hit && hit.dataset.dropParent === hit.dataset.id) {
            const inner = point ? inside(point, '[data-drop-parent]') : null;
            if (inner && inner !== hit && hit.contains(inner)) return placeInside(inner.dataset.dropParent, inner, event.clientX, event.clientY);
            return placeInside(hit.dataset.id, hit, event.clientX, event.clientY);
        } else if (!hit) {
            const host = point ? inside(point, '[data-drop-parent]') : null;
            if (host?.dataset.dropParent) return placeInside(host.dataset.dropParent, host, event.clientX, event.clientY);
            return { parent: null, before: null, node: null, where: null };
        }
        const target = hit;
        const parent = target.dataset.parentId || null;
        const dragged = controlById(draggingId);
        const sameParent = !!dragged && (dragged.dataset.parentId || null) === parent;
        const draggedBox = dragged ? boxOf(dragged) : null;
        const targetBox = boxOf(target);
        const after = sameParent ? event.clientY > draggedBox.top + 4 : event.clientY >= targetBox.top + targetBox.height / 2;
        return { parent, before: after ? nextSiblingId(target) : target.dataset.id, node: target, where: after ? 'after' : 'before' };
    }
    // A layout box with a direction places a drop by pointer position along that direction.
    function flowDrop(container, event) {
        const parent = container.dataset.dropParent;
        const all = [...container.querySelectorAll('.dc-responsive')].filter(item => item.dataset.parentId === parent);
        const items = all.filter(item => item.dataset.id !== draggingId);
        // Rows stack on a phone-sized page, so ask the browser which way the children run.
        const row = all.length ? getComputedStyle(all[0].parentElement).flexDirection === 'row' : container.dataset.flow === 'row';
        const found = items.findIndex(item => {
            const box = boxOf(item);
            return row ? event.clientX < box.left + box.width / 2 : event.clientY < box.top + box.height / 2;
        });
        const index = found < 0 ? items.length : found;
        const unchanged = !!draggingId && index === all.findIndex(item => item.dataset.id === draggingId);
        return { parent, before: items[index]?.dataset.id ?? null, node: null, where: null, flow: { container, items, row, index }, unchanged };
    }
    function hideLineMarker() { lineMarker?.remove(); lineMarker = null; }
    function showLineMarker({ container, items, row, index }) {
        const outer = boxOf(container);
        let box = { left: outer.left, top: outer.top, width: outer.width, height: outer.height };
        if (items.length) {
            const before = items[index - 1] && boxOf(items[index - 1]), after = items[index] && boxOf(items[index]);
            const near = before ?? after;
            if (row) box = { left: (before && after ? (before.right + after.left) / 2 : before ? before.right + 3 : after.left - 3) - 1.5, top: near.top, width: 3, height: near.height };
            else box = { left: near.left, top: (before && after ? (before.bottom + after.top) / 2 : before ? before.bottom + 3 : after.top - 3) - 1.5, width: near.width, height: 3 };
        }
        // Keep the marker outside the page tree that Blazor owns.
        if (!lineMarker) {
            lineMarker = document.createElement('div');
            lineMarker.dataset.designerDropMarker = 'true';
            document.body.append(lineMarker);
        }
        lineMarker.style.cssText = 'position:fixed;z-index:2000;pointer-events:none;box-sizing:border-box;' +
            (items.length ? 'background:#2563eb;' : 'border:2px solid #2563eb;') +
            `left:${box.left}px;top:${box.top}px;width:${box.width}px;height:${box.height}px`;
    }
    function dropAccepted(place) {
        if (!place || !draggingId || !place.parent) return !!place;
        if (place.parent === draggingId) return false;
        const dragged = controlById(draggingId);
        const parent = controlById(place.parent);
        return !dragged || !parent || !dragged.contains(parent);
    }
    function dragStart(event) {
        if (settings.readOnly) { event.preventDefault(); return; }
        const tool = inside(event.target, '[data-tool]');
        const component = inside(event.target, '[data-designer-surface] .dc-responsive');
        if (!tool && !component) return;
        // A layout box moves only by its name tag. Stop here so its parent does not move instead.
        if (!tool && component.dataset.layoutBox && !inside(event.target, '[data-move-tag]')) {
            event.preventDefault(); event.stopPropagation(); return;
        }
        event.dataTransfer.setData('application/x-blazorstudio-designer', root.dataset.designerScope);
        if (tool) {
            draggingId = null;
            event.dataTransfer.setData('text/plain', tool.dataset.tool);
            event.dataTransfer.effectAllowed = 'copy';
        } else {
            sawDrag = true;
            draggingId = component.dataset.id;
            armSource(component);
            event.dataTransfer.setData('application/x-blazorstudio-control', component.dataset.id);
            event.dataTransfer.effectAllowed = 'move';
            if (component.dataset.layoutBox) event.dataTransfer.setDragImage?.(component, 8, 8);
        }
        event.stopPropagation();
    }
    function dragOver(event) {
        if (settings.readOnly || !inside(event.target, '[data-designer-surface]')) return;
        event.preventDefault();
        event.dataTransfer.dropEffect = event.dataTransfer.types.includes('application/x-blazorstudio-control') ? 'move' : 'copy';
        if (surface()?.dataset.layout !== 'responsive' || placing) return;
        placing = true;
        try {
            const place = placeFromPointer(event);
            if (place.flow) {
                clearDropMarker();
                if (!place.unchanged && dropAccepted(place)) showLineMarker(place.flow); else hideLineMarker();
            } else {
                hideLineMarker();
                if (dropAccepted(place)) showDropMarker(place);
                else clearDropMarker();
            }
        } finally {
            placing = false;
        }
    }
    function drop(event) {
        const targetSurface = inside(event.target, '[data-designer-surface]');
        if (!targetSurface) return;
        event.preventDefault();
        event.stopPropagation();
        const place = targetSurface.dataset.layout === 'responsive' ? placeFromPointer(event) : null;
        const accepted = place == null || (!place.unchanged && dropAccepted(place)); // Dropped back where it was is not an edit.
        const moved = event.dataTransfer.getData('application/x-blazorstudio-control') || draggingId;
        clearDropMarker();
        hideLineMarker();
        draggingId = null;
        if (settings.readOnly) return;
        const owner = event.dataTransfer.getData('application/x-blazorstudio-designer');
        if (owner && owner !== root.dataset.designerScope) return; // Never move IDs between documents.
        const kind = event.dataTransfer.getData('text/plain');
        if (targetSurface.dataset.layout === 'responsive') {
            if (!accepted) return;
            call('PlacePageControl', kind || null, moved || null, place.parent, place.before);
        } else if (kind) {
            const bounds = targetSurface.getBoundingClientRect();
            call('AddControl', kind, snap(event.clientX - bounds.left, event.altKey), snap(event.clientY - bounds.top, event.altKey));
        }
    }
    function dragEnd() {
        sawDrag = false;
        press = null;
        clearSource();
        draggingId = null;
        clearDropMarker();
        hideLineMarker();
    }
    function dragLeave(event) { if (!event.relatedTarget || !root.contains(event.relatedTarget)) hideLineMarker(); }
    function finishPress() {
        // A responsive drag used to select on pointerdown. That redraws the surface
        // while the browser is still dragging and is what locked the page.
        if (press && !sawDrag) call('Select', press.id);
        press = null;
    }
    function pointerDown(event) {
        if (event.button !== 0 || !inside(event.target, '[data-designer-surface]')) return;
        root.focus({ preventScroll: true });
        const tab = inside(event.target, '[data-select-id]');
        if (tab) { call('Select', tab.dataset.selectId); return; }
        const control = inside(event.target, '.dc');
        if (surface()?.dataset.layout === 'responsive') {
            press = { id: control?.dataset.id || null };
            sawDrag = false;
            return;
        }
        call('Select', control?.dataset.id || null);
        if (!control || settings.readOnly) return;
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
    listen('dragstart', dragStart); listen('dragover', dragOver); listen('drop', drop); listen('dragend', dragEnd); listen('dragleave', dragLeave);
    listen('pointerdown', pointerDown); listen('pointermove', pointerMove);
    listen('pointerup', () => { finishPress(); cancelDrag(true); }); listen('pointercancel', () => { press = null; cancelDrag(false); });
    listen('dblclick', doubleClick); listen('click', click, true); listen('keydown', keyDown, true);
    instances.set(root, {
        update(next) { if (next.readOnly) cancelDrag(false); settings = next; },
        dispose() { stopped = true; clearSource(); cancelDrag(false); hideLineMarker(); abort.abort(); reference = null; }
    });
}

export function update(root, settings) { instances.get(root)?.update(settings); }
export function dispose(root) { instances.get(root)?.dispose(); instances.delete(root); }
