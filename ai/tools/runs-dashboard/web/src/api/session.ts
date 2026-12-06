import { cleanTokenHash } from './hash';
import { createSession } from './client';

export async function bootstrapSession(): Promise<boolean> {
    const token = cleanTokenHash();
    if (token) {
        try {
            await createSession(token);
            return true;
        } catch {
            return false;
        }
    }
    try {
        const response = await fetch('/api/runs', { credentials: 'same-origin' });
        return response.ok;
    } catch {
        return false;
    }
}
