/** Types of the demo-authored example data files (spec FR-010). Not a MOBAflow file format. */

/**
 * One entry of the WinUI navigation (spec FR-022). Transcribed from `NavigationRegistration.cs`; the portable
 * test `Test/MOBAdemo/Navigation` fails when this file drifts from the app.
 */
export interface NavigationEntry {
  /** Page tag of the registration, for example "traincontrol". */
  key: string;
  title: string;
  /** Segoe MDL2 Assets glyph; null when the entry uses `pathIconData`. */
  icon: string | null;
  /** NavigationCategory name; the entries are listed in category, then order. */
  category: string;
  order: number;
  isBold: boolean;
  /** SVG path of the custom icon (Signal Box only). */
  pathIconData: string | null;
  /** Feature toggle page key; null for Help, Info and Settings. */
  featureToggleKey: string | null;
  /** Preview badge label, null for no badge. */
  badge: string | null;
  /** True for entries that open an example page; other entries open the desktop-only explanation page (FR-035, FR-080). */
  demoPage: boolean;
}

export interface NavigationFile {
  entries: NavigationEntry[];
}

export type Direction = 'forward' | 'reverse';
export type DccSpeedSteps = 14 | 28 | 126;

export interface LocomotiveFunction {
  /** Function number, F0 to F31. */
  number: number;
  /** Symbol name from the MOBAflow function symbol set, without file extension. */
  icon: string;
  /** Display name; example data, so it may be German ("Stirnlicht"). Empty only on non-selected locomotives. */
  name: string;
  /** Prepared pressed state. */
  pressed: boolean;
}

export interface PreparedDriveState {
  direction: Direction;
  speedSteps: DccSpeedSteps;
  /** Slider position, 0 to 126. */
  speed: number;
  /** Speedometer value, 0 to 400 km/h. */
  speedKmh: number;
  accelerationRamp: boolean;
  brake: boolean;
  doorRelease: boolean;
  doorBlocking: boolean;
  currentAmps: number;
  maxCurrentAmps: number;
  trackVoltage: number;
}

export interface ExampleLocomotive {
  id: string;
  name: string;
  /** Series shown by the series search, for example "BR 211". */
  series: string;
  address: number;
  /** Key into the imported image modules (see photos.ts). */
  photo: string;
  selected: boolean;
  functions: LocomotiveFunction[];
  prepared: PreparedDriveState;
}

export interface LocomotivesFile {
  locomotives: ExampleLocomotive[];
}

export interface TimetableStop {
  station: string;
  platform: string;
  /** HH:MM, absent at the first stop. */
  arrival?: string;
  /** HH:MM, absent at the last stop. */
  departure?: string;
}

export interface TimetableFile {
  trainName: string;
  currentStopIndex: number;
  stops: TimetableStop[];
}

export type WorkflowNodeType = 'trigger' | 'action' | 'terminate';
export type WorkflowNodeState = 'idle' | 'completed';

export interface WorkflowNode {
  id: string;
  name: string;
  type: WorkflowNodeType;
  summary: string;
  /** Step number shown on the node. */
  step: number;
  state: WorkflowNodeState;
  position: { x: number; y: number };
}

export interface WorkflowProperty {
  label: string;
  value: string;
}

export interface WorkflowFile {
  list: { id: string; name: string }[];
  selectedId: string;
  description: string;
  nodes: WorkflowNode[];
  edges: { from: string; to: string }[];
  properties: WorkflowProperty[];
}

export type SignalBoxElementType = 'TrackStraight' | 'TrackCurve' | 'Turnout' | 'Detector' | 'Signal';

export interface SignalBoxElement {
  id: string;
  type: SignalBoxElementType;
  x: number;
  y: number;
  rotation: number;
  name: string;
  /** Turnouts only. */
  position?: 'straight' | 'diverging';
}

export interface SignalAspect {
  id: string;
  name: string;
  description: string;
}

export interface SignalBoxFile {
  grid: { width: number; height: number; cellSize: number };
  elements: SignalBoxElement[];
  signal: {
    elementId: string;
    system: 'Ks';
    aspects: SignalAspect[];
    preparedAspect: string;
    multiplexer: { articleNumber: string; baseAddress: number; outputs: { label: string; value: string }[] };
  };
}

export interface TextsFile {
  statusBar: {
    solution: string;
    z21: string;
    trackPowerLabel: string;
    trackPowerOn: boolean;
    restApi: string;
    speech: string;
  };
  firstVisitMessage: { severity: 'info'; text: string };
  inertHint: string;
  /** Visible on every example page (FR-082). */
  browserOnlyHint: string;
  fixedProjectHint: string;
}

/** The five raw files, as imported. */
export interface RawExamples {
  locomotives: unknown;
  timetable: unknown;
  workflow: unknown;
  signalBox: unknown;
  texts: unknown;
}

export type ResolvedLocomotive = ExampleLocomotive & { photoUrl: string };

/** The validated data the pages use. */
export interface ExampleData {
  locomotives: ResolvedLocomotive[];
  timetable: TimetableFile;
  workflow: WorkflowFile;
  signalBox: SignalBoxFile;
  texts: TextsFile;
}

