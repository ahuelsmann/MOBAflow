import { useId, useState, type ReactNode } from 'react';
import { ColumnBadge, ColumnPin } from '../../tokens/ColumnBadge';
import texts from '../../examples/texts.json';
import type {
  CollectionData, CollectionField, CollectionItem, CollectionList, CollectionPane,
} from '../../examples/types';
import { InertButton } from '../../shell/inert/InertButton';
import { ClampedNumberInput } from './ClampedNumberInput';
import './collection.css';

export const browserOnlyHint = texts.browserOnlyHint;

const defaultOrder: CollectionPane[] = ['list', 'properties', 'lists', 'libraries'];

function emptyValue(field: CollectionField): CollectionField['value'] {
  if (field.kind === 'toggle') return false;
  if (field.kind === 'number') return 0;
  if (field.kind === 'select') return field.options?.[0] ?? '';
  return '';
}

function createItem(data: CollectionData, count: number): CollectionItem {
  const template = data.items[0];
  return {
    id: `new-${count}`,
    name: `New ${data.noun} ${count}`,
    fields: (template?.fields ?? []).map((field) => ({ ...field, value: emptyValue(field) })),
    lists: (template?.lists ?? []).map((list) => ({ title: list.title, entries: [] })),
  };
}

const displayName = (item: CollectionItem) => (item.name.trim() === '' ? '(unnamed)' : item.name);

interface FieldEditorProps {
  field: CollectionField;
  id: string;
  onChange: (value: CollectionField['value']) => void;
}

function FieldEditor({ field, id, onChange }: Readonly<FieldEditorProps>) {
  if (field.kind === 'toggle') {
    return (
      <label className="collection-toggle">
        <input type="checkbox" role="switch" checked={field.value === true} onChange={(event) => onChange(event.currentTarget.checked)} />
        <span>{field.label}</span>
      </label>
    );
  }
  return (
    <div className="collection-field">
      <label htmlFor={id}>{field.label}</label>
      {field.kind === 'select' && (
        <select id={id} className="collection-input" value={String(field.value)} onChange={(event) => onChange(event.currentTarget.value)}>
          {field.options?.map((option) => <option key={option} value={option}>{option}</option>)}
        </select>
      )}
      {field.kind === 'number' && (
        <ClampedNumberInput id={id} className="collection-input" value={Number(field.value)} min={field.min} onCommit={onChange} />
      )}
      {field.kind === 'text' && (
        <input id={id} className="collection-input" value={String(field.value)} onChange={(event) => onChange(event.currentTarget.value)} />
      )}
    </div>
  );
}

function PaneHeading({ role, children }: Readonly<{ role: 'collection' | 'helper' | 'properties'; children: ReactNode }>) {
  return <h2 className="moba-col-title"><ColumnBadge role={role} />{children}<ColumnPin /></h2>;
}

