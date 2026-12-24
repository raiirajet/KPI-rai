const test = require('node:test');
const assert = require('node:assert/strict');
const { CompanyCloudStore } = require('../online-weekplan/functions/company-cloud-store');

// Minimal fake Firestore: doc get/set(merge), collection doc/get/stream,
// runTransaction (immediate), batch.
class FakeDocRef {
  constructor(db, path) { this.db = db; this.path = path; this.id = path.split('/').at(-1); }
  collection(name) { return new FakeCollectionRef(this.db, this.path + '/' + name); }
  async get() {
    const data = this.db.store.get(this.path);
    return { exists: data !== undefined, id: this.id, ref: this, data: () => data };
  }
  async set(data, options = {}) {
    const next = options.merge ? { ...(this.db.store.get(this.path) || {}) } : {};
    Object.assign(next, data);
    this.db.store.set(this.path, next);
  }
}
class FakeCollectionRef {
  constructor(db, path) { this.db = db; this.path = path; }
  doc(id) { return new FakeDocRef(this.db, this.path + '/' + id); }
  async get() {
    const docs = [];
    for (const [path, data] of this.db.store) {
      if (path.split('/').slice(0, -1).join('/') !== this.path) continue;
      const ref = new FakeDocRef(this.db, path);
      docs.push({ id: ref.id, ref, data: () => data });
    }
    return { empty: docs.length === 0, size: docs.length, docs };
  }
  stream() {
    const db = this.db, path = this.path;
    return (async function* () {
      for (const [p, data] of [...db.store]) {
        if (p.split('/').slice(0, -1).join('/') !== path) continue;
        yield { id: p.split('/').at(-1), data: () => data };
      }
    })();
  }
}
class FakeDb {
  constructor() { this.store = new Map(); }
  collection(name) { return new FakeCollectionRef(this, name); }
  seed(path, data) { this.store.set(path, data); return this; }
  async runTransaction(fn) {
    return fn({
      get: ref => ref.get(),
      set: (ref, data, options) => { ref.set(data, options); },
    });
  }
  batch() {
    const writes = [];
    return {
      set: (ref, data, options) => writes.push(() => ref.set(data, options)),
      delete: () => {},
      commit: async () => { for (const w of writes) await w(); },
    };
  }
}

const COMPANY = 'company0000000000001';
const INSTALLATION = 'installation00000001';
const DEVICE = { installationId: 'device-installation-0001', secret: 'x'.repeat(40) };

function setup(user) {
  const db = new FakeDb();
  const { hash } = require('../online-weekplan/functions/company-cloud-store');
  db.seed(`companies/${COMPANY}`, {
    companyCode: 'SC-TEST01', companyName: 'Irajet', isActive: true,
    licenseInstallationId: INSTALLATION, activeDataSet: null, cloudDataEnabled: false,
  });
  db.seed(`licenses/${INSTALLATION}`, {
    status: 'active',
    validUntil: { toDate: () => new Date(Date.now() + 86400000) },
  });
  db.seed(`companies/${COMPANY}/authUsers/1`, {
    sourceUserId: 1, username: 'admin', displayName: 'Irajet', isActive: true,
    credentialVersion: 'legacy', ...user,
  });
  db.seed(`companies/${COMPANY}/devices/${DEVICE.installationId}`, {
    secretHash: hash(DEVICE.secret), isActive: true,
  });
  const claims = { companyId: COMPANY, sourceUserId: 1, role: user.role, credentialVersion: 'legacy' };
  return { db, store: new CompanyCloudStore(db), claims };
}

test('first cloud release: administrator can release empty start, audit written', async () => {
  const { db, store, claims } = setup({ role: 'Administrator', mustChangePassword: false });
  const { dataSetId } = await store.beginImport(claims, DEVICE, { entryCount: 0 });
  const result = await store.completeImport(claims, DEVICE, { dataSetId });
  assert.equal(result.dataSetId, dataSetId);
  const company = db.store.get(`companies/${COMPANY}`);
  assert.equal(company.activeDataSet, dataSetId);
  assert.equal(company.cloudDataEnabled, true);
  assert.equal(company.cloudReleasedByUsername, 'admin');
  assert.ok(company.cloudReleasedAtUtc);
  const audits = [...db.store.entries()].filter(([p]) => p.includes('/cloudAudit/'));
  assert.equal(audits.length, 1);
  assert.equal(audits[0][1].action, 'first_cloud_release');
  assert.equal(audits[0][1].emptyStart, true);
  assert.equal(audits[0][1].byUsername, 'admin');
});

test('first cloud release: non-administrator is blocked', async () => {
  const { store, claims } = setup({ role: 'Planer', mustChangePassword: false });
  await assert.rejects(() => store.beginImport(claims, DEVICE, { entryCount: 0 }),
    /Administrator erforderlich/);
});

test('first cloud release: temporary password must be changed first', async () => {
  const { store, claims } = setup({ role: 'Administrator', mustChangePassword: true, temporaryPasswordExpiresAtUtc: new Date(Date.now() + 86400000).toISOString() });
  await assert.rejects(() => store.beginImport(claims, DEVICE, { entryCount: 0 }),
    /neues Passwort setzen/);
});

test('first cloud release: second release is rejected once data exists', async () => {
  const { store, claims } = setup({ role: 'Administrator', mustChangePassword: false });
  const { dataSetId } = await store.beginImport(claims, DEVICE, { entryCount: 0 });
  await store.completeImport(claims, DEVICE, { dataSetId });
  await assert.rejects(() => store.beginImport(claims, DEVICE, { entryCount: 0 }),
    /bereits gemeinsame Daten/);
});
