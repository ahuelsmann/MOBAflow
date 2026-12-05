import { arrayOf, checker, isNonEmptyText, isNumber, isText, objectOf } from './loader';
import type { Check } from './loader';
import type { SettingsFile } from './types';

const KINDS = new Set(['text', 'number', 'toggle', 'select']);

/** Validates settings.json. Throws an {@link ExampleDataError} naming the file. */
export function parseSettings(raw: unknown): SettingsFile {
  const check: Check = checker('settings.json');
  const file = objectOf(check, raw, 'the file');
  const sorts = arrayOf(check, file['sortOptions'], 'sortOptions');
  check(sorts.length > 0 && sorts.every(isNonEmptyText), 'sortOptions must be a non-empty list of text');

  const sections = arrayOf(check, file['sections'], 'sections');
  check(sections.length > 0, 'sections must not be empty');
  const ids = new Set<unknown>();
  sections.forEach((section, index) => {
    const where = `sections[${index}]`;
    const entry = objectOf(check, section, where);
    check(isNonEmptyText(entry['id']) && !ids.has(entry['id']), `${where}.id is missing or not unique`);
    ids.add(entry['id']);
    check(isNonEmptyText(entry['title']), `${where}.title is missing`);
    for (const key of ['description', 'note']) check(entry[key] === undefined || isText(entry[key]), `${where}.${key} must be text`);
    check(arrayOf(check, entry['commands'], `${where}.commands`).every(isNonEmptyText), `${where}.commands must all be text`);
    arrayOf(check, entry['fields'], `${where}.fields`).forEach((field, fieldIndex) => {
      const fieldWhere = `${where}.fields[${fieldIndex}]`;
      const item = objectOf(check, field, fieldWhere);
      check(isNonEmptyText(item['label']), `${fieldWhere}.label is missing`);
      const kind = item['kind'];
      check(typeof kind === 'string' && KINDS.has(kind), `${fieldWhere}.kind "${String(kind)}" must be text, number, toggle or select`);
      if (kind === 'text') check(isText(item['value']), `${fieldWhere}.value must be text`);
      if (kind === 'toggle') check(typeof item['value'] === 'boolean', `${fieldWhere}.value must be true or false`);
      if (kind === 'select') {
        const options = arrayOf(check, item['options'], `${fieldWhere}.options`);
        check(options.length > 0 && options.every(isText), `${fieldWhere}.options must be a non-empty list of text`);
        check(isText(item['value']) && options.includes(item['value']), `${fieldWhere}.value must be one of the options`);
      }
      if (kind === 'number') {
        const { value, min, max } = item;
        check(isNumber(value) && isNumber(min) && isNumber(max), `${fieldWhere} needs a numeric value, min and max`);
        check(min <= value && value <= max, `${fieldWhere}.value must lie between min and max`);
      }
    });
  });
  return file as unknown as SettingsFile;
}
