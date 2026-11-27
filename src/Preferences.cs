using System;
using System.IO;
using System.Web.Script.Serialization;

namespace AmplifierTuner
{
    internal static class Preferences
    {
        private static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AmplifierTuner", "settings.json"); }
        }

        public static AppPreferences Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var preferences = new JavaScriptSerializer().Deserialize<AppPreferences>(File.ReadAllText(FilePath));
                    preferences.Tuning.Validate();
                    preferences.Port.Validate();
                    if (preferences.Cat == null) preferences.Cat = new CatSettings();
                    try { preferences.Cat.Validate(false); }
                    catch (ArgumentException) { preferences.Cat = new CatSettings(); }
                    if (preferences.PhonePort < 1024 || preferences.PhonePort > 65535) throw new ArgumentException();
                    return preferences;
                }
            }
            catch { /* Invalid/unreadable settings fall back to disconnected defaults. */ }
            return new AppPreferences();
        }

        public static void Save(AppPreferences preferences)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            string temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(preferences));
            if (File.Exists(FilePath)) File.Replace(temporary, FilePath, null);
            else File.Move(temporary, FilePath);
        }
    }
}
