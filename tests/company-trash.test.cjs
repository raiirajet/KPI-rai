const test = require('node:test');
const assert = require('node:assert/strict');
const trash = require('../online-weekplan/functions/company-trash');
const passwordReset = require('../online-weekplan/functions/password-reset');

// --- Minimal fake Firestore/Auth -------------------------------------------
// Supports exactly what company-trash.js uses: collection().doc(),
// collection().where(field, '=='|'<=', value).get(), doc get/set(merge)/
// delete, recursiveDelete(ref) and auth.deleteUser(uid).
const DELETE = { __fieldDelete: true };

class FakeDocRef {
  constructor(db, path) { this.db = db; this.path = path; this.id = path.split('/').at(-1); }
  collection(name) { return new FakeCollectionRef(this.db, this.path + '/' + name); }
  async get() {
    const data = this.db.store.get(this.path);
    return { exists: data !== undefined, id: this.id, ref: this, data: () => data };
  }
  async set(data, options = {}) {
    const next = options.merge ? { ...(this.db.store.get(this.path) || {}) } : {};
    for (const [key, value] of Object.entries(data)) {
      if (value === DELETE) delete next[key];
      else next[key] = value;
    }
    this.db.store.set(this.path, next);
  }
  async delete() { this.db.store.delete(this.path); }
}
class FakeQuery {
  constructor(db, collectionPath, filters = []) {
    this.db = db; this.collectionPath = collectionPath; this.filters = filters;
  }
  where(field, op, value) {
    return new FakeQuery(this.db, this.collectionPath, [...this.filters, { field, op, value }]);
  }
  async get() {
    const docs = [];
    for (const [path, data] of this.db.store) {
      const parent = path.split('/').slice(0, -1).join('/');
      if (parent !== this.collectionPath) continue;
      const matches = this.filters.every(({ field, op, value }) => {
        if (!(field in data) || data[field] === null || data[field] === undefined) return false;
        if (op === '==') return data[field] === value;
        if (op === '<=') return data[field] <= value;
        throw new Error('unsupported op ' + op);
      });
      if (matches) {
        const ref = new FakeDocRef(this.db, path);
        docs.push({ id: ref.id, ref, data: () => data });
      }
    }
    return { empty: docs.length === 0, size: docs.length, docs };
  }
}
class FakeCollectionRef extends FakeQuery {
  constructor(db, path) { super(db, path); this.path = path; }
  doc(id) { return new FakeDocRef(this.db, this.path + '/' + id); }
}
class FakeDb {
  constructor() { this.store = new Map(); }
  collection(name) { return new FakeCollectionRef(this, name); }
  async recursiveDelete(ref) {
    for (const path of [...this.store.keys()])
      if (path === ref.path || path.startsWith(ref.path + '/')) this.store.delete(path);
  }
  seed(path, data) { this.store.set(path, data); return this; }
  paths() { return [...this.store.keys()].sort(); }
}
class FakeAuth {
  constructor(uids = []) { this.uids = new Set(uids); }
  async deleteUser(uid) {
    if (!this.uids.delete(uid)) throw Object.assign(new Error('not found'), { code: 'auth/user-not-found' });
  }
}

const NOW = new Date('2026-12-24T09:00:00.000Z');
const COMPANY_ID = 'company-000000000001';
const INSTALLATION_ID = 'installation-0000000001';

