# Firmenkonto und Homeoffice über Firebase

Der Firebase-Modus speichert gemeinsame Betriebsdaten in Firestore. SQLite ist die lokale Arbeitskopie, einschließlich noch nicht bestätigter Änderungen. PostgreSQL/SignalR bleibt ein separater, optionaler Betriebsmodus; beide Modi werden nicht gleichzeitig aktiviert.

## Erste Übernahme einer bestehenden lokalen Firma

1. Alle beteiligten PCs auf die neue App-Version aktualisieren. Die Firma und ihre Benutzer müssen bereits über den vorhandenen Online-Zugang mit aktiver Firmenlizenz registriert sein.
2. Eine Datensicherung der bisherigen Installation erstellen.
3. Im Login „Bei bestehender Firma über Firebase anmelden“ wählen und Firmen-Code, Benutzername und Passwort des Firmenadministrators eingeben.
4. Die angezeigte erste Übernahme bestätigen. Die App überträgt die vorhandenen lokalen Datensätze einschließlich Historie und Nachrichten portionsweise. Firebase veröffentlicht den Datensatz erst nach vollständiger Prüfung.
5. Nach dem Download arbeitet dieser PC auf einer neuen Firmen-Arbeitskopie; die ursprüngliche SQLite-Datei bleibt erhalten.

Eine bereits aktiv genutzte PostgreSQL-Installation benötigt eine gesonderte Übernahme ihres aktuellen Datenbestands. Die App verhindert einen unbemerkten Wechsel auf eine möglicherweise ältere lokale SQLite-Kopie.

## Neuer PC / Homeoffice

App installieren, „Bei bestehender Firma über Firebase anmelden“ wählen und dieselben Firmen-Zugangsdaten eingeben. Der Benutzer meldet sich mit **seinem eigenen Firmenkonto** an, nicht mit dem Administratorpasswort. Ein neues Gerät wird automatisch der aktiven Firmenlizenz zugeordnet. Eine zweite Firma oder ein zweites Administratorkonto wird dabei nicht angelegt.

Der erste Login und Download benötigen Internet. Bei späteren Anmeldungen bleibt die vorhandene Arbeitskopie mit ausstehenden Änderungen erhalten. Pro Benutzer und Rolle werden getrennte Arbeitskopien verwendet. Andere Benutzerpasswörter, lokale PINs, Gerätegeheimnisse und Anbieter-Zugangsdaten sind nicht Bestandteil der Firmendatensynchronisation.

## Gemeinsame Daten und Sicherheit

Synchronisiert werden Mitarbeiter, Qualifikationen, Arbeitsplätze, Schichten, Regeln, Abwesenheiten, Betriebskalender, Arbeitszeiten, Artikel, Planung, Produktionsaufträge, Lauf-/Fertigungsdaten, Arbeitsgänge, Ist-Produktion, Stillstände, Schichtübergaben und Papierkorb. Audit-Historie ist Administratoren vorbehalten. Persönliche Nachrichten sind auf ihre jeweiligen Absender/Empfänger beschränkt.

Jeder Datensatz besitzt eine globale ID, einen Versionsstand und einen serverseitigen Änderungszeitpunkt. Lokale Integer-IDs bleiben erhalten und werden an Beziehungen eindeutig übersetzt. Qualifikationszuordnungen haben eine deterministische Kennung aus Mitarbeiter und Qualifikation. Der Backend-Zugriff erfolgt über Firebase-ID-Tokens mit Prüfung der aktuellen Benutzer-Version, Rolle, Aktivierung und Firmenlizenz; operative Datensynchronisation prüft zusätzlich die Gerätebindung. Direkte Firestore-Zugriffe auf Daten, Nachrichten, Geräte und Kennwortdaten sind gesperrt.

Benutzerverwaltung und Passwortänderungen laufen über Cloud-Endpunkte. Alte Installationen dürfen nach Aktivierung des Firmenkontos keine vollständigen Benutzerlisten mehr über den bisherigen Desktop-Sync ersetzen. Lokale PINs bleiben gerätespezifisch. Tokens werden unter Windows mit DPAPI geschützt gespeichert.

