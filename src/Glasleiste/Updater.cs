using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace Glasleiste
{
    /// <summary>
    /// Automatische Updates: schaut bei GitHub nach einer neueren Version,
    /// lädt sie herunter, prüft die Prüfsumme und tauscht die App-Datei aus.
    /// Es wird nur von github.com (über HTTPS) geladen, nirgendwo sonst her.
    /// </summary>
    public static class Updater
    {
        private const string Repo = "Envy505/glasleiste";
        private const string ExeName = "Glasleiste.exe";
        private const string HashName = "Glasleiste.exe.sha256.txt";

        public static Version Current
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }

        private static string UpdateFolder => Path.Combine(Settings.Folder, "update");

        private static HttpClient CreateClient()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Glasleiste-Updater");
            return http;
        }

        /// <summary>Räumt nach einem Update auf (alte Datei löschen).</summary>
        public static void CleanupAfterUpdate()
        {
            try
            {
                string? exe = Environment.ProcessPath;
                if (exe == null) return;
                string old = exe + ".alt";
                if (File.Exists(old)) File.Delete(old);
                if (Directory.Exists(UpdateFolder)) Directory.Delete(UpdateFolder, true);
            }
            catch (Exception ex) { App.Log("Aufräumen nach Update: " + ex.Message); }
        }

        /// <summary>ReadyFile ist nur gesetzt, wenn die neue Version fertig geladen und geprüft ist.</summary>
        public sealed record Result(bool UpdateFound, string Message, Version? NewVersion = null, string? ReadyFile = null);

        /// <summary>Sucht nach einer neuen Version und lädt sie fertig herunter.</summary>
        public static async Task<Result> CheckAndDownloadAsync()
        {
            try
            {
                using var http = CreateClient();
                string json = await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest");
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                string tag = root.GetProperty("tag_name").GetString() ?? "";
                if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest))
                    return new Result(false, "Unbekannte Versionsnummer: " + tag);
                latest = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build));
                if (latest <= Current)
                    return new Result(false, $"Du hast die neueste Version ({Current}).");

                string? exeUrl = null, hashUrl = null;
                foreach (var asset in root.GetProperty("assets").EnumerateArray())
                {
                    string name = asset.GetProperty("name").GetString() ?? "";
                    string url = asset.GetProperty("browser_download_url").GetString() ?? "";
                    if (name == ExeName) exeUrl = url;
                    if (name == HashName) hashUrl = url;
                }
                if (exeUrl == null || hashUrl == null) return new Result(false, "Update unvollständig, wird übersprungen.");

                // Nur Downloads direkt von GitHub annehmen
                string prefix = $"https://github.com/{Repo}/releases/download/";
                if (!exeUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                    !hashUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return new Result(false, "Update-Adresse ist nicht von GitHub, wird übersprungen.");

                string expected = (await http.GetStringAsync(hashUrl)).Split(' ', '\t', '\r', '\n').First().Trim().ToUpperInvariant();
                if (expected.Length != 64) return new Result(false, "Prüfsumme fehlt, Update übersprungen.");

                Directory.CreateDirectory(UpdateFolder);
                string target = Path.Combine(UpdateFolder, ExeName);
                await using (var s = await http.GetStreamAsync(exeUrl))
                await using (var f = File.Create(target))
                    await s.CopyToAsync(f);

                string actual;
                await using (var f = File.OpenRead(target))
                    actual = Convert.ToHexString(await SHA256.HashDataAsync(f));
                if (actual != expected)
                {
                    File.Delete(target);
                    return new Result(true, "Prüfsumme passt nicht, Update gelöscht.");
                }

                return new Result(true, $"Version {latest} ist bereit.", latest, target);
            }
            catch (Exception ex)
            {
                App.Log("Update-Suche: " + ex.Message);
                return new Result(false, "Keine Verbindung zu GitHub. Später nochmal versuchen.");
            }
        }

        /// <summary>
        /// Tauscht die laufende Datei gegen die neue aus und startet die neue Version.
        /// Windows erlaubt, eine laufende .exe umzubenennen, daher braucht es kein Hilfsprogramm.
        /// </summary>
        public static bool Apply(string newFile)
        {
            string? exe = Environment.ProcessPath;
            if (exe == null) return false;
            string old = exe + ".alt";
            try
            {
                if (File.Exists(old)) File.Delete(old);
                File.Move(exe, old);
                try { File.Move(newFile, exe); }
                catch
                {
                    File.Move(old, exe); // zurück wie vorher
                    throw;
                }
                Process.Start(new ProcessStartInfo(exe, "--nach-update") { UseShellExecute = false });
                return true;
            }
            catch (Exception ex)
            {
                App.Log("Update einspielen: " + ex.Message);
                return false;
            }
        }
    }
}
