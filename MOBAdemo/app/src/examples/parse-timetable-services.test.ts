import { describe, expect, it } from 'vitest';
import { ExampleDataError } from './loader';
import { parseTimetableServices } from './parse-timetable-services';
import servicesJson from './timetable-services.json';

// Test helper: the mutations below deliberately break the shape, so the file is edited untyped.
// eslint-disable-next-line @typescript-eslint/no-explicit-any
type Json = Record<string, any>;

function rejects(change: (file: Json) => void, message: RegExp) {
  const file = structuredClone(servicesJson) as Json;
  change(file);
  expect(() => parseTimetableServices(file)).toThrow(ExampleDataError);
  expect(() => parseTimetableServices(file)).toThrow(message);
}

describe('timetable-services.json validation (plan.md loader rule)', () => {
  it('accepts the committed file', () => {
    expect(parseTimetableServices(structuredClone(servicesJson)).services.length).toBeGreaterThan(0);
  });

  it('names the file in the error', () => {
    rejects((file) => { delete file['services']; }, /^timetable-services\.json: /);
  });

  it('rejects duplicate ids, missing stops and bad times', () => {
    rejects((file) => { file['services'][1].id = file['services'][0].id; }, /not unique/);
    rejects((file) => { file['services'][0].stops = []; }, /stops must not be empty/);
    rejects((file) => { file['services'][0].stops[0].departure = '10.05'; }, /must be a time/);
    rejects((file) => { file['services'][0].hour = '9'; }, /hour must be two digits/);
  });

  it('rejects a stop without a platform', () => {
    rejects((file) => { delete file['services'][0].stops[0].platform; }, /needs station and platform/);
  });
});
