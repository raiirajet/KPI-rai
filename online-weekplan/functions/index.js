const { onRequest } = require("firebase-functions/v2/https");
const { initializeApp } = require("firebase-admin/app");
const { getAuth } = require("firebase-admin/auth");
const { getFirestore, FieldValue, Timestamp } = require("firebase-admin/firestore");
const crypto = require("crypto");
const { userCollection } = require("./snapshot-store");
const passwordReset = require("./password-reset");
const companyTrash = require("./company-trash");

initializeApp();
const db = getFirestore();
const OWNER_EMAIL = "irajet.ramadani@gmail.com";

function cors(res) {
  res.set("Access-Control-Allow-Origin", "*");
  res.set("Access-Control-Allow-Headers", "Content-Type, Authorization");
  res.set("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
}

function fail(res, status, message) {
  res.status(status).json({ error: message });
}

function failWithCode(res, status, message, code) {
  res.status(status).json({ error: message, code });
}

function sha256(value) {
  return crypto.createHash("sha256").update(String(value || ""), "utf8").digest("hex");
}

function validInstallationId(value) {
  return /^[A-Za-z0-9_-]{20,100}$/.test(String(value || ""));
}

function validSecret(value) {
  return /^[A-Za-z0-9_-]{30,120}$/.test(String(value || ""));
}

function toIso(value) {
  if (!value) return null;
  if (typeof value.toDate === "function") return value.toDate().toISOString();
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? null : date.toISOString();
}

async function requireOwner(req, res) {
  const authHeader = String(req.headers.authorization || "");
  if (!authHeader.startsWith("Bearer ")) {
    fail(res, 401, "Authentifizierung erforderlich.");
    return null;
  }
  try {
    const claims = await getAuth().verifyIdToken(authHeader.slice("Bearer ".length), true);
    const email = String(claims.email || "").trim().toLowerCase();
    if (email !== OWNER_EMAIL || claims.email_verified !== true) {
      fail(res, 403, "Keine Berechtigung für die Lizenzverwaltung.");
      return null;
    }
    return claims;
  } catch {
    fail(res, 401, "Anmeldung ist ungültig oder abgelaufen.");
    return null;
  }
}

// --- V14: temporary passwords, rate limiting, credential changes ----------

function securityAttemptRef(companyCode, username) {
  return db.collection("securityAttempts").doc(passwordReset.securityAttemptId(companyCode, username));
}

async function isLoginRateLimited(companyCode, username) {
  try {
    const snap = await securityAttemptRef(companyCode, username).get();
    return snap.exists && passwordReset.isRateLimited(snap.data());
  } catch (error) {
    console.error(error);
    return false;
  }
}

async function noteLoginFailure(companyCode, username) {
  try {
    const ref = securityAttemptRef(companyCode, username);
    await db.runTransaction(async transaction => {
      const snap = await transaction.get(ref);
      transaction.set(ref, passwordReset.recordFailure(snap.exists ? snap.data() : null));
    });
  } catch (error) {
    console.error(error);
  }
}

async function clearLoginFailures(companyCode, username) {
  try {
    await securityAttemptRef(companyCode, username).delete();
  } catch (error) {
    console.error(error);
  }
}

function rateLimitResponse(res) {
  return failWithCode(res, 429, "Zu viele Fehlversuche. Bitte in 15 Minuten erneut versuchen.", "rate_limited");
}

async function revokeUserTokens(companyId, sourceUserId) {
  try {
    await getAuth().revokeRefreshTokens("solutioncompakt-" + companyId + "-" + String(sourceUserId));
  } catch {
    // Best effort: the new credentialVersion already invalidates old tokens
    // on every server-side authorization check.
  }
}

async function findCompanyByCode(companyCode) {
  const snap = await db.collection("companies").where("companyCode", "==", companyCode).limit(1).get();
  if (snap.empty) return null;
  return { companyRef: snap.docs[0].ref, companyId: snap.docs[0].id, companyData: snap.docs[0].data() };
}

// Company for a license installation: licenses/{id}.companyId first, then
// the licenseInstallationId binding on the company document as fallback.
async function findCompanyForInstallation(installationId) {
  const licenseSnap = await db.collection("licenses").doc(installationId).get();
  const license = licenseSnap.exists ? licenseSnap.data() : null;
  const companyId = String(license?.companyId || "").trim();
  if (/^[A-Za-z0-9_-]{16,100}$/.test(companyId)) {
    const companyRef = db.collection("companies").doc(companyId);
    const companySnap = await companyRef.get();
    if (companySnap.exists)
      return { companyRef, companyId, companyData: companySnap.data(), license };
  }
  const bound = await db.collection("companies")
    .where("licenseInstallationId", "==", installationId).limit(1).get();
  if (!bound.empty)
    return { companyRef: bound.docs[0].ref, companyId: bound.docs[0].id, companyData: bound.docs[0].data(), license };
  return null;
}

// --- V15: company trash (30 days) ------------------------------------------

async function loadLicense(installationId) {
  const ref = db.collection("licenses").doc(installationId);
  const snap = await ref.get();
  return { ref, snap, data: snap.exists ? snap.data() : null };
}

function trashedConflict(res) {
  return failWithCode(res, 409, companyTrash.TRASHED_ADMIN_MESSAGE, "company_trashed");
}

// Anonymous tombstone left behind by a purge (see company-trash.js).
async function deletedTombstone(installationId) {
  const snap = await db.collection("deletedInstallations")
    .doc(companyTrash.deletedInstallationId(installationId)).get();
  return snap.exists ? snap.data() : null;
}

async function loadCompanyUsers(companyRef, companyData) {
  const snap = await userCollection(companyRef, companyData).get();
  return snap.docs.map(doc => {
    const data = doc.data();
    return { ...data, sourceUserId: Number(data.sourceUserId) || Number(doc.id) };
  });
}

// Applies a credential change to one user and writes the audit entry.
// Versioned user sets: a complete new set is staged and the pointer is
// switched transactionally (same pattern as manageUser), so a concurrent
// change aborts instead of being overwritten. Legacy sets update the user
// document directly inside the transaction. Returns the updated user.
async function applyCredentialChange({ companyRef, companyData, sourceUserId, mutate, audit }) {
  const users = await loadCompanyUsers(companyRef, companyData);
  const target = users.find(u => u.sourceUserId === sourceUserId);
  if (!target) return null;
  const updatedTarget = mutate({ ...target });
  const auditRef = companyRef.collection("passwordAudit").doc(crypto.randomUUID());
  const auditDoc = { ...audit, sourceUserId, targetUsername: target.username || "" };

  if (!companyData.activeUserVersion) {
    const userRef = userCollection(companyRef, companyData).doc(String(sourceUserId));
    await db.runTransaction(async transaction => {
      const current = await transaction.get(userRef);
      if (!current.exists ||
          (current.data().credentialVersion || "legacy") !== (target.credentialVersion || "legacy"))
        throw new Error("credential_conflict");
      transaction.set(userRef, updatedTarget, { merge: true });
      transaction.set(auditRef, auditDoc);
    });
    return updatedTarget;
  }

  const updated = users.map(u => u.sourceUserId === sourceUserId ? updatedTarget : u);
  const version = crypto.randomUUID();
  const versionRef = companyRef.collection("authUserSets").doc(version);
  await versionRef.set({
    snapshotKind: "authUsers", versionId: version, createdAt: FieldValue.serverTimestamp(),
    createdBy: audit.by || "password-reset", status: "uploading", userCount: updated.length
  });
  await replaceCollection(versionRef.collection("users"),
    updated.map(u => ({ ...u, id: String(u.sourceUserId) })));
  const uploaded = await versionRef.collection("users").get();
  if (uploaded.size !== updated.length) throw new Error("Benutzersatz unvollständig.");
  await db.runTransaction(async transaction => {
    const currentCompany = await transaction.get(companyRef);
    if (currentCompany.data()?.activeUserVersion !== companyData.activeUserVersion)
      throw new Error("credential_conflict");
    transaction.set(companyRef.collection("authUserSets").doc(companyData.activeUserVersion), {
      status: "superseded", supersededAt: FieldValue.serverTimestamp()
    }, { merge: true });
    transaction.set(versionRef, { status: "active", completedAt: FieldValue.serverTimestamp() }, { merge: true });
    transaction.set(companyRef, {
      activeUserVersion: version, authUsersUpdatedAt: FieldValue.serverTimestamp(),
      updatedAt: FieldValue.serverTimestamp()
    }, { merge: true });
    transaction.set(auditRef, auditDoc);
  });
  return updatedTarget;
}

// Authorization is checked against current server data, not only long-lived token claims.
async function activeCompany(companyRef) {
  const company = await companyRef.get();
  if (!company.exists || company.data().isActive === false) return null;
  const data = company.data();
  const installationId = String(data.licenseInstallationId || "");
  if (!validInstallationId(installationId)) return null;
  const license = await db.collection("licenses").doc(installationId).get();
  const value = license.exists ? license.data() : {};
  const until = value.validUntil?.toDate?.();
  return value.status === "active" && until && until > new Date() ? data : null;
}

async function requireCompanyAdmin(req, res) {
  const header = String(req.headers.authorization || "");
  if (!header.startsWith("Bearer ")) {
    fail(res, 401, "Authentifizierung erforderlich.");
    return null;
  }
  let claims;
  try {
    claims = await getAuth().verifyIdToken(header.slice(7), true);
  } catch {
    fail(res, 401, "Bitte erneut anmelden.");
    return null;
  }
  if (claims.role !== "Administrator" || !/^[A-Za-z0-9_-]{16,100}$/.test(String(claims.companyId || "")) ||
      !Number.isInteger(claims.sourceUserId) || claims.sourceUserId < 1) {
    fail(res, 403, "Administrator erforderlich.");
    return null;
  }
  const companyRef = db.collection("companies").doc(claims.companyId);
  const company = await activeCompany(companyRef);
  if (!company) {
    fail(res, 403, "Online-Zugang ist nicht freigeschaltet.");
    return null;
  }
  const user = await userCollection(companyRef, company).doc(String(claims.sourceUserId)).get();
  const data = user.exists ? user.data() : {};
  if (data.isActive !== true || data.role !== "Administrator" ||
      (data.credentialVersion || "legacy") !== (claims.credentialVersion || "legacy")) {
    fail(res, 403, "Berechtigung geändert. Bitte erneut anmelden.");
    return null;
  }
  return { claims, companyRef };
}

function validateItems(items) {
  const seen = new Set();
  for (const item of items) {
    const id = String(item?.id || "").trim();
    if (!id || id.includes("/") || id === "." || id === ".." || id.length > 200 || seen.has(id))
      throw new Error("Ungültige oder doppelte Eintragskennung.");
    seen.add(id);
  }
}

exports.login = onRequest({ region: "europe-west1" }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");

  try {
    const companyCode = String(req.body?.companyCode || "").trim().toUpperCase();
    const username = String(req.body?.username || "").trim().toLowerCase();
    const password = String(req.body?.password || "");
    if (!companyCode || !username || !password)
      return fail(res, 400, "Firmen-Code, Benutzername und Passwort erforderlich.");
    if (await isLoginRateLimited(companyCode, username)) return rateLimitResponse(res);

    const failLogin = async () => {
      await noteLoginFailure(companyCode, username);
      return fail(res, 401, "Anmeldung nicht möglich.");
    };

    const found = await findCompanyByCode(companyCode);
    if (!found) return failLogin();
    const { companyRef, companyId, companyData } = found;

    const currentCompany = await activeCompany(companyRef);
    if (!currentCompany) {
      // A trashed company must not be revealed by the company code alone:
      // the trash message is only shown after a correct password, exactly
      // like the temporary-password expiry below. Everything else stays
      // generic.
      let trashed = companyTrash.isTrashed(companyData);
      if (!trashed && validInstallationId(String(companyData.licenseInstallationId || ""))) {
        const license = await loadLicense(String(companyData.licenseInstallationId));
        trashed = companyTrash.isTrashed(license.data);
      }
      if (trashed) {
        const trashSnap = await userCollection(companyRef, companyData)
          .where("usernameNormalized", "==", username).limit(1).get();
        const trashUser = trashSnap.empty ? null : trashSnap.docs[0].data();
        if (!trashUser || trashUser.isActive !== true ||
            !passwordReset.verifyPassword(password, trashUser.passwordHash, trashUser.passwordSalt))
          return failLogin();
        await clearLoginFailures(companyCode, username);
        return failWithCode(res, 403, companyTrash.TRASHED_MESSAGE, "company_trashed");
      }
      if (companyData.isActive === false) return failLogin();
      return fail(res, 401, "Online-Zugang ist nicht freigeschaltet.");
    }

    const snap = await userCollection(companyRef, currentCompany)
      .where("usernameNormalized", "==", username)
      .limit(1)
      .get();

    if (snap.empty) return failLogin();

    const data = snap.docs[0].data();
    if (data.isActive !== true || !data.passwordHash || !data.passwordSalt)
      return failLogin();

    if (!passwordReset.verifyPassword(password, data.passwordHash, data.passwordSalt))
      return failLogin();

    // Correct credential from here on: do not count towards the rate limit.
    await clearLoginFailures(companyCode, username);
    const mustChangePassword = data.mustChangePassword === true;
    const temporaryPasswordExpiresAtUtc = passwordReset.toIsoOrNull(data.temporaryPasswordExpiresAtUtc);
    if (passwordReset.isTemporaryPasswordExpired(data))
      return failWithCode(res, 401, passwordReset.TEMPORARY_PASSWORD_EXPIRED_MESSAGE, "temporary_password_expired");

    try {
      await snap.docs[0].ref.set({ lastLoginAtUtc: new Date().toISOString() }, { merge: true });
    } catch (error) {
      console.error(error);
    }

    const uid = "solutioncompakt-" + companyId + "-" + String(data.sourceUserId);
    const customToken = await getAuth().createCustomToken(uid, {
      credentialVersion: data.credentialVersion || "legacy",
      role: data.role || "Beobachter",
      username: data.username || username,
      displayName: data.displayName || data.username || username,
      sourceUserId: data.sourceUserId,
      companyId,
      companyCode,
      mustChangePassword
    });

    res.json({ customToken, mustChangePassword, temporaryPasswordExpiresAtUtc });
  } catch (error) {
    console.error(error);
    fail(res, 500, "Anmeldung konnte nicht verarbeitet werden.");
  }
});

