import { useState } from 'react';
import { parseTools } from '../../examples/parse-tools';
import toolsJson from '../../examples/tools.json';
import { ColumnBadge, ColumnPin } from '../../tokens/ColumnBadge';
import { browserOnlyHint } from '../collection/CollectionPage';
import './tools.css';

const tools = parseTools(toolsJson);

/** Monitor example page (FR-080): Z21 traffic table and application log; pause and clear act on browser memory only. */
export function MonitorPage() {
  const [packets, setPackets] = useState(tools.monitor.packets);
  const [logs, setLogs] = useState(tools.monitor.logs);
  const [paused, setPaused] = useState(false);
  return (
    <div className="tools-page">
      <div className="sr-only"><h1>Monitor</h1></div>
      <p className="tools-hint">{browserOnlyHint}</p>
      <div className="tools-panes">
        <section className="tools-pane moba-col moba-col--collection" aria-label="Z21 Traffic">
          <div className="tools-pane-header">
            <h2 className="moba-col-title"><ColumnBadge role="collection" />Z21 Traffic<ColumnPin /></h2>
            <div className="tools-actions">
              <button type="button" aria-pressed={paused} onClick={() => setPaused(!paused)}>Pause auto-scroll</button>
              <button type="button" onClick={() => setPackets([])}>Clear traffic</button>
            </div>
          </div>
          <table className="tools-table" aria-label="Z21 traffic packets">
            <thead><tr><th scope="col">Time</th><th scope="col">Dir</th><th scope="col">InPort</th><th scope="col">Packet type</th></tr></thead>
            <tbody>
              {packets.map((packet) => (
                <tr key={packet.time}><td>{packet.time}</td><td>{packet.dir}</td><td>{packet.inport}</td><td>{packet.type}</td></tr>
              ))}
            </tbody>
          </table>
          <p className="tools-empty" role="status">{packets.length === 0 ? 'No traffic captured.' : ''}</p>
        </section>
        <section className="tools-pane moba-col moba-col--helper" aria-label="Application Log">
          <div className="tools-pane-header">
            <h2 className="moba-col-title"><ColumnBadge role="helper" />Application Log<ColumnPin /></h2>
            <button type="button" onClick={() => setLogs([])}>Clear log</button>
          </div>
          <ul className="tools-log" aria-label="Log entries">
            {logs.map((line) => <li key={line}>{line}</li>)}
          </ul>
          <p className="tools-empty" role="status">{logs.length === 0 ? 'No log entries.' : ''}</p>
        </section>
      </div>
    </div>
  );
}
