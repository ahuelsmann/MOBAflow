import { fireEvent, render, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import texts from '../../examples/texts.json';
import { SettingsPage } from './SettingsPage';

describe('SettingsPage (FR-080)', () => {
  it('shows the heading, the browser-only hint and the Z21 section opened first', () => {
    render(<SettingsPage />);
    expect(screen.getByRole('heading', { level: 1, name: 'Settings' })).toBeInTheDocument();
    expect(screen.getByText(texts.browserOnlyHint)).toBeVisible();
    expect(screen.getByRole('button', { name: 'Z21 Connection' })).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByLabelText('Auto-Connect Retry Interval (seconds)')).toHaveValue(10);
    expect(screen.getByRole('button', { name: 'REST API' })).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByLabelText('Port')).toBeNull();
  });

  it('expands and collapses a section and keeps edits while it is closed', () => {
    render(<SettingsPage />);
    fireEvent.click(screen.getByRole('button', { name: 'REST API' }));
    const port = screen.getByLabelText('Port');
    fireEvent.change(port, { target: { value: '5002' } });
    fireEvent.click(screen.getByRole('button', { name: 'REST API' }));
    expect(screen.queryByLabelText('Port')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'REST API' }));
    expect(screen.getByLabelText('Port')).toHaveValue(5002);
  });

  it('clamps a number to its range on blur', () => {
    render(<SettingsPage />);
    const retry = screen.getByLabelText('Auto-Connect Retry Interval (seconds)');
    fireEvent.change(retry, { target: { value: '99' } });
    fireEvent.blur(retry);
    expect(retry).toHaveValue(60);
    fireEvent.change(retry, { target: { value: '1' } });
    fireEvent.blur(retry);
    expect(retry).toHaveValue(5);
  });

  it('sorts the sections alphabetically on request', () => {
    render(<SettingsPage />);
    const titles = () => screen.getAllByRole('heading', { level: 2 }).map((heading) => heading.textContent);
    expect(titles()[0]).toBe('Z21 Connection');
    fireEvent.change(screen.getByLabelText('Sort sections by'), { target: { value: 'Alphabetical' } });
    expect(titles()[0]).toBe('Application Behavior');
  });

  it('resets the feature toggles in browser memory and shows the desktop hint on plain commands', () => {
    render(<SettingsPage />);
    fireEvent.click(screen.getByRole('button', { name: 'Feature Toggles' }));
    const monitor = screen.getByRole('checkbox', { name: 'Monitor' });
    fireEvent.click(monitor);
    expect(monitor).not.toBeChecked();
    fireEvent.click(screen.getByRole('button', { name: 'Reset to Defaults' }));
    expect(screen.getByRole('checkbox', { name: 'Monitor' })).toBeChecked();
    expect(screen.getByRole('status')).toHaveTextContent('Feature Toggles restored');
    fireEvent.click(screen.getByRole('button', { name: 'Speech Synthesis' }));
    const region = screen.getByRole('region', { name: 'Speech Synthesis' });
    expect(within(region).getByRole('button', { name: 'Save Key' })).toHaveAccessibleDescription('Available in the MOBAflow desktop app');
    expect(within(region).queryByLabelText(/API Key/)).toBeNull();
  });
});