exports.adminCompanyUsers = onRequest({ region: "europe-west1" }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");
  const claims = await requireOwner(req, res);
  if (!claims) return;

  try {
    const installationId = String(req.body?.installationId || "").trim();
    if (!validInstallationId(installationId))
      return fail(res, 400, "Ungültige Installationskennung.");

    const found = await findCompanyForInstallation(installationId);
    if (companyTrash.isTrashed(found?.license) || companyTrash.isTrashed(found?.companyData))
      return trashedConflict(res);
    if (!found) {
      const license = await loadLicense(installationId);
      if (companyTrash.isTrashed(license.data)) return trashedConflict(res);
      return res.json({ ok: true, company: null, users: [] });
    }

    const users = (await loadCompanyUsers(found.companyRef, found.companyData))
      .map(passwordReset.publicUser)
      .sort((a, b) => String(a.username).localeCompare(String(b.username), "de"));
    res.json({
      ok: true,
      company: {
        companyId: found.companyId,
        companyCode: found.companyData.companyCode || found.license?.companyCode || null,
        companyName: found.companyData.companyName || found.license?.companyName || ""
      },
      users
    });
  } catch (error) {
    console.error(error);
    fail(res, 500, "Benutzer konnten nicht geladen werden.");
  }
});

exports.adminResetUserPassword = onRequest({ region: "europe-west1" }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");
  const claims = await requireOwner(req, res);
  if (!claims) return;

  try {
    const installationId = String(req.body?.installationId || "").trim();
    const sourceUserId = Number(req.body?.sourceUserId);
    if (!validInstallationId(installationId) || !Number.isInteger(sourceUserId) || sourceUserId < 1)
      return fail(res, 400, "Installation und Benutzer sind erforderlich.");

    const found = await findCompanyForInstallation(installationId);
    if (companyTrash.isTrashed(found?.license) || companyTrash.isTrashed(found?.companyData))
      return trashedConflict(res);
    if (!found) {
      const license = await loadLicense(installationId);
      if (companyTrash.isTrashed(license.data)) return trashedConflict(res);
      return fail(res, 404, "Für diese Installation ist noch keine Firma synchronisiert.");
    }

    const users = await loadCompanyUsers(found.companyRef, found.companyData);
    const target = users.find(u => u.sourceUserId === sourceUserId);
    if (!target) return fail(res, 404, "Benutzer nicht gefunden.");
    if (target.isActive !== true)
      return fail(res, 409, "Für einen inaktiven Benutzer kann kein Passwort zurückgesetzt werden.");

    const now = new Date();
    const nowIso = now.toISOString();
    const expiresAtUtc = passwordReset.temporaryPasswordExpiresAt(now);
    const temporaryPassword = passwordReset.generateTemporaryPassword();
    const credentials = passwordReset.hashPassword(temporaryPassword);
    const by = String(claims.email || OWNER_EMAIL);

    let updated;
    try {
      updated = await applyCredentialChange({
        companyRef: found.companyRef,
        companyData: found.companyData,
        sourceUserId,
        mutate: user => ({
          ...user,
          ...credentials,
          mustChangePassword: true,
          temporaryPasswordExpiresAtUtc: expiresAtUtc,
          passwordChangedAtUtc: nowIso,
          passwordResetAtUtc: nowIso,
          passwordResetBy: by
        }),
        audit: { action: "admin_password_reset", by, atUtc: nowIso }
      });
    } catch (error) {
      if (error.message === "credential_conflict")
        return fail(res, 409, "Die Benutzerliste wurde gleichzeitig geändert. Bitte erneut versuchen.");
      throw error;
    }
    if (!updated) return fail(res, 404, "Benutzer nicht gefunden.");

    await revokeUserTokens(found.companyId, sourceUserId);
    // The temporary password is returned exactly once and never stored or
    // logged in plain text; only its PBKDF2 hash is persisted.
    res.json({ ok: true, username: updated.username, temporaryPassword, expiresAtUtc });
  } catch (error) {
    console.error(error);
    fail(res, 500, "Passwort konnte nicht zurückgesetzt werden.");
  }
});

