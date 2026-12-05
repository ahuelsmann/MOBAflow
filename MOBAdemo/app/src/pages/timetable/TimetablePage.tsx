import { useEffect, useId, useRef, useState } from 'react';
import servicesJson from '../../examples/timetable-services.json';
import { parseTimetableServices } from '../../examples/parse-timetable-services';
import type { TimetableService } from '../../examples/types';
import { InertButton } from '../../shell/inert/InertButton';
import { browserOnlyHint } from '../collection/CollectionPage';
import './timetable.css';

const initial = parseTimetableServices(servicesJson).services;

type Status = 'Planned' | 'Held' | 'Completed' | 'Cancelled';

export function shiftTime(time: string | undefined, minutes: number): string | undefined {
  if (!time) return time;
  const [hours = 0, mins = 0] = time.split(':').map(Number);
  const total = (((hours * 60 + mins + minutes) % 1440) + 1440) % 1440;
  return `${String(Math.floor(total / 60)).padStart(2, '0')}:${String(total % 60).padStart(2, '0')}`;
}

/** Timetable example page (FR-080): filters, service list, details, operation and stops; browser memory only. */
export function TimetablePage() {
  const prefix = useId();
  const [services, setServices] = useState<TimetableService[]>(initial);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [search, setSearch] = useState('');
  const [hour, setHour] = useState('all');
  const [statuses, setStatuses] = useState<Record<string, Status>>({});
  const [stopIndex, setStopIndex] = useState(0);
  const [actuals, setActuals] = useState<Record<string, string>>({});
  const listRef = useRef<HTMLUListElement>(null);
  const searchRef = useRef<HTMLInputElement>(null);
  const refocusAfterDelete = useRef(false);
  const query = search.trim().toLowerCase();
  const hours = [...new Set(initial.map((service) => service.hour))];
  const visible = services.filter(
    (service) => (hour === 'all' || service.hour === hour)
      && (!query || `${service.number} ${service.name}`.toLowerCase().includes(query)),
  );
  const selected = services.find((service) => service.id === selectedId);
  const status = selected ? statuses[selected.id] ?? 'Planned' : 'Planned';

  // After a delete the focused button is gone: move focus to the next service, or to the search box when none is left.
  useEffect(() => {
    if (!refocusAfterDelete.current) return;
    refocusAfterDelete.current = false;
    (listRef.current?.querySelector<HTMLElement>('button') ?? searchRef.current)?.focus();
  }, [services]);

  function deleteSelected() {
    if (!selected) return;
    refocusAfterDelete.current = true;
    setServices((current) => current.filter((service) => service.id !== selected.id));
    setSelectedId(null);
  }

  function updateService(change: (service: TimetableService) => TimetableService) {
    setServices((current) => current.map((service) => (service.id === selectedId ? change(service) : service)));
  }

  function setStatus(next: Status) {
    if (selected) setStatuses((current) => ({ ...current, [selected.id]: next }));
  }

  function record(kind: 'arrival' | 'departure') {
    const stop = selected?.stops[stopIndex];
    const planned = stop?.[kind];
    if (selected && planned) setActuals((current) => ({ ...current, [`${selected.id}-${stopIndex}-${kind}`]: planned }));
  }

  function shift(minutes: number) {
    updateService((service) => ({
      ...service,
      stops: service.stops.map((stop, index) => (index === stopIndex
        ? { ...stop, arrival: shiftTime(stop.arrival, minutes), departure: shiftTime(stop.departure, minutes) }
        : stop)),
    }));
  }

  function clearFilters() {
    setSearch('');
    setHour('all');
  }

  return (
    <div className="timetable-page">
      <div className="timetable-header">
        <h1>Timetable</h1>
        <p>Plan services and manage the current operating session.</p>
      </div>
      <p className="timetable-hint">{browserOnlyHint}</p>
      <div className="timetable-panes">
        <section className="timetable-pane moba-col moba-col--collection" aria-label="Services">
          <h2 className="moba-col-title">Services</h2>
          <div className="timetable-filters">
            <label htmlFor={`${prefix}-hour`}>Upcoming hours</label>
            <select id={`${prefix}-hour`} className="timetable-input" value={hour} onChange={(event) => setHour(event.currentTarget.value)}>
              <option value="all">All hours</option>
              {hours.map((value) => <option key={value} value={value}>{value}:00</option>)}
            </select>
            <input ref={searchRef} type="search" className="timetable-input" aria-label="Search services" placeholder="Search services..." value={search} onChange={(event) => setSearch(event.currentTarget.value)} />
            <button type="button" aria-label="Clear timetable filters" onClick={clearFilters}>Clear</button>
          </div>
          <ul ref={listRef} className="timetable-list" aria-label="Timetable services">
            {visible.map((service) => (
              <li key={service.id}>
                <button type="button" className="timetable-list-item" aria-pressed={service.id === selectedId} onClick={() => { setSelectedId(service.id); setStopIndex(0); }}>
                  <strong>{service.number}</strong> {service.name}
                </button>
              </li>
            ))}
          </ul>
          {visible.length === 0 && (
            <>
              <div role="status" className="timetable-empty">
                <p><strong>No matching services</strong></p>
                <p>Change your search or clear the filters.</p>
              </div>
              <button type="button" onClick={clearFilters}>Clear filters</button>
            </>
          )}
        </section>

        <section className="timetable-pane moba-col moba-col--properties" aria-label="Service details">
          {selected ? (
            <>
              <h2 className="moba-col-title">Service details</h2>
              <div className="timetable-field">
                <label htmlFor={`${prefix}-number`}>Service number</label>
                <input id={`${prefix}-number`} className="timetable-input" value={selected.number} onChange={(event) => { const number = event.currentTarget.value; updateService((service) => ({ ...service, number })); }} />
              </div>
              <div className="timetable-field">
                <label htmlFor={`${prefix}-name`}>Name</label>
                <input id={`${prefix}-name`} className="timetable-input" value={selected.name} onChange={(event) => { const name = event.currentTarget.value; updateService((service) => ({ ...service, name })); }} />
              </div>
              <InertButton className="timetable-command">Save definition</InertButton>

              <h3>Service operation</h3>
              <p className="timetable-status" role="status">Status: {status}</p>
              <div className="timetable-commands">
                <button type="button" onClick={() => setStatus('Held')}>Hold 5 min</button>
                <button type="button" onClick={() => setStatus('Planned')}>Release</button>
                <button type="button" onClick={() => setStatus('Completed')}>Complete</button>
                <InertButton className="timetable-command">Next train</InertButton>
                <InertButton className="timetable-command">Next journey</InertButton>
                <button type="button" onClick={() => setStatus('Cancelled')}>Cancel service</button>
                <button type="button" onClick={deleteSelected}>Delete definition</button>
              </div>

              <h3>Station stops</h3>
              <p className="timetable-note">Select a stop to record arrival or departure.</p>
              <table className="timetable-table" aria-label="Station stops for the selected service">
                <thead>
                  <tr><th scope="col">Station</th><th scope="col">Platform</th><th scope="col">Arrival planned</th><th scope="col">Arrival actual</th><th scope="col">Departure planned</th><th scope="col">Departure actual</th></tr>
                </thead>
                <tbody>
                  {selected.stops.map((stop, index) => (
                    <tr key={`${stop.station}-${index}`}>
                      <th scope="row">
                        <button type="button" aria-pressed={index === stopIndex} onClick={() => setStopIndex(index)}>{stop.station}</button>
                      </th>
                      <td>{stop.platform}</td>
                      <td>{stop.arrival ?? '-'}</td>
                      <td>{actuals[`${selected.id}-${index}-arrival`] ?? '-'}</td>
                      <td>{stop.departure ?? '-'}</td>
                      <td>{actuals[`${selected.id}-${index}-departure`] ?? '-'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
              <div className="timetable-commands">
                <button type="button" onClick={() => record('arrival')}>Record arrival</button>
                <button type="button" onClick={() => record('departure')}>Record departure</button>
                <InertButton className="timetable-command">Next platform</InertButton>
                <button type="button" onClick={() => shift(-5)}>Shift 5 min earlier</button>
                <button type="button" onClick={() => shift(5)}>Shift 5 min later</button>
              </div>
            </>
          ) : (
            <div role="status" className="timetable-empty">
              <h2 className="moba-col-title">Select a service</h2>
              <p>Choose a service to edit its details, view station stops and manage its operation.</p>
            </div>
          )}
        </section>
      </div>
    </div>
  );
}
