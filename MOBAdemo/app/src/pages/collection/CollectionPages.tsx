import collectionsJson from '../../examples/collections.json';
import { parseCollections } from '../../examples/parse-collections';
import { CollectionPage } from './CollectionPage';

const collections = parseCollections(collectionsJson);

export function JourneysPage() {
  return <CollectionPage data={collections.journeys} />;
}

export function LocomotivesPage() {
  return <CollectionPage data={collections.locomotives} />;
}

export function SolutionPage() {
  return <CollectionPage data={collections.solution} />;
}

export function StationsPage() {
  return <CollectionPage data={collections.stations} />;
}

export function PassengerWagonsPage() {
  return <CollectionPage data={collections.passengerWagons} />;
}

export function GoodsWagonsPage() {
  return <CollectionPage data={collections.goodsWagons} />;
}

export function TrainsPage() {
  return <CollectionPage data={collections.trains} />;
}

export function EventManagerPage() {
  return <CollectionPage data={collections.eventManager} />;
}
