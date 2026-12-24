# V16 – Branchen sauber trennen

Qualifikationen, Schichten und Arbeitsplätze tragen neu eine
Branchenzugehörigkeit (`IndustryProfileId`: `produktion`, `spital`,
`buero` oder `alle`). Sichtbar ist in jeder Branche nur, was zu dieser
Branche gehört oder ausdrücklich für alle Branchen freigegeben ist
(z. B. eine neu angelegte Qualifikation mit Haken „für alle Branchen“).

- **Migration:** Beim Start ordnet die App Altbestand ohne Zuordnung
  einmalig zu (bekannte Vorlagen-/Demo-Namen und Arbeitsplatz-Typen;
  Unbekanntes zur aktiven Branche). Es wird nichts gelöscht, die
  Migration ist idempotent. Gleiches gilt für die zentrale
  PostgreSQL-Datenbank.
- **Anlegen** stempelt immer die aktive Branche (inkl. Importe,
  Assistent, Vorlagen). Gleiche Namen in verschiedenen Branchen sind
  erlaubt.
- **Demo-Daten** (Produktion) werden nicht mehr vor der Branchenwahl
  und nicht in Spital/Büro angelegt. Bestehende Demo-Daten bleiben
  erhalten und erscheinen nur noch in der Produktion.
- **Navigation:** Produktionsmodule nur Produktion, Pikett-Kalender
  nur Spital (auch für Administratoren; Testen über Profilwechsel).
  Tages- und Wochenplanung sind in allen Branchen in der Navigation
  (Dienstplan/Arbeitsplan/Tagesplanung je Profil).
- **Regeln:** Mindestbesetzung gilt in allen Branchen,
  „Geforderte Qualifikationen (Mindestanzahl)“ und „Schichtübergabe
  nötig“ werden in Dashboard/Konflikten ausgewertet. Pikett- und
  Ruhezeit-Regeln bleiben Spital, Homeoffice Büro.

## Cloud-Deploy (wichtig)

Das neue Feld steht im Cloud-Schema (beide Kopien) und wird serverseitig
validiert (`online-weekplan/functions/cloud-validation.js`). Die
**Firebase Functions müssen deployt werden, bevor Clients mit V16 das
Feld synchronisieren** – ein alter Server lehnt das unbekannte Feld ab
und der Sync schlägt fehl. Reihenfolge: zuerst Functions deployen,
danach V16-Clients ausrollen.
