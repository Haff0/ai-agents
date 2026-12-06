import { useCallback, useEffect, useState } from 'react';
import { api, SessionExpiredError } from './client';
import type { RunActivity, RunEvent, RunState, RunsResponse, StreamChange } from './types';

export function useRuns() {
    const [data, setData] = useState<RunsResponse | null>(null);
    const [error, setError] = useState('');
    const refresh = useCallback(async () => {
        try {
            setData(await api.runs());
            setError('');
        } catch (e) {
            setError(e instanceof Error ? e.message : 'Could not load runs');
        }
    }, []);
    useEffect(() => {
        void refresh();
    }, [refresh]);
    return { data, error, refresh };
}

export function useRun(runId: string | null) {
    const [state, setState] = useState<RunState | null>(null);
    const [events, setEvents] = useState<RunEvent[]>([]);
    const [activity, setActivity] = useState<RunActivity[]>([]);
    const [plan, setPlan] = useState('');
    const [error, setError] = useState('');
    const refresh = useCallback(
        async (change?: StreamChange) => {
            if (!runId) return;
            try {
                const kind = change?.kind;
                const tasks: Promise<unknown>[] = [];
                if (!kind || kind === 'state' || kind === 'active')
                    tasks.push(api.run(runId).then((value) => setState(value.state)));
                if (!kind || kind === 'events')
                    tasks.push(api.events(runId).then((value) => setEvents(value.items)));
                if (!kind || kind === 'activity')
                    tasks.push(api.activity(runId).then((value) => setActivity(value.items)));
                if (!kind || kind === 'plan')
                    tasks.push(api.plan(runId).then((value) => setPlan(value.content)));
                if (kind === 'live') tasks.push(api.run(runId).then((value) => setState(value.state)));
                await Promise.all(tasks);
                setError('');
            } catch (e) {
                setError(
                    e instanceof SessionExpiredError
                        ? 'Session expired. Start the dashboard again.'
                        : e instanceof Error
                          ? e.message
                          : 'Could not load run',
                );
            }
        },
        [runId],
    );
    useEffect(() => {
        setState(null);
        setEvents([]);
        setActivity([]);
        setPlan('');
        void refresh();
    }, [refresh]);
    return { state, events, activity, plan, error, refresh };
}
