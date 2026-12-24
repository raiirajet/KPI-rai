const { onSchedule } = require("firebase-functions/v2/scheduler");
const { getAuth } = require("firebase-admin/auth");
const { getFirestore, FieldValue } = require("firebase-admin/firestore");
const { cleanVersions } = require("./snapshot-store");
const { cleanCloudImports } = require("./cloud-retention");
const { purgeDueTrash } = require("./company-trash");

exports.cleanupSnapshots = onSchedule({
  schedule: "every day 03:00", timeZone: "Etc/UTC", region: "europe-west1",
  timeoutSeconds: 540, memory: "512MiB"
}, async () => {
  const db = getFirestore();
  let cursor;
  let deleted = 0;
  for (;;) {
    let query = db.collection("companies").orderBy("__name__").limit(50);
    if (cursor) query = query.startAfter(cursor);
    const companies = await query.get();
    if (companies.empty) break;
    for (const company of companies.docs) {
      deleted += await cleanVersions(db, company.ref, "authUserSets", "activeUserVersion");
      deleted += await cleanCloudImports(db, company.ref);
      const weeks = await company.ref.collection("weekPlans").listDocuments();
      for (const week of weeks)
        deleted += await cleanVersions(db, week, "versions", "activeVersion");
    }
    cursor = companies.docs.at(-1);
  }
  console.info("Snapshot retention completed", { deleted });

  // V15 company trash: companies/licenses whose 30 trash days are over are
  // purged for good. Errors are isolated per company inside purgeDueTrash;
  // only counts are logged, never contents.
  try {
    const trash = await purgeDueTrash(db, getAuth(), {
      by: "retention", fieldDelete: FieldValue.delete()
    });
    console.info("Company trash retention completed", {
      purged: trash.purged, failed: trash.failed, counts: trash.counts
    });
  } catch (error) {
    console.error("Company trash retention failed", error?.code || error?.name || "error");
  }
});
