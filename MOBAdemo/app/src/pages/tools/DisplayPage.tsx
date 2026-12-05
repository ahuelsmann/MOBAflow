import { useId, useState } from 'react';
import toolsJson from '../../examples/tools.json';
import type { ToolsFile } from '../../examples/types';
import { ColumnBadge, ColumnPin } from '../../tokens/ColumnBadge';
import { browserOnlyHint } from '../collection/CollectionPage';
import { ClampedNumberInput } from '../collection/ClampedNumberInput';
import './tools.css';

const display = (toolsJson as ToolsFile).display;

/** ESP32 Display example page (FR-080): connecting only reveals example negotiation values; nothing leaves the browser. */
export function DisplayPage() {
  const prefix = useId();
  const [connected, setConnected] = useState(false);
  const [brightness, setBrightness] = useState(80);
  const [result, setResult] = useState('No command sent.');
  return (
    <div className="tools-page">
      <div className="tools-header"><h1>ESP32 Display</h1></div>
      <p className="tools-hint">{browserOnlyHint}</p>
      <div className="tools-panes">
        <section className="tools-pane moba-col moba-col--collection" aria-label="Endpoint">
          <h2 className="moba-col-title"><ColumnBadge role="collection" />Endpoint<ColumnPin /></h2>
          <p>{display.endpoint}</p>
          <p className="tools-empty">Validate the endpoint and negotiate protocol capabilities</p>
          <button type="button" onClick={() => { setConnected(true); setResult('Negotiated with the example device.'); }}>Connect and negotiate</button>
          <p role="status">Connection: {connected ? 'Negotiated (example)' : 'Not connected'}</p>
          <h3>Negotiation</h3>
          {connected ? (
            <dl className="tools-defs">
              {display.negotiation.map((row) => (
                <div key={row.label}><dt>{row.label}</dt><dd>{row.value}</dd></div>
              ))}
            </dl>
          ) : <p className="tools-empty">Connect to read protocol, capability and health information.</p>}
        </section>
        <section className="tools-pane moba-col moba-col--properties" aria-label="Live device diagnostics">
          <h2 className="moba-col-title"><ColumnBadge role="properties" />Live device diagnostics<ColumnPin /></h2>
          <button type="button" disabled={!connected} onClick={() => setResult(`Health: ${display.health}`)}>Refresh health</button>
          <h3>Test and optional commands</h3>
          <div className="tools-actions">
            <button type="button" disabled={!connected} onClick={() => setResult('Standard test pattern sent (example).')}>Send standard test pattern</button>
            <button type="button" disabled={!connected} onClick={() => setResult('Device test pattern rendered (example).')}>Render device test pattern</button>
          </div>
          <div className="tools-field">
            <label htmlFor={`${prefix}-brightness`}>Brightness percentage</label>
            <ClampedNumberInput id={`${prefix}-brightness`} className="tools-input" value={brightness} onCommit={(value) => setBrightness(Math.min(100, value))} />
          </div>
          <button type="button" disabled={!connected} onClick={() => setResult(`Brightness set to ${brightness}% (example).`)}>Apply brightness</button>
          <h3>Last result</h3>
          <p role="status">{result}</p>
        </section>
      </div>
    </div>
  );
}
