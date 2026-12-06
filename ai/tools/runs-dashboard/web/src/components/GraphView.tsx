import type { RunActivity, RunEvent, RunState } from '../api/types';

export function GraphView({
    run,
    activity,
    events,
}: {
    run: RunState | null;
    activity: RunActivity[];
    events: RunEvent[];
}) {
    const agents = run?.activeAgents ?? [];
    const lanes = agents.length
        ? agents.map((agent) => agent.role)
        : [
              ...new Set([
                  ...events.map((event) => event.agentRole || event.agent || 'run'),
                  ...activity.map((item) => item.agentRole || item.ai),
              ]),
          ];
    return (
        <section className="graph-panel panel">
            <div className="panel-heading">
                <strong>ACTIVITY GRAPH</strong>
                <span>
                    {activity.length} activity · {events.length} events
                </span>
            </div>
            {!activity.length && !events.length ? (
                <div className="placeholder">Waiting for run activity</div>
            ) : (
                <div className="graph-lanes">
                    {lanes.map((lane) => (
                        <div className="lane" key={lane}>
                            <span className="lane-name">{lane}</span>
                            <div className="lane-items">
                                {events
                                    .filter((event) => (event.agentRole || event.agent || 'run') === lane)
                                    .map((event, index) => (
                                        <span
                                            className={`event-node ${event.status}`}
                                            key={`${event.ts}-${index}`}
                                            title={`${event.phase}: ${event.status}`}
                                        >
                                            {event.phase}
                                        </span>
                                    ))}
                                {activity
                                    .filter((item) => (item.agentRole || item.ai) === lane)
                                    .slice(-8)
                                    .map((item, index) => (
                                        <span
                                            className={`activity-node ${item.category}`}
                                            key={`${item.ts}-${index}`}
                                            title={`${item.tool}: ${item.target}`}
                                        >
                                            {item.category}
                                        </span>
                                    ))}
                            </div>
                        </div>
                    ))}
                </div>
            )}
        </section>
    );
}