## Offline und Konflikte

Die App bestätigt Änderungen zuerst lokal und speichert den Übertragungsauftrag in derselben SQLite-Transaktion. Änderungen werden in der Regel alle 15 Sekunden übertragen bzw. abgefragt. Verbindungsfehler erhalten die Warteschlange; identische Wiederholungen erzeugen keine zusätzlichen Datensätze oder Nachrichten. Bei aktueller, bestätigter Berechtigung ist Offline-Arbeit für bis zu 24 Stunden möglich, niemals über das Lizenzende hinaus. Neue Online-Prüfungen verweigern deaktivierten Benutzern oder gesperrten Firmen den Zugriff.

Die Versionsprüfung schützt vor stiller Überschreibung. Eingaben werden bei eingehenden Daten nicht automatisch verworfen. Unter „Firmenkonto / Synchronisation“ können ausstehende Änderungen, Fehler und Konflikte geprüft werden. Ein erneutes Übernehmen lokaler Änderungen verwendet eine neue Auftragskennung und den aktuellen Firmen-Versionsstand. Ein vollständiges Neuladen mit Verwerfen lokaler Änderungen verlangt eine ausdrückliche Entscheidung und erhält zusätzlich die vorherige Arbeitskopie.

Ein lokales `.kpibackup` darf die Firmencloud nicht zurücksetzen. Wiederherstellung des zentralen Cloud-Bestands benötigt einen kontrollierten Administratorablauf. Vor Produktivbetrieb sind Firestore-Backups und die Wiederherstellung zu prüfen; eine lokale Arbeitskopie ersetzt kein Cloud-Backup.

## V16: Branchenfeld – Deploy-Reihenfolge

Qualifikationen, Schichten und Arbeitsplätze synchronisieren ab V16 das
optionale Feld `IndustryProfileId` (`produktion`/`spital`/`buero`/`alle`).
Die Functions (Schema + Validierung) müssen **vor** dem Ausrollen von
V16-Clients deployt werden, sonst lehnt der alte Server das unbekannte
Feld ab. Details: [`docs/V16-BRANCHEN.md`](V16-BRANCHEN.md).

## Bereitstellung und Abnahme

Die bestehende Firebase-Pipeline veröffentlicht die zusätzlichen HTTPS-Funktionen, Regeln und Indizes im Projekt `solution-compact`. Kundendaten werden dadurch nicht automatisch hochgeladen; die erstmalige Datenübernahme wird in der App vom Firmenadministrator gestartet.

Arbeitsplatz-Typ und -Hierarchie (übergeordneter Arbeitsplatz, z. B. Station → Zimmer → Bett) werden seit V7 mit synchronisiert. Die beiden Felder sind im Cloud-Schema optional: Ältere App-Versionen senden sie nicht und ignorieren sie beim Empfang, ohne dass lokale Werte gelöscht werden. **Rollout-Reihenfolge:** Zuerst die Cloud Functions mit dem neuen Schema veröffentlichen, erst danach die neue App-Version verteilen – ein alter Server lehnt die neuen Felder als nicht erlaubt ab, und betroffene Änderungspakete bleiben dann als Konflikt in der Warteschlange stehen. Wird ein übergeordneter Arbeitsplatz gelöscht, werden seine Kinder serverseitig zur obersten Ebene; Hierarchie-Zyklen werden serverseitig abgelehnt und beim Empfang defensiv aufgebrochen.

Die selbst definierten Stations-Vorgaben (V10: Kurzcode, Farbe, Standort, Notizen, Stationsleitung/Stellvertretung, Pikett nötig + Pikett-Schicht, Ruhezeit, Mindestbesetzung kritisch, Übergabe nötig, Dienstplan-Sichtbarkeit, Reihenfolge, Betriebstage, Besetzungs-Vorgaben pro Schicht/Qualifikation) werden ebenfalls als optionale Felder synchronisiert. Gleiche Rollout-Reihenfolge: zuerst Cloud Functions mit dem V10-Schema deployen, dann die neue App-Version verteilen. Wird eine verknüpfte Person oder Pikett-Schicht gelöscht, setzt der Server die Referenz auf leer.

