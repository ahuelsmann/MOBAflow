import { fireEvent, render, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import collections from '../../examples/collections.json';
import { App } from '../../App';
import { browserOnlyHint } from './CollectionPage';
import {
  GoodsWagonsPage, JourneysPage, LocomotivesPage, PassengerWagonsPage, StationsPage, TrainsPage,
} from './CollectionPages';

describe('CollectionPage (FR-080, FR-081, FR-083)', () => {
  it('shows the heading, the browser-only hint and the example list with the first item selected', () => {
    render(<LocomotivesPage />);
    expect(screen.getByRole('heading', { level: 1, name: 'Locomotives' })).toBeInTheDocument();
    expect(screen.getByText(browserOnlyHint)).toBeVisible();
    const list = screen.getByRole('list', { name: 'Locomotives library' });
    expect(within(list).getAllByRole('button')).toHaveLength(collections.locomotives.items.length);
    expect(within(list).getByRole('button', { name: 'BR 211' })).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByLabelText('Address')).toHaveValue(211);
  });

  it('moves the selection and shows the properties of the selected item', () => {
    render(<LocomotivesPage />);
    fireEvent.click(screen.getByRole('button', { name: 'BR 103' }));
    expect(screen.getByRole('button', { name: 'BR 103' })).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('button', { name: 'BR 211' })).toHaveAttribute('aria-pressed', 'false');
    expect(screen.getByLabelText('Series')).toHaveValue('BR 103');
  });

  it('filters the list by the search text', () => {
    render(<LocomotivesPage />);
    fireEvent.change(screen.getByRole('searchbox', { name: 'Search locomotives' }), { target: { value: 'v 2' } });
    const list = screen.getByRole('list', { name: 'Locomotives library' });
    expect(within(list).getAllByRole('button').map((b) => b.textContent)).toEqual(['V 200']);
    fireEvent.change(screen.getByRole('searchbox', { name: 'Search locomotives' }), { target: { value: 'zzz' } });
    expect(screen.getByText('No locomotive matches.')).toBeVisible();
  });

  it('adds and deletes items in browser memory', () => {
    render(<LocomotivesPage />);
    fireEvent.click(screen.getByRole('button', { name: 'Add locomotive' }));
    expect(screen.getByRole('button', { name: 'New locomotive 1' })).toHaveAttribute('aria-pressed', 'true');
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Class 66' } });
    expect(screen.getByRole('button', { name: 'Class 66' })).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Delete locomotive' }));
    expect(screen.queryByRole('button', { name: 'Class 66' })).toBeNull();
    for (let i = 0; i < collections.locomotives.items.length; i++) {
      fireEvent.click(screen.getByRole('button', { name: 'Delete locomotive' }));
    }
    expect(screen.getByRole('button', { name: 'Delete locomotive' })).toBeDisabled();
    expect(screen.getByText('Select or add a locomotive.')).toBeVisible();
  });

  it('edits fields, switches and selects locally', () => {
    render(<LocomotivesPage />);
    fireEvent.change(screen.getByLabelText('Address'), { target: { value: '42' } });
    expect(screen.getByLabelText('Address')).toHaveValue(42);
    const whistle = screen.getByRole('switch', { name: 'Feedback whistle automation' });
    expect(whistle).toBeChecked();
    fireEvent.click(whistle);
    expect(whistle).not.toBeChecked();
    fireEvent.change(screen.getByLabelText('DCC speed steps'), { target: { value: '28' } });
    expect(screen.getByLabelText('DCC speed steps')).toHaveValue('28');
  });

  it('shows the desktop hint for plain commands', () => {
    render(<LocomotivesPage />);
    const command = screen.getByRole('button', { name: 'Show usage' });
    expect(command).toHaveAccessibleDescription('Available in the MOBAflow desktop app');
    fireEvent.click(command);
    expect(screen.getByRole('tooltip')).toHaveTextContent('Available in the MOBAflow desktop app');
  });

  it('adds a city from the library to the stations of the selected journey', () => {
    render(<JourneysPage />);
    const stations = screen.getByRole('list', { name: 'Stations of ICE 1 Nord-Süd' });
    expect(within(stations).getAllByRole('listitem')).toHaveLength(4);
    fireEvent.click(within(screen.getByRole('list', { name: 'City Library' })).getByRole('button', { name: 'Fulda' }));
    expect(within(stations).getAllByRole('listitem')).toHaveLength(5);
  });

  it('opens from the navigation without the explanation page', async () => {
    render(<App load={async () => {}} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Journeys' }));
    expect(screen.getByRole('heading', { level: 1, name: 'Journeys' })).toBeInTheDocument();
    expect(within(screen.getByRole('main')).queryByText(/not included in this web demo/)).toBeNull();
  });
});

describe('Stations, wagons and trains pages (FR-080)', () => {
  it('adds a workflow from the library to the assigned workflows, not to the platforms', () => {
    render(<StationsPage />);
    const platforms = screen.getByRole('list', { name: 'Platforms of Main Station' });
    const workflows = screen.getByRole('list', { name: 'Assigned workflows of Main Station' });
    expect(within(workflows).getAllByRole('listitem')).toHaveLength(2);
    fireEvent.click(within(screen.getByRole('list', { name: 'Workflow Library' })).getByRole('button', { name: 'Shunting Announcement' }));
    expect(within(workflows).getAllByRole('listitem')).toHaveLength(3);
    expect(within(platforms).getAllByRole('listitem')).toHaveLength(3);
  });

  it.each([
    [PassengerWagonsPage, 'Passenger Wagons', 'Intercity 1st class', 'passenger wagon'],
    [GoodsWagonsPage, 'Goods Wagons', 'Box car', 'goods wagon'],
  ])('%# lists wagons with properties and add and delete', (Page, title, first, noun) => {
    render(<Page />);
    expect(screen.getByRole('heading', { level: 1, name: title })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: first })).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByLabelText('Length (mm)')).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: `Add ${noun}` }));
    expect(screen.getByRole('button', { name: `New ${noun} 1` })).toBeVisible();
  });

  it('shows three libraries and adds vehicles to the consist of the selected train', () => {
    render(<TrainsPage />);
    const consist = screen.getByRole('list', { name: 'Vehicles of Intercity Example' });
    expect(within(consist).getAllByRole('listitem')).toHaveLength(4);
    for (const name of ['Locomotive Library', 'Passenger Wagon Library', 'Goods Wagon Library']) {
      expect(screen.getByRole('list', { name })).toBeVisible();
    }
    fireEvent.click(within(screen.getByRole('list', { name: 'Goods Wagon Library' })).getByRole('button', { name: 'Tank wagon' }));
    expect(within(consist).getAllByRole('listitem')).toHaveLength(5);
    expect(screen.getByLabelText('Direction')).toHaveValue('Forward');
    expect(screen.getByRole('button', { name: 'Train card' })).toHaveAccessibleDescription('Available in the MOBAflow desktop app');
  });
});
