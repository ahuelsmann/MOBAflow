import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { App } from '../App';
import { ExampleDataError, defaultSources, loadExamples, parseExamples } from './loader';
import { examplePhotos } from './photos';
import type { RawExamples } from './types';

const PHOTO_LIMIT_BYTES = 60 * 1024;
const FIRST_VISIT_PHOTO_LIMIT = 3;

function freshExamples() {
  return parseExamples(structuredClone(defaultSources) as RawExamples);
}

type Path = (string | number)[];

/** Copies the committed sources and sets (or, with undefined, removes) the value at a path. */
function changed(path: Path, value: unknown): RawExamples {
  const copy = structuredClone(defaultSources) as unknown as Record<string, unknown>;
  let target = copy;
  for (const key of path.slice(0, -1)) {
    target = target[key] as Record<string, unknown>;
  }
  const last = String(path[path.length - 1]);
  if (value === undefined) {
    delete target[last];
  } else {
    target[last] = value;
  }
  return copy as unknown as RawExamples;
}

describe('example locomotives (FR-036)', () => {
  it('has exactly one selected locomotive', () => {
    const selected = freshExamples().locomotives.filter((locomotive) => locomotive.selected);
    expect(selected).toHaveLength(1);
  });

  it('gives every locomotive exactly the functions F0 to F31 without duplicates', () => {
    const expected = Array.from({ length: 32 }, (_, number) => number);
    for (const locomotive of freshExamples().locomotives) {
      const numbers = locomotive.functions.map((fn) => fn.number).sort((a, b) => a - b);
      expect(numbers, locomotive.name).toEqual(expected);
    }
  });

  it('names every function of the selected locomotive and gives each an icon', () => {
    const selected = freshExamples().locomotives.find((locomotive) => locomotive.selected);
    expect(selected).toBeDefined();
    for (const fn of selected!.functions) {
      expect(fn.name.trim(), `F${fn.number}`).not.toBe('');
      expect(fn.icon.trim(), `F${fn.number}`).not.toBe('');
    }
  });

  it('prepares at least one pressed function on the selected locomotive', () => {
    const selected = freshExamples().locomotives.find((locomotive) => locomotive.selected);
    expect(selected!.functions.some((fn) => fn.pressed)).toBe(true);
  });

  it('references a photo for every locomotive that resolves through the imported modules', () => {
    for (const locomotive of freshExamples().locomotives) {
      expect(locomotive.photoUrl, locomotive.name).toBe(examplePhotos[locomotive.photo]);
      expect(locomotive.photoUrl).toBeTruthy();
    }
  });

  it('rejects two selected locomotives', () => {
    const raw = changed(['locomotives', 'locomotives', 1, 'selected'], true);
    expect(() => parseExamples(raw)).toThrow(/locomotives\.json/);
  });

  it('rejects a duplicated function number', () => {
    const raw = changed(['locomotives', 'locomotives', 0, 'functions', 5, 'number'], 4);
    expect(() => parseExamples(raw)).toThrow(/locomotives\.json/);
  });

  it.each([0, 10240, 1.5])('rejects the DCC address %s', (address) => {
    const raw = changed(['locomotives', 'locomotives', 0, 'address'], address);
    expect(() => parseExamples(raw)).toThrow(/locomotives\.json/);
  });

  it('rejects a photo key inherited from Object.prototype', () => {
    const raw = changed(['locomotives', 'locomotives', 0, 'photo'], 'toString');
    expect(() => parseExamples(raw)).toThrow(/locomotives\.json/);
  });

  it('rejects a photo whose URL is not a non-empty string', () => {
    expect(() => parseExamples(structuredClone(defaultSources) as RawExamples, Object.fromEntries(Object.keys(examplePhotos).map((key) => [key, ''])))).toThrow(/locomotives\.json/);
  });

  it('rejects a selected locomotive with an unnamed function', () => {
    const selectedIndex = freshExamples().locomotives.findIndex((locomotive) => locomotive.selected);
    const raw = changed(['locomotives', 'locomotives', selectedIndex, 'functions', 3, 'name'], '');
    expect(() => parseExamples(raw)).toThrow(/locomotives\.json/);
  });

  it('rejects a photo that is not an imported module', () => {
    const raw = changed(['locomotives', 'locomotives', 0, 'photo'], 'missing-photo');
    expect(() => parseExamples(raw)).toThrow(/locomotives\.json/);
  });
});

