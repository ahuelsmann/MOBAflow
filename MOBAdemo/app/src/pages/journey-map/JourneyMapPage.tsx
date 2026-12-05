import { useId, useState } from 'react';
import mapJson from '../../examples/journey-map.json';
import { parseJourneyMap } from '../../examples/parse-journey-map';
import { InertButton } from '../../shell/inert/InertButton';
import { browserOnlyHint } from '../collection/CollectionPage';
import './journey-map.css';

const journeys = parseJourneyMap(mapJson).journeys;

/** Journey Map example page (FR-080): route with stops, progress and status; "Next stop" moves only the marker in the browser. */
export function JourneyMapPage() {
  const selectId = useId();
  const [journeyId, setJourneyId] = useState(journeys[0]?.id ?? '');
  const [positions, setPositions] = useState<Record<string, number>>(
    () => Object.fromEntries(journeys.map((journey) => [journey.id, journey.currentStop])),
  );
  const journey = journeys.find((entry) => entry.id === journeyId);
  const current = journey ? positions[journey.id] ?? 0 : 0;
  const last = journey ? journey.stops.length - 1 : 0;
  const progress = last > 0 ? Math.round((current / last) * 100) : 0;
  const status = current >= last ? 'Arrived' : current === 0 ? 'Ready to depart' : 'En route';

  function move(delta: number) {
    if (!journey) return;
    setPositions((state) => ({ ...state, [journey.id]: Math.min(last, Math.max(0, current + delta)) }));
  }

  return (
    <div className="journey-map-page">
      <div className="sr-only"><h1>Journey Map</h1></div>
      <p className="journey-map-hint">{browserOnlyHint}</p>
      <section className="journey-map-panel moba-col moba-col--collection" aria-label="Journey route">
        <div className="journey-map-toolbar">
          <label htmlFor={selectId}>Active journey</label>
          <select id={selectId} value={journeyId} onChange={(event) => setJourneyId(event.currentTarget.value)}>
            {journeys.map((entry) => <option key={entry.id} value={entry.id}>{entry.name}</option>)}
          </select>
          <button type="button" onClick={() => move(-1)} disabled={current === 0}>Previous stop</button>
          <button type="button" onClick={() => move(1)} disabled={current >= last}>Next stop</button>
          <InertButton className="journey-map-exit">Exit</InertButton>
        </div>
        {journey ? (
          <>
            <ol className="journey-map-route" aria-label={`Route of ${journey.name}`}>
              {journey.stops.map((stop, index) => (
                <li key={`${stop.station}-${index}`} className="journey-map-stop" aria-current={index === current ? 'step' : undefined} data-passed={index < current ? 'true' : undefined}>
                  <span className="journey-map-marker" aria-hidden="true" />
                  <span className="journey-map-station">{stop.station}</span>
                  <span className="journey-map-times">
                    {stop.arrival && <span>Arrival {stop.arrival}</span>}
                    {stop.departure && <span>Departure {stop.departure}</span>}
                  </span>
                </li>
              ))}
            </ol>
            <p>Progress: <progress max={100} value={progress} aria-label="Journey progress">{progress}%</progress> {progress}%</p>
            <p role="status">Status: {status}</p>
          </>
        ) : (
          <p role="status">No journey selected</p>
        )}
      </section>
    </div>
  );
}
