import { useState, type KeyboardEvent, type MouseEvent } from 'react';
import toolsJson from '../../examples/tools.json';
import type { ToolsFile } from '../../examples/types';
import { ColumnBadge, ColumnPin } from '../../tokens/ColumnBadge';
import { browserOnlyHint } from '../collection/CollectionPage';
import './tools.css';

const matrix = (toolsJson as ToolsFile).matrix;

/** Matrix Images example page (FR-080): paint a 5x5 matrix with a colour palette; left click or Enter sets, right click or Delete clears. */
export function MatrixPage() {
  const [color, setColor] = useState(0);
  const [pixels, setPixels] = useState<(number | null)[]>(() => Array.from({ length: matrix.size * matrix.size }, () => null));

  function paint(index: number, value: number | null) {
    setPixels((current) => current.map((pixel, i) => (i === index ? value : pixel)));
  }

  function onKey(event: KeyboardEvent<HTMLButtonElement>, index: number) {
    if (event.key === 'Delete' || event.key === 'Backspace') {
      event.preventDefault();
      paint(index, null);
    }
  }

  function onContext(event: MouseEvent<HTMLButtonElement>, index: number) {
    event.preventDefault();
    paint(index, null);
  }

  return (
    <div className="tools-page">
      <div className="sr-only"><h1>Matrix Images</h1></div>
      <p className="tools-hint">{browserOnlyHint}</p>
      <div className="tools-panes">
        <section className="tools-pane moba-col moba-col--helper" aria-label="Color Palette">
          <h2 className="moba-col-title"><ColumnBadge role="helper" />Color Palette<ColumnPin /></h2>
          <ul className="tools-list" aria-label="Palette colors">
            {matrix.colors.map((name, index) => (
              <li key={name}>
                <button type="button" className="tools-list-item" aria-pressed={index === color} onClick={() => setColor(index)}>
                  <span className={`matrix-swatch matrix-color-${index}`} aria-hidden="true" /> {name}
                </button>
              </li>
            ))}
          </ul>
        </section>
        <section className="tools-pane moba-col moba-col--collection" aria-label="Matrix Images">
          <h2 className="moba-col-title"><ColumnBadge role="collection" />5x5 Matrix<ColumnPin /></h2>
          <p className="tools-empty">Left-click sets a pixel, right-click clears it. With the keyboard, Enter sets and Delete clears.</p>
          <div className="matrix-grid" role="group" aria-label="5x5 matrix pixels">
            {pixels.map((pixel, index) => {
              const label = `Pixel ${Math.floor(index / matrix.size) + 1},${(index % matrix.size) + 1}`;
              return (
                <button
                  key={index}
                  type="button"
                  className={pixel === null ? 'matrix-pixel' : `matrix-pixel matrix-color-${pixel}`}
                  aria-label={`${label}, ${pixel === null ? 'off' : matrix.colors[pixel]}`}
                  onClick={() => paint(index, color)}
                  onContextMenu={(event) => onContext(event, index)}
                  onKeyDown={(event) => onKey(event, index)}
                />
              );
            })}
          </div>
          <button type="button" onClick={() => setPixels(pixels.map(() => null))}>Clear matrix</button>
        </section>
      </div>
    </div>
  );
}
