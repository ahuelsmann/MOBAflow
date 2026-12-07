import { ColumnBadge, ColumnPin } from '../../tokens/ColumnBadge';
import { browserOnlyHint } from '../collection/CollectionPage';
import './tools.css';

/** Automation Testbench preview page keeping web demo navigation synchronized with desktop registration. */
export function AutomationTestbenchPage() {
  return (
    <div className="tools-page">
      <div className="sr-only"><h1>Automation Testbench</h1></div>
      <p className="tools-hint">{browserOnlyHint}</p>
      <div className="tools-panes">
        <section className="tools-pane moba-col moba-col--collection" aria-label="Isolated test run">
          <div className="tools-pane-header">
            <h2 className="moba-col-title"><ColumnBadge role="collection" />Isolated test run<ColumnPin /></h2>
          </div>
          <p>
            Desktop scenarios run in an isolated virtual-time graph with synthetic inputs and typed expectations,
            without affecting connected command stations or saved layouts.
          </p>
        </section>
        <section className="tools-pane moba-col moba-col--helper" aria-label="Synthetic input">
          <div className="tools-pane-header">
            <h2 className="moba-col-title"><ColumnBadge role="helper" />Synthetic input<ColumnPin /></h2>
          </div>
          <p>
            Author scenarios, counter seeds, initial journey stops, timed inputs, and expectations in MOBAflow Desktop.
          </p>
        </section>
      </div>
    </div>
  );
}
