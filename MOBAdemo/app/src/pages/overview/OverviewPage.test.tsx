import { fireEvent, render, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { App } from '../../App';
import { browserOnlyHint } from '../collection/CollectionPage';
import { SolutionPage } from '../collection/CollectionPages';
import { OverviewPage } from './OverviewPage';

describe('OverviewPage (FR-080, FR-081)', () => {
  it('shows heading, hint and the cards of the main window overview', () => {
    render(<OverviewPage />);
    expect(screen.getByRole('heading', { level: 1, name: 'Overview' })).toBeInTheDocument();
    expect(screen.getByText(browserOnlyHint)).toBeVisible();
    for (const name of ['REST API and Clients', 'Z21 System State', 'Counter Settings', 'Track Statistics']) {
      expect(screen.getByRole('region', { name })).toBeVisible();
    }
    expect(screen.getByText('Firmware version')).toBeVisible();
  });

  it('edits counter settings in browser memory', () => {
    render(<OverviewPage />);
    const interval = screen.getByLabelText('Timer interval (seconds)');
    const filter = screen.getByRole('switch', { name: 'Use timer filter' });
    expect(interval).toBeEnabled();
    fireEvent.click(filter);
    expect(interval).toBeDisabled();
    fireEvent.change(screen.getByLabelText('Target lap count'), { target: { value: '12' } });
    expect(screen.getAllByText(/\/ 12$/)).toHaveLength(3);
  });

  it('sets and resets counters', () => {
    render(<OverviewPage />);
    const table = screen.getByRole('table');
    const row = within(table).getByRole('row', { name: /InPort 3/ });
    expect(within(row).getByRole('button', { name: 'Set InPort 3' })).toBeDisabled();
    fireEvent.change(within(row).getByLabelText('New counter value for InPort 3'), { target: { value: '5' } });
    fireEvent.click(within(row).getByRole('button', { name: 'Set InPort 3' }));
    expect(within(row).getByText('5 / 10')).toBeVisible();
    fireEvent.click(within(row).getByRole('button', { name: 'Reset InPort 3' }));
    expect(within(row).getByText('0 / 10')).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Reset all counters' }));
    expect(within(table).getAllByText('0 / 10')).toHaveLength(3);
  });

  it('opens Overview and Solution from the navigation', async () => {
    render(<App load={async () => {}} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Overview' }));
    expect(screen.getByRole('heading', { level: 1, name: 'Overview' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Solution' }));
    expect(screen.getByRole('heading', { level: 1, name: 'Solution' })).toBeInTheDocument();
  });

  it('Solution assigns a Z21 from the finder to the selected project', () => {
    render(<SolutionPage />);
    const assigned = screen.getByRole('list', { name: 'Assigned Z21 of MOBAflow demo layout' });
    expect(within(assigned).getAllByRole('listitem')).toHaveLength(1);
    fireEvent.click(within(screen.getByRole('list', { name: 'Z21 Finder' })).getByRole('button', { name: 'Z21 XL (example C)' }));
    expect(within(assigned).getAllByRole('listitem')).toHaveLength(2);
  });

  it('keeps a Z21 on one project and follows the WinUI pane order of Solution (L4, L5)', () => {
    render(<SolutionPage />);
    expect(screen.getAllByRole('region').map((r) => r.getAttribute('aria-label'))).toEqual(['Solution list', 'Z21 Finder', 'Properties']);
    expect(screen.queryByLabelText('Locomotives')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Save solution' })).toBeNull();
    const assigned = screen.getByRole('list', { name: 'Assigned Z21 of MOBAflow demo layout' });
    fireEvent.click(within(screen.getByRole('list', { name: 'Z21 Finder' })).getByRole('button', { name: 'Z21 white (example A)' }));
    expect(within(assigned).getAllByRole('listitem')).toHaveLength(1);
    fireEvent.click(screen.getByRole('button', { name: 'Shunting yard' }));
    fireEvent.click(within(screen.getByRole('list', { name: 'Z21 Finder' })).getByRole('button', { name: 'Z21 white (example A)' }));
    expect(screen.getByText('Z21 white (example A) is already assigned.')).toBeVisible();
    expect(within(screen.getByRole('list', { name: 'Assigned Z21 of Shunting yard' })).queryAllByRole('listitem')).toHaveLength(0);
  });

  it('lets counter settings be cleared and refuses negative counter values (L2)', () => {
    render(<OverviewPage />);
    const laps = screen.getByLabelText('Target lap count');
    fireEvent.change(laps, { target: { value: '' } });
    expect(laps).toHaveValue(null);
    fireEvent.blur(laps);
    expect(laps).toHaveValue(0);
    const row = within(screen.getByRole('table')).getByRole('row', { name: /InPort 3/ });
    fireEvent.change(within(row).getByLabelText('New counter value for InPort 3'), { target: { value: '-4' } });
    expect(within(row).getByRole('button', { name: 'Set InPort 3' })).toBeDisabled();
  });
});
