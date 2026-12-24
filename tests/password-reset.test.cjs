const test = require('node:test');
const assert = require('node:assert/strict');
const pr = require('../online-weekplan/functions/password-reset');

test('temporary password format, policy and unambiguous alphabet', () => {
  for (let i = 0; i < 200; i++) {
    const password = pr.generateTemporaryPassword();
    assert.match(password, /^Temp-[ABCDEFGHJKMNPQRSTUVWXYZ23456789]{4}-[ABCDEFGHJKMNPQRSTUVWXYZ23456789]{4}-\d{2}$/);
    assert.equal(pr.passwordPolicyError(password), null);
    assert.ok(!/[0O1ILl]/.test(password.split('-').slice(1, 3).join('')), password);
  }
});

test('temporary passwords are random (no repeats in a sample)', () => {
  const seen = new Set(Array.from({ length: 500 }, () => pr.generateTemporaryPassword()));
  assert.equal(seen.size, 500);
});

test('password policy requires length, upper, lower and digit', () => {
  assert.ok(pr.passwordPolicyError('Short1A'));
  assert.ok(pr.passwordPolicyError('alllowercase1'));
  assert.ok(pr.passwordPolicyError('ALLUPPERCASE1'));
  assert.ok(pr.passwordPolicyError('NoDigitsHere'));
  assert.ok(pr.passwordPolicyError(''));
  assert.ok(pr.passwordPolicyError(null));
  assert.equal(pr.passwordPolicyError('ValidPass1'), null);
});

test('hash/verify roundtrip; wrong password and tampered hash fail', () => {
  const { passwordHash, passwordSalt, credentialVersion } = pr.hashPassword('Temp-ABCD-EFGH-42');
  assert.equal(Buffer.from(passwordHash, 'base64').length, 32);
  assert.equal(Buffer.from(passwordSalt, 'base64').length, 16);
  assert.equal(credentialVersion, pr.credentialVersionFor(passwordHash, passwordSalt));
  assert.ok(pr.verifyPassword('Temp-ABCD-EFGH-42', passwordHash, passwordSalt));
  assert.ok(!pr.verifyPassword('Temp-ABCD-EFGH-43', passwordHash, passwordSalt));
  assert.ok(!pr.verifyPassword('', passwordHash, passwordSalt));
  const tampered = Buffer.from(passwordHash, 'base64');
  tampered[0] ^= 1;
  assert.ok(!pr.verifyPassword('Temp-ABCD-EFGH-42', tampered.toString('base64'), passwordSalt));
  assert.ok(!pr.verifyPassword('Temp-ABCD-EFGH-42', 'not-base64!!', passwordSalt));
  assert.ok(!pr.verifyPassword('Temp-ABCD-EFGH-42', null, null));
  // Same password, different salt -> different hash and credential version.
  const again = pr.hashPassword('Temp-ABCD-EFGH-42');
  assert.notEqual(again.passwordHash, passwordHash);
  assert.notEqual(again.credentialVersion, credentialVersion);
});

test('publicUser exposes exactly the admin fields and no secrets', () => {
  const user = pr.publicUser({
    sourceUserId: 7, username: 'max', displayName: 'Max Muster', role: 'Planer',
    isActive: true, passwordHash: 'SECRET-HASH', passwordSalt: 'SECRET-SALT',
    credentialVersion: 'SECRET-VERSION', passwordResetBy: 'owner@example.com',
    mustChangePassword: true, temporaryPasswordExpiresAtUtc: '2026-12-31T00:00:00.000Z',
    lastLoginAtUtc: '2026-12-20T10:00:00.000Z', synchronizedAt: {}
  });
  assert.deepEqual(Object.keys(user).sort(), [
    'displayName', 'isActive', 'lastLoginAtUtc', 'mustChangePassword',
    'role', 'sourceUserId', 'temporaryPasswordExpiresAtUtc', 'username'
  ]);
  assert.ok(!JSON.stringify(user).includes('SECRET'));
  assert.equal(user.mustChangePassword, true);
  assert.equal(user.lastLoginAtUtc, '2026-12-20T10:00:00.000Z');
  const empty = pr.publicUser({});
  assert.equal(empty.isActive, false);
  assert.equal(empty.mustChangePassword, false);
  assert.equal(empty.lastLoginAtUtc, null);
});

test('temporary password expiry: only when mustChangePassword, boundary counts as expired', () => {
  const now = new Date('2026-12-24T12:00:00.000Z');
  assert.equal(pr.temporaryPasswordExpiresAt(now), '2026-12-31T12:00:00.000Z');
  assert.ok(!pr.isTemporaryPasswordExpired({ mustChangePassword: false, temporaryPasswordExpiresAtUtc: '2026-01-01T00:00:00.000Z' }, now));
  assert.ok(!pr.isTemporaryPasswordExpired({ mustChangePassword: true, temporaryPasswordExpiresAtUtc: '2026-12-24T12:00:01.000Z' }, now));
  assert.ok(pr.isTemporaryPasswordExpired({ mustChangePassword: true, temporaryPasswordExpiresAtUtc: '2026-12-24T12:00:00.000Z' }, now));
  assert.ok(pr.isTemporaryPasswordExpired({ mustChangePassword: true, temporaryPasswordExpiresAtUtc: null }, now));
  assert.ok(pr.isTemporaryPasswordExpired({ mustChangePassword: true }, now));
});

