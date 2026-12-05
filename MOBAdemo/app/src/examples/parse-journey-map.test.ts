import { describe, expect, it } from 'vitest';
import mapJson from './journey-map.json';
import { ExampleDataError } from './loader';
import { parseJourneyMap } from './parse-journey-map';

// Test helper: the mutations below deliberately break the shape, so the file is edited untyped.
// eslint-disable-next-line @typescript-eslint/no-explicit-any
type Json = Record<string, any>;

function rejects(change: (file: Json) => void, message: RegExp) {
  const file = structuredClone(mapJson) as Json;
  change(file);
  expect(() => parseJourneyMap(file)).toThrow(ExampleDataError);
  expect(() => parseJourneyMap(file)).toThrow(message);
}

describe('journey-map.json validation (plan.md loader rule)', () => {
  it('accepts the committed file', () => {
    expect(parseJourneyMap(structuredClone(mapJson)).journeys.length).toBeGreaterThan(0);
  });

  it('names the file in the error', () => {
    rejects((file) => { file['journeys'] = 'none'; }, /^journey-map\.json: /);
  });

  it('rejects a current stop outside the route', () => {
    rejects((file) => { file['journeys'][0].currentStop = 99; }, /currentStop must point at one of the stops/);
    rejects((file) => { file['journeys'][0].currentStop = -1; }, /currentStop/);
  });

  it('rejects too few stops, duplicate ids and bad times', () => {
    rejects((file) => { file['journeys'][0].stops = file['journeys'][0].stops.slice(0, 1); }, /at least two stops/);
    rejects((file) => { file['journeys'][1].id = file['journeys'][0].id; }, /not unique/);
    rejects((file) => { file['journeys'][0].stops[1].arrival = '9:05'; }, /must be a time/);
  });
});