describe('example timetable (FR-036)', () => {
  it('has stops with times and a current stop inside the list', () => {
    const { timetable } = freshExamples();
    expect(timetable.stops.length).toBeGreaterThanOrEqual(3);
    expect(timetable.currentStopIndex).toBeGreaterThanOrEqual(0);
    expect(timetable.currentStopIndex).toBeLessThan(timetable.stops.length);
    for (const stop of timetable.stops) {
      expect(stop.departure ?? stop.arrival).toMatch(/^\d{2}:\d{2}$/);
    }
  });

  it('rejects a current stop outside the list', () => {
    const raw = changed(['timetable', 'currentStopIndex'], 99);
    expect(() => parseExamples(raw)).toThrow(/timetable\.json/);
  });
});

describe('example workflow (FR-037)', () => {
  it('gives every workflow node a position', () => {
    for (const node of freshExamples().workflow.nodes) {
      expect(Number.isFinite(node.position.x), node.id).toBe(true);
      expect(Number.isFinite(node.position.y), node.id).toBe(true);
    }
  });

  it('connects the trigger node, directly or transitively, to every other node and selects the example workflow', () => {
    const { workflow } = freshExamples();
    const nodeIds = new Set(workflow.nodes.map((node) => node.id));
    expect(workflow.nodes.filter((node) => node.type === 'trigger')).toHaveLength(1);
    const trigger = workflow.nodes.find((node) => node.type === 'trigger')!;
    const reached = new Set([trigger.id]);
    for (let grew = true; grew; ) {
      grew = false;
      for (const edge of workflow.edges) {
        if (reached.has(edge.from) && !reached.has(edge.to)) {
          reached.add(edge.to);
          grew = true;
        }
      }
    }
    expect(reached).toEqual(nodeIds);
    for (const edge of workflow.edges) {
      expect(nodeIds.has(edge.from)).toBe(true);
      expect(nodeIds.has(edge.to)).toBe(true);
    }
    expect(workflow.list.filter((entry) => entry.id === workflow.selectedId)).toHaveLength(1);
  });

  it('rejects a workflow without edges', () => {
    const raw = changed(['workflow', 'edges'], []);
    expect(() => parseExamples(raw)).toThrow(/workflow\.json/);
  });

  it('rejects an edge to an unknown node', () => {
    const raw = changed(['workflow', 'edges', 0, 'to'], 'no-such-node');
    expect(() => parseExamples(raw)).toThrow(/workflow\.json/);
  });

  it('rejects a node the trigger does not reach', () => {
    const raw = changed(['workflow', 'edges', 4, 'from'], 'n5');
    expect(() => parseExamples(raw)).toThrow(/workflow\.json/);
  });

  it('rejects a node without a position', () => {
    const raw = changed(['workflow', 'nodes', 1, 'position'], undefined);
    expect(() => parseExamples(raw)).toThrow(/workflow\.json/);
  });
});

describe('example signal box (FR-039)', () => {
  it('has turnouts and a Ks signal whose prepared aspect is one of its aspects', () => {
    const { signalBox } = freshExamples();
    expect(signalBox.elements.some((element) => element.type === 'Turnout')).toBe(true);
    const signalElement = signalBox.elements.find((element) => element.id === signalBox.signal.elementId);
    expect(signalElement?.type).toBe('Signal');
    const aspects = signalBox.signal.aspects.map((aspect) => aspect.id);
    expect(aspects).toContain(signalBox.signal.preparedAspect);
  });

  it('rejects a multiplexer output that is not an object', () => {
    const raw = changed(['signalBox', 'signal', 'multiplexer', 'outputs'], [null]);
    expect(() => parseExamples(raw)).toThrow(/signal-box\.json/);
  });

  it('rejects a multiplexer output with a numeric label', () => {
    const raw = changed(['signalBox', 'signal', 'multiplexer', 'outputs'], [{ label: 5, value: 'x' }]);
    expect(() => parseExamples(raw)).toThrow(/signal-box\.json/);
  });

  it('rejects a prepared aspect that the signal does not have', () => {
    const raw = changed(['signalBox', 'signal', 'preparedAspect'], 'NotAnAspect');
    expect(() => parseExamples(raw)).toThrow(/signal-box\.json/);
  });
});

