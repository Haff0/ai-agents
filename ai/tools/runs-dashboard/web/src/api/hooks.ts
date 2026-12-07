import { useCallback, useEffect, useRef, useState } from 'react';
import type { Dispatch, SetStateAction } from 'react';
import { api, SessionExpiredError } from './client';
import type {
    Collection,
    RunActivity,
    RunEvent,
    RunState,
    RunsResponse,
    StreamChange,
} from './types';

// Browser-side caps keep long runs cheap to render; the server still pages the source.
const ACTIVITY_CAP = 2000;
const EVENTS_CAP = 500;

/** Offsets of the last page received for one run; undefined means "load from the start". */
interface RunCursors {
    runId: string;
    activityOffset?: number;
    eventsOffset?: number;
}

// Both hooks load only once `enabled` is true: requests before the session cookie exists would get 401.
export function useRuns(enabled: boolean) {
    const [data, setData] = useState<RunsResponse | null>(null);
    const [error, setError] = useState('');
    const refresh = useCallback(async () => {
        if (!enabled) return;
        try {
            setData(await api.runs());
            setError('');
        } catch (e) {
            setError(e instanceof Error ? e.message : 'Could not load runs');
        }
    }, [enabled]);
    useEffect(() => {
        void refresh();
    }, [refresh]);
    return { data, error, refresh };
}

/** An offset-addressed page extends the list only when it continues from the stored cursor. */
function appendOrReplace<T>(
    previous: T[],
    page: Collection<T>,
    fromOffset: number | undefined,
    cap: number,
): T[] {
    const canAppend = fromOffset !== undefined && page.nextOffset !== undefined && !page.reset;
    const next = canAppend ? [...previous, ...page.items] : page.items;
    return next.slice(-cap);
}

/** Cursors belong to a single run; switching runs or resyncing starts from the beginning. */
function cursorsFor(runId: string, cursors: RunCursors, change?: StreamChange): RunCursors {
    return cursors.runId === runId && change?.kind !== 'resync' ? cursors : { runId };
}

async function syncCollection<T>(
    page: Promise<Collection<T>>,
    fromOffset: number | undefined,
    cap: number,
    setItems: Dispatch<SetStateAction<T[]>>,
): Promise<number | undefined> {
    const value = await page;
    setItems((previous) => appendOrReplace(previous, value, fromOffset, cap));
    return value.nextOffset;
}

export function useRun(runId: string | null, enabled: boolean) {
    const [state, setState] = useState<RunState | null>(null);
    const [events, setEvents] = useState<RunEvent[]>([]);
    const [activity, setActivity] = useState<RunActivity[]>([]);
    const [plan, setPlan] = useState('');
    const [error, setError] = useState('');
    const cursors = useRef<RunCursors>({ runId: '' });
    // Loads run one after another so an incremental request never reads a cursor that is still moving.
    const queue = useRef<Promise<void>>(Promise.resolve());

    const load = useCallback(
        async (change?: StreamChange) => {
            if (!runId || !enabled) return;
            const kind = change?.kind === 'resync' ? undefined : change?.kind;
            const cursor = cursorsFor(runId, cursors.current, change);
            cursors.current = cursor;
            try {
                const tasks: Promise<unknown>[] = [];
                if (!kind || kind === 'state' || kind === 'active')
                    tasks.push(api.run(runId).then((value) => setState(value.state)));
                if (!kind || kind === 'events') {
                    const fromOffset = kind === 'events' ? cursor.eventsOffset : undefined;
                    tasks.push(
                        syncCollection(
                            api.events(runId, { afterOffset: fromOffset }),
                            fromOffset,
                            EVENTS_CAP,
                            setEvents,
                        ).then((next) => {
                            cursor.eventsOffset = next;
                        }),
                    );
                }
                if (!kind || kind === 'activity') {
                    const fromOffset = kind === 'activity' ? cursor.activityOffset : undefined;
                    tasks.push(
                        syncCollection(
                            api.activity(runId, { afterOffset: fromOffset }),
                            fromOffset,
                            ACTIVITY_CAP,
                            setActivity,
                        ).then((next) => {
                            cursor.activityOffset = next;
                        }),
                    );
                }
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
        [runId, enabled],
    );

    const refresh = useCallback(
        (change?: StreamChange) => {
            const next = queue.current.then(() => load(change));
            queue.current = next;
            return next;
        },
        [load],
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