// A trashed company with users, subcollections, a second bound license,
// rate-limit records and provider-audit entries carrying personal data.
function seedTrashed(db, { purgeAfterUtc = trash.purgeAfterIso(NOW) } = {}) {
  const fields = {
    status: 'trashed', statusBeforeTrash: 'active',
    deletedAtUtc: NOW.toISOString(), purgeAfterUtc,
    deletedBy: 'irajet.ramadani@gmail.com', deleteReason: 'Kunde gekündigt'
  };
  db.seed(`companies/${COMPANY_ID}`, {
    companyId: COMPANY_ID, companyCode: 'ACME-1', companyName: 'Acme GmbH',
    isActive: false, licenseInstallationId: INSTALLATION_ID,
    activeUserVersion: 'v1', ...fields
  });
  db.seed(`companies/${COMPANY_ID}/authUserSets/v1/users/1`,
    { sourceUserId: 1, username: 'max', usernameNormalized: 'max', isActive: true });
  db.seed(`companies/${COMPANY_ID}/authUserSets/v1/users/2`,
    { sourceUserId: 2, username: 'anna', usernameNormalized: 'anna', isActive: true });
  db.seed(`companies/${COMPANY_ID}/dataSets/ds1/records/Employee_1`, { kind: 'Employee' });
  db.seed(`companies/${COMPANY_ID}/weekPlans/2026-W52`, { weekId: '2026-W52' });
  db.seed(`companies/${COMPANY_ID}/passwordAudit/a1`, { action: 'admin_password_reset' });
  db.seed(`licenses/${INSTALLATION_ID}`, {
    installationId: INSTALLATION_ID, companyId: COMPANY_ID, companyCode: 'ACME-1',
    companyName: 'Acme GmbH', contactEmail: 'chef@acme.example', ...fields
  });
  db.seed('licenses/installation-0000000002', {
    installationId: 'installation-0000000002', companyId: COMPANY_ID,
    companyName: 'Acme GmbH', status: 'pending'
  });
  db.seed(`securityAttempts/${passwordReset.securityAttemptId('ACME-1', 'max')}`,
    { failureCount: 3 });
  db.seed('providerAudit/audit-trash', {
    action: 'company_trashed', by: 'irajet.ramadani@gmail.com', atUtc: NOW.toISOString(),
    companyId: COMPANY_ID, companyName: 'Acme GmbH',
    companyCodeHash: trash.companyCodeHash('ACME-1'),
    installationId: INSTALLATION_ID, deleteReason: 'Kunde gekündigt',
    contactEmail: 'chef@acme.example', purgeAfterUtc
  });
  return fields;
}

// --- Pure logic -------------------------------------------------------------

test('trash retention is 30 days', () => {
  assert.equal(trash.TRASH_RETENTION_DAYS, 30);
  assert.equal(trash.purgeAfterIso(NOW), '2027-01-23T09:00:00.000Z');
  assert.equal(trash.purgeAfterIso(NOW.toISOString()), '2027-01-23T09:00:00.000Z');
});

test('remainingDays rounds up, hits 0 at the purge moment, never negative', () => {
  const purge = trash.purgeAfterIso(NOW);
  assert.equal(trash.remainingDays(purge, NOW), 30);
  assert.equal(trash.remainingDays(purge, new Date(NOW.getTime() + 3600000)), 30);
  assert.equal(trash.remainingDays(purge, new Date(NOW.getTime() + 86400000)), 29);
  assert.equal(trash.remainingDays(purge, new Date(purge)), 0);
  assert.equal(trash.remainingDays(purge, new Date(new Date(purge).getTime() + 86400000)), 0);
  assert.equal(trash.remainingDays(null, NOW), null);
  assert.equal(trash.remainingDays('kein-datum', NOW), null);
});

test('isTrashed / isPurgeDue incl. exact due boundary', () => {
  const fields = trash.trashFields({ by: 'admin', reason: 'x', now: NOW, previousStatus: 'active' });
  assert.ok(trash.isTrashed(fields));
  assert.ok(!trash.isTrashed({ status: 'active' }));
  assert.ok(!trash.isTrashed(null));
  assert.ok(!trash.isTrashed({ deletedAtUtc: NOW.toISOString() }));
  const purge = new Date(fields.purgeAfterUtc);
  assert.ok(!trash.isPurgeDue(fields, new Date(purge.getTime() - 1)));
  assert.ok(trash.isPurgeDue(fields, purge));
  assert.ok(trash.isPurgeDue(fields, new Date(purge.getTime() + 1)));
  assert.ok(!trash.isPurgeDue({ status: 'active', purgeAfterUtc: fields.purgeAfterUtc },
    new Date(purge.getTime() + 1)));
});