exports.changeTemporaryPassword = onRequest({ region: "europe-west1" }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");

  try {
    const companyCode = String(req.body?.companyCode || "").trim().toUpperCase();
    const username = String(req.body?.username || "").trim().toLowerCase();
    const temporaryPassword = String(req.body?.temporaryPassword || "");
    const newPassword = String(req.body?.newPassword || "");
    if (!companyCode || !username || !temporaryPassword || !newPassword)
      return fail(res, 400, "Firmen-Code, Benutzername, temporäres und neues Passwort erforderlich.");
    if (await isLoginRateLimited(companyCode, username)) return rateLimitResponse(res);

    const failChange = async () => {
      await noteLoginFailure(companyCode, username);
      return fail(res, 401, "Passwortänderung nicht möglich. Bitte Angaben prüfen.");
    };

    const found = await findCompanyByCode(companyCode);
    if (!found || found.companyData.isActive === false) return failChange();
    const currentCompany = await activeCompany(found.companyRef);
    if (!currentCompany) return failChange();

    const snap = await userCollection(found.companyRef, currentCompany)
      .where("usernameNormalized", "==", username).limit(1).get();
    if (snap.empty) return failChange();
    const data = snap.docs[0].data();
    if (data.isActive !== true || data.mustChangePassword !== true ||
        !passwordReset.verifyPassword(temporaryPassword, data.passwordHash, data.passwordSalt))
      return failChange();

    // Temporary password proven; only now reveal expiry / policy problems.
    await clearLoginFailures(companyCode, username);
    if (passwordReset.isTemporaryPasswordExpired(data))
      return failWithCode(res, 401, passwordReset.TEMPORARY_PASSWORD_EXPIRED_MESSAGE, "temporary_password_expired");
    const policyError = passwordReset.passwordPolicyError(newPassword);
    if (policyError) return fail(res, 400, policyError);
    if (newPassword === temporaryPassword)
      return fail(res, 400, "Das neue Passwort darf nicht mit dem temporären Passwort übereinstimmen.");

    const nowIso = new Date().toISOString();
    const credentials = passwordReset.hashPassword(newPassword);
    let updated;
    try {
      updated = await applyCredentialChange({
        companyRef: found.companyRef,
        companyData: currentCompany,
        sourceUserId: Number(data.sourceUserId),
        mutate: user => ({
          ...user,
          ...credentials,
          mustChangePassword: false,
          temporaryPasswordExpiresAtUtc: null,
          passwordChangedAtUtc: nowIso
        }),
        audit: { action: "temporary_password_changed", by: data.username || username, atUtc: nowIso }
      });
    } catch (error) {
      if (error.message === "credential_conflict")
        return fail(res, 409, "Die Benutzerliste wurde gleichzeitig geändert. Bitte erneut versuchen.");
      throw error;
    }
    if (!updated) return failChange();

    await revokeUserTokens(found.companyId, Number(data.sourceUserId));
    res.json({ ok: true });
  } catch (error) {
    console.error(error);
    fail(res, 500, "Passwort konnte nicht geändert werden.");
  }
});

