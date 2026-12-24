'use strict';
// Pure logic for V14 "Anmeldedaten wiederherstellen": temporary passwords,
// credential hashing/verification, public user projection, sync merge
// protection and login rate limiting. No Firestore/Auth access here so every
// decision stays unit-testable (tests/password-reset.test.cjs).
const crypto = require('node:crypto');

const TEMPORARY_PASSWORD_TTL_DAYS = 7;
const RATE_LIMIT_MAX_FAILURES = 10;
const RATE_LIMIT_WINDOW_MS = 15 * 60 * 1000;
const RATE_LIMIT_LOCK_MS = 15 * 60 * 1000;
const PBKDF2_ITERATIONS = 150000;

const TEMPORARY_PASSWORD_EXPIRED_MESSAGE =
  'Das temporäre Passwort ist abgelaufen. Bitte den Administrator um eine neue Zurücksetzung bitten.';
const RECOVERY_CODE_GONE_MESSAGE =
  'Recovery-Codes werden aus Sicherheitsgründen nicht mehr angezeigt. Bitte in der Lizenzverwaltung ein temporäres Passwort erzeugen.';
const PASSWORD_POLICY_MESSAGE =
  'Passwort benötigt mindestens 10 Zeichen, Groß- und Kleinbuchstaben sowie eine Zahl.';

function sha256(value) {
  return crypto.createHash('sha256').update(String(value || ''), 'utf8').digest('hex');
}

// Unambiguous alphabet: no 0/O, 1/I/L lookalikes, so a temporary password can
// be read aloud / typed from paper without confusion.
const TEMP_ALPHABET = 'ABCDEFGHJKMNPQRSTUVWXYZ23456789';

function randomGroup(length, randomInt) {
  let group = '';
  for (let i = 0; i < length; i++) group += TEMP_ALPHABET[randomInt(TEMP_ALPHABET.length)];
  return group;
}

// Format Temp-XXXX-XXXX-99. "Temp" supplies upper+lower case, the trailing
// two digits plus the groups satisfy the password policy (>=10 chars).
function generateTemporaryPassword(randomInt = crypto.randomInt) {
  const digits = String(randomInt(100)).padStart(2, '0');
  return `Temp-${randomGroup(4, randomInt)}-${randomGroup(4, randomInt)}-${digits}`;
}

function passwordPolicyError(password) {
  const p = password;
  if (typeof p !== 'string' || p.length < 10 || p.length > 256 ||
      !/\p{Lu}/u.test(p) || !/\p{Ll}/u.test(p) || !/\p{Nd}/u.test(p))
    return PASSWORD_POLICY_MESSAGE;
  return null;
}

function credentialVersionFor(passwordHash, passwordSalt) {
  return sha256(passwordHash + ':' + passwordSalt);
}

function hashPassword(password, randomBytes = crypto.randomBytes) {
  const salt = randomBytes(16);
  const passwordSalt = salt.toString('base64');
  const passwordHash = crypto.pbkdf2Sync(password, salt, PBKDF2_ITERATIONS, 32, 'sha256').toString('base64');
  return { passwordHash, passwordSalt, credentialVersion: credentialVersionFor(passwordHash, passwordSalt) };
}

function verifyPassword(password, passwordHash, passwordSalt) {
  if (typeof password !== 'string' || !password || !passwordHash || !passwordSalt) return false;
  let expected, salt;
  try {
    expected = Buffer.from(String(passwordHash), 'base64');
    salt = Buffer.from(String(passwordSalt), 'base64');
  } catch {
    return false;
  }
  if (expected.length < 16 || expected.length > 64 || salt.length < 8 || salt.length > 64) return false;
  const actual = crypto.pbkdf2Sync(password, salt, PBKDF2_ITERATIONS, expected.length, 'sha256');
  return crypto.timingSafeEqual(expected, actual);
}