Abgebrochene, nicht aktive Erstimporte werden nach 24 Stunden ohne Fortschritt durch die tägliche Bereinigung entfernt. Der aktive Firmenbestand bleibt erhalten. Versionskonflikte und Verbindungsfehler werden getrennt behandelt; nur ein bestätigter Konflikt kann einen neuen Übertragungsauftrag erzeugen.

Automatisierte Prüfungen laufen gegen den Firestore-Emulator und isolierte Windows-/SQLite-Fixtures. Zusätzlich mit zwei echten PCs prüfen: erstmaliger Homeoffice-Login, gemeinsamer Datenstand, Nachrichten und Lesebestätigung, Offline-Wiederanlauf, gleichzeitige Bearbeitung, Rollenänderung, Lizenzsperre, große Datenbestände und PDF-/Windows-/DPI-Verhalten. Code-Signing und die dokumentierte manuelle Release-Abnahme bleiben Voraussetzungen offizieller Releases.

V13 ergänzt optionale Felder Schichtfarbe/Kurzzeichen (`Shift.Color`, `Shift.ShortCode`) und Stundensatz (`Employee.HourlyRate`). Gleiche Rollout-Reihenfolge: zuerst Cloud Functions deployen, dann die neue App-Version verteilen. Design (Firmenfarbe/Logo/Modus), Feiertage, Zuschläge und Regel-Einstellungen sind lokale App-Einstellungen und werden nicht über die Cloud synchronisiert.

V14 ergänzt „Anmeldedaten wiederherstellen“: Der Anbieter kann in der Lizenzverwaltung pro Installation die Benutzer der synchronisierten Firma sehen und für einen aktiven Benutzer ein einmaliges temporäres Passwort erzeugen (Format `Temp-XXXX-XXXX-99`, nur als PBKDF2-Hash gespeichert, 7 Tage gültig, Änderung beim ersten Login erzwungen, alte Tokens werden über eine neue `credentialVersion` ungültig, jeder Reset wird in `companies/{id}/passwordAudit` ohne Passwort protokolliert). Der Benutzer setzt sein neues Passwort über `changeTemporaryPassword` (Firmen-Code, Benutzername, temporäres und neues Passwort); Login und Passwortänderung sind pro Firmen-Code+Benutzername rate-limitiert (10 Fehlversuche in 15 Minuten sperren 15 Minuten). Ein Desktop-Sync mit veralteten lokalen Zugangsdaten darf einen serverseitigen Reset nicht rückgängig machen (Merge-Schutz in `syncOnlineAccess`). Recovery-Codes werden nicht mehr im Klartext synchronisiert oder angezeigt: `licenseRecoverySync` speichert nur noch `supportRecoveryCodeHash`, `adminGetRecoveryCode` antwortet mit 410, und vorhandene Klartext-Felder werden beim Auflisten der Lizenzen gelöscht. Rollout-Reihenfolge wie gehabt: zuerst Cloud Functions (inkl. Hosting/Admin-Seite) deployen, dann die App-Version verteilen, die `mustChangePassword` im Login-Flow auswertet.

## Firma löschen: Papierkorb mit 30 Tagen (V15)

