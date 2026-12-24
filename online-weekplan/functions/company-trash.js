'use strict';
// Pure logic + injectable purge for V15 "Firma löschen mit Papierkorb
// (30 Tage)". No firebase-admin import here: db/auth are passed in, so every
// decision stays unit-testable with a fake db (tests/company-trash.test.cjs).
//
// Lifecycle: the license admin moves a company to the trash
// (license status "trashed", company isActive=false, purgeAfterUtc = +30
// days). Within those 30 days the company can be restored; afterwards (or
// immediately from the trash tab) it is purged for good: company document
// incl. all subcollections, every bound license, login rate-limit records,
// Firebase-Auth users, and the provider audit is anonymized. An anonymous
// tombstone in deletedInstallations/{sha256(installationId)} lets the app
// show "Firma gelöscht" instead of "nicht registriert" after the purge.
const crypto = require('node:crypto');
const passwordReset = require('./password-reset');
const { userCollection } = require('./snapshot-store');

const TRASH_RETENTION_DAYS = 30;
const DAY_MS = 24 * 60 * 60 * 1000;
const MAX_DELETE_REASON_LENGTH = 500;

const TRASHED_MESSAGE =
  'Diese Firma wurde gelöscht und befindet sich im Papierkorb. ' +
  'Sie wird nach 30 Tagen endgültig gelöscht. ' +
  'Bitte den Administrator kontaktieren, wenn dies ein Fehler ist.';
const DELETED_MESSAGE =
  'Diese Firma wurde endgültig gelöscht. ' +
  'Bitte den Administrator kontaktieren, wenn dies ein Fehler ist.';
const PURGED_MESSAGE = DELETED_MESSAGE;
// Shown to the license admin when a normal admin action hits a trashed
// company (HTTP 409); only restore/purge are allowed from the trash.
const TRASHED_ADMIN_MESSAGE =
  'Diese Firma befindet sich im Papierkorb. ' +
  'Nur Wiederherstellen oder endgültiges Löschen ist möglich.';

const RESTORABLE_STATUSES = ['active', 'pending', 'suspended', 'trial'];

function sha256(value) {
  return crypto.createHash('sha256').update(String(value || ''), 'utf8').digest('hex');
}

// Anonymous tombstone key for a purged installation: the raw installationId
// is never stored after the purge.
function deletedInstallationId(installationId) {
  return sha256(String(installationId || '').trim());
}

function companyCodeHash(companyCode) {
  const code = String(companyCode || '').trim().toUpperCase();
  return code ? sha256(code) : null;
}

// Accepts Firestore Timestamp-like values, Dates, ISO strings and epoch ms.
function toDateOrNull(value) {
  if (value === null || value === undefined || value === '') return null;
  if (typeof value.toDate === 'function') {
    const date = value.toDate();
    return date instanceof Date && !Number.isNaN(date.getTime()) ? date : null;
  }
  const date = value instanceof Date ? value : new Date(value);
  return Number.isNaN(date.getTime()) ? null : date;
}

function purgeAfterIso(now = new Date()) {
  const base = toDateOrNull(now) || new Date();
  return new Date(base.getTime() + TRASH_RETENTION_DAYS * DAY_MS).toISOString();
}

// Whole days left until the purge, rounded up so the trash day itself shows
// 30 and the last partial day still shows 1. Never negative; null when the
// purge date is missing/invalid.
function remainingDays(purgeAfter, now = new Date()) {
  const purge = toDateOrNull(purgeAfter);
  const current = toDateOrNull(now);
  if (!purge || !current) return null;
  const diff = purge.getTime() - current.getTime();
  if (diff <= 0) return 0;
  return Math.ceil(diff / DAY_MS);
}

// Works for license and company documents alike: both carry the same trash
// fields (see trashFields).
function isTrashed(data) {
  if (!data || typeof data !== 'object') return false;
  if (String(data.status || '').trim().toLowerCase() === 'trashed') return true;
  return Boolean(toDateOrNull(data.deletedAtUtc) && toDateOrNull(data.purgeAfterUtc));
}

