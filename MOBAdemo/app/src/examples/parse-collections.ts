import { arrayOf, checker, isNonEmptyText, isNumber, isText, objectOf } from './loader';
import type { Check, Obj } from './loader';
import type { CollectionData, CollectionsFile } from './types';

const FIELD_KINDS = new Set(['text', 'number', 'toggle', 'select']);
const PANES = new Set(['list', 'properties', 'lists', 'libraries']);

function parseList(check: Check, raw: unknown, where: string): Obj {
  const list = objectOf(check, raw, where);
  check(isNonEmptyText(list['title']), `${where}.title is missing`);
  const entries = arrayOf(check, list['entries'], `${where}.entries`);
  check(entries.every(isText), `${where}.entries must all be text`);
  if (list['unique'] !== undefined) {
    check(list['unique'] === 'item' || list['unique'] === 'collection', `${where}.unique must be item or collection`);
  }
  if (list['targetList'] !== undefined) {
    check(Number.isInteger(list['targetList']) && (list['targetList'] as number) >= 0, `${where}.targetList must be a whole number from 0`);
  }
  return list;
}

function parseField(check: Check, raw: unknown, where: string): void {
  const field = objectOf(check, raw, where);
  check(isNonEmptyText(field['label']), `${where}.label is missing`);
  const kind = field['kind'];
  check(typeof kind === 'string' && FIELD_KINDS.has(kind), `${where}.kind "${String(kind)}" must be text, number, toggle or select`);
  const value = field['value'];
  if (kind === 'number') check(isNumber(value), `${where}.value must be a number`);
  if (kind === 'toggle') check(typeof value === 'boolean', `${where}.value must be true or false`);
  if (kind === 'text') check(isText(value), `${where}.value must be text`);
  if (kind === 'select') {
    const options = arrayOf(check, field['options'], `${where}.options`);
    check(options.length > 0 && options.every(isText), `${where}.options must be a non-empty list of text`);
    check(isText(value) && options.includes(value), `${where}.value must be one of the options`);
  }
  if (field['min'] !== undefined) check(isNumber(field['min']), `${where}.min must be a number`);
}

function parseCollection(check: Check, raw: unknown, name: string): CollectionData {
  const data = objectOf(check, raw, name);
  for (const key of ['title', 'noun', 'searchLabel']) check(isNonEmptyText(data[key]), `${name}.${key} is missing`);
  if (data['pageTitle'] !== undefined) check(isNonEmptyText(data['pageTitle']), `${name}.pageTitle must not be empty`);
  const commands = arrayOf(check, data['commands'], `${name}.commands`);
  check(commands.every(isNonEmptyText), `${name}.commands must all be text`);

  if (data['paneOrder'] !== undefined) {
    const order = arrayOf(check, data['paneOrder'], `${name}.paneOrder`);
    check(order.every((pane) => typeof pane === 'string' && PANES.has(pane)), `${name}.paneOrder has an unknown pane`);
    check(new Set(order).size === order.length, `${name}.paneOrder must not repeat a pane`);
  }

  const libraries: unknown[] = [];
  if (data['library'] !== null) libraries.push(parseList(check, data['library'], `${name}.library`));
  if (data['moreLibraries'] !== undefined) {
    arrayOf(check, data['moreLibraries'], `${name}.moreLibraries`).forEach((library, index) => {
      libraries.push(parseList(check, library, `${name}.moreLibraries[${index}]`));
    });
  }

  const items = arrayOf(check, data['items'], `${name}.items`).map((raw, index) => {
    const where = `${name}.items[${index}]`;
    const item = objectOf(check, raw, where);
    check(isNonEmptyText(item['id']), `${where}.id is missing`);
    check(isText(item['name']), `${where}.name must be text`);
    arrayOf(check, item['fields'], `${where}.fields`).forEach((field, fieldIndex) => parseField(check, field, `${where}.fields[${fieldIndex}]`));
    arrayOf(check, item['lists'], `${where}.lists`).forEach((list, listIndex) => parseList(check, list, `${where}.lists[${listIndex}]`));
    return item;
  });
  check(new Set(items.map((item) => item['id'])).size === items.length, `${name}.items must have unique ids`);

  for (const library of libraries as Obj[]) {
    if (library['targetList'] === undefined) continue;
    check(
      items.every((item) => (library['targetList'] as number) < (item['lists'] as unknown[]).length),
      `${name}: library "${String(library['title'])}" targets a list that items do not have`,
    );
  }
  return data as unknown as CollectionData;
}

/** Validates collections.json; every present collection must be well-formed. Throws an {@link ExampleDataError} naming the file. */
export function parseCollections(raw: unknown): CollectionsFile {
  const check: Check = checker('collections.json');
  const file = objectOf(check, raw, 'the file');
  for (const [name, collection] of Object.entries(file)) parseCollection(check, collection, name);
  return file as unknown as CollectionsFile;
}
