const instances = new WeakMap();
const ghostStyles = ['display', 'flex-direction', 'align-items', 'justify-content', 'gap', 'padding', 'color', 'background-color', 'border', 'border-radius',
    'font-family', 'font-size', 'font-weight', 'font-style', 'line-height', 'letter-spacing', 'text-align', 'text-transform', 'white-space'];
export function mount(root, frame, dotnet) {
    dispose(root);
    const state = { root, frame, dotnet, html: null, scroll: null, stopped: false, abort: new AbortController(), inner: null, token: crypto.randomUUID(), selected: null, ids: [],
        unreported: false, saving: false, queue: [], held: new Set() };
    state.invoke = async (method, args) => {
        if (state.stopped) return false;
        // A function is an id that is read when the call is sent. An edit changes the
        // ids after it, because they are source positions.
        try { return await state.dotnet.invokeMethodAsync(method, ...args.map(arg => typeof arg === 'function' ? arg() : arg)); }
        catch (error) { if (!state.stopped) console.error('Source designer action failed:', error); return false; }
    };
    // A drop is saved in the background, so the next drag can start at once. Anything
    // that happens meanwhile is sent in order once the canvas shows the saved source.
    const send = job => { if (state.saving) state.queue.push(job); else job(); };
    state.call = (method, ...args) => send(() => { state.invoke(method, args); });
    state.save = (gesture, method, ...args) => send(async () => {
        state.saving = true;
        let timer;
        const rendered = new Promise(resolve => { state.rendered = resolve; });
        if (await state.invoke(method, args) === true)
            await Promise.race([rendered, new Promise(resolve => { timer = setTimeout(resolve, 3000); })]);
        clearTimeout(timer);
        state.saving = false;
        // The control now has its saved style. If the edit was refused, it goes back.
        release(state, gesture);
        while (!state.saving && state.queue.length) state.queue.shift()();
    });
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
    state.queue = [];
    state.held.clear();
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
    const reportSelection = () => {
        state.unreported = false;
        if (state.ids.length > 1) state.call('SelectManyNative', () => state.ids);
        else state.call('SelectNative', () => state.selected);
    };
    const reportPressed = () => { if (state.unreported) reportSelection(); };
    const idOf = node => () => node?.dataset.nativeId ?? null;
    const choose = (id, toggle = false, keepGroup = false, pressed = false) => {
        if (toggle && id) state.ids = state.ids.includes(id) ? state.ids.filter(value => value !== id) : [...state.ids, id].slice(0, 200);
        else if (!keepGroup || !state.ids.includes(id)) state.ids = id ? [id] : [];
        state.selected = state.ids.at(-1) ?? null;
        applySelection(state);
        if (pressed) state.unreported = true; else reportSelection();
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
    const moveTo = (item, location) => {
        if (location.item && !location.item.dataset.nativeId) state.call('UnsupportedDrop');
        else if (state.ids.length > 1) state.call('MoveSelectionNative', () => state.ids, idOf(location.parent), idOf(location.before));
        else state.call('DropNative', idOf(item), idOf(location.parent), idOf(location.before), null);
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
            boxes.push({ item: node, left, top, translate, inline: translate && style.display === 'inline' });
        }
        return boxes.length ? boxes : null;
    };
    const size = gesture => {
        const [x, y] = directions[gesture.resize];
        return { width: Math.max(1, gesture.width + x * gesture.dx), height: Math.max(1, gesture.height + y * gesture.dy),
            left: gesture.positioned ? gesture.left + (x < 0 ? Math.min(gesture.dx, gesture.width - 1) : 0) : null,
            top: gesture.positioned ? gesture.top + (y < 0 ? Math.min(gesture.dy, gesture.height - 1) : 0) : null };
    };
    // The canvas shows the same values that are saved, so nothing shifts after a drop.
    const styleOf = (gesture, box) => {
        const px = value => value === null ? 'auto' : `${value}px`;
        if (gesture.resize) {
            const { width, height, left, top } = size(gesture);
            return { width: px(width), height: px(height), ...(gesture.inline && { display: 'inline-block' }),
                ...(gesture.positioned && { left: px(left), top: px(top), right: 'auto', bottom: 'auto' }) };
        }
        const { left, top, right, bottom } = placement(box, gesture.dx, gesture.dy);
        if (!gesture.free) return { left: px(left), top: px(top), right: px(right), bottom: px(bottom) };
        return { ...(box.translate ? { translate: `${px(left)} ${px(top)}` } : { position: 'relative', left: px(left), top: px(top) }),
            ...(box.inline && { display: 'inline-block' }) };
    };
    const show = gesture => {
        if (!state.held.has(gesture)) {
            for (const box of gesture.boxes) box.css = takeOver(state, box.item) ?? box.item.style.cssText;
            state.held.add(gesture);
        }
        for (const box of gesture.boxes) Object.assign(box.item.style, styleOf(gesture, box));
        doc.documentElement.dataset.nativeMoving = 'true';
        state.updateHandles?.();
    };
    const save = gesture => {
        if (gesture.resize) {
            const { width, height, left, top } = size(gesture);
            state.save(gesture, 'ResizeNative', idOf(gesture.item), width, height, left, top, gesture.inline);
        } else if (gesture.free) state.save(gesture, 'MoveFreeNative', () => gesture.boxes.map(box => ({ id: box.item.dataset.nativeId ?? box.item.dataset.nativeSource,
            left: box.left + gesture.dx, top: box.top + gesture.dy, translate: box.translate, inline: box.inline })));
        else state.save(gesture, 'LayoutSelectionNative', () => gesture.boxes.map(box => ({ ...placement(box, gesture.dx, gesture.dy), id: box.item.dataset.nativeId })));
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
            moving = { item: source, id: null, pointer: event.pointerId, x: event.clientX, y: event.clientY, dragging: false, free, boxes: free };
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
            inline: style.display === 'inline',
            right: px(style.right, null), bottom: px(style.bottom, null),
            left: px(style.left, item.offsetLeft - (Number.parseFloat(style.marginLeft) || 0)),
            top: px(style.top, item.offsetTop - (Number.parseFloat(style.marginTop) || 0)) };
        if (!resize && !positioned)
            moving.free = freeBoxes(state.ids.length > 1 ? state.ids.map(id => doc.querySelector(`[data-native-id="${id}"]`)).filter(Boolean) : [source ?? item]);
        if (state.ids.length > 1 && positioned) {
            try { moving.group = positionedBoxes(state, state.ids); }
            catch (error) { moving = null; reportPressed(); state.call('DesignerNotice', error.message); return; }
        }
        moving.boxes = moving.free ?? moving.group ?? (resize || positioned ? [moving] : []);
    });
    // Pressing a field moves it. It must not open its list or take the keyboard.
    listen('mousedown', event => { if (moving) event.preventDefault(); });
    // Snapping lines a dragged control up with the edges and centers of the others,
    // and falls back to the grid where none is close.
    const bounds = items => {
        const rects = items.map(item => item.getBoundingClientRect());
        return { left: Math.min(...rects.map(r => r.left)), top: Math.min(...rects.map(r => r.top)),
            right: Math.max(...rects.map(r => r.right)), bottom: Math.max(...rects.map(r => r.bottom)) };
    };
    const snapBoxes = gesture => {
        const items = gesture.boxes.map(box => box.item), view = doc.documentElement;
        const others = [...doc.querySelectorAll('[data-native-id], [data-native-source]')]
            .filter(node => !items.some(item => item.contains(node))).map(node => ({ node, rect: node.getBoundingClientRect() }))
            .filter(({ rect: r }) => r.width && r.height && r.right > 0 && r.bottom > 0 && r.left < view.clientWidth && r.top < view.clientHeight);
        return { box: bounds(items), others };
    };
    // Resizing can push other controls along. Line up only with those that stay put.
    const still = ({ node, rect }) => {
        const now = node.getBoundingClientRect();
        return ['left', 'top', 'right', 'bottom'].every(side => Math.abs(now[side] - rect[side]) < 0.5);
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
    // Shift reorders or nests. Controls that cannot move freely always do.
    const reorders = (gesture, event) => gesture.boxes.length === 0 || !!gesture.free && !!gesture.id && event.shiftKey;
    // Sets how far the gesture has moved and returns the lines it snapped to.
    const track = (gesture, event) => {
        const rawX = event.clientX - gesture.x, rawY = event.clientY - gesture.y;
        gesture.dx = rawX; gesture.dy = rawY;
        const grid = event.altKey ? 0 : Number(state.root.dataset?.snap) || 0;
        if (!grid || reorders(gesture, event)) return null;
        const sides = gesture.resize ? directions[gesture.resize] : null;
        const snap = gesture.snap ??= snapBoxes(gesture);
        const others = (sides ? snap.others.filter(still) : snap.others).map(other => other.rect);
        const aligned = alignBox(snap.box, others, rawX, rawY, sides);
        const onGrid = (start, moved, side = 1) => side ? (snapValue(start + side * moved, grid) - start) / side : 0;
        const [startX, startY] = sides ? [gesture.width, gesture.height] : [gesture.boxes[0].left, gesture.boxes[0].top];
        gesture.dx = aligned.x?.delta ?? onGrid(startX, rawX, sides?.[0]);
        gesture.dy = aligned.y?.delta ?? onGrid(startY, rawY, sides?.[1]);
        return { aligned, others };
    };
    const dropAt = (gesture, event) => {
        const target = doc.elementFromPoint(event.clientX, event.clientY);
        // Shift chose to reorder, so it does not also force "insert before".
        const location = target ? dropLocation({ target, clientY: event.clientY, shiftKey: event.shiftKey && !gesture.free }) : null;
        return location && !insideDragged(gesture, location) ? location : null;
    };
    listen('pointermove', event => {
        if (moving?.pointer !== event.pointerId || panning()) return;
        // The button was released outside the canvas before a drag began.
        if (!moving.dragging && event.buttons === 0) { moving = null; reportPressed(); return; }
        if (!moving.dragging && Math.hypot(event.clientX - moving.x, event.clientY - moving.y) < 3) return;
        const snapped = track(moving, event);
        if (!moving.dragging) {
            moving.dragging = true;
            doc.documentElement.setPointerCapture(event.pointerId);
        }
        event.preventDefault();
        if (!reorders(moving, event)) {
            hideGhost(moving);
            clearDrop();
            show(moving);
            showGuides(snapped && guideLines(bounds(moving.boxes.map(box => box.item)), snapped.others, snapped.aligned));
            return;
        }
        release(state, moving);
        showGuides(null);
        if (!moving.ghost) showGhost(moving);
        moveGhost(moving, event);
        const location = dropAt(moving, event);
        if (location) showDrop(location); else clearDrop();
    });
    const stopMoving = (event, commit) => {
        if (moving?.pointer !== event.pointerId) return;
        const gesture = moving;
        moving = null;
        showGuides(null);
        clearDrop();
        hideGhost(gesture);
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
        if (doc.documentElement.hasPointerCapture(event.pointerId)) doc.documentElement.releasePointerCapture(event.pointerId);
        track(gesture, event);
        const reorder = reorders(gesture, event), [x, y] = gesture.resize ? directions[gesture.resize] : [1, 1];
        // Snapping can bring a control back to where it started. Leave the source alone then.
        if (!commit || panning() || reorder || !(x * gesture.dx) && !(y * gesture.dy)) release(state, gesture);
        else { show(gesture); save(gesture); }
        delete doc.documentElement.dataset.nativeMoving;
        const location = commit && !panning() && reorder ? dropAt(gesture, event) : null;
        if (location) moveTo(gesture.item, location);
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
    listen('dblclick', event => { event.preventDefault(); const item = targetOf(event.target); if (!panning() && item?.dataset.nativeId) state.call('DoubleClickNative', idOf(item)); });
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
    let recentDrop = Number.NEGATIVE_INFINITY;
    const readPayload = event => { try { return JSON.parse(event.dataTransfer.getData('application/x-native-razor')); } catch { return null; } };
    const commitDrop = (payload, location) => {
        const now = performance.now();
        if (!payload || payload.token !== state.token || now - recentDrop < 50) return;
        recentDrop = now;
        clearDrop();
        if (location?.item && !location.item.dataset.nativeId) { state.call('UnsupportedDrop'); return; }
        state.call('DropNative', payload.id ?? null, idOf(location?.parent), idOf(location?.before), payload.tag ?? null);
    };
    // elementFromPoint during dragover can re-enter this handler. A second entry
    // must return without asking for another hit-test, or the page stops responding.
    let locating = false;
    const frameLocation = event => {
        if (locating) return { item: null, parent: null, before: null };
        locating = true;
        try {
            const rect = state.frame.getBoundingClientRect();
            const y = event.clientY - rect.top;
            const target = doc.elementFromPoint(event.clientX - rect.left, y);
            return target ? dropLocation({ target, clientY: y, shiftKey: event.shiftKey }) : { item: null, parent: null, before: null };
        } finally {
            locating = false;
        }
    };
    const nativeDrag = event => [...event.dataTransfer.types].includes('application/x-native-razor');
    // The page lives in a frame. The parent must accept the drag or the browser cancels the drop before the frame sees it.
    canvas?.addEventListener('dragover', event => {
        if (panning() || !nativeDrag(event)) return;
        event.preventDefault();
        event.dataTransfer.dropEffect = 'copy';
        const location = frameLocation(event);
        if (location.item) showDrop(location); else clearDrop();
    }, { signal: state.inner.signal });
    canvas?.addEventListener('drop', event => {
        if (panning() || !nativeDrag(event)) return;
        event.preventDefault();
        const payload = readPayload(event);
        const location = frameLocation(event);
        setTimeout(() => commitDrop(payload, location), 0);
    }, { signal: state.inner.signal });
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
        commitDrop(readPayload(event), dropLocation(event));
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
    const before = state.html;
    state.html = html;
    const patched = patch(state, before, html);
    // A press or a queued selection is newer than the one that came with this page.
    if (!patched || !state.unreported && !state.queue.length) {
        state.selected = selected;
        state.ids = ids ?? (selected ? [selected] : []);
    }
    state.rendered?.();
    if (patched) { applySelection(state); return; }
    // srcdoc navigation replaces the document asynchronously. Stop using the
    // old document now, rather than waiting for the next frame load event.
    const view = state.inner && !state.inner.signal.aborted ? state.frame.contentDocument?.scrollingElement : null;
    if (view) state.scroll = [view.scrollLeft, view.scrollTop];
    state.inner?.abort();
    state.updateHandles = null;
    state.unreported = false;
    state.frame.srcdoc = html;
}
/** Puts a page that differs only in attributes and text into the open document, so the canvas does not reload. */
function patch(state, before, after) {
    const doc = state.frame.contentDocument;
    if (!before || !doc?.body || !state.inner || state.inner.signal.aborted) return false;
    const split = html => { const at = html.indexOf('<body'); return [html.slice(0, at), html.slice(at)]; };
    const [oldHead, oldBody] = split(before), [newHead, newBody] = split(after);
    if (oldHead !== newHead) return false;
    const parse = html => new DOMParser().parseFromString(html, 'text/html').body;
    const changes = [];
    // The designer adds its own handles and guides after the page's last node.
    const compare = (from, to, live) => {
        if (!live || from.nodeName !== to.nodeName || live.nodeName !== from.nodeName || from.childNodes.length !== to.childNodes.length) return false;
        if (from.nodeType !== 1) {
            if (from.nodeValue !== to.nodeValue) changes.push(() => { live.nodeValue = to.nodeValue; });
            return true;
        }
        for (const name of new Set([...from.getAttributeNames(), ...to.getAttributeNames()])) {
            const value = to.getAttribute(name);
            if (from.getAttribute(name) !== value) changes.push(() => setAttribute(state, live, name, value));
        }
        return [...from.childNodes].every((child, index) => compare(child, to.childNodes[index], live.childNodes[index]));
    };
    if (!compare(parse(oldBody), parse(newBody), doc.body)) return false;
    const chosen = state.ids.map(id => doc.querySelector(`[data-native-id="${id}"]`));
    for (const change of changes) change();
    state.ids = chosen.map(node => node?.dataset.nativeId).filter(Boolean);
    state.selected = state.ids.at(-1) ?? null;
    return true;
}
function setAttribute(state, node, name, value) {
    // A control that is being dragged, or waits for its own save, keeps its place.
    const box = name === 'style' && heldBox(state, node)?.box;
    if (box) box.css = value ?? '';
    else if (value === null) node.removeAttribute(name);
    else node.setAttribute(name, value);
}
function heldBox(state, node) {
    for (const gesture of state.held)
        for (const box of gesture.boxes) if (box.item === node && !gesture.released?.includes(box)) return { gesture, box };
    return null;
}
/** A new drag of a control that still waits for its save takes over its saved style. */
function takeOver(state, node) {
    const found = heldBox(state, node);
    if (!found) return null;
    found.gesture.released = [...found.gesture.released ?? [], found.box];
    return found.box.css;
}
/** Gives the controls of a gesture the style from the source again. */
function release(state, gesture) {
    if (!state.held.delete(gesture)) return;
    for (const box of gesture.boxes) if (!gesture.released?.includes(box)) box.item.style.cssText = box.css;
    state.updateHandles?.();
}
export function select(root, selected, ids) {
    const state = instances.get(root);
    // During a save these ids can already belong to the next page, which brings its own.
    if (!state || state.saving) return;
    state.selected = selected;
    state.ids = ids ?? (selected ? [selected] : []);
    applySelection(state);
}
// A save in the background does not hold up the canvas.
function rootBusy(state) { return !state.saving && state.root.getAttribute?.('aria-busy') === 'true'; }
function applySelection(state) {
    const doc = state.frame.contentDocument;
    doc?.documentElement?.toggleAttribute('data-studio-pan', state.frame.parentElement?.dataset.pan === 'true');
    for (const item of doc?.querySelectorAll('[data-native-id]') ?? []) item.toggleAttribute('data-native-selected', state.ids.includes(item.dataset.nativeId));
    state.updateHandles?.();
}
const snapDistance = 4;
const axes = { x: ['left', 'right', 'top', 'bottom'], y: ['top', 'bottom', 'left', 'right'] };
/**
 * The smallest shift that lines an edge with an edge, or a center with a center, on each axis.
 * For a resize, sides holds the direction of the handle on each axis, and only that edge moves.
 */
export function alignBox(box, others, dx, dy, sides = null) {
    const nearest = ([start, end], moved, side) => {
        if (side === 0) return null;
        let best = null;
        const consider = (from, at) => {
            const delta = at - from, distance = Math.abs(delta - moved);
            if (distance <= snapDistance && (!best || distance < best.distance)) best = { at, delta, distance };
        };
        const edges = side ? [box[side < 0 ? start : end]] : [box[start], box[end]];
        for (const other of others) {
            for (const edge of edges) { consider(edge, other[start]); consider(edge, other[end]); }
            if (!side) consider((box[start] + box[end]) / 2, (other[start] + other[end]) / 2);
        }
        return best;
    };
    return { x: nearest(axes.x, dx, sides?.[0]), y: nearest(axes.y, dy, sides?.[1]) };
}
/** A line for each aligned axis, long enough to reach every control on it. */
function guideLines(box, others, aligned) {
    const near = (r, start, end, at, distance) => [r[start], r[end], (r[start] + r[end]) / 2].some(value => Math.abs(value - at) < distance);
    return ['x', 'y'].map(axis => {
        const at = aligned[axis]?.at, [start, end, from, to] = axes[axis];
        // CSS such as max-width or centering can keep a control from reaching the line.
        if (at === undefined || !near(box, start, end, at, 1)) return null;
        const on = [box, ...others.filter(r => near(r, start, end, at, 0.5))];
        return { at, from: Math.min(...on.map(r => r[from])), to: Math.max(...on.map(r => r[to])) };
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
            left: px(style.left, item.offsetLeft - (Number.parseFloat(style.marginLeft) || 0)),
            top: px(style.top, item.offsetTop - (Number.parseFloat(style.marginTop) || 0)), right: px(style.right, null), bottom: px(style.bottom, null) };
    });
    if (boxes.some(box => box.item.parentElement !== boxes[0].item.parentElement || box.parent !== boxes[0].parent || box.position !== boxes[0].position))
        throw new Error('Choose sibling controls in the same positioning container.');
    return boxes;
}
function placement(box, dx, dy) {
    return { id: box.id, left: box.left + dx, top: box.top + dy, right: box.right == null ? null : box.right - dx, bottom: box.bottom == null ? null : box.bottom - dy };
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