test('confirmationMatches: name or code, trimmed, case-insensitive, never empty', () => {
  assert.ok(trash.confirmationMatches('Acme GmbH', 'Acme GmbH', 'ACME-1'));
  assert.ok(trash.confirmationMatches('  acme gmbh ', 'Acme GmbH', 'ACME-1'));
  assert.ok(trash.confirmationMatches('acme-1', 'Acme GmbH', 'ACME-1'));
  assert.ok(trash.confirmationMatches(' ACME-1 ', 'Acme GmbH', 'ACME-1'));
  assert.ok(!trash.confirmationMatches('Acme', 'Acme GmbH', 'ACME-1'));
  assert.ok(!trash.confirmationMatches('Acme  GmbH', 'Acme GmbH', 'ACME-1'));
  assert.ok(!trash.confirmationMatches('', 'Acme GmbH', 'ACME-1'));
  assert.ok(!trash.confirmationMatches('   ', '', ''));
  assert.ok(!trash.confirmationMatches(null, 'Acme GmbH', 'ACME-1'));
  assert.ok(trash.confirmationMatches('ACME-1', '', 'ACME-1'));
});

test('trashFields / restoreFields roundtrip', () => {
  const fields = trash.trashFields({
    by: 'irajet.ramadani@gmail.com', reason: '  doppelt angelegt  ',
    now: NOW, previousStatus: 'suspended'
  });
  assert.deepEqual(fields, {
    status: 'trashed', statusBeforeTrash: 'suspended',
    deletedAtUtc: NOW.toISOString(), purgeAfterUtc: '2027-01-23T09:00:00.000Z',
    deletedBy: 'irajet.ramadani@gmail.com', deleteReason: 'doppelt angelegt'
  });
  // Unknown/absent previous status falls back to pending, reason is capped.
  const fallback = trash.trashFields({ by: '', reason: 'x'.repeat(900), now: NOW });
  assert.equal(fallback.statusBeforeTrash, 'pending');
  assert.equal(fallback.deleteReason.length, 500);
  assert.equal(fallback.deletedBy, null);

  assert.deepEqual(trash.restoreFields('active', DELETE), {
    status: 'active', statusBeforeTrash: DELETE, deletedAtUtc: DELETE,
    purgeAfterUtc: DELETE, deletedBy: DELETE, deleteReason: DELETE
  });
  assert.equal(trash.restoreFields('trashed').status, 'pending');
  assert.equal(trash.restoreFields(null).status, 'pending');
  assert.equal(trash.restoreFields('trial').status, 'trial');
  // A restored document is no longer trashed (delete sentinel applied).
  const restored = { ...fields, ...trash.restoreFields(fields.statusBeforeTrash, DELETE) };
  for (const key of Object.keys(restored)) if (restored[key] === DELETE) delete restored[key];
  assert.ok(!trash.isTrashed(restored));
});

test('German messages name trash, 30 days and the administrator', () => {
  assert.match(trash.TRASHED_MESSAGE, /Papierkorb/);
  assert.match(trash.TRASHED_MESSAGE, /30 Tagen endgültig gelöscht/);
  assert.match(trash.TRASHED_MESSAGE, /Administrator kontaktieren/);
  assert.match(trash.DELETED_MESSAGE, /endgültig gelöscht/);
  assert.equal(trash.PURGED_MESSAGE, trash.DELETED_MESSAGE);
});

test('isTrashed blocks normal access decisions (license + company)', () => {
  // Mirrors the server checks: activeCompany/authorize require status
  // 'active' and isActive !== false, admin actions answer 409 when trashed.
  const license = { status: 'trashed', validUntil: { toDate: () => new Date('2030-01-01') } };
  const company = { isActive: false, status: 'trashed' };
  assert.ok(trash.isTrashed(license) && license.status !== 'active');
  assert.ok(trash.isTrashed(company) && company.isActive === false);
  assert.match(trash.TRASHED_ADMIN_MESSAGE, /Papierkorb/);
});

// --- purgeCompany with fake db ----------------------------------------------

