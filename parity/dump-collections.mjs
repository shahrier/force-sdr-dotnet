import { mkdir, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { ComponentSet, DestructiveChangesType } from '@salesforce/source-deploy-retrieve';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const pkgPath = path.join(
  __dirname,
  'node_modules',
  '@salesforce',
  'source-deploy-retrieve',
  'package.json'
);
const fixturesDir = path.join(__dirname, 'fixtures');
const snapshotPath = path.join(__dirname, 'snapshots', 'collections.json');

function compareStrings(a, b) {
  return a < b ? -1 : a > b ? 1 : 0;
}

function summarizeMembers(set) {
  return [...set]
    .map((c) => ({
      typeId: c.type.id,
      typeName: c.type.name,
      fullName: c.fullName,
      isSource: Boolean(c.xml || c.content),
    }))
    .sort(
      (a, b) =>
        compareStrings(a.typeId, b.typeId) ||
        compareStrings(a.fullName, b.fullName) ||
        Number(a.isSource) - Number(b.isSource)
    );
}

const pkg = JSON.parse(await readFile(pkgPath, 'utf8'));
const basicDir = path.join(fixturesDir, 'resolve-basic');
const sampleManifest = path.join(fixturesDir, 'manifests', 'sample-package.xml');

// Case 1: full fromSource
const fromSourceBasic = ComponentSet.fromSource(basicDir);
fromSourceBasic.sourceApiVersion = '68.0';

// Case 2: include CustomLabel only (must emit <name>CustomLabel</name>, not CustomLabels)
const fromSourceCustomLabel = ComponentSet.fromSource({
  fsPaths: [basicDir],
  include: new ComponentSet([{ type: 'CustomLabel', fullName: 'Alpha_Banner' }]),
});
fromSourceCustomLabel.sourceApiVersion = '68.0';

// Case 3: include CustomField + wildcard ApexClass:* + decoded Layout name matching %28Active%29
const fromSourceFiltered = ComponentSet.fromSource({
  fsPaths: [basicDir],
  include: new ComponentSet([
    { type: 'CustomField', fullName: 'Invoice__c.Amount__c' },
    { type: 'ApexClass', fullName: '*' },
    { type: 'Layout', fullName: 'Contact-Contact Layout (Active)' },
  ]),
});
fromSourceFiltered.sourceApiVersion = '68.0';

// Case 4: manifest only
const fromManifestOnly = await ComponentSet.fromManifest(sampleManifest);

// Case 5: manifest + resolveSourcePaths
const fromManifestWithSource = await ComponentSet.fromManifest({
  manifestPath: sampleManifest,
  resolveSourcePaths: [basicDir],
});

// Case 6: constructive + destructive Pre & Post
// Note: SDR's add() only populates destructiveComponents for SourceComponent instances.
const { SourceComponent, RegistryAccess } = await import('@salesforce/source-deploy-retrieve');
const reg = new RegistryAccess();
const destructiveWithSources = new ComponentSet([], reg);
destructiveWithSources.sourceApiVersion = '68.0';
destructiveWithSources.add(new SourceComponent({ type: reg.getTypeByName('ApexClass'), name: 'AccountService' }));
destructiveWithSources.add(
  new SourceComponent({ type: reg.getTypeByName('Flow'), name: 'Old_Flow' }),
  DestructiveChangesType.PRE
);
destructiveWithSources.add(
  new SourceComponent({ type: reg.getTypeByName('ApexClass'), name: 'LegacyHelper' }),
  DestructiveChangesType.POST
);

const cases = [
  {
    name: 'from-source-basic',
    sourceApiVersion: fromSourceBasic.sourceApiVersion,
    members: summarizeMembers(fromSourceBasic),
    packageXml: await fromSourceBasic.getPackageXml(4),
  },
  {
    name: 'from-source-include-custom-label',
    sourceApiVersion: fromSourceCustomLabel.sourceApiVersion,
    members: summarizeMembers(fromSourceCustomLabel),
    packageXml: await fromSourceCustomLabel.getPackageXml(4),
  },
  {
    name: 'from-source-include-custom-field-and-wildcard',
    sourceApiVersion: fromSourceFiltered.sourceApiVersion,
    members: summarizeMembers(fromSourceFiltered),
    packageXml: await fromSourceFiltered.getPackageXml(4),
  },
  {
    name: 'from-manifest-only',
    sourceApiVersion: fromManifestOnly.sourceApiVersion,
    members: summarizeMembers(fromManifestOnly),
    packageXml: await fromManifestOnly.getPackageXml(4),
  },
  {
    name: 'from-manifest-with-source',
    sourceApiVersion: fromManifestWithSource.sourceApiVersion,
    members: summarizeMembers(fromManifestWithSource),
    packageXml: await fromManifestWithSource.getPackageXml(4),
  },
  {
    name: 'destructive-changes',
    sourceApiVersion: destructiveWithSources.sourceApiVersion,
    members: summarizeMembers(destructiveWithSources),
    packageXml: await destructiveWithSources.getPackageXml(4),
    destructivePreXml: await destructiveWithSources.getPackageXml(4, DestructiveChangesType.PRE),
    destructivePostXml: await destructiveWithSources.getPackageXml(4, DestructiveChangesType.POST),
  },
];

const snapshot = {
  upstreamVersion: pkg.version,
  cases,
};

await mkdir(path.dirname(snapshotPath), { recursive: true });
await writeFile(snapshotPath, `${JSON.stringify(snapshot, null, 2)}\n`, 'utf8');
console.log(
  `Wrote ${path.relative(process.cwd(), snapshotPath)} (SDR ${snapshot.upstreamVersion}: ${cases.length} cases)`
);
