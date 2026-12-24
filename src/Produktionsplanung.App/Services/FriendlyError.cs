using System.Diagnostics;
using System.Net.Http;

namespace Produktionsplanung.App.Services;

/// <summary>
/// Übersetzt technische Ausnahmen in verständliche deutsche Meldungen für die
/// Oberfläche. Rohe Exception-Texte (z. B. englische
/// TypeInitializationException-Meldungen) werden nie angezeigt; die vollständige
/// Ausnahme inklusive InnerException landet stattdessen im Fehlerprotokoll.
/// Bewusst deutsch formulierte Meldungen der App (InvalidOperationException)
/// und des Servers (FirebaseCloudException) werden durchgereicht.
/// </summary>
public static class FriendlyError
{
    public const string GenericMessage =
        "Es ist ein unerwarteter Fehler aufgetreten. Bitte erneut versuchen. " +
        "Bleibt der Fehler bestehen, bitte den Administrator kontaktieren.";

    public const string MissingProgramFileMessage =
        "Eine benötigte Programmdatei fehlt oder ist beschädigt. Bitte SolutionCompakt " +
        "vollständig neu herunterladen bzw. installieren (nicht nur die einzelne EXE-Datei " +
        "kopieren) oder den Administrator kontaktieren.";

    /// <summary>Deutsche Anzeigemeldung zu einer Ausnahme; protokolliert den Originalfehler.</summary>
    public static string Describe(Exception exception, string? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var message = DescribeCore(exception, fallback);
        // Durchgereichte, bereits verständliche Meldungen nicht doppelt protokollieren.
        if (!ReferenceEquals(message, exception.Message))
            Log("Anzeige einer übersetzten Fehlermeldung", exception);
        return message;
    }

    internal static string DescribeCore(Exception exception, string? fallback = null)
    {
        // Papierkorb/gelöscht immer mit der kanonischen, verständlichen Meldung.
        if (LicenseService.TryGetCompanyBlock(exception, out var blockStatus, out var purgeAfterUtc))
        {
            // Bereits kanonische Meldung (z. B. aus dem Sync) unverändert
            // durchreichen, sonst mit Datum/Administrator ergänzen.
            var unwrappedBlock = Unwrap(exception);
            if (unwrappedBlock.Message.StartsWith("Diese Firma wurde", StringComparison.Ordinal))
                return unwrappedBlock.Message;
            return LicenseService.BlockingMessage(blockStatus, purgeAfterUtc);
        }

        var unwrapped = Unwrap(exception);
        switch (unwrapped)
        {
            case FirebaseCloudException cloud:
                // Servermeldungen sind deutsch und sollen unverändert ankommen
                // (z. B. Sync-403 bei Firma im Papierkorb).
                return string.IsNullOrWhiteSpace(cloud.Message) ? fallback ?? GenericMessage : cloud.Message;
            case InvalidOperationException invalid when LooksLikeAppMessage(invalid.Message):
                return invalid.Message;
            case HttpRequestException:
            case TaskCanceledException:
            case TimeoutException:
                return "Keine Verbindung zum Server. Bitte Internetverbindung prüfen und erneut versuchen.";
            case FileNotFoundException:
            case DirectoryNotFoundException:
                return MissingProgramFileMessage;
            case UnauthorizedAccessException:
                return "SolutionCompakt hat keine Berechtigung für eine benötigte Datei. " +
                       "Bitte Schreibrechte im Programmordner prüfen oder den Administrator kontaktieren.";
            case IOException:
                return "Eine Datei konnte nicht gelesen oder geschrieben werden. " +
                       "Bitte prüfen, ob die Datei von einem anderen Programm verwendet wird, und erneut versuchen.";
            default:
                return fallback ?? GenericMessage;
        }
    }

    /// <summary>
    /// Entpackt Hüllen-Ausnahmen (TypeInitializationException, AggregateException),
    /// damit die eigentliche Ursache eingeordnet werden kann.
    /// </summary>
    internal static Exception Unwrap(Exception exception)
    {
        var current = exception;
        while (true)
        {
            switch (current)
            {
                case TypeInitializationException { InnerException: { } inner }:
                    current = inner;
                    break;
                case AggregateException { InnerExceptions.Count: 1 } aggregate:
                    current = aggregate.InnerExceptions[0];
                    break;
                default:
                    return current;
            }
        }
    }

    private static bool LooksLikeAppMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;
        // Englische Framework-Texte nie roh anzeigen.
        return !message.Contains("type initializer", StringComparison.OrdinalIgnoreCase) &&
               !message.Contains("Object reference not set", StringComparison.OrdinalIgnoreCase) &&
               !message.Contains("Sequence contains", StringComparison.OrdinalIgnoreCase) &&
               !message.Contains("was not found", StringComparison.OrdinalIgnoreCase) &&
               !message.Contains("Could not find", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Protokolliert die vollständige Ausnahme (inkl. InnerException) in die
    /// Trace-Ausgabe und – wenn möglich – in eine lokale Fehlerdatei.
    /// Protokollfehler dürfen die App nie zum Absturz bringen.
    /// </summary>
    public static void Log(string context, Exception exception)
    {
        try
        {
            Trace.TraceError("{0}: {1}", context, exception);
        }
        catch
        {
            // Protokollierung ist nur Diagnose.
        }

        try
        {
            Directory.CreateDirectory(AppPaths.RootDirectory);
            var path = Path.Combine(AppPaths.RootDirectory, "solutioncompakt-fehler.log");
            // Protokoll begrenzen, damit es nicht unbegrenzt wächst.
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                File.Delete(path);
            File.AppendAllText(path,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Z. B. schreibgeschützter Programmordner: Anzeige bleibt trotzdem deutsch.
        }
    }
}