// Accepts Firestore Timestamp-like values, Dates and ISO strings.
function toIsoOrNull(value) {
  if (!value) return null;
  if (typeof value.toDate === 'function') {
    const date = value.toDate();
    return date instanceof Date && !Number.isNaN(date.getTime()) ? date.toISOString() : null;
  }
  const date = value instanceof Date ? value : new Date(value);
  return Number.isNaN(date.getTime()) ? null : date.toISOString();
}

// Validates an optional ISO date coming from a client payload.
// Returns { valid, value } where value is a normalized ISO string or null.
function normalizeIsoInput(value) {
  if (value === undefined || value === null || value === '') return { valid: true, value: null };
  if (typeof value !== 'string') return { valid: false, value: null };
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return { valid: false, value: null };
  return { valid: true, value: date.toISOString() };
}

function temporaryPasswordExpiresAt(now = new Date()) {
  return new Date(now.getTime() + TEMPORARY_PASSWORD_TTL_DAYS * 24 * 60 * 60 * 1000).toISOString();
}

function isTemporaryPasswordExpired(user, now = new Date()) {
  if (!user || user.mustChangePassword !== true) return false;
  const expires = toIsoOrNull(user.temporaryPasswordExpiresAtUtc);
  // A forced change without a (valid) expiry is treated as expired: the
  // temporary credential must never become a permanent one by accident.
  if (!expires) return true;
  return new Date(expires).getTime() <= now.getTime();
}

// Projection for the admin user list. Never exposes hashes, salts or
// credential versions.
function publicUser(user) {
  const u = user || {};
  return {
    sourceUserId: u.sourceUserId,
    username: u.username || '',
    displayName: u.displayName || u.username || '',
    role: u.role || '',
    isActive: u.isActive === true,
    lastLoginAtUtc: toIsoOrNull(u.lastLoginAtUtc),
    mustChangePassword: u.mustChangePassword === true,
    temporaryPasswordExpiresAtUtc: toIsoOrNull(u.temporaryPasswordExpiresAtUtc)
  };
}

function newerIso(a, b) {
  const left = toIsoOrNull(a), right = toIsoOrNull(b);
  if (!left) return right;
  if (!right) return left;
  return left >= right ? left : right;
}

// Merge protection for syncOnlineAccess: a desktop sync carrying stale local
// credentials must not undo a server-side password reset/change. Existing
// credentials win when a temporary password is pending and the incoming hash
// differs, or when the existing passwordChangedAtUtc is newer than the
// incoming one. All other fields synchronize normally; lastLoginAtUtc never
// moves backwards.
function mergeSyncUser(existing, incoming) {
  const merged = { ...incoming };
  merged.lastLoginAtUtc = newerIso(existing?.lastLoginAtUtc, incoming.lastLoginAtUtc);
  if (!existing) {
    merged.passwordResetAtUtc = incoming.passwordResetAtUtc ?? null;
    merged.passwordResetBy = incoming.passwordResetBy ?? null;
    return merged;
  }
  if (merged.passwordResetAtUtc === undefined) merged.passwordResetAtUtc = existing.passwordResetAtUtc ?? null;
  if (merged.passwordResetBy === undefined) merged.passwordResetBy = existing.passwordResetBy ?? null;
  const existingChanged = toIsoOrNull(existing.passwordChangedAtUtc);
  const incomingChanged = toIsoOrNull(incoming.passwordChangedAtUtc);
  const preserveCredentials =
    (existing.mustChangePassword === true && incoming.passwordHash !== existing.passwordHash) ||
    (existingChanged !== null && (incomingChanged === null || existingChanged > incomingChanged));
  if (preserveCredentials) {
    merged.passwordHash = existing.passwordHash;
    merged.passwordSalt = existing.passwordSalt;
    merged.credentialVersion = existing.credentialVersion || credentialVersionFor(existing.passwordHash, existing.passwordSalt);
    merged.mustChangePassword = existing.mustChangePassword === true;
    merged.temporaryPasswordExpiresAtUtc = toIsoOrNull(existing.temporaryPasswordExpiresAtUtc);
    merged.passwordChangedAtUtc = existingChanged;
    merged.passwordResetAtUtc = existing.passwordResetAtUtc ?? null;
    merged.passwordResetBy = existing.passwordResetBy ?? null;
  }
  return merged;
}

