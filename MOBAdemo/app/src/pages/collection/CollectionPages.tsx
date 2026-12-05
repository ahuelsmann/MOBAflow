import collectionsJson from '../../examples/collections.json';
import type { CollectionsFile } from '../../examples/types';
import { CollectionPage } from './CollectionPage';

const collections = collectionsJson as CollectionsFile;

export function JourneysPage() {
  return <CollectionPage data={collections.journeys} />;
}

export function LocomotivesPage() {
  return <CollectionPage data={collections.locomotives} />;
}

export function SolutionPage() {
  return <CollectionPage data={collections.solution} />;
}
