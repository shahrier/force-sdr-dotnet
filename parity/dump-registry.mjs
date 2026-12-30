import { mkdir, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { RegistryAccess, standardValueSet } from '@salesforce/source-deploy-retrieve';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const pkgPath = path.join(
  __dirname,
  'node_modules',
  '@salesforce',
  'source-deploy-retrieve',
  'package.json'
);
const snapshotPath = path.join(__dirname, 'snapshots', 'registry.json');

function sortRecord(record) {
  if (!record) return null;
  const out = {};
  for (const key of Object.keys(record).sort(compareStrings)) {
    out[key] = record[key];
  }
  return out;
}

function normalizeType(t) {
  if (!t) return null;
  return {
    id: t.id,
    name: t.name,
    directoryName: t.directoryName,
    inFolder: t.inFolder ?? null,
    suffix: t.suffix ?? null,
    metaFileSuffix: t.metaFileSuffix ?? null,
    strictDirectoryName: t.strictDirectoryName ?? null,
    versionSeparator: t.versionSeparator ?? null,
    ignoreParsedFullName: t.ignoreParsedFullName ?? null,
    folderContentType: t.folderContentType ?? null,
    folderType: t.folderType ?? null,
    ignoreParentName: t.ignoreParentName ?? null,
    xmlElementName: t.xmlElementName ?? null,
    legacySuffix: t.legacySuffix ?? null,
    uniqueIdElement: t.uniqueIdElement ?? null,
    isAddressable: t.isAddressable ?? null,
    unaddressableWithoutParent: t.unaddressableWithoutParent ?? null,
    excludeFromManifest: t.excludeFromManifest ?? null,
    supportsWildcardAndName: t.supportsWildcardAndName ?? null,
    supportsPartialDelete: t.supportsPartialDelete ?? null,
    enrichment: t.enrichment
      ? {
          targetType: t.enrichment.targetType,
          targetDirectory: t.enrichment.targetDirectory,
          directory: t.enrichment.directory,
        }
      : null,
    aliasFor: t.aliasFor ?? null,
    strategies: t.strategies
      ? {
          adapter: t.strategies.adapter,
          transformer: t.strategies.transformer ?? null,
          decomposition: t.strategies.decomposition ?? null,
          recomposition: t.strategies.recomposition ?? null,
          transport: t.strategies.transport ?? null,
        }
      : null,
    childTypeIds: t.children?.types ? Object.keys(t.children.types).sort(compareStrings) : [],
  };
}

function compareStrings(a, b) {
  return a < b ? -1 : a > b ? 1 : 0;
}

const pkg = JSON.parse(await readFile(pkgPath, 'utf8'));
const registryAccess = new RegistryAccess();
const rawRegistry = registryAccess.getRegistry();

const typesMap = {};
const nameInputs = new Set();

for (const [id, t] of Object.entries(rawRegistry.types)) {
  typesMap[id] = normalizeType(t);
  nameInputs.add(id);
  nameInputs.add(t.name);
  if (t.children?.types) {
    for (const [cid, ct] of Object.entries(t.children.types)) {
      typesMap[cid] = normalizeType(ct);
      nameInputs.add(cid);
      nameInputs.add(ct.name);
    }
  }
}

for (const extra of [
  'apexclass',
  'APEXCLASS',
  '  ApexClass  ',
  'CustomField',
  'CUSTOMFIELD',
  '  customfield  ',
  'emailtemplatefolder',
  'EmailTemplateFolder',
  'EmailFolder',
  'CustomObject',
  'customobject.pilotaigenerateddescriptionenrichment',
  'NonExistentType',
  '',
  '   ',
]) {
  nameInputs.add(extra);
}

const byName = [];
for (const input of [...nameInputs].sort(compareStrings)) {
  try {
    const resolved = registryAccess.getTypeByName(input);
    byName.push({
      input,
      found: true,
      errorName: null,
      typeId: resolved.id,
    });
  } catch (err) {
    byName.push({
      input,
      found: false,
      errorName: err?.name ?? 'Error',
      typeId: null,
    });
  }
}

const suffixInputs = new Set(Object.keys(rawRegistry.suffixes));
for (const extra of [
  'field',
  'validationRule',
  'workflowAlert',
  'labels',
  'CLS',
  'Cls',
  'object-meta.xml',
  'doesnotexist',
  '',
]) {
  suffixInputs.add(extra);
}

const bySuffix = [];
for (const input of [...suffixInputs].sort(compareStrings)) {
  const resolved = registryAccess.getTypeBySuffix(input);
  bySuffix.push({
    input,
    typeId: resolved?.id ?? null,
  });
}

const parentInputs = new Set(Object.keys(rawRegistry.childTypes));
for (const extra of [
  'CustomField',
  'CUSTOMFIELD',
  '  CustomField  ',
  'apexclass',
  'customobject',
  'nope',
  '',
]) {
  parentInputs.add(extra);
}

const parentTypes = [];
for (const input of [...parentInputs].sort(compareStrings)) {
  const resolved = registryAccess.getParentType(input);
  parentTypes.push({
    input,
    typeId: resolved?.id ?? null,
  });
}

const strictFolderTypes = registryAccess.getStrictFolderTypes().map((t) => t.id).sort(compareStrings);
const folderContentTypes = registryAccess.getFolderContentTypes().map((t) => t.id).sort(compareStrings);
const aliasTypes = registryAccess.getAliasTypes().map((t) => t.id).sort(compareStrings);
const enrichmentTypes = registryAccess.getEnrichmentTypes().map((t) => t.id).sort(compareStrings);

const enrichmentLookups = [
  { targetDirectory: 'objects', directory: 'aiGeneratedDescriptions' },
  { targetDirectory: 'OBJECTS', directory: 'aiGeneratedDescriptions' },
  { targetDirectory: 'objects', directory: 'missing' },
  { targetDirectory: 'classes', directory: 'aiGeneratedDescriptions' },
].map(({ targetDirectory, directory }) => ({
  targetDirectory,
  directory,
  typeId: registryAccess.getEnrichmentType(targetDirectory, directory)?.id ?? null,
}));

const findTypeCases = [
  { name: 'byDirectoryObjects', typeId: registryAccess.findType((t) => t.directoryName === 'objects')?.id ?? null },
  { name: 'byDirectoryEmailAliasRedirect', typeId: registryAccess.findType((t) => t.directoryName === 'email')?.id ?? null },
  { name: 'byAliasForEmailFolder', typeId: registryAccess.findType((t) => t.aliasFor === 'emailfolder')?.id ?? null },
  { name: 'bySuffixCls', typeId: registryAccess.findType((t) => t.suffix === 'cls')?.id ?? null },
  { name: 'noMatch', typeId: registryAccess.findType((t) => t.name === 'NoSuchType')?.id ?? null },
];

const snapshot = {
  upstreamVersion: pkg.version,
  counts: {
    types: Object.keys(rawRegistry.types).length,
    suffixes: Object.keys(rawRegistry.suffixes).length,
    strictDirectoryNames: Object.keys(rawRegistry.strictDirectoryNames).length,
    childTypes: Object.keys(rawRegistry.childTypes).length,
    strictFolderTypes: strictFolderTypes.length,
    folderContentTypes: folderContentTypes.length,
    aliasTypes: aliasTypes.length,
    enrichmentTypes: enrichmentTypes.length,
    standardValueSets: standardValueSet.fullnames.length,
  },
  strictFolderTypes,
  folderContentTypes,
  aliasTypes,
  enrichmentTypes,
  enrichmentLookups,
  findTypeCases,
  standardValueSets: [...standardValueSet.fullnames],
  strictDirectoryNames: sortRecord(rawRegistry.strictDirectoryNames),
  types: sortRecord(typesMap),
  byName,
  bySuffix,
  parentTypes,
};

await mkdir(path.dirname(snapshotPath), { recursive: true });
await writeFile(snapshotPath, `${JSON.stringify(snapshot, null, 2)}\n`, 'utf8');
console.log(
  `Wrote ${path.relative(process.cwd(), snapshotPath)} (SDR ${snapshot.upstreamVersion}: ` +
    `${Object.keys(typesMap).length} types, ${byName.length} byName, ${bySuffix.length} bySuffix, ${parentTypes.length} parentTypes)`
);