exports.publishWeekPlan = onRequest({ region: "europe-west1", timeoutSeconds: 120 }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");

  try {
    const access = await requireCompanyAdmin(req, res);
    if (!access) return;
    const { claims, companyRef } = access;

    const snapshot = req.body;
    if (!snapshot || snapshot.schemaVersion !== "1.1" || !snapshot.weekId ||
        !snapshot.companyId || !snapshot.companyCode ||
        !Array.isArray(snapshot.entries) || !Array.isArray(snapshot.productionSlots)) {
      return fail(res, 400, "Ungültiges Wochenplan-Paket.");
    }
    if (String(snapshot.companyId) !== String(claims.companyId) ||
        String(snapshot.companyCode).toUpperCase() !== String(claims.companyCode || "").toUpperCase()) {
      return fail(res, 403, "Wochenplan gehört zu einer anderen Firma.");
    }

    if (!/^\d{4}-W\d{2}$/.test(String(snapshot.weekId)) ||
        snapshot.entries.length + snapshot.productionSlots.length > 10000)
      return fail(res, 400, "Ungültige Woche oder zu grosses Wochenplan-Paket.");
    try {
      validateItems(snapshot.entries);
      validateItems(snapshot.productionSlots);
    } catch (error) {
      return fail(res, 400, error.message);
    }

    const weekRef = companyRef.collection("weekPlans").doc(String(snapshot.weekId));
    // A failed/concurrent upload cannot modify the currently published snapshot.
    const version = crypto.randomUUID();
    const versionRef = weekRef.collection("versions").doc(version);
    await versionRef.set({
      snapshotKind: "weekPlan", versionId: version, createdAt: FieldValue.serverTimestamp(),
      createdBy: claims.username || claims.uid, status: "uploading",
      entryCount: snapshot.entries.length, productionSlotCount: snapshot.productionSlots.length
    });
    await replaceCollection(versionRef.collection("entries"), snapshot.entries);
    await replaceCollection(versionRef.collection("productionSlots"), snapshot.productionSlots);
    // Recheck authorization after the potentially lengthy upload.
    if (!await requireCompanyAdmin(req, res)) return;
    const metadata = {
      activeVersion: version,
      schemaVersion: snapshot.schemaVersion,
      companyId: snapshot.companyId,
      companyCode: snapshot.companyCode,
      weekId: snapshot.weekId,
      isoYear: snapshot.isoYear,
      isoWeek: snapshot.isoWeek,
      weekStart: snapshot.weekStart,
      weekEnd: snapshot.weekEnd,
      companyName: snapshot.companyName || "SolutionCompakt",
      siteName: snapshot.siteName || "",
      preparedAtUtc: snapshot.preparedAtUtc || null,
      preparedBy: snapshot.preparedBy || "",
      publishedAt: FieldValue.serverTimestamp(),
      publishedBy: claims.username || claims.uid,
      assignmentCount: snapshot.entries.length,
      productionSlotCount: snapshot.productionSlots.length
    };
    const publishedAt = FieldValue.serverTimestamp();
    await db.runTransaction(async transaction => {
      const current = await transaction.get(weekRef);
      const staged = await transaction.get(versionRef);
      if (staged.data()?.status !== "uploading") throw new Error("Snapshot nicht mehr verfügbar.");
      const previous = current.data()?.activeVersion;
      if (previous) transaction.set(weekRef.collection("versions").doc(previous), {
        snapshotKind: "weekPlan", status: "superseded", supersededAt: publishedAt
      }, { merge: true });
      transaction.set(versionRef, { status: "active", completedAt: publishedAt }, { merge: true });
      transaction.set(weekRef, { ...metadata, publishedAt }, { merge: true });
    });

    // Read this immutable version's completion timestamp, not a concurrently replaced week.
    const committed = await versionRef.get();
    res.json({ ok: true, weekId: snapshot.weekId, publishedAtUtc: committed.data().completedAt.toDate().toISOString() });
  } catch (error) {
    console.error(error);
    fail(res, 500, "Wochenplan konnte nicht veröffentlicht werden.");
  }
});

