import { arrayOf, checker, isNonEmptyText, objectOf } from './loader';
import type { Check } from './loader';
import type { JourneyMapFile } from './types';

const TIME = /^\d{2}:\d{2}$/;

/** Validates journey-map.json. Throws an {@link ExampleDataError} naming the file. */
export function parseJourneyMap(raw: unknown): JourneyMapFile {
  const check: Check = checker('journey-map.json');
  const file = objectOf(check, raw, 'the file');
  const journeys = arrayOf(check, file['journeys'], 'journeys');
  check(journeys.length > 0, 'journeys must not be empty');
  const ids = new Set<unknown>();
  journeys.forEach((journey, index) => {
    const where = `journeys[${index}]`;
    const entry = objectOf(check, journey, where);
    check(isNonEmptyText(entry['id']) && !ids.has(entry['id']), `${where}.id is missing or not unique`);
    ids.add(entry['id']);
    check(isNonEmptyText(entry['name']), `${where}.name is missing`);
    const stops = arrayOf(check, entry['stops'], `${where}.stops`);
    check(stops.length >= 2, `${where}.stops needs at least two stops`);
    check(
      Number.isInteger(entry['currentStop']) && (entry['currentStop'] as number) >= 0 && (entry['currentStop'] as number) < stops.length,
      `${where}.currentStop must point at one of the stops`,
    );
    stops.forEach((stop, stopIndex) => {
      const stopWhere = `${where}.stops[${stopIndex}]`;
      const item = objectOf(check, stop, stopWhere);
      check(isNonEmptyText(item['station']), `${stopWhere}.station is missing`);
      for (const key of ['arrival', 'departure']) {
        const value = item[key];
        check(value === undefined || (typeof value === 'string' && TIME.test(value)), `${stopWhere}.${key} must be a time like 08:15`);
      }
    });
  });
  return file as unknown as JourneyMapFile;
}
