using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Glasleiste
{
    /// <summary>Deine Einstellungen, gespeichert unter %AppData%\Glasleiste\settings.json.</summary>
    public sealed class Settings
    {
        public bool HideWindowsTaskbar { get; set; } = true;
        public bool Magnify { get; set; } = true;
        public bool AutoUpdate { get; set; } = true;
        /// <summary>"glas" = Glasleiste ersetzt Windows-Leiste, "windows" = normale Windows-Leiste.</summary>
        public string Mode { get; set; } = "glas";
        public double GlowStrength { get; set; } = 0.8; // 0 .. 1
        public double GlassTint { get; set; } = 0.5;    // 0 .. 1
        public string GlassStyle { get; set; } = "fluessig"; // "fluessig" oder "matt"
        public bool AutoHide { get; set; } = true;
        /// <summary>Unscharfes Glas hinter der Leiste (aus = dunkle, perfekt runde Leiste ohne Unschärfe).</summary>
        public bool Blur { get; set; } = false; // Windows zeichnet die Unschärfe eckig, die Ecken schauen dann hervor
        /// <summary>Testmodus: neue Ideen ausprobieren. Aus = Original.</summary>
        public bool TestMode { get; set; } = false;
        public double MagnifyStrength { get; set; } = 0.6; // 0.1 .. 1.0
        public string Accent { get; set; } = "#5940E7";
        /// <summary>Programme in der Leiste, in dieser Reihenfolge. Leer = noch nie eingerichtet.</summary>
        public List<PinnedItem>? PinnedItems { get; set; }

        public static string Folder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Glasleiste");
        private static string FilePath => Path.Combine(Folder, "settings.json");

        public static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
            }
            catch (Exception ex) { App.Log("Einstellungen laden: " + ex.Message); }
            return new Settings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { App.Log("Einstellungen speichern: " + ex.Message); }
        }
    }
}