test('merge protection: pending temporary password survives stale local sync', () => {
  const existing = {
    sourceUserId: 1, username: 'max', passwordHash: 'temp-hash', passwordSalt: 'temp-salt',
    credentialVersion: 'temp-version', mustChangePassword: true,
    temporaryPasswordExpiresAtUtc: '2026-12-31T00:00:00.000Z',
    passwordChangedAtUtc: '2026-12-24T00:00:00.000Z',
    passwordResetAtUtc: '2026-12-24T00:00:00.000Z', passwordResetBy: 'owner@example.com',
    lastLoginAtUtc: '2026-12-23T00:00:00.000Z'
  };
  const incoming = {
    sourceUserId: 1, username: 'max-neu', displayName: 'Max Neu', role: 'Administrator',
    isActive: true, passwordHash: 'old-local-hash', passwordSalt: 'old-local-salt',
    credentialVersion: 'old-local-version', mustChangePassword: false,
    temporaryPasswordExpiresAtUtc: null, passwordChangedAtUtc: null,
    lastLoginAtUtc: '2026-12-20T00:00:00.000Z'
  };
  const merged = pr.mergeSyncUser(existing, incoming);
  // Credentials + flag + expiry preserved...
  assert.equal(merged.passwordHash, 'temp-hash');
  assert.equal(merged.passwordSalt, 'temp-salt');
  assert.equal(merged.credentialVersion, 'temp-version');
  assert.equal(merged.mustChangePassword, true);
  assert.equal(merged.temporaryPasswordExpiresAtUtc, '2026-12-31T00:00:00.000Z');
  assert.equal(merged.passwordChangedAtUtc, '2026-12-24T00:00:00.000Z');
  assert.equal(merged.passwordResetBy, 'owner@example.com');
  // ...while other fields synchronize normally and lastLogin never regresses.
  assert.equal(merged.username, 'max-neu');
  assert.equal(merged.role, 'Administrator');
  assert.equal(merged.lastLoginAtUtc, '2026-12-23T00:00:00.000Z');
});

test('merge protection: newer existing passwordChangedAtUtc wins even without flag', () => {
  const existing = {
    passwordHash: 'server-hash', passwordSalt: 'server-salt', credentialVersion: 'server-version',
    mustChangePassword: false, temporaryPasswordExpiresAtUtc: null,
    passwordChangedAtUtc: '2026-12-24T00:00:00.000Z', lastLoginAtUtc: null
  };
  const stale = {
    passwordHash: 'local-hash', passwordSalt: 'local-salt', credentialVersion: 'local-version',
    mustChangePassword: false, temporaryPasswordExpiresAtUtc: null,
    passwordChangedAtUtc: '2026-12-01T00:00:00.000Z', lastLoginAtUtc: '2026-12-24T01:00:00.000Z'
  };
  const merged = pr.mergeSyncUser(existing, stale);
  assert.equal(merged.passwordHash, 'server-hash');
  assert.equal(merged.lastLoginAtUtc, '2026-12-24T01:00:00.000Z');
});

test('merge: genuinely newer local password change is accepted', () => {
  const existing = {
    passwordHash: 'temp-hash', passwordSalt: 'temp-salt', credentialVersion: 'temp-version',
    mustChangePassword: true, temporaryPasswordExpiresAtUtc: '2026-12-31T00:00:00.000Z',
    passwordChangedAtUtc: '2026-12-24T00:00:00.000Z',
    passwordResetAtUtc: '2026-12-24T00:00:00.000Z', passwordResetBy: 'owner@example.com',
    lastLoginAtUtc: null
  };
  const incoming = {
    passwordHash: 'new-hash', passwordSalt: 'new-salt', credentialVersion: 'new-version',
    mustChangePassword: false, temporaryPasswordExpiresAtUtc: null,
    passwordChangedAtUtc: '2026-12-25T00:00:00.000Z', lastLoginAtUtc: null
  };
  // Pending flag + different hash still protects the reset until the change
  // happens through the server flow.
  assert.equal(pr.mergeSyncUser(existing, incoming).passwordHash, 'temp-hash');
  // Without a pending flag, the newer local change wins.
  const noFlag = { ...existing, mustChangePassword: false, temporaryPasswordExpiresAtUtc: null };
  const merged = pr.mergeSyncUser(noFlag, incoming);
  assert.equal(merged.passwordHash, 'new-hash');
  assert.equal(merged.mustChangePassword, false);
  assert.equal(merged.passwordChangedAtUtc, '2026-12-25T00:00:00.000Z');
  assert.equal(merged.passwordResetBy, 'owner@example.com');
});

