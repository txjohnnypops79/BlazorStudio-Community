// Blazor Studio - runtime interop (needed by running pages, also in exported apps).
window.blazorStudioRuntime = (() => {
    let page = null;

    // JavaScript -> C#: await callPage("MethodName", "optional string argument")
    window.callPage = (method, arg) =>
        page
            ? page.invokeMethodAsync('CallPage', method, arg == null ? null : String(arg))
            : Promise.reject(new Error('No page is running.'));
    // Compatibility for existing saved scripts; new projects use callPage.
    window.callForm = window.callPage;

    return {
        openDialog(element) { if (element && !element.open) element.showModal(); },
        closeDialog(element) { element?.close(); },
        focusTab(id) { document.getElementById(id)?.focus(); },
        attach(ref) { page = ref; },
        detach() { page = null; },

        // Runs the Script tab. Returns an error message, or null.
        loadUserScript(code) {
            document.getElementById('fs-user-script')?.remove();
            if (!code || !code.trim()) return null;
            let error = null;
            const onError = ev => {
                error = ev.message + (ev.lineno ? ' (Script.js line ' + ev.lineno + ')' : '');
                ev.preventDefault();
            };
            window.addEventListener('error', onError);
            const s = document.createElement('script');
            s.id = 'fs-user-script';
            // Wrapped in a block so let/const can be re-declared on the next run; functions stay global.
            s.textContent = '{' + code + '\n}';
            document.body.appendChild(s);
            window.removeEventListener('error', onError);
            return error;
        }
    };
})();