exports.syncOnlineAccess = onRequest({ region: "europe-west1", timeoutSeconds: 60 }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");

  try {
    const installationId = String(req.body?.installationId || "").trim();
    const secret = String(req.body?.secret || "").trim();
    const appVersion = String(req.body?.appVersion || "").trim();
    const companyId = String(req.body?.companyId || "").trim();
    const companyCode = String(req.body?.companyCode || "").trim().toUpperCase();
    const companyName = String(req.body?.companyName || "").trim();
    const users = Array.isArray(req.body?.users) ? req.body.users : [];

    if (!validInstallationId(installationId) || !validSecret(secret))
      return fail(res, 400, "Ungültige Installationskennung.");
    if (!/^[A-Za-z0-9_-]{16,100}$/.test(companyId) ||
        !/^[A-Z0-9-]{3,24}$/.test(companyCode) ||
        companyName.length < 2)
      return fail(res, 400, "Ungültige Firmendaten.");
    if (users.length < 1 || users.length > 500)
      return fail(res, 400, "Mindestens ein und höchstens 500 Benutzer sind erforderlich.");

    const licenseRef = db.collection("licenses").doc(installationId);
    const licenseSnap = await licenseRef.get();
    if (!licenseSnap.exists) return fail(res, 401, "Installation ist noch nicht freigeschaltet.");
    const license = licenseSnap.data();
    if (license.secretHash !== sha256(secret))
      return fail(res, 401, "Diese Installation konnte nicht bestätigt werden.");

    if (companyTrash.isTrashed(license))
      return failWithCode(res, 403, companyTrash.TRASHED_MESSAGE, "company_trashed");
    const validUntil = license.validUntil?.toDate?.() || null;
    if (String(license.status || "").toLowerCase() !== "active" || !validUntil || validUntil <= new Date())
      return fail(res, 403, "Die Lizenz ist für den Online-Zugang nicht aktiv.");

    const normalizedSeen = new Set();
    const sourceIds = new Set();
    const synchronizedUsers = [];
    for (const raw of users) {
      const sourceUserId = Number(raw?.sourceUserId);
      const username = String(raw?.username || "").trim();
      const usernameNormalized = String(raw?.usernameNormalized || username).trim().toLowerCase();
      const displayName = String(raw?.displayName || username).trim();
      const role = String(raw?.role || "").trim();
      const passwordHash = String(raw?.passwordHash || "").trim();
      const passwordSalt = String(raw?.passwordSalt || "").trim();

      if (!Number.isInteger(sourceUserId) || sourceUserId < 1 ||
          username.length < 3 || username.length > 100 ||
          usernameNormalized.length < 3 || usernameNormalized.length > 100 ||
          displayName.length < 1 || displayName.length > 160 ||
          !["Administrator", "Planer", "Beobachter"].includes(role))
        return fail(res, 400, "Ungültige Benutzerdaten.");

      if (sourceIds.has(sourceUserId))
        return fail(res, 400, "Benutzerkennungen müssen eindeutig sein.");
      sourceIds.add(sourceUserId);

      if (normalizedSeen.has(usernameNormalized))
        return fail(res, 400, "Benutzernamen dürfen sich online nicht nur durch Gross-/Kleinschreibung unterscheiden.");
      normalizedSeen.add(usernameNormalized);

      let hashBytes, saltBytes;
      try {
        hashBytes = Buffer.from(passwordHash, "base64");
        saltBytes = Buffer.from(passwordSalt, "base64");
      } catch {
        return fail(res, 400, "Ungültige Passwortdaten.");
      }
      if (hashBytes.length !== 32 || saltBytes.length !== 16)
        return fail(res, 400, "Ungültige Passwortdaten.");

      if (raw?.mustChangePassword !== undefined && typeof raw.mustChangePassword !== "boolean")
        return fail(res, 400, "Ungültige Benutzerdaten.");
      const lastLoginAtUtc = passwordReset.normalizeIsoInput(raw?.lastLoginAtUtc);
      const temporaryPasswordExpiresAtUtc = passwordReset.normalizeIsoInput(raw?.temporaryPasswordExpiresAtUtc);
      const passwordChangedAtUtc = passwordReset.normalizeIsoInput(raw?.passwordChangedAtUtc);
      if (!lastLoginAtUtc.valid || !temporaryPasswordExpiresAtUtc.valid || !passwordChangedAtUtc.valid)
        return fail(res, 400, "Ungültige Benutzerdaten.");

      synchronizedUsers.push({
        id: String(sourceUserId),
        sourceUserId,
        username,
        usernameNormalized,
        displayName,
        role,
        isActive: raw?.isActive === true,
        passwordHash,
        passwordSalt,
        credentialVersion: sha256(passwordHash + ":" + passwordSalt),
        mustChangePassword: raw?.mustChangePassword === true,
        temporaryPasswordExpiresAtUtc: temporaryPasswordExpiresAtUtc.value,
        passwordChangedAtUtc: passwordChangedAtUtc.value,
        lastLoginAtUtc: lastLoginAtUtc.value,
        synchronizedAt: FieldValue.serverTimestamp()
      });
    }

    const codeMatch = await db.collection("companies")
      .where("companyCode", "==", companyCode)
      .limit(2)
      .get();
    if (codeMatch.docs.some(doc => doc.id !== companyId))
      return fail(res, 409, "Dieser Firmen-Code ist bereits einer anderen Firma zugeordnet.");

    const companyRef = db.collection("companies").doc(companyId);
    const companySnap = await companyRef.get();
    if (companySnap.exists) {
      const current = companySnap.data();
      if (current.cloudDataEnabled === true)
        return fail(res, 409, "Diese Firma verwaltet Benutzer über die Cloud. Bitte die aktuelle App verwenden.");
      const boundInstallationId = String(current.licenseInstallationId || "").trim();
      if (boundInstallationId && boundInstallationId !== installationId)
        return fail(res, 409, "Diese Firma ist bereits einer anderen Installation zugeordnet.");
    }

    // Merge protection: a local sync with stale credentials must not undo a
    // server-side temporary-password reset (see password-reset.js).
    if (companySnap.exists) {
      const existingById = new Map(
        (await loadCompanyUsers(companyRef, companySnap.data())).map(u => [u.sourceUserId, u]));
      for (let i = 0; i < synchronizedUsers.length; i++)
        synchronizedUsers[i] = passwordReset.mergeSyncUser(
          existingById.get(synchronizedUsers[i].sourceUserId), synchronizedUsers[i]);
    } else {
      for (let i = 0; i < synchronizedUsers.length; i++)
        synchronizedUsers[i] = passwordReset.mergeSyncUser(null, synchronizedUsers[i]);
    }

    const version = crypto.randomUUID();
    const versionRef = companyRef.collection("authUserSets").doc(version);
    await versionRef.set({
      snapshotKind: "authUsers", versionId: version, createdAt: FieldValue.serverTimestamp(),
      createdBy: installationId, status: "uploading", userCount: synchronizedUsers.length
    });
    await replaceCollection(versionRef.collection("users"), synchronizedUsers);
    const uploaded = await versionRef.collection("users").get();
    if (uploaded.size !== synchronizedUsers.length) throw new Error("Benutzersatz unvollständig.");

    // Company, license and pointer become visible together only after a complete upload.
    await db.runTransaction(async transaction => {
      const currentCompany = await transaction.get(companyRef);
      const currentLicense = await transaction.get(licenseRef);
      const staged = await transaction.get(versionRef);
      if (currentCompany.data()?.cloudDataEnabled === true)
        throw new Error("Firmenkonto während der Synchronisation auf Cloud-Verwaltung umgestellt.");
      const current = currentLicense.data();
      if (!current || current.secretHash !== sha256(secret) || current.status !== "active" ||
          !current.validUntil?.toDate?.() || current.validUntil.toDate() <= new Date())
        throw new Error("Lizenz während der Synchronisation geändert.");
      const binding = currentCompany.data()?.licenseInstallationId;
      if (binding && binding !== installationId) throw new Error("Firmenbindung geändert.");
      if (staged.data()?.status !== "uploading") throw new Error("Benutzersatz nicht mehr verfügbar.");
      const previous = currentCompany.data()?.activeUserVersion;
      if (previous) transaction.set(companyRef.collection("authUserSets").doc(previous), {
        status: "superseded", supersededAt: FieldValue.serverTimestamp()
      }, { merge: true });
      transaction.set(versionRef, { status: "active", completedAt: FieldValue.serverTimestamp() }, { merge: true });
      transaction.set(companyRef, {
        companyId, companyCode, companyName, isActive: true,
        licenseInstallationId: installationId, lastDesktopAppVersion: appVersion,
        activeUserVersion: version, authUsersUpdatedAt: FieldValue.serverTimestamp(),
        updatedAt: FieldValue.serverTimestamp()
      }, { merge: true });
      transaction.set(licenseRef, {
        companyId, companyCode, companyName, lastAppVersion: appVersion,
        onlineAccessLastSyncedAt: FieldValue.serverTimestamp(), updatedAt: FieldValue.serverTimestamp()
      }, { merge: true });
    });

    res.json({
      ok: true,
      userCount: synchronizedUsers.length,
      message: `${synchronizedUsers.length} Benutzer für den Online-Wochenplan synchronisiert.`
    });
  } catch (error) {
    console.error(error);
    fail(res, 500, "Online-Zugang konnte nicht synchronisiert werden.");
  }
});

exports.licenseRequest = onRequest({ region: "europe-west1" }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");

  try {
    const installationId = String(req.body?.installationId || "").trim();
    const secret = String(req.body?.secret || "").trim();
    const companyName = String(req.body?.companyName || "").trim();
    const contactEmail = String(req.body?.email || "").trim().toLowerCase();
    const appVersion = String(req.body?.appVersion || "").trim();

    if (!validInstallationId(installationId) || !validSecret(secret))
      return fail(res, 400, "Ungültige Installationskennung.");
    if (companyName.length < 2 || !contactEmail.includes("@"))
      return fail(res, 400, "Firma und gültige E-Mail-Adresse sind erforderlich.");

    const ref = db.collection("licenses").doc(installationId);
    const snap = await ref.get();
    const secretHash = sha256(secret);

    if (snap.exists) {
      const current = snap.data();
      if (current.secretHash && current.secretHash !== secretHash)
        return fail(res, 401, "Diese Installation konnte nicht bestätigt werden.");
      if (companyTrash.isTrashed(current)) {
        return res.json({
          ok: true, status: "trashed", validUntilUtc: toIso(current.validUntil),
          purgeAfterUtc: toIso(current.purgeAfterUtc),
          message: companyTrash.TRASHED_MESSAGE
        });
      }

      const preservedStatus = ["active", "suspended"].includes(String(current.status || "").toLowerCase())
        ? current.status
        : "pending";

      await ref.set({
        companyName,
        contactEmail,
        status: preservedStatus,
        lastAppVersion: appVersion,
        requestedAt: FieldValue.serverTimestamp(),
        updatedAt: FieldValue.serverTimestamp()
      }, { merge: true });

      const after = (await ref.get()).data();
      return res.json({
        ok: true,
        status: after.status || "pending",
        validUntilUtc: toIso(after.validUntil),
        message: after.status === "active"
          ? "Registrierung ist bereits freigeschaltet."
          : after.status === "suspended"
            ? "Diese Installation wurde gesperrt. Bitte wenden Sie sich an den Administrator: irajet.ramadani@gmail.com"
            : "Registrierungsanfrage wurde aktualisiert und wartet auf Freischaltung."
      });
    }

    if (await deletedTombstone(installationId)) {
      return res.json({
        ok: true, status: "deleted", validUntilUtc: null,
        message: companyTrash.DELETED_MESSAGE
      });
    }

    await ref.set({
      installationId,
      secretHash,
      companyName,
      contactEmail,
      status: "pending",
      validUntil: null,
      lastAppVersion: appVersion,
      createdAt: FieldValue.serverTimestamp(),
      requestedAt: FieldValue.serverTimestamp(),
      updatedAt: FieldValue.serverTimestamp()
    });

    res.json({
      ok: true,
      status: "pending",
      validUntilUtc: null,
      message: "Registrierungsanfrage wurde gesendet und wartet auf Freischaltung."
    });
  } catch (error) {
    console.error(error);
    fail(res, 500, "Registrierungsanfrage konnte nicht verarbeitet werden.");
  }
});