test('purgeCompany deletes company, licenses, attempts, auth users; audit anonymous', async () => {
  const db = new FakeDb();
  seedTrashed(db);
  db.seed('licenses/other-installation-001', { companyId: 'other-company-00001', status: 'active' });
  db.seed('companies/other-company-00001', { companyCode: 'OTHER-1', isActive: true });
  const auth = new FakeAuth([
    `solutioncompakt-${COMPANY_ID}-1`, `solutioncompakt-${COMPANY_ID}-2`,
    'solutioncompakt-other-company-00001-1'
  ]);

  const counts = await trash.purgeCompany(db, auth, {
    companyRef: db.collection('companies').doc(COMPANY_ID),
    companyId: COMPANY_ID,
    companyData: (await db.collection('companies').doc(COMPANY_ID).get()).data(),
    licenseRefs: [db.collection('licenses').doc(INSTALLATION_ID)],
    installationIds: [INSTALLATION_ID],
    by: 'irajet.ramadani@gmail.com', now: NOW, fieldDelete: DELETE
  });

  assert.deepEqual(counts, {
    company: 1, licenses: 2, securityAttempts: 1,
    authUsers: 2, tombstones: 2, auditEntriesAnonymized: 1
  });
  const remaining = db.paths();
  assert.ok(!remaining.some(p => p.startsWith(`companies/${COMPANY_ID}`)), remaining.join(','));
  assert.ok(!remaining.includes(`licenses/${INSTALLATION_ID}`));
  assert.ok(!remaining.includes('licenses/installation-0000000002'));
  assert.ok(!remaining.some(p => p.startsWith('securityAttempts/')));
  // Other company/license untouched.
  assert.ok(remaining.includes('companies/other-company-00001'));
  assert.ok(remaining.includes('licenses/other-installation-001'));
  assert.deepEqual([...auth.uids], ['solutioncompakt-other-company-00001-1']);
  // Anonymous tombstones keyed by hash, no raw installation id stored.
  const tombstone = db.store.get(`deletedInstallations/${trash.deletedInstallationId(INSTALLATION_ID)}`);
  assert.deepEqual(tombstone, { deletedAtUtc: NOW.toISOString() });
  // Provider audit: no company name, code, reason or customer e-mail left.
  const auditJson = JSON.stringify(
    [...db.store].filter(([p]) => p.startsWith('providerAudit/')).map(([, v]) => v));
  for (const secret of ['Acme', 'ACME-1', 'chef@acme.example', 'gekündigt', INSTALLATION_ID, COMPANY_ID])
    assert.ok(!auditJson.includes(secret), `audit still contains ${secret}: ${auditJson}`);
  const purgeAudit = [...db.store.values()].find(v => v.action === 'company_purged');
  assert.equal(purgeAudit.by, 'irajet.ramadani@gmail.com');
  assert.equal(purgeAudit.atUtc, NOW.toISOString());
  assert.equal(purgeAudit.counts.company, 1);
});

test('purgeCompany is idempotent: second run deletes nothing, no error', async () => {
  const db = new FakeDb();
  seedTrashed(db);
  const auth = new FakeAuth([`solutioncompakt-${COMPANY_ID}-1`]);
  const options = () => ({
    companyRef: db.collection('companies').doc(COMPANY_ID),
    companyId: COMPANY_ID,
    companyData: { companyId: COMPANY_ID, companyCode: 'ACME-1', licenseInstallationId: INSTALLATION_ID, activeUserVersion: 'v1' },
    licenseRefs: [db.collection('licenses').doc(INSTALLATION_ID)],
    installationIds: [INSTALLATION_ID],
    users: [{ sourceUserId: 1, usernameNormalized: 'max' }],
    by: 'retention', now: NOW, fieldDelete: DELETE
  });
  const first = await trash.purgeCompany(db, auth, options());
  assert.ok(first.company === 1 && first.licenses === 2);
  const auditCount = db.paths().filter(p => p.startsWith('providerAudit/')).length;
  const second = await trash.purgeCompany(db, auth, options());
  assert.deepEqual(second, {
    company: 0, licenses: 0, securityAttempts: 0,
    authUsers: 0, tombstones: 0, auditEntriesAnonymized: 0
  });
  assert.equal(db.paths().filter(p => p.startsWith('providerAudit/')).length, auditCount);
});

