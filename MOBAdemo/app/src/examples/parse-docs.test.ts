import { describe, expect, it } from 'vitest';
import helpJson from './help.json';
import infoJson from './info.json';
import { ExampleDataError } from './loader';
import { parseHelp, parseInfo } from './parse-docs';

// Test helper: the mutations below deliberately break the shape, so the file is edited untyped.
// eslint-disable-next-line @typescript-eslint/no-explicit-any
type Json = Record<string, any>;

function rejectsInfo(change: (file: Json) => void, message: RegExp) {
  const file = structuredClone(infoJson) as Json;
  change(file);
  expect(() => parseInfo(file)).toThrow(ExampleDataError);
  expect(() => parseInfo(file)).toThrow(message);
}

function rejectsHelp(change: (file: Json) => void, message: RegExp) {
  const file = structuredClone(helpJson) as Json;
  change(file);
  expect(() => parseHelp(file)).toThrow(ExampleDataError);
  expect(() => parseHelp(file)).toThrow(message);
}

describe('info.json validation (plan.md loader rule)', () => {
  it('accepts the committed file and names the file in an error', () => {
    expect(parseInfo(structuredClone(infoJson)).cards.length).toBeGreaterThan(0);
    rejectsInfo((file) => { delete file['cards']; }, /^info\.json: /);
  });

  it('rejects a card without content and a resource without address', () => {
    rejectsInfo((file) => { delete file['cards'][0].paragraphs; }, /needs paragraphs, bullets or items/);
    rejectsInfo((file) => { file['resources'].items[0].address = ''; }, /needs label and address/);
    rejectsInfo((file) => { file['cards'][2].bullets = []; }, /non-empty list of text/);
  });
});

describe('help.json validation (plan.md loader rule)', () => {
  it('accepts the committed file and names the file in an error', () => {
    expect(parseHelp(structuredClone(helpJson)).categories.length).toBeGreaterThan(0);
    rejectsHelp((file) => { delete file['categories']; }, /^help\.json: /);
  });

  it('rejects duplicate topic ids and a topic without text', () => {
    rejectsHelp((file) => { file['categories'][1].topics[0].id = file['categories'][0].topics[0].id; }, /not unique/);
    rejectsHelp((file) => { file['categories'][0].topics[0].paragraphs = []; }, /non-empty list of text/);
    rejectsHelp((file) => { file['categories'][0].topics = []; }, /topics must not be empty/);
  });
});
