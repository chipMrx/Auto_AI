using System;
using System.IO;

namespace FbAutoPoster.Services
{
    public static class AppPaths
    {
        private static readonly Lazy<string> ResolvedRoot = new(ResolveWritableRoot);

        public static string AppDataRoot => ResolvedRoot.Value;
        public static string DataDirectory => Path.Combine(AppDataRoot, "data");
        public static string ProfileDirectory => Path.Combine(AppDataRoot, "fb_profile");
        public static string YouTubeProfileDirectory => Path.Combine(AppDataRoot, "yt_profile");

        private static string ResolveWritableRoot()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (CanWriteToDirectory(baseDir))
            {
                return baseDir;
            }

            string localAppData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AutoPoster");
            Directory.CreateDirectory(localAppData);
            return localAppData;
        }

        private static bool CanWriteToDirectory(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, $".write_probe_{Guid.NewGuid():N}.tmp");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
