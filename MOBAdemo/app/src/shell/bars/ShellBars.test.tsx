import { fireEvent, render, screen, within } from '@testing-library/react';
import { expect, it } from 'vitest';
import { App } from '../../App';

const load = async () => {};
const initialInfo = 'Visual web demo: example views, no hardware connected. Every control responds in your browser only; driving, switching and saving happen in the MOBAflow desktop app.';

it('shows the theme toggle beside a clickable command bar', async () => {
  render(<App load={load} />);
  await screen.findByRole('main');
  const header = screen.getByRole('banner');
  const theme = within(header).getByRole('button', { name: 'Light theme' });
  expect(theme).not.toHaveAttribute('aria-disabled');
  const commands = within(header).getByRole('group', { name: 'Commands' });
  for (const name of ['New', 'Open', 'Simulate', 'Reset']) {
    expect(within(commands).getByRole('button', { name })).toBeEnabled();
    expect(within(commands).getByRole('button', { name })).not.toHaveAttribute('aria-disabled');
  }
  for (const name of ['New', 'Open']) {
    expect(within(commands).getByRole('button', { name })).toHaveAccessibleDescription('Fixed example project in the web demo');
  }
  const open = within(commands).getByRole('button', { name: 'Open' });
  fireEvent.focus(open);
  expect(screen.getByRole('tooltip')).toBeVisible();
  expect(screen.getByRole('tooltip')).toHaveTextContent('Fixed example project in the web demo');
  fireEvent.blur(open);

  const inPort = within(commands).getByRole('spinbutton', { name: 'Feedback Point (InPort)' });
  expect(inPort).not.toHaveAttribute('readonly');
  expect(inPort).toHaveValue(0);
  fireEvent.change(inPort, { target: { value: '12' } });
  expect(inPort).toHaveValue(12);
});

it('shows the first-visit message expanded and lets every bar control respond in the browser', async () => {
  render(<App load={load} />);
  const main = await screen.findByRole('main');
  const messages = screen.getByRole('region', { name: 'Messages' });
  const status = screen.getByRole('contentinfo', { name: 'Demo status' });
  expect(within(messages).getByText(initialInfo)).toBeVisible();
  const expander = within(messages).getByRole('button', { name: 'Messages' });
  expect(expander).toHaveAttribute('aria-expanded', 'true');
  for (const name of ['Errors 0', 'Warnings 0', 'Information 1', 'Refresh']) {
    expect(within(messages).getByRole('button', { name })).not.toHaveAttribute('aria-disabled');
  }
  const segments = within(status).getAllByRole('listitem');
  expect(segments).toHaveLength(4);
  [
    'Solution: MOBAflow demo layout', 'Z21: Not connected (web demo)',
    'REST API: Not available in the web demo', 'Speech: Not available in the web demo',
  ].forEach((text, index) => expect(segments[index]).toHaveTextContent(text));
  const power = within(status).getByRole('button', { name: 'Track Power' });
  expect(power).toHaveAttribute('aria-pressed', 'false');
  expect(within(status).getByRole('button', { name: 'Speech provider' })).not.toHaveAttribute('aria-disabled');
  expect(screen.queryAllByRole('button').filter(button => button.getAttribute('aria-disabled') === 'true')).toHaveLength(0);

  // Track Power only flips its own switch: the demo has no hardware and no connection.
  fireEvent.click(power);
  expect(power).toHaveAttribute('aria-pressed', 'true');
  fireEvent.click(power);
  expect(power).toHaveAttribute('aria-pressed', 'false');
  fireEvent.click(within(messages).getByRole('button', { name: 'Refresh' }));
  expect(expander).toHaveAttribute('aria-expanded', 'true');
  expect(within(main).getByRole('heading', { level: 1 })).toHaveTextContent('Train Control');
  expect(within(messages).getByText(initialInfo)).toBeVisible();
});

it('adds a warning on load failure without exposing the underlying host details', async () => {
  const privateDetails = 'https://internal-host:8080/private/example-data.json';
  render(<App load={() => Promise.reject(new Error(privateDetails))} />);
  expect(await screen.findByRole('alert')).toHaveTextContent('The demo data could not be loaded.');
  const messages = screen.getByRole('region', { name: 'Messages' });
  expect(within(messages).getByRole('button', { name: 'Warnings 1' })).toBeVisible();
  expect(within(messages).getByText(initialInfo)).toBeVisible();
  expect(within(messages).getByText('Warning')).toBeVisible();
  expect(document.body).not.toHaveTextContent(privateDetails);
});
