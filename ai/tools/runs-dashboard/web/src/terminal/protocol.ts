export type PtyMessage = { type: 'input'; data: string } | { type: 'resize'; cols: number; rows: number };
export const encodePtyMessage = (message: PtyMessage): string => JSON.stringify(message);
export function reconnectDelay(attempt: number): number {
    return Math.min(1000 * 2 ** Math.max(0, attempt), 15000);
}
