import { fireEvent, render, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { App } from '../../App';
import { browserOnlyHint } from '../collection/CollectionPage';
import { DisplayPage } from './DisplayPage';
import { MatrixPage } from './MatrixPage';
import { MonitorPage } from './MonitorPage';
import { RecorderPage } from './RecorderPage';

describe('MonitorPage (FR-080)', () => {
  it('shows traffic and log, and clears them in memory with a status message', () => {
    render(<MonitorPage />);
    expect(screen.getByRole('heading', { level: 1, name: 'Monitor' })).toBeInTheDocument();
    expect(screen.getByText(browserOnlyHint)).toBeVisible();
    expect(within(screen.getByRole('table')).getAllByRole('row')).toHaveLength(7);
    const pause = screen.getByRole('button', { name: 'Pause auto-scroll' });
    fireEvent.click(pause);
    expect(pause).toHaveAttribute('aria-pressed', 'true');
    fireEvent.click(screen.getByRole('button', { name: 'Clear traffic' }));
    expect(screen.getByText('No traffic captured.')).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Clear log' }));
    expect(screen.getByText('No log entries.')).toBeVisible();
  });
});

describe('RecorderPage (FR-080)', () => {
  it('keeps keyboard focus on a session button after Start, Pause, Resume and Stop', () => {
    render(<RecorderPage />);
    const press = (pressed: string, focused: string) => {
      const button = screen.getByRole('button', { name: pressed });
      button.focus();
      fireEvent.click(button);
      expect(document.activeElement, `after ${pressed}`).toBe(screen.getByRole('button', { name: focused }));
    };
    press('Start', 'Pause');
    press('Pause', 'Resume');
    press('Resume', 'Pause');
    press('Pause', 'Resume');
    press('Stop', 'Start');
  });

  it('runs the session state machine in memory', () => {
    render(<RecorderPage />);
    expect(screen.getByText('State: Idle')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Pause' })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Start' }));
    expect(screen.getByText('State: Recording')).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Pause' }));
    expect(screen.getByText('State: Paused')).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Resume' }));
    fireEvent.click(screen.getByRole('button', { name: 'Stop' }));
    expect(screen.getByText('State: Idle')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Import' })).toHaveAccessibleDescription('Available in the MOBAflow desktop app');
  });

  it('adds markers, filters the timeline and selects an entry', () => {
    render(<RecorderPage />);
    const timeline = screen.getByRole('list', { name: 'Recording timeline' });
    expect(within(timeline).getAllByRole('listitem')).toHaveLength(4);
    fireEvent.change(screen.getByLabelText('Marker or note'), { target: { value: 'Switch checked' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add marker' }));
    expect(within(timeline).getAllByRole('listitem')).toHaveLength(5);
    fireEvent.change(screen.getByLabelText('Severity'), { target: { value: 'Warning' } });
    expect(within(timeline).getAllByRole('listitem')).toHaveLength(1);
    fireEvent.click(within(timeline).getByRole('button'));
    expect(screen.getByText(/from Z21: Short voltage dip/)).toBeVisible();
    fireEvent.change(screen.getByRole('searchbox'), { target: { value: 'zzz' } });
    expect(screen.getByText(/No timeline entries/)).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Clear' }));
    expect(within(timeline).getAllByRole('listitem')).toHaveLength(5);
  });
});

describe('DisplayPage (FR-080)', () => {
  it('only reveals example values after connecting and keeps commands disabled before', () => {
    render(<DisplayPage />);
    expect(screen.getByRole('button', { name: 'Apply brightness' })).toBeDisabled();
    expect(screen.getByText('Connection: Not connected')).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Connect and negotiate' }));
    expect(screen.getByText('Connection: Negotiated (example)')).toBeVisible();
    expect(screen.getAllByText('64 x 32', { selector: 'dd' })).toHaveLength(2);
    fireEvent.change(screen.getByLabelText('Brightness percentage'), { target: { value: '150' } });
    fireEvent.blur(screen.getByLabelText('Brightness percentage'));
    fireEvent.click(screen.getByRole('button', { name: 'Apply brightness' }));
    expect(screen.getByText('Brightness set to 100% (example).')).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Refresh health' }));
    expect(screen.getByText('Health: Healthy (example)')).toBeVisible();
  });
});

describe('MatrixPage (FR-080)', () => {
  it('sets a pixel with the selected colour and clears it with right click or Delete', () => {
    render(<MatrixPage />);
    fireEvent.click(screen.getByRole('button', { name: 'Blue' }));
    const pixel = screen.getByRole('button', { name: 'Pixel 1,1, off' });
    fireEvent.click(pixel);
    expect(screen.getByRole('button', { name: 'Pixel 1,1, Blue' })).toBeVisible();
    fireEvent.contextMenu(screen.getByRole('button', { name: 'Pixel 1,1, Blue' }));
    expect(screen.getByRole('button', { name: 'Pixel 1,1, off' })).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Pixel 2,2, off' }));
    fireEvent.keyDown(screen.getByRole('button', { name: 'Pixel 2,2, Blue' }), { key: 'Delete' });
    expect(screen.getByRole('button', { name: 'Pixel 2,2, off' })).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Pixel 3,3, off' }));
    fireEvent.click(screen.getByRole('button', { name: 'Clear matrix' }));
    expect(screen.getAllByRole('button', { name: /, off$/ })).toHaveLength(25);
  });

  it('opens all four tools pages from the navigation', async () => {
    render(<App load={async () => {}} />);
    for (const [name, heading] of [['Monitor', 'Monitor'], ['Recorder', 'Recorder'], ['ESP32 Display', 'ESP32 Display'], ['Matrix Images', 'Matrix Images']] as const) {
      fireEvent.click(await screen.findByRole('button', { name }));
      expect(screen.getByRole('heading', { level: 1, name: heading })).toBeInTheDocument();
    }
  });
});
