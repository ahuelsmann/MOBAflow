import { useId, useState } from 'react';
import { ColumnBadge, ColumnPin } from '../../tokens/ColumnBadge';
import type { CollectionData, CollectionField, CollectionItem, CollectionList } from '../../examples/types';
import { InertButton } from '../../shell/inert/InertButton';
import './collection.css';

export const browserOnlyHint = 'Browser-only demo: example data, nothing is saved and no hardware is connected.';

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
      {field.kind === 'select' ? (
        <select id={id} className="collection-input" value={String(field.value)} onChange={(event) => onChange(event.currentTarget.value)}>
          {field.options?.map((option) => <option key={option} value={option}>{option}</option>)}
        </select>
      ) : (
        <input
          id={id}
          className="collection-input"
          type={field.kind === 'number' ? 'number' : 'text'}
          value={String(field.value)}
          onChange={(event) => onChange(field.kind === 'number' ? Number(event.currentTarget.value) || 0 : event.currentTarget.value)}
        />
      )}
    </div>
  );
}

/** Master-detail example page (FR-083): list with search, add and delete, properties, item lists and a catalogue. Browser memory only. */
export function CollectionPage({ data }: Readonly<{ data: CollectionData }>) {
  const prefix = useId();
  const [items, setItems] = useState<CollectionItem[]>(data.items);
  const [created, setCreated] = useState(0);
  const [selectedId, setSelectedId] = useState(data.items[0]?.id ?? '');
  const [search, setSearch] = useState('');
  const query = search.trim().toLowerCase();
  const visible = query ? items.filter((item) => item.name.toLowerCase().includes(query)) : items;
  const selected = items.find((item) => item.id === selectedId);
  const libraries = [data.library, ...(data.moreLibraries ?? [])].filter((library): library is CollectionList => library !== null);

  function update(change: (item: CollectionItem) => CollectionItem) {
    setItems((current) => current.map((item) => (item.id === selectedId ? change(item) : item)));
  }

  function add() {
    const next = created + 1;
    const item = createItem(data, next);
    setCreated(next);
    setItems((current) => [...current, item]);
    setSelectedId(item.id);
  }

  function remove() {
    const index = items.findIndex((item) => item.id === selectedId);
    const rest = items.filter((item) => item.id !== selectedId);
    setItems(rest);
    setSelectedId(rest[Math.min(index, rest.length - 1)]?.id ?? '');
  }

  function addFromLibrary(library: CollectionList, entry: string) {
    const target = library.targetList ?? 0;
    update((item) => ({
      ...item,
      lists: item.lists.map((list, index) => (index === target ? { ...list, entries: [...list.entries, entry] } : list)),
    }));
  }

  return (
    <div className="collection-page">
      <div className="sr-only"><h1>{data.pageTitle ?? data.title}</h1></div>
      <p className="collection-hint">{browserOnlyHint}</p>
      <div className="collection-panes">
        <section className="collection-pane moba-col moba-col--collection" aria-label={`${data.title} list`}>
          <div className="collection-pane-header">
            <h2 className="moba-col-title"><ColumnBadge role="collection" />{data.title}<ColumnPin /></h2>
            <fieldset className="collection-actions" aria-label={`${data.title} list actions`}>
              <button type="button" className="collection-icon-button" aria-label={`Add ${data.noun}`} onClick={add}>+</button>
              <button type="button" className="collection-icon-button" aria-label={`Delete ${data.noun}`} disabled={!selected} onClick={remove}>&minus;</button>
            </fieldset>
          </div>
          <input type="search" className="collection-input" aria-label={data.searchLabel} placeholder={`${data.searchLabel}...`} value={search} onChange={(event) => setSearch(event.currentTarget.value)} />
          <ul className="collection-list" aria-label={`${data.title} library`}>
            {visible.map((item) => (
              <li key={item.id}>
                <button type="button" className="collection-list-item" aria-pressed={item.id === selectedId} onClick={() => setSelectedId(item.id)}>{item.name}</button>
              </li>
            ))}
          </ul>
          {visible.length === 0 && <p className="collection-empty" role="status">No {data.noun} matches.</p>}
        </section>

        <section className="collection-pane moba-col moba-col--properties" aria-label="Properties">
          <div className="collection-pane-header">
            <h2 className="moba-col-title"><ColumnBadge role="properties" />Properties<ColumnPin /></h2>
          </div>
          {selected ? (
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
              <div className="collection-commands">
                {data.commands.map((command) => <InertButton key={command} className="collection-command">{command}</InertButton>)}
              </div>
            </div>
          ) : (
            <p className="collection-empty" role="status">Select or add a {data.noun}.</p>
          )}
        </section>

        {(libraries.length > 0 || (selected && selected.lists.length > 0)) && (
          <section className="collection-pane moba-col moba-col--helper" aria-label={selected?.lists[0]?.title ?? libraries[0]?.title}>
            {selected?.lists.map((list) => (
              <div key={list.title} className="collection-subpane">
                <div className="collection-pane-header">
                  <h2 className="moba-col-title"><ColumnBadge role="helper" />{list.title}<ColumnPin /></h2>
                </div>
                <ul className="collection-list" aria-label={`${list.title} of ${selected.name}`}>
                  {list.entries.map((entry, index) => (
                    <li key={`${entry}-${index}`}><InertButton className="collection-list-item" pressed={false}>{entry}</InertButton></li>
                  ))}
                </ul>
                {list.entries.length === 0 && <p className="collection-empty">No entries yet.</p>}
              </div>
            ))}
            {selected && libraries.map((library) => (
              <div key={library.title} className="collection-subpane">
                <h2 className="moba-col-title">{library.title}</h2>
                <ul className="collection-list" aria-label={library.title}>
                  {library.entries.map((entry) => (
                    <li key={entry}><button type="button" className="collection-list-item" onClick={() => addFromLibrary(library, entry)}>{entry}</button></li>
                  ))}
                </ul>
              </div>
            ))}
          </section>
        )}
      </div>
    </div>
  );
}
