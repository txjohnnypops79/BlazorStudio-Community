// Host-owned DOM elements only. There is no script-text API or global page reference.
export function openDialog(element) { if (element && !element.open) element.showModal(); }
export function closeDialog(element) { element?.close(); }