/** Master-detail example page (FR-083): list with search, add and delete, properties, item lists and catalogues. Browser memory only. */
export function CollectionPage({ data }: Readonly<{ data: CollectionData }>) {
  const prefix = useId();
  const [items, setItems] = useState<CollectionItem[]>(data.items);
  const [created, setCreated] = useState(0);
  const [selectedId, setSelectedId] = useState(data.items[0]?.id ?? '');
  const [search, setSearch] = useState('');
  const [entrySelection, setEntrySelection] = useState<Record<string, number | undefined>>({});
  const [notice, setNotice] = useState('');
  const query = search.trim().toLowerCase();
  const visible = query ? items.filter((item) => item.name.toLowerCase().includes(query)) : items;
  const selected = items.find((item) => item.id === selectedId);
  const libraries = [data.library, ...(data.moreLibraries ?? [])].filter((library): library is CollectionList => library !== null);
  const order = data.paneOrder ?? defaultOrder;
  const hasListsPane = order.includes('lists') && (selected?.lists.length ?? 0) > 0;
  const paneCount = order.filter((pane) => (pane === 'lists' ? hasListsPane : pane !== 'libraries' || libraries.length > 0)).length;

  function update(change: (item: CollectionItem) => CollectionItem) {
    setItems((current) => current.map((item) => (item.id === selectedId ? change(item) : item)));
  }

  function add() {
    const next = created + 1;
    const item = createItem(data, next);
    setCreated(next);
    setItems((current) => [...current, item]);
    setSelectedId(item.id);
    setNotice('');
  }

  function remove() {
    const index = items.findIndex((item) => item.id === selectedId);
    const rest = items.filter((item) => item.id !== selectedId);
    setItems(rest);
    setSelectedId(rest[Math.min(index, rest.length - 1)]?.id ?? '');
    setNotice('');
  }

  function addFromLibrary(library: CollectionList, entry: string) {
    const target = library.targetList ?? 0;
    const scope = library.unique === 'collection' ? items : selected ? [selected] : [];
    if (library.unique && scope.some((item) => item.lists[target]?.entries.includes(entry))) {
      setNotice(`${entry} is already assigned.`);
      return;
    }
    setNotice('');
    update((item) => ({
      ...item,
      lists: item.lists.map((list, index) => (index === target ? { ...list, entries: [...list.entries, entry] } : list)),
    }));
  }

  function removeEntry(listIndex: number) {
    const entryIndex = entrySelection[`${selectedId}:${listIndex}`];
    if (entryIndex === undefined) return;
    update((item) => ({
      ...item,
      lists: item.lists.map((list, index) => (index === listIndex ? { ...list, entries: list.entries.filter((_, i) => i !== entryIndex) } : list)),
    }));
    setEntrySelection((current) => ({ ...current, [`${selectedId}:${listIndex}`]: undefined }));
  }

  const listsView = selected?.lists.map((list, listIndex) => {
    const chosen = entrySelection[`${selected.id}:${listIndex}`];
    return (
      <div key={list.title} className="collection-subpane">
        <div className="collection-pane-header">
          <PaneHeading role="helper">{list.title}</PaneHeading>
          <button type="button" className="collection-icon-button" aria-label={`Remove selected from ${list.title}`} title={`Remove selected from ${list.title}`} disabled={chosen === undefined} onClick={() => removeEntry(listIndex)}>&minus;</button>
        </div>
        <ul className="collection-list" aria-label={`${list.title} of ${displayName(selected)}`}>
          {list.entries.map((entry, index) => (
            <li key={`${entry}-${index}`}>
              <button type="button" className="collection-list-item" aria-pressed={chosen === index} onClick={() => setEntrySelection((current) => ({ ...current, [`${selected.id}:${listIndex}`]: chosen === index ? undefined : index }))}>{entry}</button>
            </li>
          ))}
        </ul>
        {list.entries.length === 0 && <p className="collection-empty">No entries yet.</p>}
      </div>
    );
  });

  const panes: Record<CollectionPane, ReactNode> = {
    list: (
      <section key="list" className="collection-pane moba-col moba-col--collection" aria-label={`${data.pageTitle ?? data.title} list`}>
        <div className="collection-pane-header">
          <PaneHeading role="collection">{data.title}</PaneHeading>
          <fieldset className="collection-actions" aria-label={`${data.title} list actions`}>
            <button type="button" className="collection-icon-button" aria-label={`Add ${data.noun}`} title={`Add ${data.noun}`} onClick={add}>+</button>
            <button type="button" className="collection-icon-button" aria-label={`Delete ${data.noun}`} title={`Delete ${data.noun}`} disabled={!selected} onClick={remove}>&minus;</button>
          </fieldset>
        </div>
        <input type="search" className="collection-input" aria-label={data.searchLabel} placeholder={`${data.searchLabel}...`} value={search} onChange={(event) => setSearch(event.currentTarget.value)} />
        <ul className="collection-list" aria-label={`${data.title} library`}>
          {visible.map((item) => (
            <li key={item.id}>
              <button type="button" className="collection-list-item" aria-pressed={item.id === selectedId} onClick={() => { setSelectedId(item.id); setNotice(''); }}>{displayName(item)}</button>
            </li>
          ))}
        </ul>
        <p className="collection-empty" role="status">{visible.length === 0 ? `No ${data.noun} matches.` : ''}</p>
      </section>
    ),
    properties: (
      <section key="properties" className="collection-pane moba-col moba-col--properties" aria-label="Properties">
        <div className="collection-pane-header">
          <PaneHeading role="properties">Properties</PaneHeading>
        </div>
        {selected && (
          <div className="collection-fields">
            <div className="collection-field">
              <label htmlFor={`${prefix}-name`}>Name</label>
              <input id={`${prefix}-name`} className="collection-input" value={selected.name} onChange={(event) => {
                const name = event.currentTarget.value;
                update((item) => ({ ...item, name }));
              }} />
            </div>
            {selected.fields.map((field, index) => (
              <FieldEditor
                key={`${selected.id}-${field.label}`}
                field={field}
                id={`${prefix}-${index}`}
                onChange={(value) => update((item) => ({ ...item, fields: item.fields.map((f, i) => (i === index ? { ...f, value } : f)) }))}
              />
            ))}
            {!order.includes('lists') && listsView}
            <div className="collection-commands">
              {data.commands.map((command) => <InertButton key={command} className="collection-command">{command}</InertButton>)}
            </div>
          </div>
        )}
        <p className="collection-empty" role="status">{selected ? '' : `Select or add a ${data.noun}.`}</p>
      </section>
    ),
    lists: hasListsPane ? (
      <section key="lists" className="collection-pane moba-col moba-col--helper" aria-label={`${selected?.lists.map((list) => list.title).join(', ')}`}>
        {listsView}
      </section>
    ) : null,
    libraries: libraries.length > 0 ? (
      <section key="libraries" className="collection-pane moba-col moba-col--helper" aria-label={libraries.map((library) => library.title).join(', ')}>
        {libraries.map((library) => (
          <div key={library.title} className="collection-subpane">
            <div className="collection-pane-header">
              <PaneHeading role="helper">{library.title}</PaneHeading>
            </div>
            <ul className="collection-list" aria-label={library.title}>
              {library.entries.map((entry) => (
                <li key={entry}><button type="button" className="collection-list-item" disabled={!selected} onClick={() => addFromLibrary(library, entry)}>{entry}</button></li>
              ))}
            </ul>
          </div>
        ))}
        <p className="collection-empty" role="status">{notice}</p>
      </section>
    ) : null,
  };

  return (
    <div className="collection-page">
      <div className="sr-only"><h1>{data.pageTitle ?? data.title}</h1></div>
      <p className="collection-hint">{browserOnlyHint}</p>
      <div className={`collection-panes collection-panes--${paneCount}`}>
        {order.map((pane) => panes[pane])}
      </div>
    </div>
  );
}
