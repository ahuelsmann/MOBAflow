import { ColumnBadge, ColumnPin } from '../../tokens/ColumnBadge';
import { useLayoutEffect, useRef, useState } from 'react';
import { InertButton } from '../../shell/inert/InertButton';
import './track-plan.css';

const CATALOGUE_GROUPS: ReadonlyArray<readonly [category: string, items: readonly string[]]> = [
  ['Straight', ['G62 (61.88 mm)', 'G107 (107.32 mm)', 'G115 (115.46 mm)', 'G119 (119.54 mm)', 'G231 (230.93 mm)', 'G239 (239.07 mm)']],
  ['Curve', ['R1 (360 mm / 30°)', 'R2 (422 mm / 30°)', 'R3 (484 mm / 30°)', 'R4 (546 mm / 30°)', 'R9 (908 mm / 15°)', 'R175 (360 mm / 7.5°)', 'R275 (422 mm / 7.5°)']],
  ['Switch', ['WR Right Turnout 15°', 'WL Left Turnout 15°', 'WY Y-Switch 30°', 'W3 Three-Way Turnout', 'BWL Left Curved Turnout', 'BWR Right Curved Turnout', 'BWLR3 Left R3→R4', 'BWRR3 Right R3→R4', 'DKW Double Slip Switch']],
  ['Crossing', ['K15 Crossing 15°', 'K30 Crossing 30°']],
];

interface ToolbarItem {
  text: string;
  label?: string;
  pressed?: boolean;
}

const TOOLBAR_ITEMS: readonly ToolbarItem[] = [
  { text: 'Undo' },
  { text: 'Redo' },
  { text: 'Export' },
  { text: 'Validate' },
  { text: 'Fit' },
  { text: '100%' },
  { text: 'Context' },
  { text: 'Snap', pressed: true },
  { text: 'Disconnect' },
  { text: 'Delete' },
  { text: 'Grid', pressed: false },
  { text: 'Validation Overlay', pressed: true },
  { text: 'Track Labels', pressed: true },
  { text: 'Rotate ←', label: 'Rotate left' },
  { text: 'Rotate →', label: 'Rotate right' },
];

const ZOOM_MIN = 10;
const ZOOM_MAX = 300;
const ZOOM_STEP = 5;
const ZOOM_BUTTON_STEP = 10;

function clampZoom(value: number) {
  return Math.min(ZOOM_MAX, Math.max(ZOOM_MIN, value));
}

/** Canvas preview with working zoom: the slider and the buttons scale the example layout picture in the browser. */
function ZoomableCanvas() {
  const [zoom, setZoom] = useState(100);
  const imageRef = useRef<HTMLImageElement>(null);
  useLayoutEffect(() => {
    if (imageRef.current) imageRef.current.style.transform = `scale(${zoom / 100})`;
  }, [zoom]);
  return (
    <div className="track-plan-canvas-frame">
      <div className="track-plan-canvas-viewport">
        <img
          className="track-plan-canvas-image"
          src="/assets/track-plan.svg"
          alt="Example model railway layout on Track Plan canvas"
          ref={imageRef}
        />
      </div>
      <fieldset className="track-plan-zoom-bar" aria-label="Zoom controls">
        <InertButton className="track-plan-zoom-button" label="Zoom out" onActivate={() => setZoom(clampZoom(zoom - ZOOM_BUTTON_STEP))}>−</InertButton>
        <input
          className="track-plan-zoom-slider"
          type="range"
          min={ZOOM_MIN}
          max={ZOOM_MAX}
          step={ZOOM_STEP}
          value={zoom}
          aria-label="Zoom"
          aria-valuetext={zoom + '%'}
          onChange={(event) => setZoom(clampZoom(Number(event.currentTarget.value)))}
        />
        <InertButton className="track-plan-zoom-button" label="Zoom in" onActivate={() => setZoom(clampZoom(zoom + ZOOM_BUTTON_STEP))}>+</InertButton>
        <span className="track-plan-zoom-value">{zoom}%</span>
      </fieldset>
    </div>
  );
}