test('merge: new user gets defaults; unchanged credentials sync through', () => {
  const incoming = {
    passwordHash: 'h', passwordSalt: 's', credentialVersion: 'v',
    mustChangePassword: false, temporaryPasswordExpiresAtUtc: null,
    passwordChangedAtUtc: null, lastLoginAtUtc: null
  };
  const created = pr.mergeSyncUser(null, incoming);
  assert.equal(created.passwordHash, 'h');
  assert.equal(created.passwordResetAtUtc, null);
  assert.equal(created.passwordResetBy, null);
  const same = pr.mergeSyncUser({ ...incoming, lastLoginAtUtc: '2026-12-24T00:00:00.000Z' }, incoming);
  assert.equal(same.passwordHash, 'h');
  assert.equal(same.lastLoginAtUtc, '2026-12-24T00:00:00.000Z');
});

test('normalizeIsoInput validates client dates', () => {
  assert.deepEqual(pr.normalizeIsoInput(undefined), { valid: true, value: null });
  assert.deepEqual(pr.normalizeIsoInput(null), { valid: true, value: null });
  assert.deepEqual(pr.normalizeIsoInput('2026-12-24T12:00:00Z'), { valid: true, value: '2026-12-24T12:00:00.000Z' });
  assert.equal(pr.normalizeIsoInput('kein-datum').valid, false);
  assert.equal(pr.normalizeIsoInput(12345).valid, false);
  assert.equal(pr.normalizeIsoInput({}).valid, false);
});

test('rate limit: 10 failures in 15 minutes lock for 15 minutes', () => {
  const t0 = Date.UTC(2026, 11, 24, 12, 0, 0);
  let record = null;
  for (let i = 1; i <= 9; i++) {
    record = pr.recordFailure(record, t0 + i * 1000);
    assert.equal(record.failureCount, i);
    assert.ok(!pr.isRateLimited(record, t0 + i * 1000));
  }
  record = pr.recordFailure(record, t0 + 10000);
  assert.equal(record.failureCount, 10);
  assert.ok(pr.isRateLimited(record, t0 + 10000));
  assert.ok(pr.isRateLimited(record, t0 + 10000 + 14 * 60 * 1000));
  assert.ok(!pr.isRateLimited(record, t0 + 10000 + 15 * 60 * 1000));
  assert.equal(pr.rateLimitRetryAfterMs(record, t0 + 10000), 15 * 60 * 1000);
  // Failures while locked do not extend the lock.
  const during = pr.recordFailure(record, t0 + 5 * 60 * 1000);
  assert.equal(during.lockedUntilUtc, record.lockedUntilUtc);
  assert.equal(during.failureCount, 10);
  // After the lock expires, counting starts over.
  const after = pr.recordFailure(record, t0 + 10000 + 15 * 60 * 1000);
  assert.equal(after.failureCount, 1);
  assert.equal(after.lockedUntilUtc, null);
});

test('rate limit: failures older than the window do not accumulate; success clears', () => {
  const t0 = Date.UTC(2026, 11, 24, 12, 0, 0);
  let record = null;
  for (let i = 0; i < 9; i++) record = pr.recordFailure(record, t0 + i * 1000);
  const later = pr.recordFailure(record, t0 + 16 * 60 * 1000);
  assert.equal(later.failureCount, 1);
  assert.ok(!pr.isRateLimited(later, t0 + 16 * 60 * 1000));
  const cleared = pr.clearedRateLimit(t0);
  assert.equal(cleared.failureCount, 0);
  assert.ok(!pr.isRateLimited(cleared, t0));
  assert.ok(!pr.isRateLimited(null, t0));
});

test('securityAttemptId is a stable sha256 per company+username', () => {
  const id = pr.securityAttemptId('SC-TEST', 'Max');
  assert.match(id, /^[a-f0-9]{64}$/);
  assert.equal(id, pr.securityAttemptId(' sc-test ', ' max '));
  assert.notEqual(id, pr.securityAttemptId('SC-TEST', 'moritz'));
  assert.notEqual(id, pr.securityAttemptId('SC-OTHER', 'max'));
  assert.ok(!id.includes('max'));
});

test('recovery code is only ever hashed', () => {
  const hash = pr.recoveryCodeHash('abcde-12345-fghij-67890-klmno-pqrst');
  assert.match(hash, /^[a-f0-9]{64}$/);
  assert.equal(hash, pr.recoveryCodeHash('ABCDE-12345-FGHIJ-67890-KLMNO-PQRST'));
  assert.ok(!hash.includes('ABCDE'));
});
