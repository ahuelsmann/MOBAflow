import { describe, expect, it } from 'vitest';
import { ExampleDataError } from './loader';
import overviewJson from './overview.json';
import { parseOverview } from './parse-overview';

// Test helper: the mutations below deliberately break the shape, so the file is edited untyped.
// eslint-disable-next-line @typescript-eslint/no-explicit-any
type Json = Record<string, any>;

function rejects(change: (file: Json) => void, message: RegExp) {
  const file = structuredClone(overviewJson) as Json;
  change(file);
  expect(() => parseOverview(file)).toThrow(ExampleDataError);
  expect(() => parseOverview(file)).toThrow(message);
}

describe('overview.json validation (plan.md loader rule)', () => {
  it('accepts the committed file', () => {
    expect(parseOverview(structuredClone(overviewJson)).restApi.rows.length).toBeGreaterThan(0);
  });

  it('names the file in the error', () => {
    rejects((file) => { delete file['z21State']; }, /^overview\.json: /);
  });

  it('rejects a row without a label', () => {
    rejects((file) => { file['versions'].rows[0].label = ''; }, /versions\.rows\[0\] needs label and value/);
  });

  it('rejects a wrong counter setting type', () => {
    rejects((file) => { file['counterSettings'].useTimerFilter = 'yes'; }, /useTimerFilter must be true or false/);
    rejects((file) => { file['counterSettings'].targetLapCount = -1; }, /targetLapCount/);
  });

  it('rejects duplicate or invalid InPort ids', () => {
    rejects((file) => { file['trackStatistics'].inPorts[1].id = file['trackStatistics'].inPorts[0].id; }, /unique ids/);
    rejects((file) => { file['trackStatistics'].inPorts[0].id = 0; }, /inPorts\[0\]\.id/);
  });

  it('rejects a non-object file', () => {
    expect(() => parseOverview(null)).toThrow(ExampleDataError);
  });
});
