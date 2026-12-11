import { createHash } from 'node:crypto';
import { existsSync, readFileSync, readdirSync, statSync, writeFileSync } from 'node:fs';
import { basename, dirname, join, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { parseArgs } from 'node:util';
import type { Plugin } from 'rolldown';

const NOTICE_FILE = /^(licen[cs]e|copying|notice|third-?party-?notices?)([.-][a-z0-9.-]*)?$/i;
const LICENCE_FILE = /^(licen[cs]e|copying)/i;
const NODE_MODULES = '/node_modules/';
const EXCLUDED_SCOPES = ['@reeve-iot/'];
const LICENCES_NEEDING_NO_TEXT = new Set(['Public Domain', 'Unlicense', 'CC0-1.0', '0BSD']);
const SUPPLEMENTARY_LICENCES: Record<string, string> = {
  '@yarnpkg/lockfile': 'yarnpkg-lockfile.txt',
};

interface Work {
  name: string;
  version: string;
  licence: string;
  inPackage: string;
  inPackageVersion: string;
  licenceFiles: string[];
  source: string;
}

interface Image {
  artefact: string;
  works: Work[];
  alsoShipped: string[];
}

const CPU_FEATURES: Work = {
  name: 'cpu_features',
  version: '0.8.0',
  licence: 'Apache-2.0',
  inPackage: 'cpu-features',
  inPackageVersion: '0.0.10',
  licenceFiles: ['deps/cpu_features/LICENSE'],
  source: 'https://github.com/google/cpu_features',
};

const TINI = '`tini`, installed from the Debian archive by the image build: its copyright and licence are in `/usr/share/doc/tini/copyright`.';

const IMAGES: Record<string, Image> = {
  'matter-adapter': {
    artefact: 'the matter-adapter image',
    works: [CPU_FEATURES],
    alsoShipped: [
      TINI,
      '`/usr/local/bin/reeve-epskc`: the libraries linked into it and their licence texts are in `/usr/share/doc/reeve-epskc/THIRD-PARTY-NOTICES.md`.',
    ],
  },
  'reeve-ble-proxy': {
    artefact: 'the reeve-ble-proxy image',
    works: [CPU_FEATURES],
    alsoShipped: [TINI],
  },
};

interface PackageJson {
  name?: string;
  version?: string;
  license?: string | { type?: string };
  licenses?: { type?: string }[];
  homepage?: string;
  repository?: string | { url?: string };
}

interface ShippedPackage {
  name: string;
  version: string;
  licence: string;
  source: string;
  directory: string;
}

interface LicenceText {
  title: string;
  content: string;
  users: Set<string>;
}

function byCodePoint(a: string, b: string): number {
  return a < b ? -1 : a > b ? 1 : 0;
}

function packageDirectoryOf(moduleId: string): string | null {
  const path = moduleId.replace(/^\0/, '').split('?')[0]!.replaceAll('\\', '/');
  const at = path.lastIndexOf(NODE_MODULES);
  if (at < 0) return null;
  const rest = path.slice(at + NODE_MODULES.length).split('/');
  const segments = rest[0]!.startsWith('@') ? 2 : 1;
  if (rest.length <= segments) return null;
  return path.slice(0, at + NODE_MODULES.length) + rest.slice(0, segments).join('/');
}

export function bundledPackages(fileName: string): Plugin {
  return {
    name: 'reeve-bundled-packages',
    generateBundle() {
      const directories = new Set<string>();
      for (const id of this.getModuleIds()) {
        const directory = packageDirectoryOf(id);
        if (directory !== null) directories.add(relative(process.cwd(), directory));
      }
      this.emitFile({ type: 'asset', fileName, source: `${JSON.stringify([...directories].sort(byCodePoint), null, 2)}\n` });
    },
  };
}

function installedPackages(nodeModules: string): string[] {
  if (!existsSync(nodeModules)) return [];
  const found: string[] = [];
  for (const entry of readdirSync(nodeModules).sort(byCodePoint)) {
    if (entry.startsWith('.')) continue;
    const path = join(nodeModules, entry);
    if (!statSync(path).isDirectory()) continue;
    const candidates = entry.startsWith('@') ? readdirSync(path).sort(byCodePoint).map((name) => join(path, name)) : [path];
    for (const candidate of candidates) {
      if (!existsSync(join(candidate, 'package.json'))) continue;
      found.push(candidate, ...installedPackages(join(candidate, 'node_modules')));
    }
  }
  return found;
}

function licenceOf(pkg: PackageJson): string {
  if (typeof pkg.license === 'string') return pkg.license;
  if (pkg.license?.type) return pkg.license.type;
  const types = pkg.licenses?.map((l) => l.type).filter((t): t is string => Boolean(t)) ?? [];
  return types.join(' OR ');
}

function sourceOf(pkg: PackageJson): string {
  const repository = typeof pkg.repository === 'string' ? pkg.repository : pkg.repository?.url;
  return (repository ?? pkg.homepage ?? '').replace(/^git\+/, '').replace(/\.git$/, '');
}

function describe(directory: string): ShippedPackage {
  const pkg = JSON.parse(readFileSync(join(directory, 'package.json'), 'utf8')) as PackageJson;
  return {
    name: pkg.name ?? basename(directory),
    version: pkg.version ?? '',
    licence: licenceOf(pkg),
    source: sourceOf(pkg),
    directory,
  };
}

function noticeFilesOf(directory: string): string[] {
  const top = readdirSync(directory).filter((f) => NOTICE_FILE.test(f) && statSync(join(directory, f)).isFile()).sort(byCodePoint);
  if (top.some((f) => LICENCE_FILE.test(f))) return top;
  const nested = readdirSync(directory, { recursive: true, encoding: 'utf8' })
    .map((f) => f.replaceAll('\\', '/'))
    .filter((f) => f.includes('/') && !f.split('/').includes('node_modules') && NOTICE_FILE.test(basename(f)))
    .filter((f) => statSync(join(directory, f)).isFile())
    .sort(byCodePoint);
  return [...top, ...nested];
}

function normalise(content: string): string {
  return content.replace(/^﻿/, '').replace(/\r\n?/g, '\n').replace(/[ \t]+$/gm, '').trim();
}

function cell(value: string): string {
  return value.replaceAll('|', String.raw`\|`).replace(/\s+/g, ' ').trim();
}

function longestRun(content: string, character: string): number {
  let longest = 0;
  let current = 0;
  for (const c of content) {
    current = c === character ? current + 1 : 0;
    longest = Math.max(longest, current);
  }
  return longest;
}

function addText(texts: Map<string, LicenceText>, title: string, file: string, user: string): void {
  const content = normalise(readFileSync(file, 'utf8'));
  const key = createHash('sha256').update(content).digest('hex');
  const text = texts.get(key) ?? { title, content, users: new Set<string>() };
  text.users.add(user);
  texts.set(key, text);
}

function shippedPackagesOf(packageDirectories: string[]): ShippedPackage[] {
  const packages = new Map<string, ShippedPackage>();
  for (const directory of packageDirectories) {
    if (!existsSync(join(directory, 'package.json'))) {
      throw new Error(`Third-party notices: ${directory} has no package.json to name its licence.`);
    }
    const pkg = describe(directory);
    if (EXCLUDED_SCOPES.some((scope) => pkg.name.startsWith(scope))) continue;
    packages.set(`${pkg.name}@${pkg.version}`, pkg);
  }
  return [...packages.values()].sort((a, b) => byCodePoint(a.name, b.name) || byCodePoint(a.version, b.version));
}

function lacksLicenceText(pkg: ShippedPackage, files: string[], supplement: string | undefined): boolean {
  return supplement === undefined && !files.some((f) => LICENCE_FILE.test(basename(f))) && !LICENCES_NEEDING_NO_TEXT.has(pkg.licence);
}

function addPackageTexts(texts: Map<string, LicenceText>, shipped: ShippedPackage[]): void {
  const missing: string[] = [];
  for (const pkg of shipped) {
    const label = `\`${pkg.name}\` ${pkg.version}`;
    const files = noticeFilesOf(pkg.directory).map((f) => join(pkg.directory, f));
    const supplement = SUPPLEMENTARY_LICENCES[pkg.name];
    if (supplement !== undefined) files.push(join(dirname(fileURLToPath(import.meta.url)), 'licenses', supplement));
    if (lacksLicenceText(pkg, files, supplement)) {
      missing.push(`${pkg.name} ${pkg.version} (${pkg.licence || 'no licence field'})`);
    }
    for (const file of files) {
      const name = file.startsWith(pkg.directory) ? relative(pkg.directory, file) : basename(file);
      addText(texts, `${label}: ${name}`, file, label);
    }
  }
  if (missing.length > 0) {
    throw new Error(
      `Third-party notices: these shipped packages carry no licence file: ${missing.join(', ')}. Give each one a text in scripts/licenses and an entry in SUPPLEMENTARY_LICENCES.`,
    );
  }
}

function addWorkTexts(texts: Map<string, LicenceText>, image: Image, shipped: ShippedPackage[]): string[] {
  const workRows: string[] = [];
  for (const work of image.works) {
    const containers = shipped.filter((p) => p.name === work.inPackage);
    if (containers.length === 0) continue;
    const other = containers.filter((p) => p.version !== work.inPackageVersion).map((p) => p.version);
    if (other.length > 0) {
      throw new Error(
        `Third-party notices: ${work.name} was reviewed inside ${work.inPackage} ${work.inPackageVersion}, but this build ships ${work.inPackage} ${other.join(', ')}. Review what that version carries and update the work in scripts/third-party-notices.ts.`,
      );
    }
    const label = `${work.name} ${work.version}`;
    for (const file of work.licenceFiles) {
      addText(texts, `${label}: ${basename(file)}`, join(containers[0]!.directory, file), label);
    }
    workRows.push(`| ${cell(work.name)} | ${cell(work.version)} | ${cell(work.licence)} | inside \`${work.inPackage}\` | ${cell(work.source)} |`);
  }
  return workRows;
}

function textSections(texts: Map<string, LicenceText>): string[] {
  const lines: string[] = [];
  for (const text of [...texts.values()].sort((a, b) => byCodePoint(a.title, b.title))) {
    const fence = '~'.repeat(Math.max(3, longestRun(text.content, '~') + 1));
    lines.push('', `### ${text.title}`, '', `Applies to: ${[...text.users].sort(byCodePoint).join(', ')}`, '', `${fence}text`, text.content, fence);
  }
  return lines;
}

function renderNotices(image: Image, packageDirectories: string[]): string {
  const shipped = shippedPackagesOf(packageDirectories);

  const texts = new Map<string, LicenceText>();
  addPackageTexts(texts, shipped);
  const workRows = addWorkTexts(texts, image, shipped);

  const lines = [
    `# Third-party notices: ${image.artefact}`,
    '',
    `The build generates this file from the npm packages ${image.artefact} contains. Each package is listed with its licence, and every distinct licence or notice text those packages carry is reproduced once below, with the packages it applies to. Reeve itself is under the MIT licence.`,
    '',
    '## Packages',
    '',
    '| Package | Version | Licence | Source |',
    '| --- | --- | --- | --- |',
    ...shipped.map((p) => `| ${cell(p.name)} | ${cell(p.version)} | ${cell(p.licence)} | ${cell(p.source)} |`),
  ];
  if (workRows.length > 0) {
    lines.push(
      '',
      '## Works carried inside the packages above',
      '',
      'These works are compiled or copied inside a package, where the package list cannot see them.',
      '',
      '| Work | Version | Licence | Shipped | Source |',
      '| --- | --- | --- | --- | --- |',
      ...workRows,
    );
  }
  if (image.alsoShipped.length > 0) {
    lines.push('', '## Also in this image', '', ...image.alsoShipped.map((line) => `- ${line}`));
  }
  lines.push('', '## Licence and notice texts', ...textSections(texts));
  return `${lines.join('\n')}\n`;
}

function main(): void {
  const { positionals, values } = parseArgs({
    allowPositionals: true,
    options: { bundle: { type: 'string' }, 'node-modules': { type: 'string', multiple: true } },
  });
  const [name, output] = positionals;
  const image = name === undefined ? undefined : IMAGES[name];
  if (image === undefined || output === undefined) {
    throw new Error(`usage: third-party-notices.ts <${Object.keys(IMAGES).join('|')}> <output> [--bundle <packages.json>] [--node-modules <dir>]...`);
  }
  const directories = [
    ...(values.bundle === undefined ? [] : (JSON.parse(readFileSync(values.bundle, 'utf8')) as string[]).map((d) => resolve(d))),
    ...(values['node-modules'] ?? []).flatMap((d) => installedPackages(resolve(d))),
  ];
  writeFileSync(output, renderNotices(image, directories));
  console.log(`Wrote ${output} (${directories.length} package directories)`);
}

if (process.argv[1] !== undefined && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  main();
}
