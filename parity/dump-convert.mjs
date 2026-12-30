import crypto from 'node:crypto';
import fs from 'node:fs';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { ComponentSet, MetadataConverter } from '@salesforce/source-deploy-retrieve';

const requireFromSdr = createRequire(import.meta.resolve('@salesforce/source-deploy-retrieve'));
const JSZip = requireFromSdr('jszip');

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const pkgPath = path.join(
  __dirname,
  'node_modules',
  '@salesforce',
  'source-deploy-retrieve',
  'package.json'
);
const basicDir = path.join(__dirname, 'fixtures', 'resolve-basic');
const snapshotPath = path.join(__dirname, 'snapshots', 'convert.json');

function compareStrings(a, b) {
  return a < b ? -1 : a > b ? 1 : 0;
}

function sha256(buf) {
  return crypto.createHash('sha256').update(buf).digest('hex');
}

function isTextExt(filePath) {
  return /\.(cls|trigger|js|html|css|svg|json|cmp|email|md|txt)$/i.test(filePath);
}

function isXmlExt(filePath) {
  return /\.(xml|object|labels|flow|permissionset|queue|approvalProcess|layout|messageChannel|workflow|sharingRules|assignmentRules|matchingRule)$/i.test(filePath);
}

async function describeZip(zipBuffer) {
  const zip = await JSZip.loadAsync(zipBuffer);
  const entries = [];
  for (const name of Object.keys(zip.files).sort(compareStrings)) {
    const obj = zip.files[name];
    if (obj.dir) continue;
    const buf = await obj.async('nodebuffer');
    if (name.endsWith('.resource') && buf.length >= 2 && buf[0] === 0x50 && buf[1] === 0x4b) {
      const innerZip = await JSZip.loadAsync(buf);
      const innerZipEntries = [];
      for (const innerName of Object.keys(innerZip.files).sort(compareStrings)) {
        const innerObj = innerZip.files[innerName];
        if (innerObj.dir) continue;
        const innerBuf = await innerObj.async('nodebuffer');
        innerZipEntries.push({
          path: innerName,
          sha256: sha256(innerBuf),
        });
      }
      entries.push({ path: name, kind: 'zip', sha256: null, content: null, innerZipEntries });
    } else if (isXmlExt(name)) {
      entries.push({ path: name, kind: 'xml', sha256: null, content: buf.toString('utf8'), innerZipEntries: [] });
    } else if (isTextExt(name)) {
      entries.push({ path: name, kind: 'text', sha256: sha256(buf), content: null, innerZipEntries: [] });
    } else {
      entries.push({ path: name, kind: 'binary', sha256: sha256(buf), content: null, innerZipEntries: [] });
    }
  }
  return entries;
}

function describeDirectory(rootDir) {
  const entries = [];
  function walk(dir) {
    for (const name of fs.readdirSync(dir).sort(compareStrings)) {
      const full = path.join(dir, name);
      const st = fs.statSync(full);
      if (st.isDirectory()) {
        walk(full);
      } else {
        const rel = path.relative(rootDir, full).split(path.sep).join('/');
        const buf = fs.readFileSync(full);
        if (isXmlExt(rel)) {
          entries.push({ path: rel, kind: 'xml', sha256: null, content: buf.toString('utf8'), innerZipEntries: [] });
        } else {
          entries.push({ path: rel, kind: 'binary', sha256: sha256(buf), content: null, innerZipEntries: [] });
        }
      }
    }
  }
  walk(rootDir);
  return entries.sort((a, b) => compareStrings(a.path, b.path));
}

const pkg = JSON.parse(await readFile(pkgPath, 'utf8'));
const converter = new MetadataConverter();

// Case 1: full source -> MDAPI zip
const basicSet = ComponentSet.fromSource(basicDir);
basicSet.sourceApiVersion = '68.0';
const basicZip = await converter.convert(basicSet, 'metadata', { type: 'zip' });

// Case 2: CustomLabel slice -> MDAPI zip
const labelSet = ComponentSet.fromSource({
  fsPaths: [basicDir],
  include: new ComponentSet([{ type: 'CustomLabel', fullName: 'Alpha_Banner' }]),
});
labelSet.sourceApiVersion = '68.0';
const labelZip = await converter.convert(labelSet, 'metadata', { type: 'zip' });

// Case 3: CustomField slice -> MDAPI zip (recomposed parent objects)
const fieldSet = ComponentSet.fromSource({
  fsPaths: [basicDir],
  include: new ComponentSet([
    { type: 'CustomField', fullName: 'Invoice__c.Amount__c' },
    { type: 'CustomField', fullName: 'Account.External_Ref__c' },
  ]),
});
fieldSet.sourceApiVersion = '68.0';
const fieldZip = await converter.convert(fieldSet, 'metadata', { type: 'zip' });

// Case 4: MDAPI dir -> Source dir round-trip
const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), 'sdr-convert-parity-'));
let roundtripEntries = [];
try {
  const mdapiOut = path.join(tmpDir, 'mdapi');
  const srcOut = path.join(tmpDir, 'source');
  fs.mkdirSync(path.join(srcOut, 'force-app'), { recursive: true });
  fs.writeFileSync(
    path.join(srcOut, 'sfdx-project.json'),
    JSON.stringify({
      packageDirectories: [{ path: 'force-app', default: true }],
      sourceApiVersion: '68.0',
    })
  );
  await converter.convert(basicSet, 'metadata', {
    type: 'directory',
    outputDirectory: mdapiOut,
    genUniqueDir: false,
  });
  const mdapiSet = ComponentSet.fromSource(mdapiOut);
  await converter.convert(mdapiSet, 'source', {
    type: 'directory',
    outputDirectory: srcOut,
    genUniqueDir: false,
  });
  fs.rmSync(path.join(srcOut, 'sfdx-project.json'), { force: true });
  roundtripEntries = describeDirectory(srcOut);
} finally {
  fs.rmSync(tmpDir, { recursive: true, force: true });
}

const snapshot = {
  upstreamVersion: pkg.version,
  cases: [
    {
      name: 'source-to-mdapi-zip-basic',
      format: 'metadata',
      entries: await describeZip(basicZip.zipBuffer),
    },
    {
      name: 'source-to-mdapi-custom-label-slice',
      format: 'metadata',
      entries: await describeZip(labelZip.zipBuffer),
    },
    {
      name: 'source-to-mdapi-field-slice',
      format: 'metadata',
      entries: await describeZip(fieldZip.zipBuffer),
    },
    {
      name: 'mdapi-to-source-roundtrip',
      format: 'source',
      entries: roundtripEntries,
    },
  ],
};

await mkdir(path.dirname(snapshotPath), { recursive: true });
await writeFile(snapshotPath, `${JSON.stringify(snapshot, null, 2)}\n`, 'utf8');
console.log(
  `Wrote ${path.relative(process.cwd(), snapshotPath)} (SDR ${snapshot.upstreamVersion}: ` +
    snapshot.cases.map((c) => `${c.name}=${c.entries.length}`).join(', ') +
    ')'
);