exports.licenseRecoverySync = onRequest({ region: "europe-west1" }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");

  try {
    const installationId = String(req.body?.installationId || "").trim();
    const secret = String(req.body?.secret || "").trim();
    const recoveryCode = String(req.body?.recoveryCode || "").trim().toUpperCase();
    // V14 clients send only the local PBKDF2 verifier (hash+salt), never the
    // plaintext code. Legacy clients still send the code; it is hashed here
    // and any stored plaintext is deleted below.
    const recoveryCodeHashInput = String(req.body?.recoveryCodeHash || "").trim();
    const recoveryCodeSaltInput = String(req.body?.recoveryCodeSalt || "").trim();
    const companyName = String(req.body?.companyName || "").trim();
    const appVersion = String(req.body?.appVersion || "").trim();

    if (!validInstallationId(installationId) || !validSecret(secret))
      return fail(res, 400, "Ungültige Installationskennung.");
    let supportRecoveryCodeHash;
    if (recoveryCodeHashInput || recoveryCodeSaltInput) {
      const hashBytes = Buffer.from(recoveryCodeHashInput, "base64");
      const saltBytes = Buffer.from(recoveryCodeSaltInput, "base64");
      if (hashBytes.length !== 32 || saltBytes.length !== 16)
        return fail(res, 400, "Ungültiger Recovery-Code.");
      supportRecoveryCodeHash = sha256(recoveryCodeHashInput + ":" + recoveryCodeSaltInput);
    } else if (/^[A-F0-9]{5}(?:-[A-F0-9]{5}){5}$/.test(recoveryCode)) {
      supportRecoveryCodeHash = passwordReset.recoveryCodeHash(recoveryCode);
    } else {
      return fail(res, 400, "Ungültiger Recovery-Code.");
    }

    const ref = db.collection("licenses").doc(installationId);
    const snap = await ref.get();
    const secretHash = sha256(secret);

    if (snap.exists) {
      const current = snap.data();
      if (current.secretHash && current.secretHash !== secretHash)
        return fail(res, 401, "Diese Installation konnte nicht bestätigt werden.");
      if (companyTrash.isTrashed(current))
        return res.json({ ok: true, status: "trashed", message: companyTrash.TRASHED_MESSAGE });

      await ref.set({
        secretHash,
        companyName: companyName || current.companyName || "",
        supportRecoveryCodeHash,
        supportRecoveryCode: FieldValue.delete(),
        supportRecoveryUpdatedAt: FieldValue.serverTimestamp(),
        lastAppVersion: appVersion,
        updatedAt: FieldValue.serverTimestamp()
      }, { merge: true });
    } else if (await deletedTombstone(installationId)) {
      return res.json({ ok: true, status: "deleted", message: companyTrash.DELETED_MESSAGE });
    } else {
      await ref.set({
        installationId,
        secretHash,
        companyName,
        contactEmail: "",
        status: "trial",
        validUntil: null,
        supportRecoveryCodeHash,
        supportRecoveryCode: FieldValue.delete(),
        supportRecoveryUpdatedAt: FieldValue.serverTimestamp(),
        lastAppVersion: appVersion,
        createdAt: FieldValue.serverTimestamp(),
        updatedAt: FieldValue.serverTimestamp()
      });
    }

    res.json({ ok: true });
  } catch (error) {
    console.error(error);
    fail(res, 500, "Recovery-Code konnte nicht für den Support hinterlegt werden.");
  }
});

exports.licenseStatus = onRequest({ region: "europe-west1" }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");

  try {
    const installationId = String(req.body?.installationId || "").trim();
    const secret = String(req.body?.secret || "").trim();
    const appVersion = String(req.body?.appVersion || "").trim();
    if (!validInstallationId(installationId) || !validSecret(secret))
      return fail(res, 400, "Ungültige Installationskennung.");

    const ref = db.collection("licenses").doc(installationId);
    const snap = await ref.get();
    if (!snap.exists) {
      const tombstone = await deletedTombstone(installationId);
      if (tombstone) {
        return res.json({
          ok: true,
          status: "deleted",
          validUntilUtc: null,
          deletedAtUtc: toIso(tombstone.deletedAtUtc),
          message: companyTrash.DELETED_MESSAGE
        });
      }
      return res.json({
        ok: true,
        status: "unregistered",
        validUntilUtc: null,
        message: "Diese Installation ist noch nicht registriert."
      });
    }

    const data = snap.data();
    if (data.secretHash !== sha256(secret))
      return fail(res, 401, "Diese Installation konnte nicht bestätigt werden.");

    await ref.set({
      lastCheckedAt: FieldValue.serverTimestamp(),
      lastAppVersion: appVersion,
      updatedAt: FieldValue.serverTimestamp()
    }, { merge: true });

    const validUntil = data.validUntil?.toDate?.() || null;
    const expired = data.status === "active" && (!validUntil || validUntil <= new Date());
    const status = companyTrash.isTrashed(data) ? "trashed"
      : expired ? "expired" : (data.status || "pending");

    res.json({
      ok: true,
      status,
      validUntilUtc: validUntil ? validUntil.toISOString() : null,
      ...(status === "trashed" ? {
        deletedAtUtc: toIso(data.deletedAtUtc),
        purgeAfterUtc: toIso(data.purgeAfterUtc),
        remainingDays: companyTrash.remainingDays(data.purgeAfterUtc)
      } : {}),
      message: status === "trashed"
        ? companyTrash.TRASHED_MESSAGE
        : status === "active"
        ? `Lizenz freigeschaltet bis ${validUntil.toLocaleDateString("de-CH")}.`
        : status === "pending"
          ? "Registrierungsanfrage wartet auf Freischaltung."
          : status === "suspended"
            ? "Diese Installation wurde gesperrt. Bitte wenden Sie sich an den Administrator: irajet.ramadani@gmail.com"
            : status === "expired"
              ? "Die Freischaltung ist abgelaufen."
              : "Diese Installation ist noch nicht freigeschaltet."
    });
  } catch (error) {
    console.error(error);
    fail(res, 500, "Lizenzstatus konnte nicht geprüft werden.");
  }
});