function isPurgeDue(data, now = new Date()) {
  if (!isTrashed(data)) return false;
  const purge = toDateOrNull(data.purgeAfterUtc);
  const current = toDateOrNull(now);
  return Boolean(purge && current && purge.getTime() <= current.getTime());
}

// The admin must type the company name or the company code to confirm.
// Both are compared trimmed and case-insensitively; the name must otherwise
// match exactly. Empty input never matches, not even an empty name/code.
function confirmationMatches(input, companyName, companyCode) {
  const typed = String(input || '').trim().toLowerCase();
  if (!typed) return false;
  const name = String(companyName || '').trim().toLowerCase();
  const code = String(companyCode || '').trim().toLowerCase();
  return (name !== '' && typed === name) || (code !== '' && typed === code);
}

// Fields written to license AND company when trashing. previousStatus is
// only meaningful on the license, but keeping it on both documents makes
// restore robust against a partially written trash state.
function trashFields({ by, reason, now = new Date(), previousStatus } = {}) {
  const at = toDateOrNull(now) || new Date();
  const previous = String(previousStatus || '').trim().toLowerCase();
  const cleanReason = String(reason || '').trim().slice(0, MAX_DELETE_REASON_LENGTH);
  return {
    status: 'trashed',
    statusBeforeTrash: RESTORABLE_STATUSES.includes(previous) ? previous : 'pending',
    deletedAtUtc: at.toISOString(),
    purgeAfterUtc: purgeAfterIso(at),
    deletedBy: String(by || '').trim() || null,
    deleteReason: cleanReason || null
  };
}

// Fields written on restore. Trash fields are cleared with deleteValue
// (pass FieldValue.delete() from firebase-admin; defaults to null so the
// pure logic stays testable). An 'active' status stays 'active' even when
// validUntil has meanwhile expired: licenseStatus derives 'expired' from
// validUntil, exactly as before the trash.
function restoreFields(previousStatus, deleteValue = null) {
  const previous = String(previousStatus || '').trim().toLowerCase();
  return {
    status: RESTORABLE_STATUSES.includes(previous) ? previous : 'pending',
    statusBeforeTrash: deleteValue,
    deletedAtUtc: deleteValue,
    purgeAfterUtc: deleteValue,
    deletedBy: deleteValue,
    deleteReason: deleteValue
  };
}

async function loadUsers(companyRef, companyData) {
  if (!companyRef || !companyData) return [];
  try {
    const snap = await userCollection(companyRef, companyData).get();
    return snap.docs.map(doc => {
      const data = doc.data() || {};
      return { ...data, sourceUserId: Number(data.sourceUserId) || Number(doc.id) };
    });
  } catch {
    return [];
  }
}

