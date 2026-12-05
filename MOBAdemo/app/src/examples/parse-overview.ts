import { arrayOf, checker, isNonEmptyText, isNumber, isText, objectOf } from './loader';
import type { Check } from './loader';
import type { OverviewFile } from './types';

function rowsOf(check: Check, value: unknown, where: string): void {
  const rows = arrayOf(check, value, where);
  check(rows.length > 0, `${where} must not be empty`);
  rows.forEach((row, index) => {
    const entry = objectOf(check, row, `${where}[${index}]`);
    check(isNonEmptyText(entry['label']) && isText(entry['value']), `${where}[${index}] needs label and value`);
  });
}

/** Validates overview.json. Throws an {@link ExampleDataError} naming the file. */
export function parseOverview(raw: unknown): OverviewFile {
  const check: Check = checker('overview.json');
  const file = objectOf(check, raw, 'the file');

  const restApi = objectOf(check, file['restApi'], 'restApi');
  check(isNonEmptyText(restApi['title']) && isNonEmptyText(restApi['clientsTitle']), 'restApi needs title and clientsTitle');
  rowsOf(check, restApi['rows'], 'restApi.rows');
  check(arrayOf(check, restApi['clients'], 'restApi.clients').every(isNonEmptyText), 'restApi.clients must all be text');

  for (const key of ['z21State', 'versions']) {
    const section = objectOf(check, file[key], key);
    check(isNonEmptyText(section['title']), `${key}.title is missing`);
    rowsOf(check, section['rows'], `${key}.rows`);
  }

  const counter = objectOf(check, file['counterSettings'], 'counterSettings');
  check(isNonEmptyText(counter['title']), 'counterSettings.title is missing');
  check(isNumber(counter['targetLapCount']) && counter['targetLapCount'] >= 0, 'counterSettings.targetLapCount must be a number from 0');
  check(typeof counter['useTimerFilter'] === 'boolean', 'counterSettings.useTimerFilter must be true or false');
  check(isNumber(counter['intervalSeconds']) && counter['intervalSeconds'] >= 0, 'counterSettings.intervalSeconds must be a number from 0');
  check(isText(counter['timerFilterHint']) && isText(counter['intervalHint']), 'counterSettings needs both hints');

  const statistics = objectOf(check, file['trackStatistics'], 'trackStatistics');
  check(isNonEmptyText(statistics['title']), 'trackStatistics.title is missing');
  const ports = arrayOf(check, statistics['inPorts'], 'trackStatistics.inPorts');
  ports.forEach((port, index) => {
    const where = `trackStatistics.inPorts[${index}]`;
    const entry = objectOf(check, port, where);
    check(isNumber(entry['id']) && Number.isInteger(entry['id']) && entry['id'] >= 1, `${where}.id must be a whole number from 1`);
    check(isText(entry['name']) && isNumber(entry['count']) && isText(entry['lastLap']) && isText(entry['lastSeen']), `${where} needs name, count, lastLap and lastSeen`);
  });
  check(new Set(ports.map((port) => (port as Record<string, unknown>)['id'])).size === ports.length, 'trackStatistics.inPorts must have unique ids');
  return file as unknown as OverviewFile;
}