exports.adminLicenses = onRequest({ region: "europe-west1" }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");
  const claims = await requireOwner(req, res);
  if (!claims) return;

  try {
    const snap = await db.collection("licenses").get();
    // Security cleanup (best effort): legacy plain-text recovery codes are
    // replaced by their hash and deleted whenever licenses are listed.
    await Promise.allSettled(snap.docs
      .filter(doc => doc.data().supportRecoveryCode)
      .map(doc => doc.ref.set({
        supportRecoveryCodeHash: doc.data().supportRecoveryCodeHash ||
          passwordReset.recoveryCodeHash(doc.data().supportRecoveryCode),
        supportRecoveryCode: FieldValue.delete(),
        updatedAt: FieldValue.serverTimestamp()
      }, { merge: true })));
    const licenses = snap.docs.map(doc => {
      const data = doc.data();
      return {
        installationId: doc.id,
        companyId: data.companyId || null,
        companyCode: data.companyCode || null,
        companyName: data.companyName || "",
        contactEmail: data.contactEmail || "",
        status: data.status || "pending",
        validUntilUtc: toIso(data.validUntil),
        createdAtUtc: toIso(data.createdAt),
        requestedAtUtc: toIso(data.requestedAt),
        lastCheckedAtUtc: toIso(data.lastCheckedAt),
        lastAppVersion: data.lastAppVersion || "",
        hasRecoveryCode: Boolean(data.supportRecoveryCodeHash || data.supportRecoveryCode),
        recoveryCodeUpdatedAtUtc: toIso(data.supportRecoveryUpdatedAt),
        statusBeforeTrash: data.statusBeforeTrash || null,
        deletedAtUtc: toIso(data.deletedAtUtc),
        purgeAfterUtc: toIso(data.purgeAfterUtc),
        deletedBy: data.deletedBy || null,
        deleteReason: data.deleteReason || null,
        remainingDays: companyTrash.isTrashed(data)
          ? companyTrash.remainingDays(data.purgeAfterUtc) : null
      };
    });
    res.json({ ok: true, licenses });
  } catch (error) {
    console.error(error);
    fail(res, 500, "Registrierungen konnten nicht geladen werden.");
  }
});

// Recovery codes are never shown anymore (V14). The endpoint stays deployed
// so older admin pages get a clear answer instead of a 404, and any legacy
// plain-text code on the requested license is deleted on the way.
exports.adminGetRecoveryCode = onRequest({ region: "europe-west1" }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");
  const claims = await requireOwner(req, res);
  if (!claims) return;

  try {
    const installationId = String(req.body?.installationId || "").trim();
    if (validInstallationId(installationId)) {
      const ref = db.collection("licenses").doc(installationId);
      const snap = await ref.get();
      if (snap.exists && snap.data().supportRecoveryCode) {
        await ref.set({
          supportRecoveryCodeHash: snap.data().supportRecoveryCodeHash ||
            passwordReset.recoveryCodeHash(snap.data().supportRecoveryCode),
          supportRecoveryCode: FieldValue.delete(),
          updatedAt: FieldValue.serverTimestamp()
        }, { merge: true });
      }
    }
  } catch (error) {
    console.error(error);
  }
  return fail(res, 410, passwordReset.RECOVERY_CODE_GONE_MESSAGE);
});

exports.adminExtendLicense = onRequest({ region: "europe-west1" }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");
  const claims = await requireOwner(req, res);
  if (!claims) return;

  try {
    const installationId = String(req.body?.installationId || "").trim();
    const days = Number(req.body?.days);
    if (!validInstallationId(installationId) || !Number.isInteger(days) || days < 1 || days > 3650)
      return fail(res, 400, "Installation und 1 bis 3650 Tage sind erforderlich.");

    const ref = db.collection("licenses").doc(installationId);
    const snap = await ref.get();
    if (!snap.exists) return fail(res, 404, "Registrierung nicht gefunden.");

    const current = snap.data();
    if (companyTrash.isTrashed(current)) return trashedConflict(res);
    const now = new Date();
    const existing = current.validUntil?.toDate?.();
    const base = existing && existing > now ? existing : now;
    const validUntil = new Date(base.getTime() + days * 24 * 60 * 60 * 1000);

    await ref.set({
      status: "active",
      validUntil: Timestamp.fromDate(validUntil),
      approvedAt: FieldValue.serverTimestamp(),
      approvedBy: String(claims.email || OWNER_EMAIL),
      updatedAt: FieldValue.serverTimestamp()
    }, { merge: true });

    res.json({
      ok: true,
      status: "active",
      validUntilUtc: validUntil.toISOString(),
      message: `Freischaltung um ${days} Tag(e) verlängert.`
    });
  } catch (error) {
    console.error(error);
    fail(res, 500, "Freischaltung konnte nicht gespeichert werden.");
  }
});

exports.adminSetLicenseStatus = onRequest({ region: "europe-west1" }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");
  const claims = await requireOwner(req, res);
  if (!claims) return;

  try {
    const installationId = String(req.body?.installationId || "").trim();
    const status = String(req.body?.status || "").trim().toLowerCase();
    if (!validInstallationId(installationId) || !["pending", "suspended"].includes(status))
      return fail(res, 400, "Ungültiger Lizenzstatus.");

    const ref = db.collection("licenses").doc(installationId);
    const snap = await ref.get();
    if (!snap.exists) return fail(res, 404, "Registrierung nicht gefunden.");
    if (companyTrash.isTrashed(snap.data())) return trashedConflict(res);

    await ref.set({
      status,
      statusChangedAt: FieldValue.serverTimestamp(),
      statusChangedBy: String(claims.email || OWNER_EMAIL),
      updatedAt: FieldValue.serverTimestamp()
    }, { merge: true });

    res.json({ ok: true, status });
  } catch (error) {
    console.error(error);
    fail(res, 500, "Lizenzstatus konnte nicht gespeichert werden.");
  }
});

// --- V15: company trash endpoints (license admin only) ---------------------
// Confirmation (company name or company code) is always checked server-side;
// the audit entry may carry the company name until the purge anonymizes it.

exports.adminTrashCompany = onRequest({ region: "europe-west1" }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");
  const claims = await requireOwner(req, res);
  if (!claims) return;

  try {
    const installationId = String(req.body?.installationId || "").trim();
    const confirmation = String(req.body?.confirmation || "");
    const reason = String(req.body?.reason || "");
    if (!validInstallationId(installationId))
      return fail(res, 400, "Ungültige Installationskennung.");

    const license = await loadLicense(installationId);
    if (!license.snap.exists) return fail(res, 404, "Registrierung nicht gefunden.");
    const found = await findCompanyForInstallation(installationId);
    if (companyTrash.isTrashed(license.data) || companyTrash.isTrashed(found?.companyData))
      return failWithCode(res, 409, "Diese Firma befindet sich bereits im Papierkorb.", "company_trashed");

    const companyName = found?.companyData?.companyName || license.data.companyName || "";
    const companyCode = found?.companyData?.companyCode || license.data.companyCode || "";
    if (!companyTrash.confirmationMatches(confirmation, companyName, companyCode))
      return fail(res, 400, "Bestätigung stimmt nicht mit Firmenname oder Firmen-Code überein.");

    let userCount = null;
    if (found) {
      try {
        userCount = (await loadCompanyUsers(found.companyRef, found.companyData)).length;
      } catch (error) {
        console.error(error);
      }
    }

    const now = new Date();
    const by = String(claims.email || OWNER_EMAIL);
    const fields = companyTrash.trashFields({
      by, reason, now, previousStatus: license.data.status
    });
    const batch = db.batch();
    batch.set(license.ref, { ...fields, updatedAt: FieldValue.serverTimestamp() }, { merge: true });
    if (found)
      batch.set(found.companyRef,
        { ...fields, isActive: false, updatedAt: FieldValue.serverTimestamp() }, { merge: true });
    batch.set(db.collection("providerAudit").doc(crypto.randomUUID()), {
      action: "company_trashed", by, atUtc: now.toISOString(),
      companyId: found?.companyId || license.data.companyId || null,
      companyName: companyName || null,
      companyCodeHash: companyTrash.companyCodeHash(companyCode),
      installationId, deleteReason: fields.deleteReason,
      purgeAfterUtc: fields.purgeAfterUtc, userCount
    });
    await batch.commit();

    res.json({
      ok: true, status: "trashed",
      deletedAtUtc: fields.deletedAtUtc, purgeAfterUtc: fields.purgeAfterUtc,
      remainingDays: companyTrash.TRASH_RETENTION_DAYS, userCount,
      message: `Firma wurde in den Papierkorb verschoben und wird am ` +
        `${new Date(fields.purgeAfterUtc).toLocaleDateString("de-CH")} endgültig gelöscht.`
    });
  } catch (error) {
    console.error(error);
    fail(res, 500, "Firma konnte nicht in den Papierkorb verschoben werden.");
  }
});