export function TrackPlanPage() {
  return (
    <div className="track-plan">
      <div className="track-plan-header moba-page-header">
        <h1 className="sr-only">Track Plan</h1>
        <div className="track-plan-toolbar" role="toolbar" aria-label="Track Plan toolbar">
          {TOOLBAR_ITEMS.map((tool) => (
            <InertButton key={tool.text} className="track-plan-tool" pressed={tool.pressed} label={tool.label}>
              {tool.text}
            </InertButton>
          ))}
        </div>
      </div>

      <div className="track-plan-workspace">
        <section className="track-plan-panel track-plan-catalogue moba-col moba-col--helper" aria-label="Piko A-Track catalogue">
          <h2 className="moba-col-title"><ColumnBadge role="helper" />Piko A-Track<ColumnPin /></h2>
          <div className="track-plan-catalogue-groups">
            {CATALOGUE_GROUPS.map(([category, items]) => (
              <div key={category} className="track-plan-catalogue-group">
                <h3>{category}</h3>
                <ul className="track-plan-catalogue-list">
                  {items.map((label) => (
                    <li key={label}>
                      <InertButton className="track-plan-catalogue-item">
                        <svg aria-hidden="true" className="track-plan-catalogue-glyph" viewBox="0 0 16 16">
                          <path d="M3 2v12m10-12v12M1 4h14M1 8h14M1 12h14" fill="none" stroke="currentColor" />
                        </svg>
                        {label}
                      </InertButton>
                    </li>
                  ))}
                </ul>
              </div>
            ))}
          </div>
        </section>

        <section className="track-plan-panel track-plan-canvas-pane" aria-label="Track Plan canvas">
          <ZoomableCanvas />
        </section>

        <aside className="track-plan-panel track-plan-context moba-col moba-col--properties" aria-label="Context properties">
          <h2 className="moba-col-title"><ColumnBadge role="properties" />Context<ColumnPin /></h2>

          <div className="track-plan-context-section">
            <h3>Layout</h3>
            <dl className="track-plan-props">
              <dt>Plan</dt>
              <dd>MOBAflow example layout</dd>
              <dt>Gauge</dt>
              <dd>H0 (1:87)</dd>
              <dt>Track System</dt>
              <dd>Piko A-Track</dd>
              <dt>Selection</dt>
              <dd>No selection</dd>
            </dl>
          </div>

          <div className="track-plan-context-section">
            <h3>Sections</h3>
            <p className="track-plan-muted">No section assigned</p>
            <div className="track-plan-context-actions">
              <InertButton className="track-plan-tool">Create Section</InertButton>
              <InertButton className="track-plan-tool">Toggle Isolator</InertButton>
            </div>
          </div>

          <div className="track-plan-context-section">
            <h3>Statistics</h3>
            <dl className="track-plan-props track-plan-stats">
              <dt>Tracks</dt>
              <dd>12</dd>
              <dt>Connections</dt>
              <dd>11</dd>
              <dt>Open Ends</dt>
              <dd>2</dd>
              <dt>Zoom</dt>
              <dd>100%</dd>
            </dl>
          </div>

          <div className="track-plan-context-section">
            <h3>Validation Overlay</h3>
            <ul className="track-plan-legend">
              <li>
                <span className="track-plan-legend-marker" aria-hidden="true">○</span>
                <span>Open ends</span>
              </li>
              <li>
                <span className="track-plan-legend-marker" aria-hidden="true">◎</span>
                <span>Disconnected, overlapping ports</span>
              </li>
              <li>
                <span className="track-plan-legend-marker" aria-hidden="true">□</span>
                <span>Disconnected groups</span>
              </li>
            </ul>
          </div>
        </aside>
      </div>

      <section className="track-plan-footer moba-page-footer" aria-label="Track Plan status">
        <span className="track-plan-status">
          <span className="track-plan-status-badge" aria-hidden="true">✓</span>
          <span>Ready — Example layout loaded</span>
        </span>
        <span className="track-plan-coordinates">X: 0 mm, Y: 0 mm</span>
      </section>
    </div>
  );
}
