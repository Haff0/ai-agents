import { useCallback, useEffect, useState } from 'react';
import { Panel, Group, Separator } from 'react-resizable-panels';
import { bootstrapSession } from '../api/session';
import { parseHash, setRunHash } from '../api/hash';
import { refetchTargets } from '../api/refetch';
import { useRun, useRuns } from '../api/hooks';
import { useRunStream } from '../api/stream';
import { readLayouts, saveLayouts } from '../api/layouts';
import { GraphView } from '../components/GraphView';
import type { SelectedNodeDetail } from '../components/GraphView';
import { LogColumns } from '../components/LogColumns';
import { RightPanel } from '../components/RightPanel';
import { TerminalBar } from '../components/TerminalBar';
import { RunSidebar } from '../components/RunSidebar';
import { TopBar } from '../components/TopBar';

export function App() {
    const [selectedNode, setSelectedNode] = useState<SelectedNodeDetail | null>(null);
    const [streamChange, setStreamChange] = useState<{
        runId: string;
        kind: string;
        file?: string;
        version: number;
    }>({ runId: '', kind: '', version: 0 });
    const [sessionReady, setSessionReady] = useState<boolean | null>(null);
    const [layouts, setLayouts] = useState(readLayouts);
    const [selectedId, setSelectedId] = useState(() => parseHash(window.location.hash).runId);
    // The hooks start loading by themselves once the session is ready.
    const runs = useRuns(sessionReady === true);
    const selected = runs.data?.runs.find((item) => item.runId === selectedId) ?? null;
    const run = useRun(selectedId, sessionReady === true);
    useEffect(() => setSelectedNode(null), [selectedId]);

    useEffect(() => {
        void bootstrapSession().then(setSessionReady);
    }, []);
    useEffect(() => {
        const syncHash = () => setSelectedId(parseHash(window.location.hash).runId);
        window.addEventListener('hashchange', syncHash);
        return () => window.removeEventListener('hashchange', syncHash);
    }, []);
    const onChange = useCallback(
        (change: Parameters<typeof refetchTargets>[0]) => {
            setStreamChange((current) => ({ ...change, version: current.version + 1 }));
            if (change.kind === 'resync') {
                void runs.refresh();
                if (selectedId) void run.refresh(change);
                return;
            }
            for (const target of refetchTargets(change)) {
                if (target.query === 'runs') void runs.refresh();
                if (target.runId === selectedId) void run.refresh(change);
            }
        },
        [runs.refresh, run.refresh, selectedId],
    );
    useRunStream(onChange, sessionReady === true);

    if (sessionReady === null) return <main className="session-message">Connecting to reader…</main>;
    if (!sessionReady)
        return (
            <main className="session-message">
                No reader session. Start the dashboard with
                ai/tools/runs-dashboard/scripts/Start-RunsDashboard.ps1.
            </main>
        );
    return (
        <main className="dashboard">
            <Group
                orientation="horizontal"
                className="workspace"
                id="workspace-panels"
                defaultLayout={layouts.workspace}
                onLayoutChanged={(layout) => {
                    const next = { ...layouts, workspace: layout };
                    setLayouts(next);
                    saveLayouts(next);
                }}
            >
                <Panel
                    id="sidebar"
                    defaultSize="18%"
                    minSize="14%"
                    maxSize="28%"
                    collapsible
                    collapsedSize="3%"
                >
                    <RunSidebar
                        runs={runs.data?.runs ?? []}
                        selectedId={selectedId}
                        onSelect={(id) => {
                            setSelectedId(id);
                            setRunHash(id);
                        }}
                    />
                </Panel>
                <Separator className="resize-handle" />
                <Panel id="main" defaultSize="57%" minSize="35%">
                    <div className="main-column">
                        <TopBar run={selected?.state ?? run.state} runsRoot={runs.data?.runsRoot ?? ''} />
                        {run.error && <div className="error-banner">{run.error}</div>}
                        <Group
                            orientation="vertical"
                            className="center-panels"
                            defaultLayout={layouts.center}
                            onLayoutChanged={(layout) => {
                                const next = { ...layouts, center: layout };
                                setLayouts(next);
                                saveLayouts(next);
                            }}
                        >
                            <Panel id="graph" defaultSize="56%" minSize="20%">
                                <GraphView
                                    run={run.state}
                                    activity={run.activity}
                                    events={run.events}
                                    onSelectNode={setSelectedNode}
                                />
                            </Panel>
                            <Separator className="resize-handle horizontal" />
                            <Panel id="logs" defaultSize="44%" minSize="20%">
                                <LogColumns
                                    run={run.state}
                                    liveLogs={selected?.liveLogs ?? []}
                                    streamFile={streamChange.file}
                                    streamRunId={streamChange.runId}
                                    streamKind={streamChange.kind}
                                    streamVersion={streamChange.version}
                                />
                            </Panel>
                        </Group>
                        <TerminalBar runId={selectedId} worktree={run.state?.worktree ?? null} />
                    </div>
                </Panel>
                <Separator className="resize-handle" />
                <Panel id="right" defaultSize="25%" minSize="18%" maxSize="38%">
                    <RightPanel
                        run={run.state}
                        plan={run.plan}
                        detail={selectedNode}
                        refreshKey={
                            streamChange.kind === 'resync' ||
                            (streamChange.runId === selectedId &&
                                ['activity', 'state'].includes(streamChange.kind))
                                ? streamChange.version
                                : 0
                        }
                    />
                </Panel>
            </Group>
        </main>
    );
}