describe('example locomotive images (FR-010, FR-058)', () => {
  // Vitest runs from the app folder (the folder of package.json).
  const photoDirectory = join(process.cwd(), 'src', 'assets', 'photos');
  const files = readdirSync(photoDirectory);

  it('keeps every image file at 60 KB or less', () => {
    expect(files.length).toBeGreaterThan(0);
    for (const file of files) {
      expect(statSync(join(photoDirectory, file)).size, file).toBeLessThanOrEqual(PHOTO_LIMIT_BYTES);
    }
  });

  it('references at most three images on the first visit', () => {
    const referenced = new Set(freshExamples().locomotives.map((locomotive) => locomotive.photoUrl));
    expect(referenced.size).toBeGreaterThan(0);
    expect(referenced.size).toBeLessThanOrEqual(FIRST_VISIT_PHOTO_LIMIT);
    expect(files.length).toBeLessThanOrEqual(FIRST_VISIT_PHOTO_LIMIT);
  });

  it('uses only the self-drawn SVG placeholders, no raster image', () => {
    expect([...files].sort()).toEqual(['placeholder-diesel.svg', 'placeholder-electric.svg']);
    for (const locomotive of freshExamples().locomotives) {
      expect(locomotive.photoUrl, locomotive.name).toMatch(/placeholder-(diesel|electric)[^/]*\.svg$/);
    }
  });

  it('carries no style attribute, style element or script in the SVGs (style-src self)', () => {
    for (const file of files) {
      const svg = readFileSync(join(photoDirectory, file), 'utf-8');
      expect(svg, file).not.toMatch(/\sstyle\s*=|<style|<script|<image|data:/i);
    }
  });

});

describe('example texts (FR-029, FR-030, FR-031)', () => {
  const hostDetail: Record<string, RegExp> = {
    'Windows path': /[A-Za-z]:\\|\\\\/,
    'Unix path': /(^|\s)\/(home|users|var|etc|usr|mnt|tmp)\//i,
    'IPv4 address': /\b\d{1,3}(\.\d{1,3}){3}\b/,
    port: /(localhost|\bhost|\bip|:)\s?:?\d{3,5}\b/i,
    localhost: /localhost/i,
    'machine name': /\b(DESKTOP|LAPTOP|WORKSTATION)-[A-Z0-9]+\b/i,
    'user directory': /\\Users\\|\/Users\/|\/home\//i,
  };

  function allStrings(value: unknown): string[] {
    if (typeof value === 'string') return [value];
    if (Array.isArray(value)) return value.flatMap(allStrings);
    if (value !== null && typeof value === 'object') return Object.values(value).flatMap(allStrings);
    return [];
  }

  it('shows the four status bar segments and the first-visit message from the spec', () => {
    const { texts } = freshExamples();
    expect(texts.statusBar.solution).toBe('Solution: MOBAflow demo layout');
    expect(texts.statusBar.z21).toBe('Z21: Not connected (web demo)');
    expect(texts.statusBar.restApi).toBe('REST API: Not available in the web demo');
    expect(texts.statusBar.speech).toBe('Speech: Not available in the web demo');
    expect(texts.firstVisitMessage.severity).toBe('info');
    expect(texts.firstVisitMessage.text).toMatch(/^Visual web demo:/);
    expect(texts.inertHint).toBe('Available in the MOBAflow desktop app');
  });

  it.each(Object.entries(hostDetail))('contains no %s in any example file', (_name, pattern) => {
    for (const [file, content] of Object.entries(defaultSources)) {
      for (const text of allStrings(content)) {
        expect(text, `${file}: ${text}`).not.toMatch(pattern);
      }
    }
  });

  it('would catch a host detail (the check itself works)', () => {
    expect('C:\\Users\\someone\\solution.json').toMatch(hostDetail['Windows path']);
    expect('REST API: 192.168.0.10:5001').toMatch(hostDetail['IPv4 address']);
    expect('listening on localhost:5001').toMatch(hostDetail.port);
  });

  it('rejects a status bar segment that is missing', () => {
    const raw = changed(['texts', 'statusBar', 'z21'], undefined);
    expect(() => parseExamples(raw)).toThrow(/texts\.json/);
  });
});

