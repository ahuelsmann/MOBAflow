import { useState } from 'react';

interface ClampedNumberInputProps {
  value: number;
  onCommit: (value: number) => void;
  min?: number;
  max?: number;
  id?: string;
  className?: string;
  label?: string;
  placeholder?: string;
  disabled?: boolean;
}

/** Number input that keeps the typed text while editing (so it can be cleared) and clamps to `min` and `max` on blur. */
export function ClampedNumberInput({
  value, onCommit, min = 0, max = Number.POSITIVE_INFINITY, id, className, label, placeholder, disabled,
}: Readonly<ClampedNumberInputProps>) {
  const [draft, setDraft] = useState<string | null>(null);
  return (
    <input
      id={id}
      type="number"
      className={className}
      aria-label={label}
      placeholder={placeholder}
      disabled={disabled}
      min={min}
      max={Number.isFinite(max) ? max : undefined}
      value={draft ?? String(value)}
      onChange={(event) => {
        const raw = event.currentTarget.value;
        setDraft(raw);
        const parsed = Number(raw);
        if (raw !== '' && Number.isFinite(parsed) && parsed >= min && parsed <= max) onCommit(parsed);
      }}
      onBlur={() => {
        if (draft === null) return;
        const parsed = Number(draft);
        onCommit(draft === '' || !Number.isFinite(parsed) ? min : Math.min(max, Math.max(min, parsed)));
        setDraft(null);
      }}
    />
  );
}
