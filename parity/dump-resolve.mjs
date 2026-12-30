import { mkdir, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { ComponentSet, MetadataResolver } from '@salesforce/source-deploy-retrieve';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const pkgPath = path.join(
  __dirname,
  'node_modules',
  '@salesforce',
  'source-deploy-retrieve',
  'package.json'
);
const fixturesDir = path.join(__dirname, 'fixtures');
const snapshotPath = path.join(__dirname, 'snapshots', 'resolve.json');

function compareStrings(a, b) {
  return a < b ? -1 : a > b ? 1 : 0;
}

function toRelPosix(baseDir, filePath) {
  if (!filePath) return null;
  return path.relative(baseDir, filePath).split(path.sep).join('/');
}

function normalizeComponent(comp, baseDir, includeChildren = true) {
  const children = includeChildren
    ? comp
        .getChildren()
        .map((c) => normalizeComponent(c, baseDir, false))
        .sort(compareComponents)
    : [];

  return {
    typeId: comp.type.id,
    typeName: comp.type.name,
    name: comp.name,
    fullName: comp.fullName,
    isAddressable: comp.isAddressable,
    xml: toRelPosix(baseDir, comp.xml),
    content: toRelPosix(baseDir, comp.content),
    parentFullName: comp.parent ? comp.parent.fullName : null,
    walkContent: comp
      .walkContent()
      .map((p) => toRelPosix(baseDir, p))
      .sort(compareStrings),
    children,
  };
}

function compareComponents(a, b) {
  return (
    compareStrings(a.typeId, b.typeId) ||
    compareStrings(a.fullName, b.fullName) ||
    compareStrings(a.xml ?? '', b.xml ?? '')
  );
}

function runCase(name, fixtureName, targetRelPath, inclusiveFilter = undefined, useFsForceIgnore = true) {
  const baseDir = path.join(fixturesDir, fixtureName);
  const targetPath = path.join(baseDir, targetRelPath);
  const resolver = new MetadataResolver(undefined, undefined, useFsForceIgnore);
  const components = resolver
    .getComponentsFromPath(targetPath, inclusiveFilter)
    .map((c) => normalizeComponent(c, baseDir, true))
    .sort(compareComponents);

  return {
    name,
    fixture: fixtureName,
    target: targetRelPath,
    useFsForceIgnore,
    components,
  };
}

const pkg = JSON.parse(await readFile(pkgPath, 'utf8'));

const alphaLabelFilter = new ComponentSet([{ type: 'CustomLabel', fullName: 'Alpha_Banner' }]);

const cases = [
  runCase('resolve-basic-all', 'resolve-basic', '.'),
  runCase('resolve-forceignore-all', 'resolve-forceignore', '.'),
  runCase('single-apex-class', 'resolve-basic', 'force-app/main/default/classes/AccountService.cls'),
  runCase(
    'single-decomposed-field',
    'resolve-basic',
    'force-app/main/default/objects/Invoice__c/fields/Amount__c.field-meta.xml'
  ),
  runCase('single-uibundle-dir', 'resolve-basic', 'force-app/main/default/uiBundles/samplePortal'),
  runCase(
    'single-staticresource-nested-file',
    'resolve-basic',
    'force-app/main/default/staticresources/appAssets/icons/check.svg'
  ),
  {
    ...runCase('filter-custom-label-alpha', 'resolve-basic', '.', alphaLabelFilter),
    filter: [{ type: 'CustomLabel', fullName: 'Alpha_Banner' }],
  },
];

const snapshot = {
  upstreamVersion: pkg.version,
  cases,
};

await mkdir(path.dirname(snapshotPath), { recursive: true });
await writeFile(snapshotPath, `${JSON.stringify(snapshot, null, 2)}\n`, 'utf8');
console.log(
  `Wrote ${path.relative(process.cwd(), snapshotPath)} (SDR ${snapshot.upstreamVersion}: ${cases.length} cases, ` +
    `${cases.map((c) => `${c.name}=${c.components.length}`).join(', ')})`
);
