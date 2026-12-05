import { fireEvent, render, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import info from '../../examples/info.json';
import texts from '../../examples/texts.json';
import { HelpPage } from './HelpPage';
import { InfoPage } from './InfoPage';

describe('InfoPage (FR-080)', () => {
  it('shows every card, the safety scope and the resources as plain text without links', () => {
    render(<InfoPage />);
    expect(screen.getByRole('heading', { level: 1, name: 'Info' })).toBeInTheDocument();
    expect(screen.getByText(texts.browserOnlyHint)).toBeVisible();
    for (const card of info.cards) expect(screen.getByRole('region', { name: card.title })).toBeVisible();
    expect(screen.getByRole('heading', { level: 3, name: 'MOBAsmart' })).toBeVisible();
    const resources = screen.getByRole('region', { name: info.resources.title });
    expect(within(resources).getByText('Website')).toBeVisible();
    expect(screen.queryByRole('link')).toBeNull();
    expect(screen.getByRole('region', { name: 'Info details' })).toHaveAttribute('tabindex', '0');
    expect(screen.getByText(info.footer)).toBeVisible();
  });
});

describe('HelpPage (FR-080)', () => {
  it('opens the first topic and switches the topic from the tree', () => {
    render(<HelpPage />);
    expect(screen.getByRole('heading', { level: 1, name: 'Help' })).toBeInTheDocument();
    expect(screen.getByText(texts.browserOnlyHint)).toBeVisible();
    expect(screen.getByRole('button', { name: 'Welcome' })).toHaveAttribute('aria-current', 'page');
    expect(screen.getByRole('article', { name: 'Welcome' })).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Safety' }));
    expect(screen.getByRole('button', { name: 'Safety' })).toHaveAttribute('aria-current', 'page');
    expect(screen.getByRole('button', { name: 'Welcome' })).not.toHaveAttribute('aria-current');
    expect(screen.getByRole('article', { name: 'Safety' })).toHaveTextContent('does not prevent collisions');
  });
});