// Final, irreversible deletion of one trashed company. db/auth are injected
// (real Firestore/Auth in production, fakes in tests). Idempotent: running
// it again on already deleted data deletes nothing and does not throw.
//
// Order matters for retryability: rate-limit records and Auth users first
// (both are recreated on demand), tombstones before the licenses disappear,
// the company (incl. subcollections) before the licenses so a failure
// leaves a trashed license that retention/manual purge can retry, audit
// anonymization last-but-one and the anonymous purge audit entry only when
// something was actually deleted.
async function purgeCompany(db, auth, {
  companyRef = null,
  companyId = null,
  companyData = null,
  licenseRefs = [],
  installationIds = [],
  users = null,
  by = null,
  now = new Date(),
  fieldDelete = null,
  action = 'company_purged'
} = {}) {
  const at = toDateOrNull(now) || new Date();
  const nowIso = at.toISOString();
  const counts = {
    company: 0, licenses: 0, securityAttempts: 0,
    authUsers: 0, tombstones: 0, auditEntriesAnonymized: 0
  };
  const effectiveCompanyId = String(companyId || companyData?.companyId || '').trim() || null;
  const companyCode = String(companyData?.companyCode || '').trim().toUpperCase();

  // Users must be known before the company document disappears: their
  // usernames key the rate-limit records, their ids key the Auth users.
  const knownUsers = Array.isArray(users) ? users : await loadUsers(companyRef, companyData);

  if (companyCode) {
    for (const user of knownUsers) {
      const username = String(user?.usernameNormalized || user?.username || '').trim().toLowerCase();
      if (!username) continue;
      const ref = db.collection('securityAttempts')
        .doc(passwordReset.securityAttemptId(companyCode, username));
      if ((await ref.get()).exists) {
        await ref.delete();
        counts.securityAttempts++;
      }
    }
  }

  if (auth && effectiveCompanyId) {
    for (const user of knownUsers) {
      const sourceUserId = Number(user?.sourceUserId);
      if (!Number.isInteger(sourceUserId) || sourceUserId < 1) continue;
      try {
        await auth.deleteUser('solutioncompakt-' + effectiveCompanyId + '-' + String(sourceUserId));
        counts.authUsers++;
      } catch {
        // Best effort: the Auth user may never have logged in.
      }
    }
  }

  // Every license bound to this company, plus the explicitly passed ones.
  const licenseRefByKey = new Map();
  const addLicenseRef = ref => {
    if (ref) licenseRefByKey.set(ref.path || ref.id, ref);
  };
  for (const ref of licenseRefs || []) addLicenseRef(ref);
  if (effectiveCompanyId) {
    const bound = await db.collection('licenses')
      .where('companyId', '==', effectiveCompanyId).get();
    for (const doc of bound.docs) addLicenseRef(doc.ref);
  }
  const existingLicenses = [];
  const allInstallationIds = new Set(
    (installationIds || []).map(value => String(value || '').trim()).filter(Boolean));
  if (companyData?.licenseInstallationId)
    allInstallationIds.add(String(companyData.licenseInstallationId).trim());
  for (const ref of licenseRefByKey.values()) {
    if ((await ref.get()).exists) {
      existingLicenses.push(ref);
      if (ref.id) allInstallationIds.add(String(ref.id));
    }
  }

  // Anonymous tombstones so licenseStatus can answer "Firma gelöscht"
  // (status 'deleted') after the license itself is gone.
  for (const installationId of allInstallationIds) {
    if (!installationId) continue;
    const ref = db.collection('deletedInstallations').doc(deletedInstallationId(installationId));
    if (!(await ref.get()).exists) {
      await ref.set({ deletedAtUtc: nowIso });
      counts.tombstones++;
    }
  }

  if (companyRef) {
    const existed = (await companyRef.get()).exists;
    // Also cleans orphaned subcollections when the document itself is gone.
    await db.recursiveDelete(companyRef);
    if (existed) counts.company++;
  }

  for (const ref of existingLicenses) {
    await ref.delete();
    counts.licenses++;
  }

  // Anonymize earlier provider-audit entries (trash/restore) for this
  // company: after the purge no company name, code hash, reason or
  // installation id may remain, only action/by/atUtc/counts.
  const auditDocs = new Map();
  if (effectiveCompanyId) {
    const snap = await db.collection('providerAudit')
      .where('companyId', '==', effectiveCompanyId).get();
    for (const doc of snap.docs) auditDocs.set(doc.id, doc);
  }
  for (const installationId of allInstallationIds) {
    const snap = await db.collection('providerAudit')
      .where('installationId', '==', installationId).get();
    for (const doc of snap.docs) auditDocs.set(doc.id, doc);
  }
  for (const doc of auditDocs.values()) {
    const data = doc.data() || {};
    if (!data.companyName && !data.companyCodeHash && !data.deleteReason &&
        !data.installationId && !data.companyId && !data.contactEmail)
      continue;
    await doc.ref.set({
      companyName: fieldDelete, companyCodeHash: fieldDelete,
      deleteReason: fieldDelete, installationId: fieldDelete,
      companyId: fieldDelete, contactEmail: fieldDelete
    }, { merge: true });
    counts.auditEntriesAnonymized++;
  }

  const total = counts.company + counts.licenses + counts.securityAttempts +
    counts.authUsers + counts.tombstones + counts.auditEntriesAnonymized;
  if (total > 0) {
    await db.collection('providerAudit').doc(crypto.randomUUID()).set({
      action, by: by || null, atUtc: nowIso, counts: { ...counts }
    });
  }
  return counts;
}

