using System;
using System.Globalization;
using System.IO;
using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace MoreInfoWalls
{
    internal sealed class WallHealthSettings
    {
        public bool HotkeyMode { get; private set; }
        public bool BarsVisible { get; set; } = true;
        public bool FairPlayMode { get; set; }
        public bool OnlyOnSubmarine { get; set; }
        public Keys ShowKey { get; set; } = Keys.LeftAlt;
        public Vector2? ToolbarAnchor { get; set; }

        public void SetHotkeyMode(bool enabled)
        {
            if (HotkeyMode && !enabled) { BarsVisible = true; }
            HotkeyMode = enabled;
        }

        public static WallHealthSettings Load()
        {
            var settings = new WallHealthSettings();
            try
            {
                string path = GetSettingsPath();
                if (!File.Exists(path)) { return settings; }

                XElement root = XElement.Load(path);
                if (root.Name != "MoreInfoWalls")
                {
                    throw new FormatException("Expected a MoreInfoWalls settings element.");
                }

                bool legacyEnabled = ReadBool(root, "modenabled", true);
                bool hasHotkeyMode = bool.TryParse((string)root.Attribute("hotkeymode"), out bool hotkeyMode);
                settings.BarsVisible = (hasHotkeyMode || legacyEnabled) &&
                    ReadBool(root, "barsvisible", settings.BarsVisible);
                settings.HotkeyMode = hasHotkeyMode ? hotkeyMode : legacyEnabled && !settings.BarsVisible;
                settings.FairPlayMode = ReadBool(root, "fairplaymode", settings.FairPlayMode);
                settings.OnlyOnSubmarine = ReadBool(root, "onlyonsubmarine", settings.OnlyOnSubmarine);
                if (Enum.TryParse((string)root.Attribute("hotkeytoshow"), true, out Keys key) && IsBindable(key))
                {
                    settings.ShowKey = key;
                }

                float x = ReadCoordinate(root, "anchorx");
                float y = ReadCoordinate(root, "anchory");
                if (IsAnchorCoordinate(x) && IsAnchorCoordinate(y))
                {
                    settings.ToolbarAnchor = new Vector2(x, y);
                }
            }
            catch (Exception ex)
            {
                LuaCsLogger.LogError($"[More Info Walls] Could not load settings: {ex.Message}");
            }

            return settings;
        }

        public void Save()
        {
            string temporaryPath = null;
            try
            {
                string path = GetSettingsPath();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

                var root = new XElement("MoreInfoWalls",
                    new XAttribute("anchorx", ToolbarAnchor?.X ?? -1f),
                    new XAttribute("anchory", ToolbarAnchor?.Y ?? -1f),
                    new XAttribute("hotkeymode", HotkeyMode),
                    new XAttribute("barsvisible", BarsVisible),
                    new XAttribute("fairplaymode", FairPlayMode),
                    new XAttribute("onlyonsubmarine", OnlyOnSubmarine),
                    new XAttribute("hotkeytoshow", ShowKey));

                root.Save(temporaryPath);
                File.Move(temporaryPath, path, overwrite: true);
                temporaryPath = null;
            }
            catch (Exception ex)
            {
                LuaCsLogger.LogError($"[More Info Walls] Could not save settings: {ex.Message}");
            }
            finally
            {
                if (temporaryPath != null)
                {
                    try { File.Delete(temporaryPath); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        public static bool IsBindable(Keys key) =>
            key != Keys.None && key != Keys.Escape && Enum.IsDefined(key);

        private static string GetSettingsPath()
        {
            string playerConfig = Path.GetFullPath(GameSettings.PlayerConfigPath);
            return Path.Combine(Path.GetDirectoryName(playerConfig), "MoreInfoWalls", "settings.xml");
        }

        private static bool ReadBool(XElement root, string name, bool fallback) =>
            bool.TryParse((string)root.Attribute(name), out bool value) ? value : fallback;

        private static float ReadCoordinate(XElement root, string name)
        {
            return float.TryParse((string)root.Attribute(name), NumberStyles.Float,
                CultureInfo.InvariantCulture, out float value) ? value : -1f;
        }

        private static bool IsAnchorCoordinate(float value) => value >= 0f && value <= 1f;
    }
}
