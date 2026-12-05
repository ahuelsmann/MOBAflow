import { useId, useState } from 'react';
import navigation from '../../examples/navigation.json';
import type { NavigationEntry } from '../../examples/types';
import {
  EventManagerPage, GoodsWagonsPage, JourneysPage, LocomotivesPage, PassengerWagonsPage, SolutionPage, StationsPage, TrainsPage,
} from '../../pages/collection/CollectionPages';
import { JourneyMapPage } from '../../pages/journey-map/JourneyMapPage';
import { DisplayPage } from '../../pages/tools/DisplayPage';
import { MatrixPage } from '../../pages/tools/MatrixPage';
import { MonitorPage } from '../../pages/tools/MonitorPage';
import { OverviewPage } from '../../pages/overview/OverviewPage';
import { SignalBoxPage } from '../../pages/signal-box/SignalBoxPage';
import { RecorderPage } from '../../pages/tools/RecorderPage';
import { TimetablePage } from '../../pages/timetable/TimetablePage';
import { TrackPlanPage } from '../../pages/track-plan/TrackPlanPage';
import { TrainControlFrame } from '../../pages/train-control/frame/TrainControlFrame';
import { WorkflowsPage } from '../../pages/workflows/WorkflowsPage';
import { NavigationIcon } from './NavigationIcon';
import './navigation.css';

const landingPage = 'traincontrol';
const disabledHint = 'Available in the MOBAflow desktop app (not included in this web demo)';

const entriesByKey = new Map<string, NavigationEntry>(
  navigation.entries.map((entry) => [entry.key, entry]),
);

const groups = new Map<string, NavigationEntry[]>();
for (const entry of navigation.entries) {
  const existing = groups.get(entry.category);
  if (existing) existing.push(entry);
  else groups.set(entry.category, [entry]);
}

function DesktopOnlyPage({ title }: Readonly<{ title: string }>) {
  return (
    <section className="demo-desktop-only moba-page-header" aria-label={title}>
      <h1>{title}</h1>
      <p>{disabledHint}</p>
    </section>
  );
}

function renderPageContent(page: string, entry: NavigationEntry | undefined) {
  if (page === landingPage) {
    return <TrainControlFrame />;
  }
  if (page === 'trackplaneditor') {
    return <TrackPlanPage />;
  }
  if (page === 'signalbox') {
    return <SignalBoxPage />;
  }
  if (page === 'workflows') {
    return <WorkflowsPage />;
  }
  if (page === 'journeys') {
    return <JourneysPage />;
  }
  if (page === 'locomotives') {
    return <LocomotivesPage />;
  }
  if (page === 'overview') {
    return <OverviewPage />;
  }
  if (page === 'solution') {
    return <SolutionPage />;
  }
  if (page === 'stations') {
    return <StationsPage />;
  }
  if (page === 'passengerwagons') {
    return <PassengerWagonsPage />;
  }
  if (page === 'goodswagons') {
    return <GoodsWagonsPage />;
  }
  if (page === 'trains') {
    return <TrainsPage />;
  }
  if (page === 'timetable') {
    return <TimetablePage />;
  }
  if (page === 'eventmanager') {
    return <EventManagerPage />;
  }
  if (page === 'journeymap') {
    return <JourneyMapPage />;
  }
  if (page === 'monitor') {
    return <MonitorPage />;
  }
  if (page === 'recorder') {
    return <RecorderPage />;
  }
  if (page === 'display') {
    return <DisplayPage />;
  }
  if (page === 'matrix') {
    return <MatrixPage />;
  }
  return <DesktopOnlyPage title={entry?.title ?? 'MOBAdemo'} />;
}

export function DemoShell() {
  const [page, setPage] = useState(landingPage);
  const hintId = useId();
  const currentEntry = entriesByKey.get(page);

  return (
    <div className="demo-nav-shell">
      <aside className="demo-nav-sidebar">
        <div className="demo-nav-chrome" aria-hidden="true">
          <span>←</span>
          <span>☰</span>
        </div>
        <p hidden id={hintId}>{disabledHint}</p>
        <nav aria-label="MOBAflow pages">
          {Array.from(groups, ([category, entries]) => (
            <ul key={category} aria-label={category}>
              {entries.map((entry) => {
                const available = entry.demoPage;
                const badgeId = entry.badge ? hintId + '-' + entry.key : undefined;
                const description = [badgeId, available ? undefined : hintId].filter(Boolean).join(' ');
                return (
                  <li key={entry.key}>
                    <button
                      type="button"
                      className="demo-nav-entry"
                      aria-current={entry.key === page ? 'page' : undefined}
                      data-desktop-only={available ? undefined : 'true'}
                      aria-describedby={description || undefined}
                      title={available ? entry.title : entry.title + '\n' + disabledHint}
                      onClick={() => setPage(entry.key)}
                    >
                      <NavigationIcon entry={entry} />
                      {entry.isBold ? <strong className="demo-nav-label">{entry.title}</strong> : <span className="demo-nav-label">{entry.title}</span>}
                      {entry.badge && (
                        <>
                          {' '}
                          <span className="demo-nav-badge" id={badgeId}>{entry.badge}</span>
                        </>
                      )}
                    </button>
                  </li>
                );
              })}
            </ul>
          ))}
        </nav>
      </aside>
      <main className="app-shell">
        {renderPageContent(page, currentEntry)}
      </main>
    </div>
  );
}
