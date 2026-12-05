import { parseInfo } from '../../examples/parse-docs';
import infoJson from '../../examples/info.json';
import { browserOnlyHint } from '../collection/CollectionPage';
import './docs.css';

const info = parseInfo(infoJson);

/** Info example page (FR-080; the page is a focusable region so keyboard users can scroll the long text): what MOBAflow is, the applications, safety scope and project resources; the web demo opens no links. */
export function InfoPage() {
  return (
    <div className="docs-page" role="region" aria-label="Info details" tabIndex={0}>
      <div className="docs-header">
        <h1>Info</h1>
        <p>{info.title}: {info.subtitle}</p>
      </div>
      <p className="docs-hint">{browserOnlyHint}</p>
      <p className="docs-version"><span className="docs-badge">{info.version}</span></p>
      <div className="docs-cards">
        {info.cards.map((card) => (
          <section key={card.title} className="docs-card moba-col moba-col--properties" aria-label={card.title}>
            <h2>{card.title}</h2>
            {card.paragraphs?.map((text) => <p key={text}>{text}</p>)}
            {card.items?.map((item) => (
              <div key={item.title} className="docs-item">
                <h3>{item.title}</h3>
                <p>{item.text}</p>
              </div>
            ))}
            {card.bullets && <ul>{card.bullets.map((text) => <li key={text}>{text}</li>)}</ul>}
          </section>
        ))}
        <section className="docs-card moba-col moba-col--properties" aria-label={info.resources.title}>
          <h2>{info.resources.title}</h2>
          <p className="docs-note">{info.resources.note}</p>
          <dl className="docs-resources">
            {info.resources.items.map((item) => (
              <div key={item.label}><dt>{item.label}</dt><dd>{item.address}</dd></div>
            ))}
          </dl>
        </section>
      </div>
      <p className="docs-footer">{info.footer}</p>
    </div>
  );
}
