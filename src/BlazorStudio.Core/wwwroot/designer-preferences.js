// Editor preferences belong to this browser profile, never to application source.
// The host validates every restored path through its normal workspace service.
const prefix = 'blazorstudio.design-styles.v1:';
function valid(paths) {
    return Array.isArray(paths) && paths.length <= 32 && paths.every(path => typeof path === 'string' && path.length <= 4096 && /\.css$/i.test(path));
}
export function readStyles(key) {
    try {
        const text = localStorage.getItem(prefix + key);
        if (!text) return { paths: [], error: null };
        if (text.length > 32768) throw new Error('Saved stylesheet settings are too large.');
        const saved = JSON.parse(text);
        if (saved.version !== 1 || !valid(saved.paths)) throw new Error('Saved stylesheet settings are invalid.');
        return { paths: saved.paths, error: null };
    } catch {
        return { paths: [], error: 'Saved stylesheet choices could not be read. You can still select CSS for this editor.' };
    }
}
export function writeStyles(key, paths) {
    try {
        if (!valid(paths)) throw new Error('Invalid stylesheet settings.');
        const text = JSON.stringify({ version: 1, paths });
        if (text.length > 32768) throw new Error('Stylesheet settings are too large.');
        if (paths.length) localStorage.setItem(prefix + key, text);
        else localStorage.removeItem(prefix + key);
        return null;
    } catch {
        return 'These stylesheet choices work in this tab but could not be saved in browser storage.';
    }
}