Nur der Lizenz-Admin (Anbieter) kann eine Firma löschen, in der Lizenzverwaltung (`admin.html`) über „In Papierkorb“ in der Firmenliste. Zur Bestätigung muss der Firmenname oder der Firmen-Code eingetippt werden (wird serverseitig geprüft, `adminTrashCompany`), ein Grund ist optional. Die Lizenz erhält den Status `trashed` (der frühere Status bleibt in `statusBeforeTrash` erhalten), die Firma wird deaktiviert (`isActive=false`), und beide Dokumente erhalten `deletedAtUtc`, `purgeAfterUtc` (+30 Tage), `deletedBy` und `deleteReason`. Ab sofort sind Login, Cloud-Sync und alle Firmen-Endpunkte gesperrt; normale Admin-Aktionen (Verlängern, Status ändern, Benutzer/Passwort-Reset) antworten mit 409. Der Login zeigt die Papierkorb-Meldung aus Sicherheitsgründen erst nach korrektem Passwort, vorher bleibt die Antwort generisch. `licenseRequest`/`licenseRecoverySync` können eine Firma im Papierkorb nicht reaktivieren, `licenseStatus` meldet `trashed` mit Löschdatum.

Im Reiter „Papierkorb (n)“ sieht der Admin gelöschte Firmen mit Löschdatum, endgültigem Löschdatum, Resttagen und Grund. „Wiederherstellen“ (`adminRestoreCompany`) ist innerhalb der 30 Tage möglich und stellt den früheren Lizenzstatus wieder her (eine inzwischen abgelaufene Lizenz bleibt abgelaufen); temporäre Passwörter von vor dem Löschen werden dabei ungültig gemacht. „Endgültig löschen“ (`adminPurgeCompany`, erneut Name/Code eintippen, nur aus dem Papierkorb) löscht sofort und unwiderruflich: Firmendokument inkl. aller Unterkollektionen (Benutzer, Datensätze, Geräte, Wochenpläne, Nachrichten, Feeds), alle gebundenen Lizenzen, Login-Rate-Limit-Einträge und die Firebase-Auth-Benutzer der Firma. Nach Ablauf der 30 Tage erledigt dieselbe Löschung automatisch die tägliche Bereinigung (`cleanupSnapshots`, 03:00 UTC). Jede Aktion steht in `providerAudit`; nach der endgültigen Löschung ist das Audit anonymisiert (nur Aktion, Zeitpunkt, Admin und Zähler, kein Firmenname/keine E-Mail). Ein anonymer Tombstone (`deletedInstallations/{sha256(installationId)}`, nur Löschdatum) sorgt dafür, dass die App danach „Firma endgültig gelöscht“ (`licenseStatus`: `deleted`) statt „nicht registriert“ anzeigt und sich die Installation nicht neu registrieren kann.

**Lokale Grenze:** Gelöscht wird nur der Cloud-Bestand. Daten auf dem Kunden-PC (lokale SQLite-Arbeitskopie, Backups, Exporte) können nicht aus der Ferne gelöscht werden und bleiben dort bestehen, bis der Kunde sie selbst entfernt; ohne aktive Lizenz ist aber kein Online-Zugang und keine Synchronisation mehr möglich.

## Erste Cloud-Übernahme ohne Sackgasse (V15.1)

Hat die Firma serverseitig noch keinen aktiven Datenstand (`activeDataSet` leer), gibt ein Firmenadministrator die erste Cloud-Übernahme direkt im Anmeldeablauf frei – nach erfolgreicher Anmeldung und abgeschlossenem Passwortwechsel (ein temporäres Passwort allein genügt nicht; der Server lehnt `cloudImportBegin`/`cloudImportComplete` bei `mustChangePassword` ab). Wahl: lokale Daten dieses PCs als ersten Cloud-Stand übernehmen (lokale Datenbank bleibt Rückfallkopie) oder mit leerem Cloud-Stand starten (vorher Backup/Archiv der lokalen Daten). Wurde die Installation gerade von einer anderen Firma umverbunden, ist nur der leere Start möglich; archivierte Fremddaten werden nie importiert. Nicht-Administratoren bleiben blockiert und sehen, welcher Firmenadministrator freigeben kann. Die Freigabe wird serverseitig nur für die Rolle `Administrator` akzeptiert und in `companies/{id}/cloudAudit` (`first_cloud_release`, wer/wann/Datensatzanzahl/leerer Start) sowie am Firmendokument (`cloudReleasedAtUtc`, `cloudReleasedByUsername`) protokolliert.
