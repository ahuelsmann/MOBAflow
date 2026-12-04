import { useId, useMemo, useState } from 'react';
import { defaultSources, parseExamples } from '../../../examples/loader';
import texts from '../../../examples/texts.json';
import { InertButton } from '../../../shell/inert/InertButton';
import { CabControlTiles } from '../gauges/CabControlTiles';
import { CurrentGauge } from '../gauges/CurrentGauge';
import { SpeedometerGauge } from '../gauges/SpeedometerGauge';
import { TimetablePanel } from '../gauges/TimetablePanel';
import { SpeedSlider } from '../slider/SpeedSlider';
import './frame.css';

// Desktop light-theme 20px symbols for the shipped flagship, kept inside the standalone app build.
const functionIcons = import.meta.glob<string>('./icons/*.png', { eager: true, query: '?url', import: 'default' });

function SeriesSearch({ value, onChange }: Readonly<{ value: string; onChange: (value: string) => void }>) {
  const hintId = useId();
  return (
    <div className="train-control-search">
      <input
        type="search"
        className="train-control-field"
        aria-label="Search by series"
        aria-describedby={hintId}
        placeholder="Search by series"
        value={value}
        onChange={(event) => onChange(event.currentTarget.value)}
      />
      <span id={hintId} className="train-control-search-hint">{texts.inertHint}</span>
    </div>
  );
}

function DirectionButton({ initialForward }: Readonly<{ initialForward: boolean }>) {
  const [forward, setForward] = useState(initialForward);
  return (
    <InertButton className="train-control-button" pressed={forward} onActivate={() => setForward(!forward)}>
      Direction: {forward ? 'Forward' : 'Reverse'}
    </InertButton>
  );
}

export function TrainControlFrame() {
  const { locomotives, timetable } = useMemo(() => parseExamples(defaultSources), []);
  const [selectedId, setSelectedId] = useState(() => locomotives.find((locomotive) => locomotive.selected)?.id);
  const [search, setSearch] = useState('');
  const selected = locomotives.find((locomotive) => locomotive.id === selectedId);
  if (!selected) return null;

  const query = search.trim().toLowerCase();
  const roster = query ? locomotives.filter((locomotive) => locomotive.name.toLowerCase().includes(query)) : locomotives;

  const drive = selected.prepared;

  return (
    <div className="train-control">
      <div className="train-control-header moba-page-header">
        <div className="train-control-toolbar" role="group" aria-label="Train Control toolbar">
          <div className="train-control-heading">
            <h1>Train Control</h1>
            <SeriesSearch value={search} onChange={setSearch} />
          </div>
          <InertButton className="train-control-emergency">
            <svg aria-hidden="true" viewBox="0 0 16 16" className="train-control-emergency-icon">
              <path d="m3 3 10 10m0-10L3 13" fill="none" stroke="currentColor" strokeWidth="2" />
            </svg>
            EMERGENCY STOP
          </InertButton>
        </div>
      </div>
      <div className="train-control-panels">
        <section className="train-control-panel" aria-label="Locomotives">
          <h2>Locomotives</h2>
          <ul className="train-control-roster">
            {roster.map((locomotive) => (
              <li key={locomotive.id}>
                <InertButton
                  className="train-control-locomotive"
                  pressed={locomotive.id === selectedId}
                  label={locomotive.name}
                  onActivate={() => setSelectedId(locomotive.id)}
                >
                  <img src={locomotive.photoUrl} alt="" />
                  <span>{locomotive.name}</span>
                </InertButton>
              </li>
            ))}
          </ul>
          {/* Keyed by locomotive so that its prepared settings come back when it is selected again. */}
          <div key={selected.id} className="train-control-drive" role="group" aria-label="Driving settings">
            <DirectionButton initialForward={drive.direction === 'forward'} />
            <InertButton className="train-control-button" label={'DCC speed steps: ' + drive.speedSteps}>
              DCC speed steps: {drive.speedSteps} <span aria-hidden="true">▾</span>
            </InertButton>
            <InertButton className="train-control-button" pressed={drive.accelerationRamp}>Acceleration ramp</InertButton>
          </div>
        </section>
        <div className="train-control-center">
          <TimetablePanel timetable={timetable} />
          <CabControlTiles
            key={selected.id}
            brake={drive.brake}
            doorRelease={drive.doorRelease}
            doorBlocking={drive.doorBlocking}
          />
          <section className="train-control-panel tc-gauge-panel" aria-label="Speedometer">
            <h2 className="sr-only">Speedometer</h2>
            <SpeedometerGauge speedKmh={drive.speedKmh} />
            <SpeedSlider initialStep={drive.speed} />
          </section>
          <CurrentGauge
            currentAmps={drive.currentAmps}
            maxCurrentAmps={drive.maxCurrentAmps}
            trackVoltage={drive.trackVoltage}
          />
        </div>
        <section className="train-control-panel" aria-label="Functions">
          <h2>Functions</h2>
          <ul key={selected.id} className="train-control-functions">
            {selected.functions.map((item) => (
              <li key={item.number}>
                <InertButton className="train-control-function" pressed={item.pressed}>
                  <img className="train-control-function-icon" src={functionIcons['./icons/' + item.icon + '.png']} alt="" />
                  <span className="train-control-function-number">F{item.number}</span>{' '}
                  <span lang="de">{item.name}</span>
                </InertButton>
              </li>
            ))}
          </ul>
        </section>
      </div>
    </div>
  );
}
