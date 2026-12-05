import { useId, useState } from 'react';
import { parseTools } from '../../examples/parse-tools';
import toolsJson from '../../examples/tools.json';
import type { RecorderEntry } from '../../examples/types';
import { InertButton } from '../../shell/inert/InertButton';
import { ColumnBadge, ColumnPin } from '../../tokens/ColumnBadge';
import { browserOnlyHint } from '../collection/CollectionPage';
import './tools.css';

const recorder = parseTools(toolsJson).recorder;

type State = 'Idle' | 'Recording' | 'Paused';

/** Recorder example page (FR-080): session controls, markers and notes, timeline filters and selection in browser memory only. */
export function RecorderPage() {
  const prefix = useId();
  const [state, setState] = useState<State>('Idle');
  const [session, setSession] = useState('Recording');
  const [entries, setEntries] = useState<RecorderEntry[]>(recorder.entries);
  const [note, setNote] = useState('');
  const [category, setCategory] = useState('');
  const [severity, setSeverity] = useState('');
  const [search, setSearch] = useState('');
  const [selectedId, setSelectedId] = useState('');
  const query = search.trim().toLowerCase();
  const visible = entries.filter((entry) => (!category || entry.category === category)
    && (!severity || entry.severity === severity) && (!query || entry.text.toLowerCase().includes(query)));
  const selected = entries.find((entry) => entry.id === selectedId);

  function append(kind: 'Marker' | 'Note') {
    const text = note.trim() === '' ? `${kind} added` : note.trim();
    setEntries((current) => [...current, {
      id: `n${current.length + 1}`, time: '10:15:00', category: kind, source: 'Operator', severity: 'Info', text,
    }]);
    setNote('');
  }

  return (
    <div className="tools-page">
      <div className="tools-header"><h1>Recorder</h1><p>Capture ordered runtime activity, add context, and inspect portable recording artifacts.</p></div>
      <p className="tools-hint">{browserOnlyHint}</p>
      <section className="tools-pane moba-col moba-col--collection tools-wide" aria-label="Session">
        <div className="tools-row">
          <div className="tools-field">
            <label htmlFor={`${prefix}-session`}>Session name</label>
            <input id={`${prefix}-session`} className="tools-input" value={session} placeholder="Recording" onChange={(event) => setSession(event.currentTarget.value)} />
          </div>
          <button type="button" disabled={state !== 'Idle'} onClick={() => setState('Recording')}>Start</button>
          <button type="button" disabled={state !== 'Recording'} onClick={() => setState('Paused')}>Pause</button>
          <button type="button" disabled={state !== 'Paused'} onClick={() => setState('Recording')}>Resume</button>
          <button type="button" disabled={state === 'Idle'} onClick={() => setState('Idle')}>Stop</button>
          <InertButton className="tools-command">Import</InertButton>
          <InertButton className="tools-command">Export</InertButton>
          <p className="tools-state" role="status">State: {state}</p>
        </div>
        <div className="tools-row">
          <div className="tools-field tools-grow">
            <label htmlFor={`${prefix}-note`}>Marker or note</label>
            <input id={`${prefix}-note`} className="tools-input" placeholder="Describe the operational context" value={note} onChange={(event) => setNote(event.currentTarget.value)} />
          </div>
          <button type="button" onClick={() => append('Marker')}>Add marker</button>
          <button type="button" onClick={() => append('Note')}>Add note</button>
        </div>
      </section>
      <div className="tools-panes">
        <section className="tools-pane moba-col moba-col--helper" aria-label="Timeline">
          <h2 className="moba-col-title"><ColumnBadge role="helper" />Timeline<ColumnPin /></h2>
          <div className="tools-row">
            <div className="tools-field">
              <label htmlFor={`${prefix}-cat`}>Category</label>
              <select id={`${prefix}-cat`} className="tools-input" value={category} onChange={(event) => setCategory(event.currentTarget.value)}>
                <option value="">All categories</option>
                {recorder.categories.map((value) => <option key={value} value={value}>{value}</option>)}
              </select>
            </div>
            <div className="tools-field">
              <label htmlFor={`${prefix}-sev`}>Severity</label>
              <select id={`${prefix}-sev`} className="tools-input" value={severity} onChange={(event) => setSeverity(event.currentTarget.value)}>
                <option value="">All severities</option>
                {recorder.severities.map((value) => <option key={value} value={value}>{value}</option>)}
              </select>
            </div>
            <div className="tools-field tools-grow">
              <label htmlFor={`${prefix}-search`}>Search</label>
              <input id={`${prefix}-search`} type="search" className="tools-input" placeholder="Search timeline text" value={search} onChange={(event) => setSearch(event.currentTarget.value)} />
            </div>
            <button type="button" onClick={() => { setCategory(''); setSeverity(''); setSearch(''); }}>Clear</button>
          </div>
          <ul className="tools-list" aria-label="Recording timeline">
            {visible.map((entry) => (
              <li key={entry.id}>
                <button type="button" className="tools-list-item" aria-pressed={entry.id === selectedId} onClick={() => setSelectedId(entry.id)}>
                  {entry.time} {entry.category} {entry.severity}: {entry.text}
                </button>
              </li>
            ))}
          </ul>
          <p className="tools-empty" role="status">{visible.length === 0 ? 'No timeline entries. Start a session, import a recording, or adjust the active filters.' : ''}</p>
        </section>
        <section className="tools-pane moba-col moba-col--properties" aria-label="Selected entry">
          <h2 className="moba-col-title"><ColumnBadge role="properties" />Selected entry<ColumnPin /></h2>
          <p className="tools-empty" role="status">{selected ? `${selected.time} from ${selected.source}: ${selected.text}` : 'Select a timeline entry.'}</p>
          <h3>Isolated replay</h3>
          <div className="tools-actions">
            <InertButton className="tools-command">Play</InertButton>
            <InertButton className="tools-command">Step</InertButton>
            <InertButton className="tools-command">Seek</InertButton>
            <InertButton className="tools-command">Reset</InertButton>
          </div>
        </section>
      </div>
    </div>
  );
}
