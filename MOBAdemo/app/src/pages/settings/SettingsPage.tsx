import { useId, useState } from 'react';
import { parseSettings } from '../../examples/parse-settings';
import settingsJson from '../../examples/settings.json';
import type { SettingsField, SettingsSection } from '../../examples/types';
import { InertButton } from '../../shell/inert/InertButton';
import { browserOnlyHint } from '../collection/CollectionPage';
import { ClampedNumberInput } from '../collection/ClampedNumberInput';
import './settings.css';

const settings = parseSettings(settingsJson);
const RESET_COMMAND = 'Reset to Defaults';

type Values = Record<string, string | number | boolean>;

const keyOf = (section: SettingsSection, field: SettingsField) => `${section.id}:${field.label}`;

function initialValues(): Values {
  const values: Values = {};
  for (const section of settings.sections) for (const field of section.fields) values[keyOf(section, field)] = field.value;
  return values;
}

function sorted(order: string): SettingsSection[] {
  const list = [...settings.sections];
  return order === 'Alphabetical' ? list.sort((a, b) => a.title.localeCompare(b.title)) : list;
}

interface FieldViewProps {
  id: string;
  field: SettingsField;
  value: string | number | boolean;
  onChange: (value: string | number | boolean) => void;
}

function FieldView({ id, field, value, onChange }: Readonly<FieldViewProps>) {
  const descriptionId = field.description ? `${id}-description` : undefined;
  const description = field.description && <p id={descriptionId} className="settings-description">{field.description}</p>;
  if (field.kind === 'toggle') {
    return (
      <div className="settings-field">
        <label className="settings-check">
          <input type="checkbox" checked={Boolean(value)} aria-describedby={descriptionId} onChange={(event) => onChange(event.currentTarget.checked)} />
          {field.label}
        </label>
        {description}
      </div>
    );
  }
  return (
    <div className="settings-field">
      <label htmlFor={id}>{field.label}</label>
      {field.kind === 'number' && (
        <ClampedNumberInput id={id} className="settings-input" value={Number(value)} min={field.min} max={field.max} onCommit={onChange} />
      )}
      {field.kind === 'text' && (
        <input id={id} className="settings-input" value={String(value)} placeholder={field.placeholder} aria-describedby={descriptionId} onChange={(event) => onChange(event.currentTarget.value)} />
      )}
      {field.kind === 'select' && (
        <select id={id} className="settings-input" value={String(value)} aria-describedby={descriptionId} onChange={(event) => onChange(event.currentTarget.value)}>
          {field.options?.map((option) => <option key={option} value={option}>{option}</option>)}
        </select>
      )}
      {description}
    </div>
  );
}

/** Settings example page (FR-080): the sections of the WinUI page as expanders; edits live in browser memory only. */
export function SettingsPage() {
  const prefix = useId();
  const [values, setValues] = useState<Values>(initialValues);
  const [open, setOpen] = useState<Record<string, boolean>>({ [settings.sections[0]?.id ?? '']: true });
  const [order, setOrder] = useState(settings.sortOptions[0] ?? '');
  const [notice, setNotice] = useState('');

  function resetToggles(section: SettingsSection) {
    setValues((current) => {
      const next = { ...current };
      for (const field of section.fields) next[keyOf(section, field)] = field.value;
      return next;
    });
    setNotice(`${section.title} restored to the example defaults.`);
  }

  return (
    <div className="settings-page">
      <div className="settings-header">
        <h1>Settings</h1>
        <p>Configure connections, speech, the REST API and application behavior.</p>
      </div>
      <p className="settings-hint">{browserOnlyHint}</p>
      <div className="settings-sort">
        <label htmlFor={`${prefix}-sort`}>Sort sections by</label>
        <select id={`${prefix}-sort`} className="settings-input" value={order} onChange={(event) => setOrder(event.currentTarget.value)}>
          {settings.sortOptions.map((option) => <option key={option} value={option}>{option}</option>)}
        </select>
      </div>
      <p className="settings-status" role="status">{notice}</p>
      <div className="settings-sections">
        {sorted(order).map((section) => {
          const expanded = open[section.id] === true;
          const bodyId = `${prefix}-${section.id}`;
          return (
            <section key={section.id} className="settings-section moba-col moba-col--properties" aria-labelledby={`${bodyId}-title`}>
              <h2 className="settings-section-title" id={`${bodyId}-title`}>
                <button type="button" aria-expanded={expanded} aria-controls={bodyId} onClick={() => setOpen((current) => ({ ...current, [section.id]: !expanded }))}>
                  {section.title}
                </button>
              </h2>
              {expanded && (
                <div className="settings-body" id={bodyId}>
                  {section.description && <p className="settings-description">{section.description}</p>}
                  {section.fields.map((field) => (
                    <FieldView
                      key={field.label}
                      id={`${bodyId}-${field.label.replaceAll(/\W+/g, '-')}`}
                      field={field}
                      value={values[keyOf(section, field)] ?? field.value}
                      onChange={(value) => setValues((current) => ({ ...current, [keyOf(section, field)]: value }))}
                    />
                  ))}
                  {section.note && <p className="settings-description">{section.note}</p>}
                  {section.commands.length > 0 && (
                    <div className="settings-commands">
                      {section.commands.map((command) => (command === RESET_COMMAND
                        ? <button key={command} type="button" onClick={() => resetToggles(section)}>{command}</button>
                        : <InertButton key={command} className="settings-command">{command}</InertButton>))}
                    </div>
                  )}
                </div>
              )}
            </section>
          );
        })}
      </div>
    </div>
  );
}