// --- Rate limiting (login + changeTemporaryPassword) -----------------------
// Record shape stored in securityAttempts/{sha256}: { failureCount,
// windowStartedAtUtc, lockedUntilUtc, updatedAtUtc } (ISO strings or null).
function securityAttemptId(companyCode, username) {
  const code = String(companyCode || '').trim().toUpperCase();
  const name = String(username || '').trim().toLowerCase();
  return sha256(code + '\n' + name);
}

function isRateLimited(record, nowMs = Date.now()) {
  const lockedUntil = toIsoOrNull(record?.lockedUntilUtc);
  return lockedUntil !== null && new Date(lockedUntil).getTime() > nowMs;
}

function rateLimitRetryAfterMs(record, nowMs = Date.now()) {
  const lockedUntil = toIsoOrNull(record?.lockedUntilUtc);
  if (!lockedUntil) return 0;
  return Math.max(0, new Date(lockedUntil).getTime() - nowMs);
}

// Returns the next record after one more failed attempt. Failures inside a
// 15-minute window accumulate; the 10th locks for 15 minutes. Attempts made
// while locked do not extend the lock. After lock/window expiry counting
// starts over.
function recordFailure(record, nowMs = Date.now()) {
  const nowIso = new Date(nowMs).toISOString();
  if (isRateLimited(record, nowMs)) return { ...record, updatedAtUtc: nowIso };
  const windowStarted = toIsoOrNull(record?.windowStartedAtUtc);
  const windowActive = windowStarted !== null &&
    nowMs - new Date(windowStarted).getTime() < RATE_LIMIT_WINDOW_MS &&
    !isRateLimited(record, nowMs) &&
    !(toIsoOrNull(record?.lockedUntilUtc) && new Date(record.lockedUntilUtc).getTime() <= nowMs);
  const failureCount = windowActive ? (Number(record.failureCount) || 0) + 1 : 1;
  return {
    failureCount,
    windowStartedAtUtc: windowActive ? windowStarted : nowIso,
    lockedUntilUtc: failureCount >= RATE_LIMIT_MAX_FAILURES
      ? new Date(nowMs + RATE_LIMIT_LOCK_MS).toISOString()
      : null,
    updatedAtUtc: nowIso
  };
}

function clearedRateLimit(nowMs = Date.now()) {
  return {
    failureCount: 0,
    windowStartedAtUtc: null,
    lockedUntilUtc: null,
    updatedAtUtc: new Date(nowMs).toISOString()
  };
}

function recoveryCodeHash(recoveryCode) {
  return sha256(String(recoveryCode || '').trim().toUpperCase());
}

module.exports = {
  TEMPORARY_PASSWORD_TTL_DAYS,
  RATE_LIMIT_MAX_FAILURES,
  RATE_LIMIT_WINDOW_MS,
  RATE_LIMIT_LOCK_MS,
  PBKDF2_ITERATIONS,
  TEMPORARY_PASSWORD_EXPIRED_MESSAGE,
  RECOVERY_CODE_GONE_MESSAGE,
  PASSWORD_POLICY_MESSAGE,
  sha256,
  generateTemporaryPassword,
  passwordPolicyError,
  credentialVersionFor,
  hashPassword,
  verifyPassword,
  toIsoOrNull,
  normalizeIsoInput,
  temporaryPasswordExpiresAt,
  isTemporaryPasswordExpired,
  publicUser,
  mergeSyncUser,
  securityAttemptId,
  isRateLimited,
  rateLimitRetryAfterMs,
  recordFailure,
  clearedRateLimit,
  recoveryCodeHash
};
