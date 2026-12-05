import { useId, useState } from 'react';
import overviewJson from '../../examples/overview.json';
import { parseOverview } from '../../examples/parse-overview';
import type { OverviewRow } from '../../examples/types';
import { browserOnlyHint } from '../collection/CollectionPage';
import { ClampedNumberInput } from '../collection/ClampedNumberInput';
import './overview.css';

const overview = parseOverview(overviewJson);

function RowList({ rows }: Readonly<{ rows: OverviewRow[] }>) {
  return (
    <dl className="overview-rows">
      {rows.map((row) => (
        <div key={row.label} className="overview-row">
          <dt>{row.label}</dt>
          <dd>{row.value}</dd>
        </div>
      ))}
    </dl>
  );
}

/** Overview dashboard example (FR-080): cards of the main window overview; counters and settings respond in browser memory only. */
export function OverviewPage() {
  const prefix = useId();
  const [lapCount, setLapCount] = useState(overview.counterSettings.targetLapCount);
  const [timerFilter, setTimerFilter] = useState(overview.counterSettings.useTimerFilter);
  const [interval, setIntervalSeconds] = useState(overview.counterSettings.intervalSeconds);
  const [counts, setCounts] = useState(() => overview.trackStatistics.inPorts.map((port) => port.count));
  const [inputs, setInputs] = useState(() => overview.trackStatistics.inPorts.map(() => ''));

  function setCount(index: number, value: number) {
    setCounts((current) => current.map((count, i) => (i === index ? value : count)));
  }

  return (
    <div className="overview-page">
      <div className="sr-only"><h1>Overview</h1></div>
      <p className="overview-hint">{browserOnlyHint}</p>
      <div className="overview-grid">
        <section className="overview-card moba-col moba-col--collection" aria-label={overview.restApi.title}>
          <h2 className="moba-col-title">{overview.restApi.title}</h2>
          <RowList rows={overview.restApi.rows} />
          <h3>{overview.restApi.clientsTitle}</h3>
          <ul className="overview-clients">
            {overview.restApi.clients.map((client) => <li key={client}>{client}</li>)}
          </ul>
        </section>

        <section className="overview-card moba-col moba-col--helper" aria-label={overview.z21State.title}>
          <h2 className="moba-col-title">{overview.z21State.title}</h2>
          <RowList rows={overview.z21State.rows} />
          <h3>{overview.versions.title}</h3>
          <RowList rows={overview.versions.rows} />
        </section>

        <section className="overview-card moba-col moba-col--properties" aria-label={overview.counterSettings.title}>
          <h2 className="moba-col-title">{overview.counterSettings.title}</h2>
          <div className="overview-field">
            <label htmlFor={`${prefix}-laps`}>Target lap count</label>
            <ClampedNumberInput id={`${prefix}-laps`} className="overview-input" value={lapCount} onCommit={setLapCount} />
          </div>
          <label className="overview-toggle">
            <input type="checkbox" role="switch" checked={timerFilter} onChange={(event) => setTimerFilter(event.currentTarget.checked)} />
            <span>Use timer filter</span>
          </label>
          <p className="overview-note">{overview.counterSettings.timerFilterHint}</p>
          <div className="overview-field">
            <label htmlFor={`${prefix}-interval`}>Timer interval (seconds)</label>
            <ClampedNumberInput id={`${prefix}-interval`} className="overview-input" disabled={!timerFilter} value={interval} onCommit={setIntervalSeconds} />
          </div>
          <p className="overview-note">{overview.counterSettings.intervalHint}</p>
        </section>

        <section className="overview-card overview-card-wide moba-col moba-col--collection" aria-label={overview.trackStatistics.title}>
          <div className="overview-card-header">
            <h2 className="moba-col-title">{overview.trackStatistics.title}</h2>
            <button type="button" onClick={() => setCounts(counts.map(() => 0))}>Reset all counters</button>
          </div>
          <table className="overview-table">
            <thead>
              <tr><th scope="col">Port</th><th scope="col">Count</th><th scope="col">Last lap</th><th scope="col">Last seen</th><th scope="col">Counter</th></tr>
            </thead>
            <tbody>
              {overview.trackStatistics.inPorts.map((port, index) => (
                <tr key={port.id}>
                  <th scope="row">{port.name}</th>
                  <td>{counts[index]} / {lapCount}</td>
                  <td>{port.lastLap}</td>
                  <td>{port.lastSeen}</td>
                  <td className="overview-counter-cell">
                    <input
                      type="number"
                      min={0}
                      className="overview-input"
                      aria-label={`New counter value for ${port.name}`}
                      placeholder="New counter value"
                      value={inputs[index]}
                      onChange={(event) => {
                        const value = event.currentTarget.value;
                        setInputs((current) => current.map((entry, i) => (i === index ? value : entry)));
                      }}
                    />
                    <button type="button" aria-label={`Set ${port.name}`} disabled={inputs[index] === '' || Number(inputs[index]) < 0} onClick={() => setCount(index, Math.max(0, Number(inputs[index]) || 0))}>Set</button>
                    <button type="button" aria-label={`Reset ${port.name}`} onClick={() => setCount(index, 0)}>Reset</button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      </div>
    </div>
  );
}
