using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Glasleiste
{
    /// <summary>
    /// Lautstärke einer einzelnen App ändern (wie im Windows-Lautstärkemixer),
    /// nicht die vom ganzen PC.
    /// </summary>
    public static class AppVolume
    {
        // ---------- Windows-Audio-Schnittstellen ----------
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            int GetAudioSessionControl(IntPtr guid, int flags, out IntPtr control);
            int GetSimpleAudioVolume(IntPtr guid, int flags, out IntPtr volume);
            int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            int GetCount(out int count);
            int GetSession(int index, out IAudioSessionControl2 session);
        }

        [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            // IAudioSessionControl
            int GetState(out int state);
            int GetDisplayName(IntPtr name);
            int SetDisplayName(IntPtr name, IntPtr ctx);
            int GetIconPath(IntPtr path);
            int SetIconPath(IntPtr path, IntPtr ctx);
            int GetGroupingParam(IntPtr guid);
            int SetGroupingParam(IntPtr guid, IntPtr ctx);
            int RegisterAudioSessionNotification(IntPtr n);
            int UnregisterAudioSessionNotification(IntPtr n);
            // IAudioSessionControl2
            int GetSessionIdentifier(IntPtr id);
            int GetSessionInstanceIdentifier(IntPtr id);
            int GetProcessId(out uint pid);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6F0B3BB3C4F0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            int SetMasterVolume(float level, ref Guid ctx);
            int GetMasterVolume(out float level);
            int SetMute(bool mute, ref Guid ctx);
            int GetMute(out bool mute);
        }

        /// <summary>Vereinfachter Name zum Vergleichen, z. B. "Spotify.exe" → "spotify".</summary>
        private static string Simplify(string s)
        {
            s = s.Trim().ToLowerInvariant();
            int bang = s.LastIndexOf('!');
            if (bang >= 0) s = s[..bang];
            s = Path.GetFileName(s);
            if (s.EndsWith(".exe")) s = s[..^4];
            return s;
        }

        /// <summary>
        /// Ändert die Lautstärke der App, die zur Musik gehört, um <paramref name="delta"/> (z. B. +0.05).
        /// Gibt die neue Lautstärke (0..1) zurück, oder null, wenn die App nicht gefunden wurde.
        /// </summary>
        public static float? Change(string sourceApp, float delta)
        {
            if (string.IsNullOrWhiteSpace(sourceApp)) return null;
            string want = Simplify(sourceApp);
            if (want.Length < 3) return null;

            var volumes = new List<ISimpleAudioVolume>();
            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                if (enumerator.GetDefaultAudioEndpoint(0 /* Wiedergabe */, 1 /* Multimedia */, out var device) != 0) return null;
                var iid = typeof(IAudioSessionManager2).GUID;
                device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out object o);
                var manager = (IAudioSessionManager2)o;
                manager.GetSessionEnumerator(out var sessions);
                sessions.GetCount(out int count);

                for (int i = 0; i < count; i++)
                {
                    sessions.GetSession(i, out var session);
                    session.GetProcessId(out uint pid);
                    if (pid == 0) continue;
                    string name;
                    try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName.ToLowerInvariant(); }
                    catch { continue; }
                    if (name.Length < 3) continue;
                    // Passt der Prozess zur Musik-Quelle? (z. B. "spotify" in "SpotifyAB.SpotifyMusic_…")
                    if (want.Contains(name) || name.Contains(want))
                        volumes.Add((ISimpleAudioVolume)session);
                }
            }
            catch (Exception ex)
            {
                App.Log("App-Lautstärke: " + ex.Message);
                return null;
            }
            if (volumes.Count == 0) return null;

            // Browser haben oft mehrere Audio-Teile: alle gleich einstellen
            volumes[0].GetMasterVolume(out float current);
            float next = Math.Clamp(current + delta, 0f, 1f);
            var ctx = Guid.Empty;
            foreach (var v in volumes)
            {
                v.SetMasterVolume(next, ref ctx);
                if (next > 0) v.SetMute(false, ref ctx);
            }
            return next;
        }
    }
}