exports.adminRestoreCompany = onRequest({ region: "europe-west1" }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");
  const claims = await requireOwner(req, res);
  if (!claims) return;

  try {
    const installationId = String(req.body?.installationId || "").trim();
    if (!validInstallationId(installationId))
      return fail(res, 400, "Ungültige Installationskennung.");

    const license = await loadLicense(installationId);
    if (!license.snap.exists) return fail(res, 404, "Registrierung nicht gefunden.");
    const found = await findCompanyForInstallation(installationId);
    if (!companyTrash.isTrashed(license.data) && !companyTrash.isTrashed(found?.companyData))
      return fail(res, 409, "Diese Firma befindet sich nicht im Papierkorb.");

    const now = new Date();
    if (companyTrash.isPurgeDue(license.data, now) ||
        companyTrash.isPurgeDue(found?.companyData, now))
      return failWithCode(res, 409,
        "Die 30 Tage im Papierkorb sind abgelaufen. Die Firma wird endgültig gelöscht.",
        "company_trash_expired");

    const by = String(claims.email || OWNER_EMAIL);
    const previousStatus = license.data.statusBeforeTrash ||
      found?.companyData?.statusBeforeTrash;
    const restored = companyTrash.restoreFields(previousStatus, FieldValue.delete());
    const companyName = found?.companyData?.companyName || license.data.companyName || "";
    const companyCode = found?.companyData?.companyCode || license.data.companyCode || "";

    const batch = db.batch();
    batch.set(license.ref, { ...restored, updatedAt: FieldValue.serverTimestamp() }, { merge: true });
    if (found)
      batch.set(found.companyRef, {
        ...restored, status: FieldValue.delete(), isActive: true,
        updatedAt: FieldValue.serverTimestamp()
      }, { merge: true });
    batch.set(db.collection("providerAudit").doc(crypto.randomUUID()), {
      action: "company_restored", by, atUtc: now.toISOString(),
      companyId: found?.companyId || license.data.companyId || null,
      companyName: companyName || null,
      companyCodeHash: companyTrash.companyCodeHash(companyCode),
      installationId
    });
    await batch.commit();

    // Temporary passwords issued before the trash must not become usable
    // again: expire them through the versioned credential change. Failures
    // per user do not undo the restore; they are reported in the response.
    let tempPasswordsInvalidated = 0;
    let tempPasswordFailures = 0;
    if (found) {
      try {
        const users = await loadCompanyUsers(found.companyRef, found.companyData);
        const nowIso = now.toISOString();
        for (const user of users.filter(u => u.mustChangePassword === true)) {
          try {
            // Re-read the company each time: every credential change moves
            // the active user-set pointer.
            const fresh = (await found.companyRef.get()).data() || found.companyData;
            await applyCredentialChange({
              companyRef: found.companyRef,
              companyData: fresh,
              sourceUserId: user.sourceUserId,
              mutate: current => ({ ...current, temporaryPasswordExpiresAtUtc: nowIso }),
              audit: { action: "temporary_password_invalidated_on_restore", by, atUtc: nowIso }
            });
            tempPasswordsInvalidated++;
          } catch (error) {
            tempPasswordFailures++;
            console.error(error);
          }
        }
      } catch (error) {
        tempPasswordFailures++;
        console.error(error);
      }
    }

    const validUntil = license.data.validUntil?.toDate?.() || null;
    const effectiveStatus = restored.status === "active" && (!validUntil || validUntil <= now)
      ? "expired" : restored.status;
    res.json({
      ok: true, status: restored.status, effectiveStatus,
      tempPasswordsInvalidated, tempPasswordFailures,
      message: effectiveStatus === "expired"
        ? "Firma wurde wiederhergestellt. Die Lizenz ist jedoch abgelaufen."
        : "Firma wurde wiederhergestellt."
    });
  } catch (error) {
    console.error(error);
    fail(res, 500, "Firma konnte nicht wiederhergestellt werden.");
  }
});

exports.adminPurgeCompany = onRequest({ region: "europe-west1", timeoutSeconds: 300 }, async (req, res) => {
  cors(res);
  if (req.method === "OPTIONS") return res.status(204).send("");
  if (req.method !== "POST") return fail(res, 405, "Method not allowed.");
  const claims = await requireOwner(req, res);
  if (!claims) return;

  try {
    const installationId = String(req.body?.installationId || "").trim();
    const confirmation = String(req.body?.confirmation || "");
    if (!validInstallationId(installationId))
      return fail(res, 400, "Ungültige Installationskennung.");

    const license = await loadLicense(installationId);
    if (!license.snap.exists) {
      // Idempotent: purging an already purged installation is a no-op.
      if (await deletedTombstone(installationId))
        return res.json({ ok: true, alreadyPurged: true, message: companyTrash.DELETED_MESSAGE });
      return fail(res, 404, "Registrierung nicht gefunden.");
    }
    const found = await findCompanyForInstallation(installationId);
    if (!companyTrash.isTrashed(license.data) && !companyTrash.isTrashed(found?.companyData))
      return fail(res, 409,
        "Endgültiges Löschen ist nur aus dem Papierkorb möglich. Bitte die Firma zuerst in den Papierkorb verschieben.");

    const companyName = found?.companyData?.companyName || license.data.companyName || "";
    const companyCode = found?.companyData?.companyCode || license.data.companyCode || "";
    if (!companyTrash.confirmationMatches(confirmation, companyName, companyCode))
      return fail(res, 400, "Bestätigung stimmt nicht mit Firmenname oder Firmen-Code überein.");

    let users = null;
    if (found) {
      try {
        users = await loadCompanyUsers(found.companyRef, found.companyData);
      } catch (error) {
        console.error(error);
      }
    }
    const counts = await companyTrash.purgeCompany(db, getAuth(), {
      companyRef: found?.companyRef || null,
      companyId: found?.companyId || license.data.companyId || null,
      companyData: found?.companyData || null,
      licenseRefs: [license.ref],
      installationIds: [installationId],
      users,
      by: String(claims.email || OWNER_EMAIL),
      fieldDelete: FieldValue.delete()
    });

    res.json({ ok: true, counts, message: "Firma wurde endgültig gelöscht." });
  } catch (error) {
    console.error(error);
    fail(res, 500, "Firma konnte nicht endgültig gelöscht werden.");
  }
});

async function replaceCollection(collectionRef, items) {
  validateItems(items);
  const existing = await collectionRef.listDocuments();
  let operations = [];

  for (const ref of existing) operations.push({ type: "delete", ref });
  for (const item of items) {
    const id = String(item.id || "").trim();
    if (!id || id.includes("/")) throw new Error("Invalid item id.");
    operations.push({ type: "set", ref: collectionRef.doc(id), data: item });
  }

  while (operations.length) {
    const batch = db.batch();
    for (const op of operations.splice(0, 450)) {
      if (op.type === "delete") batch.delete(op.ref);
      else batch.set(op.ref, op.data);
    }
    await batch.commit();
  }
}
