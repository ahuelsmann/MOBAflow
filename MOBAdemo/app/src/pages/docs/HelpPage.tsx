import { useState } from 'react';
import { parseHelp } from '../../examples/parse-docs';
import helpJson from '../../examples/help.json';
import { ColumnBadge, ColumnPin } from '../../tokens/ColumnBadge';
import { browserOnlyHint } from '../collection/CollectionPage';
import './docs.css';

const help = parseHelp(helpJson);
const topics = help.categories.flatMap((category) => category.topics);

/** Help example page (FR-080): wiki topic tree and the selected topic; example text only, no documentation is fetched. */
export function HelpPage() {
  const [topicId, setTopicId] = useState(topics[0]?.id ?? '');
  const topic = topics.find((item) => item.id === topicId) ?? topics[0];
  return (
    <div className="docs-page">
      <div className="docs-header">
        <h1>Help</h1>
        <p>Read the MOBAflow wiki topics.</p>
      </div>
      <p className="docs-hint">{browserOnlyHint}</p>
      <div className="docs-panes">
        <nav className="docs-pane moba-col moba-col--collection" aria-label={help.treeTitle}>
          <h2 className="moba-col-title"><ColumnBadge role="collection" />{help.treeTitle}<ColumnPin /></h2>
          {help.categories.map((category) => (
            <div key={category.title}>
              <h3>{category.title}</h3>
              <ul className="docs-tree" aria-label={category.title}>
                {category.topics.map((item) => (
                  <li key={item.id}>
                    <button type="button" aria-current={item.id === topic?.id ? 'page' : undefined} onClick={() => setTopicId(item.id)}>{item.title}</button>
                  </li>
                ))}
              </ul>
            </div>
          ))}
        </nav>
        <section className="docs-pane moba-col moba-col--properties" aria-label={help.contentTitle}>
          <h2 className="moba-col-title"><ColumnBadge role="properties" />{help.contentTitle}<ColumnPin /></h2>
          {topic && (
            <article aria-label={topic.title}>
              <h3 className="docs-topic-title">{topic.title}</h3>
              {topic.paragraphs.map((text) => <p key={text}>{text}</p>)}
            </article>
          )}
        </section>
      </div>
    </div>
  );
}
