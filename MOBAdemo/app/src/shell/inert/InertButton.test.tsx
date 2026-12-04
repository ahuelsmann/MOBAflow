import { fireEvent, render, screen } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import { InertButton } from './InertButton';

const hint = 'Available in the MOBAflow desktop app';

it('is an enabled control that leaves the form unchanged and describes what the desktop app does', () => {
  const submit = vi.fn((event: React.FormEvent<HTMLFormElement>) => event.preventDefault());
  render(<form onSubmit={submit}><InertButton>Reset</InertButton></form>);
  const button = screen.getByRole('button', { name: 'Reset' });
  expect(button).toBeEnabled();
  expect(button).not.toHaveAttribute('aria-disabled');
  expect(button).toHaveAccessibleDescription(hint);
  fireEvent.click(button);
  expect(submit).not.toHaveBeenCalled();
  expect(screen.getByRole('tooltip')).toHaveTextContent(hint);
});

it('shows the hint through both hover and focus', () => {
  render(<InertButton>Simulate</InertButton>);
  const button = screen.getByRole('button', { name: 'Simulate' });
  expect(screen.queryByRole('tooltip')).not.toBeInTheDocument();
  fireEvent.pointerEnter(button);
  expect(screen.getByRole('tooltip')).toHaveTextContent(hint);
  fireEvent.focus(button);
  fireEvent.pointerLeave(button);
  expect(screen.getByRole('tooltip')).toBeVisible();
  fireEvent.blur(button);
  expect(screen.queryByRole('tooltip')).not.toBeInTheDocument();
});

it('toggles its own pressed state on click and keeps a custom hint as description', () => {
  render(<InertButton hint="Read-only preview" pressed>Power</InertButton>);
  const button = screen.getByRole('button', { name: 'Power' });
  expect(button).toHaveAccessibleDescription('Read-only preview');
  expect(button).toHaveAttribute('aria-pressed', 'true');
  fireEvent.click(button);
  expect(button).toHaveAttribute('aria-pressed', 'false');
  expect(screen.queryByRole('tooltip')).not.toBeInTheDocument();
  fireEvent.click(button);
  expect(button).toHaveAttribute('aria-pressed', 'true');
});

it('leaves a controlled pressed state to the caller and reports each activation', () => {
  const activate = vi.fn();
  render(<InertButton pressed={false} onActivate={activate}>BR 110</InertButton>);
  const button = screen.getByRole('button', { name: 'BR 110' });
  fireEvent.click(button);
  expect(activate).toHaveBeenCalledTimes(1);
  expect(button).toHaveAttribute('aria-pressed', 'false');
});

it('closes a tapped hint when another element is pressed', () => {
  render(
    <>
      <InertButton>First</InertButton>
      <InertButton>Second</InertButton>
    </>,
  );
  const first = screen.getByRole('button', { name: 'First' });
  const second = screen.getByRole('button', { name: 'Second' });
  fireEvent.click(first);
  expect(screen.getByRole('tooltip')).toBeVisible();
  fireEvent.pointerDown(second);
  expect(screen.queryByRole('tooltip')).not.toBeInTheDocument();
});

it('dismisses a hover hint on Escape without moving focus', () => {
  render(<InertButton>Simulate</InertButton>);
  const button = screen.getByRole('button', { name: 'Simulate' });
  fireEvent.pointerEnter(button);
  expect(screen.getByRole('tooltip')).toBeVisible();

  fireEvent.keyDown(document, { key: 'Escape' });
  expect(screen.queryByRole('tooltip')).not.toBeInTheDocument();
  expect(button).toHaveAccessibleDescription(hint);
  fireEvent.pointerLeave(button);
  fireEvent.pointerEnter(button);
  expect(screen.getByRole('tooltip')).toBeVisible();
});

it('clamps the hint to the viewport and moves it above a bottom-edge trigger', () => {
  const viewport = document.documentElement;
  const width = vi.spyOn(viewport, 'clientWidth', 'get').mockReturnValue(320);
  const height = vi.spyOn(viewport, 'clientHeight', 'get').mockReturnValue(480);
  const boxWidth = vi.spyOn(HTMLElement.prototype, 'offsetWidth', 'get').mockReturnValue(180);
  const boxHeight = vi.spyOn(HTMLElement.prototype, 'offsetHeight', 'get').mockReturnValue(48);
  try {
    render(<InertButton>Simulate</InertButton>);
    const button = screen.getByRole('button', { name: 'Simulate' });
    vi.spyOn(button, 'getBoundingClientRect').mockReturnValue(new DOMRect(280, 432, 40, 40));
    fireEvent.focus(button);
    const tooltip = screen.getByRole('tooltip');
    expect(tooltip.style.left).toBe('132px');
    expect(tooltip.style.top).toBe('384px');
  } finally {
    width.mockRestore();
    height.mockRestore();
    boxWidth.mockRestore();
    boxHeight.mockRestore();
  }
});