test('purgeCompany without company (license-only trash) still purges + tombstone', async () => {
  const db = new FakeDb();
  db.seed(`licenses/${INSTALLATION_ID}`, {
    companyName: 'Nur Lizenz AG', contactEmail: 'a@b.example',
    status: 'trashed', purgeAfterUtc: NOW.toISOString()
  });
  db.seed('providerAudit/audit-trash', {
    action: 'company_trashed', companyId: null, companyName: 'Nur Lizenz AG',
    installationId: INSTALLATION_ID, atUtc: NOW.toISOString()
  });
  const counts = await trash.purgeCompany(db, null, {
    licenseRefs: [db.collection('licenses').doc(INSTALLATION_ID)],
    installationIds: [INSTALLATION_ID], by: 'admin', now: NOW, fieldDelete: DELETE
  });
  assert.equal(counts.company, 0);
  assert.equal(counts.licenses, 1);
  assert.equal(counts.tombstones, 1);
  assert.equal(counts.auditEntriesAnonymized, 1);
  assert.ok(!JSON.stringify([...db.store.values()]).includes('Nur Lizenz'));
});

// --- purgeDueTrash (retention sweep) -----------------------------------------

test('purgeDueTrash purges only due entries and isolates failures', async () => {
  const db = new FakeDb();
  seedTrashed(db, { purgeAfterUtc: '2026-12-24T08:00:00.000Z' }); // due
  // Not yet due: must survive.
  db.seed('companies/company-000000000002', {
    companyCode: 'LATER-1', isActive: false, status: 'trashed',
    deletedAtUtc: NOW.toISOString(), purgeAfterUtc: '2027-01-23T09:00:00.000Z',
    licenseInstallationId: 'installation-0000000003'
  });
  db.seed('licenses/installation-0000000003', {
    companyId: 'company-000000000002', status: 'trashed',
    purgeAfterUtc: '2027-01-23T09:00:00.000Z'
  });
  // Due license without company.
  db.seed('licenses/installation-0000000004', {
    status: 'trashed', purgeAfterUtc: '2026-12-01T00:00:00.000Z'
  });
  // Active company/license without trash fields: untouched.
  db.seed('companies/company-000000000005', { companyCode: 'OK-1', isActive: true });
  db.seed('licenses/installation-0000000005', { companyId: 'company-000000000005', status: 'active' });

  const auth = new FakeAuth([`solutioncompakt-${COMPANY_ID}-1`, `solutioncompakt-${COMPANY_ID}-2`]);
  const result = await trash.purgeDueTrash(db, auth, { now: NOW, fieldDelete: DELETE });
  assert.equal(result.failed, 0);
  assert.equal(result.purged, 2); // due company + due license-only
  assert.equal(result.counts.company, 1);
  assert.equal(result.counts.licenses, 3);
  const remaining = db.paths();
  assert.ok(remaining.includes('companies/company-000000000002'));
  assert.ok(remaining.includes('licenses/installation-0000000003'));
  assert.ok(remaining.includes('companies/company-000000000005'));
  assert.ok(!remaining.some(p => p.startsWith(`companies/${COMPANY_ID}`)));
  assert.ok(!remaining.includes('licenses/installation-0000000004'));
  // Second sweep is a no-op.
  const again = await trash.purgeDueTrash(db, auth, { now: NOW, fieldDelete: DELETE });
  assert.deepEqual(again, {
    purged: 0, failed: 0,
    counts: { company: 0, licenses: 0, securityAttempts: 0, authUsers: 0, tombstones: 0, auditEntriesAnonymized: 0 }
  });
});

test('purgeDueTrash keeps going when one company fails', async () => {
  const db = new FakeDb();
  seedTrashed(db, { purgeAfterUtc: '2026-12-01T00:00:00.000Z' });
  db.seed('licenses/installation-0000000004', {
    status: 'trashed', purgeAfterUtc: '2026-12-01T00:00:00.000Z'
  });
  const broken = {
    collection: name => db.collection(name),
    recursiveDelete: async () => { throw new Error('boom'); }
  };
  const result = await trash.purgeDueTrash(broken, new FakeAuth(), { now: NOW, fieldDelete: DELETE });
  assert.equal(result.failed, 1);
  assert.equal(result.purged, 1); // the license-only entry still purged
  assert.ok(!db.paths().includes('licenses/installation-0000000004'));
});
