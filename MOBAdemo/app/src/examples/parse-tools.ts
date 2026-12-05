import { arrayOf, checker, isNonEmptyText, isNumber, isText, objectOf } from './loader';
import type { Check } from './loader';
import type { ToolsFile } from './types';

function textsOf(check: Check, value: unknown, where: string): string[] {
  const list = arrayOf(check, value, where);
  check(list.length > 0 && list.every(isNonEmptyText), `${where} must be a non-empty list of text`);
  return list as string[];
}

/** Validates tools.json. Throws an {@link ExampleDataError} naming the file. */
export function parseTools(raw: unknown): ToolsFile {
  const check: Check = checker('tools.json');
  const file = objectOf(check, raw, 'the file');

  const monitor = objectOf(check, file['monitor'], 'monitor');
  arrayOf(check, monitor['packets'], 'monitor.packets').forEach((packet, index) => {
    const where = `monitor.packets[${index}]`;
    const entry = objectOf(check, packet, where);
    check(isNonEmptyText(entry['time']) && isNonEmptyText(entry['inport']) && isNonEmptyText(entry['type']), `${where} needs time, inport and type`);
    check(entry['dir'] === 'TX' || entry['dir'] === 'RX', `${where}.dir must be TX or RX`);
  });
  check(arrayOf(check, monitor['logs'], 'monitor.logs').every(isText), 'monitor.logs must all be text');

  const recorder = objectOf(check, file['recorder'], 'recorder');
  const categories = textsOf(check, recorder['categories'], 'recorder.categories');
  const sources = textsOf(check, recorder['sources'], 'recorder.sources');
  const severities = textsOf(check, recorder['severities'], 'recorder.severities');
  const ids = new Set<unknown>();
  arrayOf(check, recorder['entries'], 'recorder.entries').forEach((entry, index) => {
    const where = `recorder.entries[${index}]`;
    const item = objectOf(check, entry, where);
    check(isNonEmptyText(item['id']) && !ids.has(item['id']), `${where}.id is missing or not unique`);
    ids.add(item['id']);
    check(isNonEmptyText(item['time']) && isText(item['text']), `${where} needs time and text`);
    check(categories.includes(item['category'] as string), `${where}.category is not one of recorder.categories`);
    check(sources.includes(item['source'] as string), `${where}.source is not one of recorder.sources`);
    check(severities.includes(item['severity'] as string), `${where}.severity is not one of recorder.severities`);
  });

  const display = objectOf(check, file['display'], 'display');
  check(isNonEmptyText(display['endpoint']) && isNonEmptyText(display['health']), 'display needs endpoint and health');
  arrayOf(check, display['negotiation'], 'display.negotiation').forEach((row, index) => {
    const entry = objectOf(check, row, `display.negotiation[${index}]`);
    check(isNonEmptyText(entry['label']) && isText(entry['value']), `display.negotiation[${index}] needs label and value`);
  });

  const matrix = objectOf(check, file['matrix'], 'matrix');
  check(isNumber(matrix['size']) && Number.isInteger(matrix['size']) && matrix['size'] >= 1 && matrix['size'] <= 64, 'matrix.size must be a whole number from 1 to 64');
  textsOf(check, matrix['colors'], 'matrix.colors');
  return file as unknown as ToolsFile;
}
