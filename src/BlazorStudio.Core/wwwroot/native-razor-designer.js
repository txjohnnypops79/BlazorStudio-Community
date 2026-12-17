const instances = new WeakMap();
const ghostStyles = ['display', 'flex-direction', 'align-items', 'justify-content', 'gap', 'padding', 'color', 'background-color', 'border', 'border-radius',
    'font-family', 'font-size', 'font-weight', 'font-style', 'line-height', 'letter-spacing', 'text-align', 'text-transform', 'white-space'];
export function mount(root, frame, dotnet) {
    dispose(root);
    const state = { root, frame, dotnet, scroll: null, stopped: false, abort: new AbortController(), inner: null, token: crypto.randomUUID(), selected: null, ids: [] };
    state.call = (method, ...args) => { if (!state.stopped) state.dotnet.invokeMethodAsync(method, ...args).catch(error => { if (!state.stopped) console.error('Source designer action failed:', error); }); };
    instances.set(root, state);
    root.addEventListener('dragstart', event => {
        const item = event.target.closest('[data-native-tag]');
        if (item && !item.disabled) event.dataTransfer.setData('application/x-native-razor', JSON.stringify({ token: state.token, tag: item.dataset.nativeTag }));
    }, { signal: state.abort.signal });
    frame.addEventListener('load', () => attach(state), { signal: state.abort.signal });
}
function attach(state) {
    state.inner?.abort();
    state.inner = new AbortController();
    const doc = state.frame.contentDocument;
    if (!doc) return;
    const listen = (name, callback) => doc.addEventListener(name, callback, { signal: state.inner.signal });
    const canvas = state.frame.parentElement;
    const panning = () => canvas?.dataset.pan === 'true';
    const busy = () => rootBusy(state);
    let pan;
    listen('pointerdown', event => {
        if (!panning() || event.button !== 0 || !event.isPrimary) return;
        const targets = [];
        // Scroll the panel under the pointer first (for example an open modal).
        // When it reaches its edge, pass the remaining distance to the canvas.
        for (let node = event.target; node && node !== doc.documentElement; node = node.parentElement) {
            const style = doc.defaultView.getComputedStyle(node);
            if ([style.overflowY, style.overflowX].some(value => ['auto', 'scroll'].includes(value))) targets.push(node);
        }
        if (doc.scrollingElement && !targets.includes(doc.scrollingElement)) targets.push(doc.scrollingElement);
        targets.push(canvas);
        pan = { targets, x: event.screenX, y: event.screenY, pointer: event.pointerId };
        doc.documentElement.setPointerCapture(event.pointerId);
        event.preventDefault();
    });
    listen('pointermove', event => {
        if (pan?.pointer !== event.pointerId) return;
        let dx = pan.x - event.screenX, dy = pan.y - event.screenY;
        pan.x = event.screenX;
        pan.y = event.screenY;
        for (const target of pan.targets) {
            const x = target.scrollLeft, y = target.scrollTop;
            target.scrollBy({ left: dx, top: dy, behavior: 'instant' });
            dx -= target.scrollLeft - x;
            dy -= target.scrollTop - y;
            if (!dx && !dy) break;
        }
    });
    for (const name of ['pointerup', 'pointercancel', 'lostpointercapture'])
        listen(name, () => { pan = null; });
    // A preview label or a skeleton cell has no source span. Do not redirect a
    // click or drop there to an editable ancestor outside its component.
    const owner = node => node?.closest('[data-native-id], [data-native-boundary], .native-readonly') ?? null;
    // A built-in input component (InputText and similar) is drawn as a read-only
    // control. Pressing it selects the HTML element that holds it.
    const targetOf = target => {
        const hit = owner(target);
        if (hit?.dataset.nativeFormControl && hit.dataset.nativeFormControl !== 'EditForm') {
            const holder = owner(hit.parentElement);
            if (holder?.dataset.nativeId) return holder;
        }
        // Once a component has moved, the div that holds its offset stands in for it.
        if (hit && !hit.dataset.nativeId && hit.parentElement?.dataset.nativeWrapper) return hit.parentElement;
        return hit;
    };
    let dropTarget;
    let moving, suppressClick = false, pointerSelected = false;
    // Selecting a control redraws the property panel, which holds up the canvas.
    // A press marks the control at once and reports it when the pointer is
    // released, so a drag never waits for that redraw.
    let unreported = false;
    const reportSelection = () => {
        unreported = false;
        if (state.ids.length > 1) state.call('SelectManyNative', state.ids);
        else state.call('SelectNative', state.selected);
    };
    const reportPressed = () => { if (unreported) reportSelection(); };
    const choose = (id, toggle = false, keepGroup = false, pressed = false) => {
        if (toggle && id) state.ids = state.ids.includes(id) ? state.ids.filter(value => value !== id) : [...state.ids, id].slice(0, 200);
        else if (!keepGroup || !state.ids.includes(id)) state.ids = id ? [id] : [];
        state.selected = state.ids.at(-1) ?? null;
        applySelection(state);
        if (pressed) unreported = true; else reportSelection();
    };
    const focusCanvas = () => {
        state.frame.focus?.();
        if (doc.body) { doc.body.tabIndex = -1; doc.body.focus?.({ preventScroll: true }); }
    };
    const clearDrop = () => {
        if (dropTarget) delete dropTarget.dataset.nativeDrop;
        dropTarget = null;
    };
    // The next editable sibling in the same component scope, if there is one.
    const nextSibling = item => {
        for (let node = item.nextElementSibling; node; node = node.nextElementSibling)
            if (node.dataset?.nativeId) return node;
        return null;
    };
    const dropLocation = event => {
        const target = targetOf(event.target);
        // Never drop inside the div that holds a moved component's offset.
        const item = target?.parentElement?.dataset?.nativeWrapper ? target.parentElement : target;
        if (!item?.dataset.nativeId) return { item, parent: null, before: null };
        const bounds = item.getBoundingClientRect();
        const parent = item.parentElement?.closest('[data-native-id]') ?? null;
        // Text and inputs cannot contain another control. The top half of one
        // drops before it and the bottom half drops after it. A container uses
        // thin top and bottom edges for the same actions; its middle accepts
        // children. Shift always drops before.
        const container = item.dataset.nativeContainer === 'true';
        const edge = container ? Math.min(14, bounds.height / 4) : bounds.height / 2;
        const topEdge = event.clientY >= bounds.top && event.clientY < bounds.top + edge;
        const bottomEdge = !topEdge && event.clientY > bounds.top + bounds.height - edge;
        if (!event.shiftKey && bottomEdge) {
            const next = nextSibling(item);
            if (next) return { item, parent, before: next, after: true };
        }
        if (event.shiftKey || !container || topEdge || bottomEdge) return { item, parent, before: item };
        return { item, parent: item, before: null };
    };
    const showDrop = location => {
        const item = location.item?.dataset.nativeId ? location.item : null;
        const side = location.after ? 'after' : location.before ? 'before' : 'inside';
        // Most moves stay over the same target. Leave the page alone for those.
        if (item && item === dropTarget && item.dataset.nativeDrop === side) return;
        clearDrop();
        if (item) {
            dropTarget = item;
            item.dataset.nativeDrop = side;
        }
    };
    // While a control is dragged, a see-through copy follows the pointer and the
    // original fades. The copy has no designer ids, ignores the pointer and is
    // removed when the drag ends.
    const showGhost = gesture => {
        const bounds = gesture.item.getBoundingClientRect();
        const copy = gesture.item.cloneNode(true);
        // Rules such as ".header h1" stop matching once the copy leaves its
        // parent. Carry the look over so the copy matches what was picked up.
        const originals = [gesture.item, ...gesture.item.querySelectorAll('*')].slice(0, 200);
        const copies = [copy, ...copy.querySelectorAll('*')];
        const looks = originals.map(node => {
            const style = doc.defaultView.getComputedStyle(node);
            return ghostStyles.map(name => [name, style.getPropertyValue(name)]);
        });
        looks.forEach((look, index) => { for (const [name, value] of look) copies[index].style?.setProperty(name, value); });
        for (const node of copies)
            for (const name of [...node.getAttributeNames()])
                if (name.startsWith('data-native') || name === 'id' || name === 'name' || name === 'for') node.removeAttribute(name);
        copy.style.margin = '0';
        copy.style.width = `${bounds.width}px`;
        copy.style.maxWidth = 'none';
        copy.style.boxSizing = 'border-box';
        const ghost = doc.createElement('div');
        ghost.className = 'native-drag-ghost';
        ghost.setAttribute('aria-hidden', 'true');
        ghost.inert = true;
        ghost.style.cssText = `left:${bounds.left}px;top:${bounds.top}px;width:${bounds.width}px;min-height:${bounds.height}px`;
        ghost.appendChild(copy);
        doc.body.appendChild(ghost);
        gesture.ghost = ghost;
        gesture.originalOpacity = gesture.item.style.opacity;
        gesture.item.style.opacity = '0.35';
        doc.documentElement.dataset.nativeDragging = 'true';
        state.updateHandles?.();
    };
    const moveGhost = (gesture, event) => {
        if (gesture.ghost) gesture.ghost.style.transform = `translate(${event.clientX - gesture.x}px, ${event.clientY - gesture.y}px)`;
    };
    const hideGhost = gesture => {
        if (!gesture?.ghost) return;
        gesture.ghost.remove();
        gesture.ghost = null;
        gesture.item.style.opacity = gesture.originalOpacity;
        delete doc.documentElement.dataset.nativeDragging;
        state.updateHandles?.();
    };
    // A drop on the dragged control itself, or inside it, changes nothing.
    const insideDragged = (gesture, location) => {
        const dragged = gesture.group ? gesture.group.map(box => box.item) : state.ids.length > 1
            ? state.ids.map(id => doc.querySelector(`[data-native-id="${id}"]`)).filter(Boolean) : [gesture.item];
        return !!location.item && dragged.some(item => item === location.item || item.contains?.(location.item));
    };
    const moveTo = (id, location) => {
        if (location.item && !location.item.dataset.nativeId) state.call('UnsupportedDrop');
        else if (state.ids.length > 1) state.call('MoveSelectionNative', state.ids, location.parent?.dataset.nativeId ?? null, location.before?.dataset.nativeId ?? null);
        else state.call('DropNative', id, location.parent?.dataset.nativeId ?? null, location.before?.dataset.nativeId ?? null, null);
    };
    // Any control can move freely by an offset from its own place, so the controls
    // around it stay where they are. data-native-free says where the source keeps the
    // offset when a control has no literal style of its own.
    const wrapperOf = item => item?.parentElement?.dataset?.nativeWrapper ? item.parentElement : null;
    const canFree = item => !!item && (!!wrapperOf(item) || !!item.dataset.nativeFree ||
        !item.hasAttribute?.('data-native-layout-locked') && !item.classList?.contains('native-component'));
    const freeBoxes = items => {
        const picked = items.map(item => wrapperOf(item) ?? item);
        const boxes = [];
        for (const node of new Set(picked)) {
            // A control inside another dragged control already moves with it.
            if (picked.some(other => other !== node && other.contains?.(node))) continue;
            if (!canFree(node)) return null;
            const style = doc.defaultView.getComputedStyle(node);
            // Keep sticky, absolute and code-controlled positions: shift those with
            // translate. Others use left and top, which a static control ignores.
            const translate = node.dataset.nativeFree === 'append' || !['static', 'relative'].includes(style.position);
            const [left = 0, top = 0] = translate ? (style.translate ?? 'none').split(' ').map(value => Number.parseFloat(value) || 0)
                : style.position === 'relative' ? [style.left, style.top].map(value => Number.parseFloat(value) || 0) : [];
            boxes.push({ id: node.dataset.nativeId ?? node.dataset.nativeSource, item: node, css: node.style.cssText, left, top, translate, inline: translate && style.display === 'inline' });
        }
        return boxes.length ? boxes : null;
    };
    const showFree = (gesture, dx, dy) => {
        for (const box of gesture.free) {
            const style = box.item.style, left = `${box.left + dx}px`, top = `${box.top + dy}px`;
            if (box.translate) style.translate = `${left} ${top}`;
            else Object.assign(style, { position: 'relative', left, top });
            if (box.inline) style.display = 'inline-block';
        }
        gesture.freeShown = true;
        doc.documentElement.dataset.nativeMoving = 'true';
        state.updateHandles?.();
    };
    const hideFree = gesture => {
        if (!gesture?.freeShown) return;
        for (const box of gesture.free) box.item.style.cssText = box.css;
        gesture.freeShown = false;
        delete doc.documentElement.dataset.nativeMoving;
        state.updateHandles?.();
    };
    const commitFree = (gesture, dx, dy) => {
        const offsets = gesture.free.map(box => ({ id: box.id, left: box.left + dx, top: box.top + dy, translate: box.translate, inline: box.inline }));
        // Keep the control where it was dropped until the edited page replaces this
        // one. If the edit was refused, this page stays and the control goes back.
        state.dotnet.invokeMethodAsync('MoveFreeNative', offsets)
            .catch(error => { if (!state.stopped) console.error('Source designer action failed:', error); })
            .finally(() => setTimeout(() => { if (!state.stopped && doc === state.frame.contentDocument) hideFree(gesture); }, 500));
    };
    const directions = { n: [0, -1], ne: [1, -1], e: [1, 0], se: [1, 1], s: [0, 1], sw: [-1, 1], w: [-1, 0], nw: [-1, -1] };
    if (doc.createElement) {
        const handles = doc.createElement('div');
        handles.className = 'native-resize-handles';
        for (const [name, [x, y]] of Object.entries(directions)) {
            const handle = doc.createElement('span');
            handle.dataset.nativeResize = name;
            handle.title = 'Resize ' + name.toUpperCase();
            handle.style.cssText = `left:${(x + 1) * 50}%;top:${(y + 1) * 50}%;cursor:${name}-resize`;
            handles.appendChild(handle);
        }
        const moveHandle = doc.createElement('span');
        moveHandle.dataset.nativeMove = 'true';
        moveHandle.textContent = 'Move';
        moveHandle.title = 'Drag the selected control';
        handles.appendChild(moveHandle);
        doc.body.appendChild(handles);
        state.updateHandles = () => {
            if (!doc.defaultView || doc !== state.frame.contentDocument) return;
            const selected = doc.querySelector(`[data-native-id="${state.selected}"]`);
            handles.hidden = !selected || panning() || doc.documentElement.dataset.nativeDragging === 'true' || selected.classList.contains('native-component') || selected.hasAttribute('data-native-layout-locked');
            if (handles.hidden) return;
            const box = selected.getBoundingClientRect();
            handles.style.cssText = `left:${box.left}px;top:${box.top}px;width:${box.width}px;height:${box.height}px`;
            const positioned = ['absolute', 'fixed'].includes(doc.defaultView.getComputedStyle(selected).position);
            for (const handle of handles.children) {
                if (handle.dataset.nativeMove) { handle.hidden = !canFree(selected); continue; }
                if (!handle.dataset.nativeResize) continue;
                const [x, y] = directions[handle.dataset.nativeResize];
                handle.hidden = state.ids.length > 1 || !positioned && (x < 0 || y < 0);
            }
        };
        // Capture scroll events from contained panels as well as the page.
        doc.addEventListener('scroll', state.updateHandles, { capture: true, signal: state.inner.signal });
        doc.defaultView.addEventListener('resize', state.updateHandles, { signal: state.inner.signal });
    }
    // Moving existing controls uses pointer events. Browser-native HTML dragging
    // is inconsistent for images/inputs inside sandboxed editing frames.
    listen('pointerdown', event => {
        suppressClick = false;
        if (panning() || busy() || event.button !== 0 || !event.isPrimary) return;
        const resize = event.target.closest('[data-native-resize]')?.dataset.nativeResize;
        const selectedHandle = resize || event.target.closest('[data-native-move]');
        const item = selectedHandle ? doc.querySelector(`[data-native-id="${state.selected}"]`) : targetOf(event.target);
        // A form field or an unregistered component has no properties to select, but it
        // still moves. Pressing a field selects the element that holds it; the Move grip
        // then moves that whole element, label included.
        const pressed = selectedHandle ? null : owner(event.target);
        const source = pressed?.dataset.nativeSource ? pressed : null;
        if (!item?.dataset.nativeId) {
            const free = source && !event.ctrlKey && !event.metaKey && !event.shiftKey ? freeBoxes([source]) : null;
            if (!free) return;
            event.preventDefault();
            focusCanvas();
            moving = { item: source, id: null, pointer: event.pointerId, x: event.clientX, y: event.clientY, dragging: false, free,
                originalWidth: source.style.width, originalHeight: source.style.height, originalDisplay: source.style.display };
            return;
        }
        event.preventDefault();
        focusCanvas();
        pointerSelected = true;
        if (event.ctrlKey || event.metaKey || event.shiftKey) { choose(item.dataset.nativeId, true); moving = null; return; }
        choose(item.dataset.nativeId, false, true, true);
        const style = doc.defaultView.getComputedStyle(item);
        const positioned = !source && !item.dataset.nativeFree && ['absolute', 'fixed'].includes(style.position);
        const px = (value, fallback) => Number.isFinite(Number.parseFloat(value)) ? Number.parseFloat(value) : fallback;
        moving = { item, id: item.dataset.nativeId, pointer: event.pointerId, x: event.clientX, y: event.clientY, dragging: false, positioned, resize,
            width: px(style.width, item.offsetWidth), height: px(style.height, item.offsetHeight),
            originalWidth: item.style.width, originalHeight: item.style.height,
            inline: style.display === 'inline', originalDisplay: item.style.display,
            right: px(style.right, null), bottom: px(style.bottom, null),
            left: px(style.left, item.offsetLeft - (Number.parseFloat(style.marginLeft) || 0)),
            top: px(style.top, item.offsetTop - (Number.parseFloat(style.marginTop) || 0)) };
        if (!resize && !positioned)
            moving.free = freeBoxes(state.ids.length > 1 ? state.ids.map(id => doc.querySelector(`[data-native-id="${id}"]`)).filter(Boolean) : [source ?? item]);
        if (state.ids.length > 1 && positioned) {
            try { moving.group = positionedBoxes(state, state.ids); }
            catch (error) { moving = null; reportPressed(); state.call('DesignerNotice', error.message); }
        }
    });
    // Snapping lines a dragged control up with the edges and centers of the others,
    // and falls back to the grid where none is close.
    const snapBoxes = gesture => {
        const items = (gesture.free ?? gesture.group ?? [gesture]).map(box => box.item);
        const rects = items.map(item => item.getBoundingClientRect());
        const box = { left: Math.min(...rects.map(r => r.left)), top: Math.min(...rects.map(r => r.top)),
            right: Math.max(...rects.map(r => r.right)), bottom: Math.max(...rects.map(r => r.bottom)) };
        const view = doc.documentElement;
        const others = [...doc.querySelectorAll('[data-native-id], [data-native-source]')]
            .filter(node => !items.some(item => item.contains(node))).map(node => node.getBoundingClientRect())
            .filter(r => r.width && r.height && r.right > 0 && r.bottom > 0 && r.left < view.clientWidth && r.top < view.clientHeight);
        return { box, others };
    };
    const guides = ['x', 'y'].map(axis => {
        const line = doc.createElement?.('div');
        if (line) { line.className = `native-snap-guide native-snap-${axis}`; line.hidden = true; doc.body.appendChild(line); }
        return line;
    });
    const showGuides = found => guides.forEach((line, index) => {
        if (!line) return;
        const guide = found?.[index];
        line.hidden = !guide;
        if (!guide) return;
        const [at, from, size] = index ? ['top', 'left', 'width'] : ['left', 'top', 'height'];
        Object.assign(line.style, { [at]: `${guide.at}px`, [from]: `${guide.from}px`, [size]: `${guide.to - guide.from}px` });
    });
    const delta = event => {
        let dx = event.clientX - moving.x, dy = event.clientY - moving.y;
        const grid = event.altKey ? 0 : Number(state.root.dataset?.snap) || 0;
        if (moving.resize) {
            const [x, y] = directions[moving.resize];
            if (x) dx = (Math.max(1, snapValue(moving.width + x * dx, grid)) - moving.width) / x;
            if (y) dy = (Math.max(1, snapValue(moving.height + y * dy, grid)) - moving.height) / y;
        } else if (moving.positioned || moving.free) {
            const { left, top } = moving.free?.[0] ?? moving;
            if (grid) {
                const { box, others } = moving.snap ??= snapBoxes(moving);
                const aligned = alignBox(box, others, dx, dy);
                dx = aligned.x?.delta ?? snapValue(left + dx, grid) - left;
                dy = aligned.y?.delta ?? snapValue(top + dy, grid) - top;
                return { dx, dy, found: guideLines(box, others, dx, dy, aligned) };
            }
        }
        return { dx, dy };
    };
    listen('pointermove', event => {
        if (moving?.pointer !== event.pointerId || panning()) return;
        // The button was released outside the canvas before a drag began.
        if (!moving.dragging && event.buttons === 0) { moving = null; reportPressed(); return; }
        if (!moving.dragging && Math.hypot(event.clientX - moving.x, event.clientY - moving.y) < 3) return;
        const { dx, dy, found } = delta(event);
        showGuides(moving.free && event.shiftKey && moving.id ? null : found);
        if (!moving.dragging) {
            moving.dragging = true;
            doc.documentElement.setPointerCapture(event.pointerId);
            moving.originalTransform = moving.item.style.transform;
        }
        event.preventDefault();
        if (moving.resize) {
            const [x, y] = directions[moving.resize];
            if (moving.inline) moving.item.style.display = 'inline-block';
            moving.item.style.width = `${Math.max(1, moving.width + x * dx)}px`;
            moving.item.style.height = `${Math.max(1, moving.height + y * dy)}px`;
            if (moving.positioned) moving.item.style.transform = `translate(${x < 0 ? Math.min(dx, moving.width - 1) : 0}px, ${y < 0 ? Math.min(dy, moving.height - 1) : 0}px) ${moving.originalTransform}`;
            state.updateHandles?.();
        } else if (moving.group) {
            for (const box of moving.group) box.item.style.transform = `translate(${dx}px, ${dy}px) ${box.transform}`;
            state.updateHandles?.();
        } else if (moving.positioned) {
            moving.item.style.transform = `translate(${dx}px, ${dy}px) ${moving.originalTransform}`;
            state.updateHandles?.();
        } else if (moving.free && (!event.shiftKey || !moving.id)) {
            hideGhost(moving);
            clearDrop();
            showFree(moving, dx, dy);
        } else {
            hideFree(moving);
            if (!moving.ghost) showGhost(moving);
            moveGhost(moving, event);
            const target = doc.elementFromPoint(event.clientX, event.clientY);
            // Shift chose this mode, so it does not also force "insert before".
            const location = target ? dropLocation({ target, clientY: event.clientY, shiftKey: event.shiftKey && !moving.free }) : null;
            if (location && !insideDragged(moving, location)) showDrop(location); else clearDrop();
        }
    });
    const stopMoving = (event, commit) => {
        if (moving?.pointer !== event.pointerId) return;
        const { dx, dy } = moving.dragging ? delta(event) : { dx: 0, dy: 0 };
        const gesture = moving;
        showGuides(null);
        const free = gesture.free && (!event.shiftKey || !gesture.id);
        moving = null;
        clearDrop();
        hideGhost(gesture);
        if (!free || !commit || panning()) hideFree(gesture);
        if (!gesture.dragging) {
            // Keep the group while a drag is possible; a plain click selects
            // just this control once we know the pointer did not move.
            if (!gesture.id) return;
            if (state.ids.length > 1) choose(gesture.id); else reportPressed();
            return;
        }
        // Report the selection before the move, which acts on it.
        reportPressed();
        suppressClick = true;
        gesture.item.style.transform = gesture.originalTransform;
        gesture.item.style.width = gesture.originalWidth;
        gesture.item.style.height = gesture.originalHeight;
        gesture.item.style.display = gesture.originalDisplay;
        if (gesture.group) for (const box of gesture.group) box.item.style.transform = box.transform;
        state.updateHandles?.();
        if (doc.documentElement.hasPointerCapture(event.pointerId)) doc.documentElement.releasePointerCapture(event.pointerId);
        if (!commit || panning()) return;
        if (gesture.resize) {
            const [x, y] = directions[gesture.resize];
            state.call('ResizeNative', gesture.id, Math.max(1, gesture.width + x * dx), Math.max(1, gesture.height + y * dy),
                gesture.positioned ? gesture.left + (x < 0 ? Math.min(dx, gesture.width - 1) : 0) : null,
                gesture.positioned ? gesture.top + (y < 0 ? Math.min(dy, gesture.height - 1) : 0) : null, gesture.inline);
        } else if (gesture.group) state.call('LayoutSelectionNative', gesture.group.map(box => placement(box, dx, dy)));
        else if (gesture.positioned) state.call('PositionNative', gesture.id, gesture.left + dx, gesture.top + dy,
            gesture.right === null ? null : gesture.right - dx, gesture.bottom === null ? null : gesture.bottom - dy);
        else if (free) {
            // Snapping can bring the control back to where it started. Leave the source alone then.
            if (!dx && !dy) { hideFree(gesture); return; }
            showFree(gesture, dx, dy);
            commitFree(gesture, dx, dy);
        } else {
            const target = doc.elementFromPoint(event.clientX, event.clientY);
            const location = target ? dropLocation({ target, clientY: event.clientY, shiftKey: event.shiftKey && !gesture.free }) : null;
            if (location && !insideDragged(gesture, location)) moveTo(gesture.id, location);
        }
    };
    listen('pointerup', event => stopMoving(event, true));
    listen('pointercancel', event => stopMoving(event, false));
    listen('lostpointercapture', event => stopMoving(event, false));
    listen('click', event => {
        if (suppressClick || pointerSelected) { suppressClick = false; pointerSelected = false; event.preventDefault(); return; }
        if (event.target.closest('[data-native-resize], [data-native-move]')) { event.preventDefault(); return; }
        if (panning() || busy()) { event.preventDefault(); return; }
        if (event.target.hasAttribute?.('data-native-disclosure')) return;
        event.preventDefault();
        const item = targetOf(event.target);
        focusCanvas();
        choose(item?.dataset.nativeId ?? null, event.ctrlKey || event.metaKey || event.shiftKey);
    });
    listen('dblclick', event => { event.preventDefault(); const item = targetOf(event.target); if (!panning() && item?.dataset.nativeId) state.call('DoubleClickNative', item.dataset.nativeId); });
    listen('submit', event => event.preventDefault());
    listen('dragstart', event => {
        if (moving) { event.preventDefault(); return; }
        if (panning()) { event.preventDefault(); return; }
        const item = targetOf(event.target);
        if (item?.dataset.nativeId) {
            event.dataTransfer.effectAllowed = 'move';
            event.dataTransfer.setData('application/x-native-razor', JSON.stringify({ token: state.token, id: item.dataset.nativeId }));
        }
    });
    listen('dragover', event => {
        clearDrop();
        if (panning() || ![...event.dataTransfer.types].includes('application/x-native-razor')) return;
        event.preventDefault();
        const location = dropLocation(event);
        showDrop(location);
    });
    listen('dragend', clearDrop);
    listen('dragleave', event => { if (event.relatedTarget?.ownerDocument !== doc) clearDrop(); });
    listen('drop', event => {
        event.preventDefault();
        clearDrop();
        if (panning()) return;
        let payload;
        try { payload = JSON.parse(event.dataTransfer.getData('application/x-native-razor')); } catch { return; }
        if (payload.token !== state.token) return;
        const { item, parent, before } = dropLocation(event);
        if (item && !item.dataset.nativeId) {
            state.call('UnsupportedDrop');
            return;
        }
        state.call('DropNative', payload.id ?? null, parent?.dataset.nativeId ?? null, before?.dataset.nativeId ?? null, payload.tag ?? null);
    });
    listen('keydown', event => {
        reportPressed();
        if (panning() || busy()) return;
        if (event.key === 'Escape') { choose(null); event.preventDefault(); return; }
        if (event.key === 'Delete' && state.selected) { event.preventDefault(); state.call('DeleteNative'); }
    });
    for (const item of doc.querySelectorAll('[data-native-id]')) item.draggable = false;
    // CSS cannot stop <animate> and <animateTransform> inside an SVG.
    for (const svg of doc.querySelectorAll('svg')) svg.pauseAnimations?.();
    // An edit reloads the page. Stay at the same scroll position, so a control
    // that was just dropped is still under the pointer.
    if (state.scroll) doc.scrollingElement?.scrollTo({ left: state.scroll[0], top: state.scroll[1], behavior: 'instant' });
    applySelection(state);
}
export function render(root, html, selected, ids) {
    const state = instances.get(root);
    if (!state) return;
    // srcdoc navigation replaces the document asynchronously. Stop using the
    // old document now, rather than waiting for the next frame load event.
    const view = state.inner && !state.inner.signal.aborted ? state.frame.contentDocument?.scrollingElement : null;
    if (view) state.scroll = [view.scrollLeft, view.scrollTop];
    state.inner?.abort();
    state.updateHandles = null;
    state.selected = selected;
    state.ids = ids ?? (selected ? [selected] : []);
    state.frame.srcdoc = html;
}
export function select(root, selected, ids) { const state = instances.get(root); if (state) { state.selected = selected; state.ids = ids ?? (selected ? [selected] : []); applySelection(state); } }
function rootBusy(state) { return state.root.getAttribute?.('aria-busy') === 'true'; }
function applySelection(state) {
    const doc = state.frame.contentDocument;
    doc?.documentElement?.toggleAttribute('data-studio-pan', state.frame.parentElement?.dataset.pan === 'true');
    for (const item of doc?.querySelectorAll('[data-native-id]') ?? []) item.toggleAttribute('data-native-selected', state.ids.includes(item.dataset.nativeId));
    state.updateHandles?.();
}
const snapDistance = 5;
const axes = { x: ['left', 'right', 'top', 'bottom'], y: ['top', 'bottom', 'left', 'right'] };
/** The smallest shift that lines an edge with an edge, or a center with a center, on each axis. */
export function alignBox(box, others, dx, dy) {
    const nearest = ([start, end], moved) => {
        let best = null;
        const consider = (from, at) => {
            const delta = at - from, distance = Math.abs(delta - moved);
            if (distance <= snapDistance && (!best || distance < best.distance)) best = { at, delta, distance };
        };
        for (const other of others) {
            for (const edge of [box[start], box[end]]) { consider(edge, other[start]); consider(edge, other[end]); }
            consider((box[start] + box[end]) / 2, (other[start] + other[end]) / 2);
        }
        return best;
    };
    return { x: nearest(axes.x, dx), y: nearest(axes.y, dy) };
}
/** A line for each aligned axis, long enough to reach every control on it. */
function guideLines(box, others, dx, dy, aligned) {
    return ['x', 'y'].map(axis => {
        const at = aligned[axis]?.at;
        if (at === undefined) return null;
        const [start, end, from, to] = axes[axis], across = axis === 'x' ? dy : dx;
        const on = others.filter(r => [r[start], r[end], (r[start] + r[end]) / 2].some(value => Math.abs(value - at) < 0.5));
        return { at, from: Math.min(box[from] + across, ...on.map(r => r[from])), to: Math.max(box[to] + across, ...on.map(r => r[to])) };
    });
}
export function snapValue(value, grid) { return grid > 0 ? Math.round(value / grid) * grid : value; }
export function reveal(root, id) {
    const state = instances.get(root), doc = state?.frame.contentDocument;
    const item = doc?.querySelector(`[data-native-id="${id}"]`);
    if (!item || !item.getClientRects().length) return false;
    item.scrollIntoView({ block: 'center', inline: 'nearest', behavior: 'instant' });
    state.updateHandles?.();
    return true;
}
function positionedBoxes(state, ids) {
    const doc = state.frame.contentDocument;
    const boxes = ids.map(id => {
        const item = doc.querySelector(`[data-native-id="${id}"]`);
        if (!item || item.hasAttribute('data-native-layout-locked') || item.classList.contains('native-component')) throw new Error('Choose editable HTML controls with literal layout styles.');
        const style = doc.defaultView.getComputedStyle(item);
        if (!['absolute', 'fixed'].includes(style.position)) throw new Error('Choose Absolute or Fixed positioning for all controls before aligning or moving them as a positioned group. Flow groups can still be reordered or deleted.');
        for (let ancestor = item; ancestor; ancestor = ancestor.parentElement)
            if (doc.defaultView.getComputedStyle(ancestor).transform !== 'none') throw new Error('Alignment of transformed controls is not supported yet.');
        const px = (value, fallback) => Number.isFinite(Number.parseFloat(value)) ? Number.parseFloat(value) : fallback;
        return { id, item, rect: item.getBoundingClientRect(), position: style.position, parent: item.offsetParent,
            transform: item.style.transform, left: px(style.left, item.offsetLeft - (Number.parseFloat(style.marginLeft) || 0)),
            top: px(style.top, item.offsetTop - (Number.parseFloat(style.marginTop) || 0)), right: px(style.right, null), bottom: px(style.bottom, null) };
    });
    if (boxes.some(box => box.item.parentElement !== boxes[0].item.parentElement || box.parent !== boxes[0].parent || box.position !== boxes[0].position))
        throw new Error('Choose sibling controls in the same positioning container.');
    return boxes;
}
function placement(box, dx, dy) {
    return { id: box.id, left: box.left + dx, top: box.top + dy, right: box.right === null ? null : box.right - dx, bottom: box.bottom === null ? null : box.bottom - dy };
}
export function arrange(root, ids, action) {
    const boxes = positionedBoxes(instances.get(root), ids);
    if (boxes.length < 2) throw new Error('Select at least two controls.');
    const anchor = boxes[0].rect;
    if (action === 'distribute-x' || action === 'distribute-y') {
        if (boxes.length < 3) throw new Error('Select at least three controls to distribute spacing.');
        const horizontal = action === 'distribute-x', axis = horizontal ? 'left' : 'top', size = horizontal ? 'width' : 'height';
        const sorted = [...boxes].sort((a, b) => a.rect[axis] - b.rect[axis]);
        const first = sorted[0].rect[axis], last = sorted.at(-1).rect[axis] + sorted.at(-1).rect[size];
        const gap = (last - first - sorted.reduce((sum, box) => sum + box.rect[size], 0)) / (sorted.length - 1);
        let cursor = first;
        const offsets = new Map();
        for (const box of sorted) { offsets.set(box.id, cursor - box.rect[axis]); cursor += box.rect[size] + gap; }
        return boxes.map(box => placement(box, horizontal ? offsets.get(box.id) : 0, horizontal ? 0 : offsets.get(box.id)));
    }
    return boxes.map(box => {
        const rect = box.rect;
        switch (action) {
            case 'left': return placement(box, anchor.left - rect.left, 0);
            case 'center-x': return placement(box, anchor.left + anchor.width / 2 - rect.left - rect.width / 2, 0);
            case 'right': return placement(box, anchor.right - rect.right, 0);
            case 'top': return placement(box, 0, anchor.top - rect.top);
            case 'center-y': return placement(box, 0, anchor.top + anchor.height / 2 - rect.top - rect.height / 2);
            case 'bottom': return placement(box, 0, anchor.bottom - rect.bottom);
            default: throw new Error('Choose an alignment action.');
        }
    });
}
export function layer(root, id, front) {
    const state = instances.get(root), doc = state?.frame.contentDocument;
    const item = doc?.querySelector(`[data-native-id="${id}"]`);
    if (!item) throw new Error('Select the element again.');
    const siblings = [...item.parentElement.children].filter(el => el !== item && el.hasAttribute('data-native-id'));
    const values = siblings.map(el => Number.parseInt(doc.defaultView.getComputedStyle(el).zIndex, 10) || 0);
    const level = front ? Math.max(0, ...values) + 1 : Math.min(0, ...values) - 1;
    const style = doc.defaultView.getComputedStyle(item);
    return { zIndex: Math.max(-2147483648, Math.min(2147483647, level)), needsPosition: style.position === 'static', inline: style.display === 'inline' };
}
export function dispose(root) { const state = instances.get(root); if (state) { state.stopped = true; state.abort.abort(); state.inner?.abort(); state.dotnet = null; instances.delete(root); } }
