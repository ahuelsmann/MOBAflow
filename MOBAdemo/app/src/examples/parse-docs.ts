import { arrayOf, checker, isNonEmptyText, objectOf } from './loader';
import type { Check } from './loader';
import type { HelpFile, InfoFile } from './types';

function textList(check: Check, value: unknown, where: string): void {
  const list = arrayOf(check, value, where);
  check(list.length > 0 && list.every(isNonEmptyText), `${where} must be a non-empty list of text`);
}

/** Validates info.json. Throws an {@link ExampleDataError} naming the file. */
export function parseInfo(raw: unknown): InfoFile {
  const check: Check = checker('info.json');
  const file = objectOf(check, raw, 'the file');
  for (const key of ['title', 'subtitle', 'version', 'footer']) check(isNonEmptyText(file[key]), `${key} is missing`);
  const cards = arrayOf(check, file['cards'], 'cards');
  check(cards.length > 0, 'cards must not be empty');
  cards.forEach((card, index) => {
    const where = `cards[${index}]`;
    const entry = objectOf(check, card, where);
    check(isNonEmptyText(entry['title']), `${where}.title is missing`);
    check(entry['paragraphs'] !== undefined || entry['bullets'] !== undefined || entry['items'] !== undefined, `${where} needs paragraphs, bullets or items`);
    if (entry['paragraphs'] !== undefined) textList(check, entry['paragraphs'], `${where}.paragraphs`);
    if (entry['bullets'] !== undefined) textList(check, entry['bullets'], `${where}.bullets`);
    if (entry['items'] !== undefined) {
      arrayOf(check, entry['items'], `${where}.items`).forEach((item, itemIndex) => {
        const itemEntry = objectOf(check, item, `${where}.items[${itemIndex}]`);
        check(isNonEmptyText(itemEntry['title']) && isNonEmptyText(itemEntry['text']), `${where}.items[${itemIndex}] needs title and text`);
      });
    }
  });
  const resources = objectOf(check, file['resources'], 'resources');
  check(isNonEmptyText(resources['title']) && isNonEmptyText(resources['note']), 'resources needs title and note');
  arrayOf(check, resources['items'], 'resources.items').forEach((item, index) => {
    const entry = objectOf(check, item, `resources.items[${index}]`);
    check(isNonEmptyText(entry['label']) && isNonEmptyText(entry['address']), `resources.items[${index}] needs label and address`);
  });
  return file as unknown as InfoFile;
}

/** Validates help.json. Throws an {@link ExampleDataError} naming the file. */
export function parseHelp(raw: unknown): HelpFile {
  const check: Check = checker('help.json');
  const file = objectOf(check, raw, 'the file');
  check(isNonEmptyText(file['treeTitle']) && isNonEmptyText(file['contentTitle']), 'treeTitle and contentTitle are required');
  const categories = arrayOf(check, file['categories'], 'categories');
  check(categories.length > 0, 'categories must not be empty');
  const ids = new Set<unknown>();
  categories.forEach((category, index) => {
    const where = `categories[${index}]`;
    const entry = objectOf(check, category, where);
    check(isNonEmptyText(entry['title']), `${where}.title is missing`);
    const topics = arrayOf(check, entry['topics'], `${where}.topics`);
    check(topics.length > 0, `${where}.topics must not be empty`);
    topics.forEach((topic, topicIndex) => {
      const topicWhere = `${where}.topics[${topicIndex}]`;
      const item = objectOf(check, topic, topicWhere);
      check(isNonEmptyText(item['id']) && !ids.has(item['id']), `${topicWhere}.id is missing or not unique`);
      ids.add(item['id']);
      check(isNonEmptyText(item['title']), `${topicWhere}.title is missing`);
      textList(check, item['paragraphs'], `${topicWhere}.paragraphs`);
    });
  });
  return file as unknown as HelpFile;
}
