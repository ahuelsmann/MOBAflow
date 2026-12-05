import { describe, expect, it } from 'vitest';
import collectionsJson from './collections.json';
import { ExampleDataError } from './loader';
import { parseCollections } from './parse-collections';

// Test helper: the mutations below deliberately break the shape, so the file is edited untyped.
// eslint-disable-next-line @typescript-eslint/no-explicit-any
type Json = Record<string, any>;

function fresh(): Json {
  return structuredClone(collectionsJson) as Json;
}

function rejects(change: (file: Json) => void, message: RegExp) {
  const file = fresh();
  change(file);
  expect(() => parseCollections(file)).toThrow(ExampleDataError);
  expect(() => parseCollections(file)).toThrow(message);
}

describe('collections.json validation (plan.md loader rule)', () => {
  it('accepts the committed file', () => {
    expect(Object.keys(parseCollections(fresh())).length).toBeGreaterThan(0);
  });

  it('names the file in every error', () => {
    rejects((file) => { file['journeys'].items[0].lists = undefined; }, /^collections\.json: /);
  });

  it('rejects a misspelled field kind instead of rendering a label without input', () => {
    rejects((file) => { file['locomotives'].items[0].fields[0].kind = 'nubmer'; }, /kind "nubmer"/);
  });

  it('rejects an item without lists', () => {
    rejects((file) => { delete file['journeys'].items[0].lists; }, /items\[0\]\.lists must be a list/);
  });

  it('rejects a value that does not match its field kind', () => {
    rejects((file) => {
      const number = file['locomotives'].items[0].fields.find((field: Json) => field.kind === 'number');
      number.value = 'fast';
    }, /value must be a number/);
  });

  it('rejects a select value that is not one of its options', () => {
    rejects((file) => {
      const select = file['locomotives'].items[0].fields.find((field: Json) => field.kind === 'select');
      select.value = 'nope';
    }, /one of the options/);
  });

  it('rejects duplicate item ids and unknown panes', () => {
    rejects((file) => { file['journeys'].items[1].id = file['journeys'].items[0].id; }, /unique ids/);
    rejects((file) => { file['journeys'].paneOrder = ['list', 'sidebar']; }, /unknown pane/);
  });

  it('rejects a library that targets a list the items do not have', () => {
    rejects((file) => { file['journeys'].library.targetList = 9; }, /targets a list that items do not have/);
  });

  it('rejects a non-object file', () => {
    expect(() => parseCollections([])).toThrow(ExampleDataError);
  });
});