describe('example data loader (FR-052 failed-load state)', () => {
  it('resolves with the parsed data', async () => {
    const data = await loadExamples();
    expect(data.locomotives.length).toBeGreaterThan(0);
  });

  it('rejects a malformed file with the file name in the error', async () => {
    const raw = changed(['signalBox'], { grid: 'not a grid' });
    await expect(loadExamples(raw)).rejects.toBeInstanceOf(ExampleDataError);
    await expect(loadExamples(raw)).rejects.toThrow(/signal-box\.json/);
  });

  it('shows the visible error state of the app when a file is malformed', async () => {
    const raw = changed(['workflow'], 'not an object');
    render(<App load={async () => void (await loadExamples(raw))} />);

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('The demo data could not be loaded');
    expect(alert).not.toHaveTextContent('workflow.json');
    expect(screen.getByRole('button', { name: 'Warnings 1' })).toBeVisible();
  });
});

describe('page example files show no host detail (FR-030)', () => {
  const files = import.meta.glob<unknown>('./*.json', { eager: true, import: 'default' });
  // Fail closed: instead of listing known-bad shapes, every token must be a plain word or one of the few
  // forms the corpus needs. Anything with a colon, a leading slash, a scheme or a dotted quad is rejected.
  const TIME = /^\d{1,2}:\d{2}(:\d{2}(\.\d{1,3})?)?$/;
  const SCALE = /^1:\d{1,3}$/;
  /** Hosts an https URL in an example may name; everything else with a scheme is rejected. */
  const URL_HOSTS = new Set(['github.com', 'ahuelsmann.github.io']);

  /** An allowed URL is https on a listed host with no port (not even an explicit default port, which URL normalizes away) and no user info; anything else (or unparsable) is not. */
  function isAllowedUrl(token: string): boolean {
    try {
      const url = new URL(token);
      // The token must literally start with the canonical https://host form: this rules out
      // explicit ports (URL normalizes :443 away), user info and malformed authorities like https:///.
      const canonical = `https://${url.hostname}`;
      if (token !== canonical && !token.startsWith(`${canonical}/`)) return false;
      return url.protocol === 'https:' && url.port === '' && url.username === '' && url.password === '' && URL_HOSTS.has(url.hostname);
    } catch {
      return false;
    }
  }

  /** The reasons a text is not allowed in an example file; empty when it is fine. */
  function violations(text: string): string[] {
    const reasons: string[] = [];
    if (/\b\d{1,3}(\.\d{1,3}){3}\b/.test(text)) reasons.push('IPv4 address');
    if (/\bports?\s*:?\s*\d{3,5}\b/i.test(text)) reasons.push('port in text');
    // Quotes, apostrophes, backticks and "=" separate tokens too, so they cannot hide a path (PhotoDir="/x").
    for (const raw of text.split(/[\s=`"']+/)) {
      const token = raw.replace(/^[([{"'=<]+/, '').replace(/[)\]}"'>,;.!?]+$/, '');
      if (token === '') continue;
      if (token.includes('::')) reasons.push('double colon');
      const scheme = /^[a-z][a-z0-9+.-]*:\/\//i.test(token);
      if (scheme && !isAllowedUrl(token)) reasons.push('URL');
      // A lone "/" is a separator ("A / B"), not a path; "/x" and "\x" start a path.
      if (!scheme && /(^|[=:,;])[/\\]./.test(token)) reasons.push('absolute path');
      if (/^[A-Za-z]:[\\/]/.test(token)) reasons.push('drive path');
      if (/\w\\+\w/.test(token)) reasons.push('backslash path');
      if (/:\d/.test(token) && !TIME.test(token) && !SCALE.test(token) && !scheme) reasons.push('colon followed by digit');
      if (/(^|[^\w])localhost\b|\.(internal|local|lan)\b/i.test(token)) reasons.push('internal host');
    }
    return [...new Set(reasons)];
  }

  function allStrings(value: unknown): string[] {
    if (typeof value === 'string') return [value];
    if (Array.isArray(value)) return value.flatMap(allStrings);
    if (value !== null && typeof value === 'object') return Object.values(value).flatMap(allStrings);
    return [];
  }

  it.each([
    ['drive path', 'C:/Tools/piper/piper.exe'],
    ['drive path', 'C:\\\\Tools\\\\piper.exe'],
    ['backslash path', 'My Documents\\\\Photos'],
    ['POSIX absolute path', '/home/user/photos'],
    ['POSIX absolute path', 'Photos live in /Users/someone/Pictures'],
    ['POSIX absolute path', '/opt/mobaflow/data'],
    ['POSIX absolute path', 'see (/var/log/app)'],
    ['URL with host or port', 'http://192.168.0.5:5100/api'],
    ['URL with host or port', 'https://printer.internal:8443'],
    ['URL with host or port', 'http://localhost:5001'],
    ['URL with host or port', 'ws://station.lan/feed'],
    ['port in text', 'listening on port 5100'],
    ['POSIX system path', '/etc/mobaflow/settings.json'],
    ['POSIX system path', 'Temp files go to /tmp/demo'],
    ['POSIX system path', 'served from /srv/www'],
    ['POSIX system path', '/root/.config'],
    ['POSIX system path', 'log (/var/log/app)'],
    ['POSIX system path', 'device /dev/ttyUSB0'],
    ['POSIX system path', 'mounted at /mnt/data'],
    ['POSIX system path', 'binary in /usr/local/bin'],
    ['POSIX system path', 'cache=/run/user/1000'],
    ['POSIX system path', '/tmp'],
    ['host with port', 'demo-host:5100'],
    ['host with port', 'raspberrypi.local:8080'],
    ['host with port', 'connect to station-pc:4210 now'],
    ['host with port', 'z21.example.org:21105'],
    ['IPv6 address', '::1'],
    ['IPv6 address', '[::1]:5100'],
    ['IPv6 address', 'fe80::1'],
    ['IPv6 address', 'fe80::a00:27ff:fe4e:66a1'],
    ['IPv6 address', '2001:db8::1'],
    ['IPv6 address', '2001:0db8:85a3:0000:0000:8a2e:0370:7334'],
    ['IPv6 address', '[2001:db8::1]'],
    ['data path', '/data'],
    ['data path', '/data/photos'],
    ['host with port', '3dprinter:5100'],
    ['host with port', 'station:9'],
    ['double colon', '::'],
    ['double colon', 'a::b'],
    ['slash path', '\\\\server\\\\share'],
    ['slash path', '(/etc/passwd)'],
    ['colon digit', 'key:5100'],
    ['colon digit', '[host:5100]'],
    ['URL', 'ftp://files.example.org/x'],
    ['URL', 'https://evil.example.org/path'],
    ['URL', 'http://github.com/ahuelsmann'],
    ['URL', 'https://github.com:5100/ahuelsmann/MOBAflow'],
    ['URL', 'https://github.com:443/ahuelsmann/MOBAflow'],
    ['URL', 'https:///github.com:443/ahuelsmann/MOBAflow'],
    ['URL', 'https://user@github.com/ahuelsmann/MOBAflow'],
    ['URL', 'https://user:secret@github.com/ahuelsmann/MOBAflow'],
    ['URL', 'https://github.com.evil.example/ahuelsmann'],
    ['absolute path', 'PhotoDir="/data/photos"'],
    ['absolute path', "path='/etc'"],
    ['absolute path', 'see `/var/log/app`'],
    ['absolute path', 'dir="C:\\Tools"'],
  ])('rejects %s: "%s"', (_name, sample) => {
    expect(violations(sample), sample).not.toEqual([]);
  });

  it.each([
    'docs/wiki/INDEX.md in the repository',
    'github.com/ahuelsmann/MOBAflow',
    'Switch on/off and/or reset',
    'assets/photos/br211.webp',
    '10:14:06 Counter InPort 3 incremented',
    '10:14:22',
    '10:14:01.120',
    '12:30',
    '1:87',
    'Scale 1:87 (H0)',
    '4210',
    '5100',
    'Protocol v1.0 uses its default port.',
    'Note: 5000 items',
    '[10:14:22]',
    '(10:14:22)',
    '[10:14:22.120]',
    'Start at 09:12, arrive 10:05.',
    'Scale 1:87.',
    'Drive an/aus and and/or on/off',
    'A / B',
    'https://github.com/ahuelsmann/MOBAflow',
    'Repository `github.com/ahuelsmann/MOBAflow` and "docs/wiki/INDEX.md"',
    'ahuelsmann.github.io/MOBAflow',
    'plans/ROADMAP.md',
    'Version 1.0.0 and v1.0',
    'Example: Default: Z21: x',
  ])('keeps legitimate text "%s" allowed', (sample) => {
    expect(violations(sample), sample).toEqual([]);
  });

  it('covers every example file', () => {
    expect(Object.keys(files).length).toBeGreaterThanOrEqual(14);
  });

  it('contains no host detail in any page example file', () => {
    for (const [file, content] of Object.entries(files)) {
      for (const text of allStrings(content)) {
        expect(violations(text), `${file}: ${text}`).toEqual([]);
      }
    }
  });
});
