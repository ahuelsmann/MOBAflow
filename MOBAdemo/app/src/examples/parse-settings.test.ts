import { describe, expect, it } from 'vitest';
import { ExampleDataError } from './loader';
import { parseSettings } from './parse-settings';
import settingsJson from './settings.json';

// Test helper: the mutations below deliberately break the shape, so the file is edited untyped.
// eslint-disable-next-line @typescript-eslint/no-explicit-any
type Json = Record<string, any>;

function rejects(change: (file: Json) => void, message: RegExp) {
  const file = structuredClone(settingsJson) as Json;
  change(file);
  expect(() => parseSettings(file)).toThrow(ExampleDataError);
  expect(() => parseSettings(file)).toThrow(message);
}

describe('settings.json validation (plan.md loader rule)', () => {
  it('accepts the committed file', () => {
    expect(parseSettings(structuredClone(settingsJson)).sections.length).toBeGreaterThan(0);
  });

  it('names the file in the error', () => {
    rejects((file) => { delete file['sections']; }, /^settings\.json: /);
  });

  it('rejects a misspelled field kind', () => {
    rejects((file) => { file['sections'][0].fields[0].kind = 'nubmer'; }, /kind "nubmer"/);
  });

  it('rejects a number outside its range or without bounds', () => {
    rejects((file) => { file['sections'][0].fields[0].value = 999; }, /between min and max/);
    rejects((file) => { delete file['sections'][0].fields[0].max; }, /numeric value, min and max/);
  });

  it('rejects a select value that is not an option and duplicate section ids', () => {
    rejects((file) => { file['sections'][2].fields[0].value = 'Nope'; }, /one of the options/);
    rejects((file) => { file['sections'][1].id = file['sections'][0].id; }, /not unique/);
  });
});
