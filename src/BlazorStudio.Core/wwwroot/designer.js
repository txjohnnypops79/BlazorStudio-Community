// Compatibility entry points for the IDE/source workspace. VisualFormDesigner uses its own scoped module.
window.blazorStudio = (() => {
    let workspaceDirty = false;
    // Splitters stay inside their Studio instance. Read the actual panel position so
    // the same mouse and keyboard gestures also work after the panel changes docks.
    function bindSplitters(root, signal) {
        let drag;
        const on = (name, handler) => root.addEventListener(name, handler, { signal });
        function measure(handle) {
            const pane = handle.dataset.next === 'true' ? handle.nextElementSibling : handle.previousElementSibling;
            const vertical = handle.getAttribute('aria-orientation') === 'vertical';
            const axis = vertical ? 'width' : 'height';
            const edge = vertical ? 'left' : 'top';
            const box = pane.getBoundingClientRect();
            return { handle, axis, size: box[axis], total: handle.parentElement.getBoundingClientRect()[axis],
                sign: box[edge] < handle.getBoundingClientRect()[edge] ? 1 : -1 };
        }
        function describe(info) {
            info.handle.setAttribute('aria-valuenow', Math.round(100 * info.size / Math.max(1, info.total)));
            info.handle.setAttribute('aria-valuetext', Math.round(info.size) + ' pixels');
        }
        function size(info, requested) {
            const property = '--studio-' + info.handle.dataset.split;
            if (requested === null) root.style.removeProperty(property);
            else root.style.setProperty(property, Math.round(Math.max(0, Math.min(info.total, requested))) + 'px');
            describe(measure(info.handle));
        }
        const handleOf = event => event.target.closest?.('[data-split]');
        const coordinate = (event, info) => info.axis === 'width' ? event.clientX : event.clientY;
        on('focusin', event => { const handle = handleOf(event); if (handle) describe(measure(handle)); });
        on('pointerdown', event => {
            const handle = handleOf(event);
            if (!handle || event.button !== 0 || drag) return;
            const info = measure(handle);
            drag = { info, start: coordinate(event, info), pointer: event.pointerId };
            handle.focus();
            handle.setPointerCapture(event.pointerId);
            root.classList.add('st-resizing');
            event.preventDefault();
        });
        on('pointermove', event => {
            if (drag?.pointer !== event.pointerId) return;
            const { info, start } = drag;
            size(info, info.size + info.sign * (coordinate(event, info) - start));
        });
        function finish(event) {
            if (drag?.pointer !== event.pointerId) return;
            drag = null;
            root.classList.remove('st-resizing');
        }
        on('pointerup', finish);
        on('pointercancel', finish);
        on('lostpointercapture', finish);
        on('dblclick', event => { const handle = handleOf(event); if (handle) size(measure(handle), null); });
        on('keydown', event => {
            const handle = handleOf(event);
            if (!handle) return;
            const info = measure(handle);
            const keys = info.axis === 'width' ? ['ArrowLeft', 'ArrowRight'] : ['ArrowUp', 'ArrowDown'];
            if (!keys.includes(event.key) && event.key !== 'Home') return;
            event.preventDefault();
            size(info, event.key === 'Home' ? null : info.size + info.sign * (event.key === keys[0] ? -16 : 16));
        });
    }
    return {
        setWorkspaceDirty(value) { workspaceDirty = !!value; },
        init(reference, root) {
            const abort = new AbortController();
            bindSplitters(root, abort.signal);
            const keys = event => {
                if (event.target.closest?.('.vfd-root') || root.querySelector('.ws-welcome,.st-command-backdrop')) return;
                const action = (event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 's' ? 'save' : event.key === 'F5' ? 'run' : null;
                if (action) { event.preventDefault(); reference.invokeMethodAsync('KeyAction', action, false); }
            };
            root.addEventListener('keydown', keys, { signal: abort.signal, capture: true });
            const leaving = event => { if (workspaceDirty) { event.preventDefault(); event.returnValue = ''; } };
            window.addEventListener('beforeunload', leaving, { signal: abort.signal });
            return { dispose() { abort.abort(); reference = null; workspaceDirty = false; } };
        }
    };
})();

// Monaco editor wrapper.
window.fsEditor = (() => {
    const editors = {};
    const pending = new Map();
    let ready = null;

    function load() {
        if (!ready) {
            ready = new Promise((resolve, reject) => {
                const base = new URL('_content/BlazorStudio.Core/monaco/vs', document.baseURI).href;
                require.config({ paths: { vs: base } });
                require(['vs/editor/editor.main'], () => {
                    monaco.editor.defineTheme('fs-dark', {
                        base: 'vs-dark', inherit: true, rules: [],
                        colors: { 'editor.background': '#15171c', 'editorGutter.background': '#15171c' }
                    });
                    resolve();
                }, reject);
            });
        }
        return ready;
    }

    return {
        async create(id, language, value, readOnly, dotnetRef) {
            // Closing a tab must also cancel an editor that is still waiting for Monaco to load.
            const request = {};
            pending.set(id, request);
            try { await load(); }
            catch (error) { if (pending.get(id) === request) pending.delete(id); throw error; }
            if (pending.get(id) !== request) return;
            pending.delete(id);
            const el = document.getElementById(id);
            if (!el || editors[id]) return;
            const ed = monaco.editor.create(el, {
                value: value || '', language, theme: 'fs-dark', readOnly,
                automaticLayout: true, minimap: { enabled: false }, fontSize: 13.5,
                fontFamily: "'Cascadia Code', Consolas, 'Courier New', monospace",
                scrollBeyondLastLine: false, tabSize: 4, renderLineHighlight: 'line',
                padding: { top: 10 }, smoothScrolling: true
            });
            const entry = { ed, silent: false };
            ed.onDidChangeModelContent(() => {
                if (!entry.silent && dotnetRef) dotnetRef.invokeMethodAsync('OnChanged', ed.getValue());
            });
            editors[id] = entry;
        },
        setValue(id, value) {
            const e = editors[id];
            if (!e || e.ed.getValue() === value) return;
            e.silent = true;
            e.ed.setValue(value || '');
            e.silent = false;
        },
        setLanguage(id, language) {
            const e = editors[id];
            if (e) monaco.editor.setModelLanguage(e.ed.getModel(), language || 'plaintext');
        },
        revealText(id, text) {
            const e = editors[id];
            if (!e) return;
            const m = e.ed.getModel().findMatches(text, false, false, true, null, false)[0];
            if (!m) return;
            const line = m.range.startLineNumber + 2; // inside the method body
            e.ed.revealLineInCenter(line);
            e.ed.setPosition({ lineNumber: Math.min(line, e.ed.getModel().getLineCount()), column: 9 });
            e.ed.focus();
        },
        revealLine(id, line, column) {
            const e = editors[id];
            if (!e) return;
            e.ed.revealLineInCenter(line);
            e.ed.setPosition({ lineNumber: line, column: column || 1 });
            e.ed.focus();
        },
        setReadOnly(id, readOnly) { editors[id]?.ed.updateOptions({ readOnly }); },
        setMarkers(id, errors) {
            const e = editors[id];
            if (!e) return;
            monaco.editor.setModelMarkers(e.ed.getModel(), 'blazorstudio', (errors || []).map(x => ({
                severity: monaco.MarkerSeverity.Error, message: x.message,
                startLineNumber: x.line, startColumn: x.column, endLineNumber: x.line, endColumn: x.column + 1
            })));
        },
        dispose(id) {
            pending.delete(id);
            const e = editors[id];
            if (e) { e.ed.dispose(); delete editors[id]; }
        }
    };
})();
