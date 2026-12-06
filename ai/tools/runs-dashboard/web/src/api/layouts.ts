type Layout = Record<string, number>;
export interface PanelLayouts {
    workspace?: Layout;
    center?: Layout;
}
const STORAGE_KEY = 'runs-dashboard-layouts';

export function readLayouts(): PanelLayouts {
    try {
        const value = localStorage.getItem(STORAGE_KEY);
        return value ? (JSON.parse(value) as PanelLayouts) : {};
    } catch {
        return {};
    }
}

export function saveLayouts(layouts: PanelLayouts): void {
    try {
        localStorage.setItem(STORAGE_KEY, JSON.stringify(layouts));
    } catch {
        /* Storage can be unavailable in private browsing. */
    }
}