// Daily retention sweep: purge every company/license whose 30 trash days
// are over. Errors are isolated per company/license and only counts are
// logged, never contents. Idempotent: already purged entries are skipped.
async function purgeDueTrash(db, auth, {
  now = new Date(), by = 'retention', fieldDelete = null
} = {}) {
  const at = toDateOrNull(now) || new Date();
  const nowIso = at.toISOString();
  const totals = {
    company: 0, licenses: 0, securityAttempts: 0,
    authUsers: 0, tombstones: 0, auditEntriesAnonymized: 0
  };
  let purged = 0;
  let failed = 0;
  // Companies that failed in this sweep: their licenses are not retried in
  // the same run (the next daily run picks them up again).
  const failedCompanyIds = new Set();
  const failedInstallationIds = new Set();
  const merge = counts => {
    for (const key of Object.keys(totals)) totals[key] += counts[key] || 0;
  };

  const companies = await db.collection('companies')
    .where('purgeAfterUtc', '<=', nowIso).get();
  for (const doc of companies.docs) {
    try {
      const data = doc.data() || {};
      if (!isPurgeDue(data, at)) continue;
      merge(await purgeCompany(db, auth, {
        companyRef: doc.ref, companyId: doc.id, companyData: data,
        installationIds: data.licenseInstallationId ? [data.licenseInstallationId] : [],
        by, now: at, fieldDelete
      }));
      purged++;
    } catch (error) {
      failed++;
      failedCompanyIds.add(doc.id);
      const installationId = String((doc.data() || {}).licenseInstallationId || '').trim();
      if (installationId) failedInstallationIds.add(installationId);
      console.error('Trash retention: purging a company failed', error?.code || error?.name || 'error');
    }
  }

  // Licenses whose company is already gone (or never existed) still have to
  // be purged once due; licenses deleted above are skipped on re-read.
  const licenses = await db.collection('licenses')
    .where('purgeAfterUtc', '<=', nowIso).get();
  for (const doc of licenses.docs) {
    try {
      const snap = await doc.ref.get();
      if (!snap.exists) continue;
      const data = snap.data() || {};
      if (!isPurgeDue(data, at)) continue;
      if (failedInstallationIds.has(doc.id) ||
          (data.companyId && failedCompanyIds.has(String(data.companyId).trim())))
        continue;
      let companyRef = null;
      let companyId = String(data.companyId || '').trim() || null;
      let companyData = null;
      if (companyId && /^[A-Za-z0-9_-]{16,100}$/.test(companyId)) {
        const ref = db.collection('companies').doc(companyId);
        const companySnap = await ref.get();
        companyData = companySnap.exists ? companySnap.data() : null;
        companyRef = ref;
      } else {
        const bound = await db.collection('companies')
          .where('licenseInstallationId', '==', doc.id).get();
        if (!bound.empty) {
          companyRef = bound.docs[0].ref;
          companyId = bound.docs[0].id;
          companyData = bound.docs[0].data();
        }
      }
      // A due license must never take a company with it that is not itself
      // in the trash (inconsistent state): purge the license only.
      if (companyData && !isTrashed(companyData)) {
        companyRef = null;
        companyData = null;
      }
      merge(await purgeCompany(db, auth, {
        companyRef, companyId, companyData,
        licenseRefs: [doc.ref], installationIds: [doc.id],
        by, now: at, fieldDelete
      }));
      purged++;
    } catch (error) {
      failed++;
      console.error('Trash retention: purging a license failed', error?.code || error?.name || 'error');
    }
  }

  return { purged, failed, counts: totals };
}

module.exports = {
  TRASH_RETENTION_DAYS,
  MAX_DELETE_REASON_LENGTH,
  TRASHED_MESSAGE,
  DELETED_MESSAGE,
  PURGED_MESSAGE,
  TRASHED_ADMIN_MESSAGE,
  sha256,
  deletedInstallationId,
  companyCodeHash,
  toDateOrNull,
  purgeAfterIso,
  remainingDays,
  isTrashed,
  isPurgeDue,
  confirmationMatches,
  trashFields,
  restoreFields,
  purgeCompany,
  purgeDueTrash
};
