import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { App } from './App';

// A page's example file is broken: its module-level parse throws when the page module is imported.
vi.mock('./examples/tools.json', () => ({ default: { broken: true } }));

describe('App with a broken page example file', () => {
  it('shows the error view instead of a blank page', async () => {
    render(<App load={() => Promise.resolve()} />);

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('could not be loaded');
    expect(screen.queryByRole('main')).not.toBeInTheDocument();
  });

  it('does not wait for the data load to report it (the page import starts in parallel)', async () => {
    render(<App load={() => new Promise<void>(() => undefined)} />);

    expect(await screen.findByRole('alert')).toHaveTextContent('could not be loaded');
  });
});
