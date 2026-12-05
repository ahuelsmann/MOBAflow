import { describe, expect, it } from 'vitest';
import { ExampleDataError } from './loader';
import { parseTools } from './parse-tools';
import toolsJson from './tools.json';

// Test helper: the mutations below deliberately break the shape, so the file is edited untyped.
// eslint-disable-next-line @typescript-eslint/no-explicit-any
type Json = Record<string, any>;

function rejects(change: (file: Json) => void, message: RegExp) {
  const file = structuredClone(toolsJson) as Json;
  change(file);
  expect(() => parseTools(file)).toThrow(ExampleDataError);
  expect(() => parseTools(file)).toThrow(message);
}

describe('tools.json validation (plan.md loader rule)', () => {
  it('accepts the committed file', () => {
    expect(parseTools(structuredClone(toolsJson)).matrix.size).toBeGreaterThan(0);
  });

  it('names the file in the error', () => {
    rejects((file) => { delete file['matrix']; }, /^tools\.json: /);
  });

  it('rejects a packet with an unknown direction', () => {
    rejects((file) => { file['monitor'].packets[0].dir = 'UP'; }, /dir must be TX or RX/);
  });

  it('rejects a recorder entry that uses an undeclared category, source or severity', () => {
    rejects((file) => { file['recorder'].entries[0].category = 'Nope'; }, /category is not one of/);
    rejects((file) => { file['recorder'].entries[0].source = 'Nope'; }, /source is not one of/);
    rejects((file) => { file['recorder'].entries[0].severity = 'Nope'; }, /severity is not one of/);
  });

  it('rejects duplicate recorder ids and a bad matrix size or colour list', () => {
    rejects((file) => { file['recorder'].entries[1].id = file['recorder'].entries[0].id; }, /not unique/);
    rejects((file) => { file['matrix'].size = 0; }, /matrix\.size/);
    rejects((file) => { file['matrix'].colors = []; }, /matrix\.colors/);
  });
});
