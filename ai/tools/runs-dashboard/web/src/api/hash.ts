export interface HashValues {
    token: string | null;
    runId: string | null;
}

export function parseHash(hash: string): HashValues {
    const params = new URLSearchParams(hash.replace(/^#/, ''));
    return { token: params.get('token'), runId: params.get('run') };
}

export function cleanTokenHash(): string | null {
    const values = parseHash(window.location.hash);
    if (values.token) {
        const params = new URLSearchParams(window.location.hash.replace(/^#/, ''));
        params.delete('token');
        window.history.replaceState(
            null,
            '',
            `${window.location.pathname}${window.location.search}${params.size ? `#${params}` : ''}`,
        );
    }
    return values.token;
}

export function setRunHash(runId: string | null): void {
    const params = new URLSearchParams(window.location.hash.replace(/^#/, ''));
    params.delete('token');
    if (runId) params.set('run', runId);
    else params.delete('run');
    window.history.replaceState(
        null,
        '',
        `${window.location.pathname}${window.location.search}${params.size ? `#${params}` : ''}`,
    );
}
