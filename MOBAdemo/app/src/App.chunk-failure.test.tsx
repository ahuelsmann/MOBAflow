import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { App } from './App';

// The page chunk cannot be loaded at all (for example a network failure while fetching it).
vi.mock('./shell/navigation/DemoShell', () => {
  throw new Error('Failed to fetch dynamically imported module');
});

describe('App when the page chunk import fails', () => {
  it('shows the error view', async () => {
    render(<App load={() => Promise.resolve()} />);

    expect(await screen.findByRole('alert')).toHaveTextContent('could not be loaded');
    expect(screen.queryByRole('main')).not.toBeInTheDocument();
  });
});
