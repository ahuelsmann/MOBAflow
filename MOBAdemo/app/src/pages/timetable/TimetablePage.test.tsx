import { fireEvent, render, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { App } from '../../App';
import { browserOnlyHint } from '../collection/CollectionPage';
import { EventManagerPage } from '../collection/CollectionPages';
import { JourneyMapPage } from '../journey-map/JourneyMapPage';
import { TimetablePage, shiftTime } from './TimetablePage';

describe('shiftTime', () => {
  it('shifts across the hour and day and keeps missing times', () => {
    expect(shiftTime('10:14', 5)).toBe('10:19');
    expect(shiftTime('10:02', -5)).toBe('09:57');
    expect(shiftTime('00:03', -5)).toBe('23:58');
    expect(shiftTime(undefined, 5)).toBeUndefined();
  });
});

describe('TimetablePage (FR-080, FR-081)', () => {
  it('shows heading, hint and an empty details state', () => {
    render(<TimetablePage />);
    expect(screen.getByRole('heading', { level: 1, name: 'Timetable' })).toBeVisible();
    expect(screen.getByText(browserOnlyHint)).toBeVisible();
    expect(screen.getByText('Select a service')).toBeVisible();
    expect(within(screen.getByRole('list', { name: 'Timetable services' })).getAllByRole('listitem')).toHaveLength(3);
  });

  it('filters by hour and search and clears the filters', () => {
    render(<TimetablePage />);
    const list = screen.getByRole('list', { name: 'Timetable services' });
    fireEvent.change(screen.getByLabelText('Upcoming hours'), { target: { value: '11' } });
    expect(within(list).getAllByRole('listitem')).toHaveLength(2);
    fireEvent.change(screen.getByRole('searchbox', { name: 'Search services' }), { target: { value: 'zzz' } });
    expect(screen.getByText('No matching services')).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Clear timetable filters' }));
    expect(within(list).getAllByRole('listitem')).toHaveLength(3);
  });

  it('edits a service, changes its status and records and shifts stops in memory', () => {
    render(<TimetablePage />);
    fireEvent.click(screen.getByRole('button', { name: /RB 21/ }));
    fireEvent.change(screen.getByLabelText('Service number'), { target: { value: 'RB 99' } });
    expect(screen.getByRole('button', { name: /RB 99/ })).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Hold 5 min' }));
    expect(screen.getByText('Status: Held')).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Release' }));
    expect(screen.getByText('Status: Planned')).toBeVisible();
    const table = screen.getByRole('table', { name: 'Station stops for the selected service' });
    fireEvent.click(within(table).getByRole('button', { name: 'Riverside' }));
    fireEvent.click(screen.getByRole('button', { name: 'Record arrival' }));
    expect(within(within(table).getByRole('row', { name: /Riverside/ })).getAllByText('10:14')).toHaveLength(2);
    fireEvent.click(screen.getByRole('button', { name: 'Shift 5 min later' }));
    expect(within(within(table).getByRole('row', { name: /Riverside/ })).getByText('10:19')).toBeVisible();
  });

  it('deletes a definition and shows the desktop hint on plain commands', () => {
    render(<TimetablePage />);
    fireEvent.click(screen.getByRole('button', { name: /IC 7/ }));
    expect(screen.getByRole('button', { name: 'Save definition' })).toHaveAccessibleDescription('Available in the MOBAflow desktop app');
    fireEvent.click(screen.getByRole('button', { name: 'Delete definition' }));
    expect(screen.queryByRole('button', { name: /IC 7/ })).toBeNull();
    expect(screen.getByText('Select a service')).toBeVisible();
  });

  it('moves focus to the next service after Delete definition and to the search box when none is left (L2)', () => {
    render(<TimetablePage />);
    const remaining = () => within(screen.getByRole('list', { name: 'Timetable services' })).queryAllByRole('button');
    while (remaining().length > 0) {
      fireEvent.click(remaining()[0]!);
      fireEvent.click(screen.getByRole('button', { name: 'Delete definition' }));
      const next = remaining()[0];
      expect(document.activeElement).toBe(next ?? screen.getByRole('searchbox', { name: 'Search services' }));
    }
  });

  it('keeps the Clear filters button outside the status region of the empty state (nit)', () => {
    render(<TimetablePage />);
    fireEvent.change(screen.getByRole('searchbox', { name: 'Search services' }), { target: { value: 'zzz' } });
    const status = screen.getByText('No matching services').closest('[role="status"]');
    expect(status).not.toBeNull();
    expect(within(status as HTMLElement).queryByRole('button')).toBeNull();
    expect(screen.getByRole('button', { name: 'Clear filters' })).toBeVisible();
  });
});

describe('JourneyMapPage and EventManagerPage (FR-080)', () => {
  it('moves the current stop and updates progress and status', () => {
    render(<JourneyMapPage />);
    expect(screen.getByRole('heading', { level: 1, name: 'Journey Map' })).toBeInTheDocument();
    expect(screen.getByText('Status: En route')).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Next stop' }));
    fireEvent.click(screen.getByRole('button', { name: 'Next stop' }));
    expect(screen.getByText('Status: Arrived')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Next stop' })).toBeDisabled();
    fireEvent.change(screen.getByLabelText('Active journey'), { target: { value: 'map-ring' } });
    expect(screen.getByText('Status: Ready to depart')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Previous stop' })).toBeDisabled();
  });

  it('shows the event list with the workflow library and enabled switch', () => {
    render(<EventManagerPage />);
    expect(screen.getByRole('heading', { level: 1, name: 'Event Manager' })).toBeInTheDocument();
    const assigned = screen.getByRole('list', { name: 'Workflow of Arrival announcement' });
    expect(within(assigned).getAllByRole('button').map((button) => button.textContent)).toEqual(['Arrival Main Station']);
    fireEvent.click(screen.getByRole('button', { name: 'Shunting Announcement' }));
    expect(within(assigned).getAllByRole('button').map((button) => button.textContent)).toEqual(['Arrival Main Station', 'Shunting Announcement']);
    expect(screen.getByLabelText('InPort')).toHaveAttribute('min', '1');
    const enabled = screen.getByRole('switch', { name: 'Enabled' });
    fireEvent.click(enabled);
    expect(enabled).not.toBeChecked();
    expect(screen.getByRole('button', { name: 'Undo' })).toHaveAccessibleDescription('Available in the MOBAflow desktop app');
  });

  it('opens the three pages from the navigation', async () => {
    render(<App load={async () => {}} />);
    for (const [name, heading] of [[/^Timetable/, 'Timetable'], [/^Event Manager/, 'Event Manager'], [/^Journey Map/, 'Journey Map']] as const) {
      fireEvent.click(await screen.findByRole('button', { name }));
      expect(screen.getByRole('heading', { level: 1, name: heading })).toBeInTheDocument();
    }
  });
});
