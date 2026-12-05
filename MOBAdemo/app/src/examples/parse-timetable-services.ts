import { arrayOf, checker, isNonEmptyText, objectOf } from './loader';
import type { Check } from './loader';
import type { TimetableServicesFile } from './types';

const TIME = /^\d{2}:\d{2}$/;

function optionalTime(check: Check, value: unknown, where: string): void {
  if (value === undefined) return;
  check(typeof value === 'string' && TIME.test(value), `${where} must be a time like 08:15`);
}

/** Validates timetable-services.json. Throws an {@link ExampleDataError} naming the file. */
export function parseTimetableServices(raw: unknown): TimetableServicesFile {
  const check: Check = checker('timetable-services.json');
  const file = objectOf(check, raw, 'the file');
  const services = arrayOf(check, file['services'], 'services');
  check(services.length > 0, 'services must not be empty');
  const ids = new Set<unknown>();
  services.forEach((service, index) => {
    const where = `services[${index}]`;
    const entry = objectOf(check, service, where);
    check(isNonEmptyText(entry['id']) && !ids.has(entry['id']), `${where}.id is missing or not unique`);
    ids.add(entry['id']);
    check(isNonEmptyText(entry['number']) && isNonEmptyText(entry['name']), `${where} needs number and name`);
    check(typeof entry['hour'] === 'string' && /^\d{2}$/.test(entry['hour']), `${where}.hour must be two digits`);
    const stops = arrayOf(check, entry['stops'], `${where}.stops`);
    check(stops.length > 0, `${where}.stops must not be empty`);
    stops.forEach((stop, stopIndex) => {
      const stopWhere = `${where}.stops[${stopIndex}]`;
      const item = objectOf(check, stop, stopWhere);
      check(isNonEmptyText(item['station']) && isNonEmptyText(item['platform']), `${stopWhere} needs station and platform`);
      optionalTime(check, item['arrival'], `${stopWhere}.arrival`);
      optionalTime(check, item['departure'], `${stopWhere}.departure`);
    });
  });
  return file as unknown as TimetableServicesFile;
}