export type CollectionFieldKind = 'text' | 'number' | 'toggle' | 'select';

/** One labelled property of a collection item (FR-083); edits live in browser memory only. */
export interface CollectionField {
  label: string;
  kind: CollectionFieldKind;
  value: string | number | boolean;
  /** Choices of a `select` field. */
  options?: string[];
  /** Smallest accepted value of a `number` field (default 0). */
  min?: number;
}

export interface CollectionList {
  title: string;
  entries: string[];
  /** For a library: index of the item list that receives a clicked entry (default 0). */
  targetList?: number;
  /** For a library: reject an entry that is already assigned within the item (`item`) or to any item (`collection`). */
  unique?: 'item' | 'collection';
}

export interface CollectionItem {
  id: string;
  name: string;
  fields: CollectionField[];
  lists: CollectionList[];
}

export type CollectionPane = 'list' | 'properties' | 'lists' | 'libraries';

export interface CollectionData {
  /** Level-1 heading when it differs from the list title (the navigation title). */
  pageTitle?: string;
  /** Pane order of the matching WinUI page; defaults to list, properties, lists, libraries. Item lists render inside the properties pane when `lists` is absent. */
  paneOrder?: CollectionPane[];
  title: string;
  /** Singular noun used by the Add and Delete buttons, for example "journey". */
  noun: string;
  searchLabel: string;
  /** Plain commands of the properties pane that only show the desktop hint. */
  commands: string[];
  /** Optional catalogue whose entries are added to the first list of the selected item. */
  library: CollectionList | null;
  /** Further catalogues next to `library`. */
  moreLibraries?: CollectionList[];
  items: CollectionItem[];
}

export interface CollectionsFile {
  journeys: CollectionData;
  locomotives: CollectionData;
  solution: CollectionData;
  stations: CollectionData;
  passengerWagons: CollectionData;
  goodsWagons: CollectionData;
  trains: CollectionData;
  eventManager: CollectionData;
}

export interface OverviewRow {
  label: string;
  value: string;
}

export interface OverviewInPort {
  id: number;
  name: string;
  count: number;
  lastLap: string;
  lastSeen: string;
}

export interface OverviewFile {
  restApi: { title: string; rows: OverviewRow[]; clientsTitle: string; clients: string[] };
  z21State: { title: string; rows: OverviewRow[] };
  versions: { title: string; rows: OverviewRow[] };
  counterSettings: {
    title: string;
    targetLapCount: number;
    useTimerFilter: boolean;
    timerFilterHint: string;
    intervalSeconds: number;
    intervalHint: string;
  };
  trackStatistics: { title: string; inPorts: OverviewInPort[] };
}

export interface TimetableServiceStop {
  station: string;
  platform: string;
  arrival?: string;
  departure?: string;
}

export interface TimetableService {
  id: string;
  number: string;
  name: string;
  /** Hour of the first departure, used by the "Upcoming hours" filter. */
  hour: string;
  stops: TimetableServiceStop[];
}

export interface TimetableServicesFile {
  services: TimetableService[];
}

export interface JourneyMapStop {
  station: string;
  arrival?: string;
  departure?: string;
}

export interface JourneyMapJourney {
  id: string;
  name: string;
  currentStop: number;
  stops: JourneyMapStop[];
}

export interface JourneyMapFile {
  journeys: JourneyMapJourney[];
}

export interface MonitorPacket {
  time: string;
  dir: 'TX' | 'RX';
  inport: string;
  type: string;
}

export interface RecorderEntry {
  id: string;
  time: string;
  category: string;
  source: string;
  severity: string;
  text: string;
}

export interface ToolsFile {
  monitor: { packets: MonitorPacket[]; logs: string[] };
  recorder: { categories: string[]; sources: string[]; severities: string[]; entries: RecorderEntry[] };
  display: { endpoint: string; negotiation: { label: string; value: string }[]; health: string };
  matrix: { size: number; colors: string[] };
}

export interface SettingsField {
  label: string;
  kind: 'text' | 'number' | 'toggle' | 'select';
  value: string | number | boolean;
  options?: string[];
  min?: number;
  max?: number;
  placeholder?: string;
  description?: string;
}

export interface SettingsSection {
  id: string;
  title: string;
  description?: string;
  note?: string;
  fields: SettingsField[];
  /** Plain commands that only show the desktop hint, except "Reset to Defaults" which resets the section's toggles. */
  commands: string[];
}

export interface SettingsFile {
  sortOptions: string[];
  sections: SettingsSection[];
}

export interface InfoCard {
  title: string;
  paragraphs?: string[];
  bullets?: string[];
  items?: { title: string; text: string }[];
}

export interface InfoFile {
  title: string;
  subtitle: string;
  version: string;
  cards: InfoCard[];
  resources: { title: string; note: string; items: { label: string; address: string }[] };
  footer: string;
}

export interface HelpTopic {
  id: string;
  title: string;
  paragraphs: string[];
}

export interface HelpFile {
  treeTitle: string;
  contentTitle: string;
  categories: { title: string; topics: HelpTopic[] }[];
}
