using System;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.LuaCs;
using Barotrauma.LuaCs.Data;
using HarmonyLib;
using Microsoft.Xna.Framework.Graphics;

namespace MoreInfoWalls
{
    public sealed class WallHealthPlugin : IAssemblyPlugin
    {
        private static WallHealthPlugin active;

        private Harmony harmony;
        private WallHealthUI ui;
        private WallHealthRenderer renderer;

        public IConfigService ConfigService { get; set; }
        public IPluginManagementService PluginService { get; set; }

        public void PreInitPatching() { }

        public void Initialize() { }

        public void OnLoadCompleted()
        {
            if (active != null) { return; }

            WallHealthSettings settings = WallHealthSettings.Load();
            ISettingBase<string> hudButtonStyle = null;
            if (ConfigService != null && PluginService != null &&
                PluginService.TryGetPackageForPlugin<WallHealthPlugin>(out ContentPackage package))
            {
                ConfigService.TryGetConfig(package, "HudButtonStyle", out hudButtonStyle);
            }
            ui = new WallHealthUI(settings, hudButtonStyle);
            renderer = new WallHealthRenderer(settings);
            harmony = new Harmony("moreinfowalls.wallhealth");

            try
            {
                harmony.PatchAll(typeof(WallHealthPlugin).Assembly);
                active = this;
            }
            catch (Exception ex)
            {
                Dispose();
                LuaCsLogger.LogError($"[More Info Walls] Could not install HUD hooks: {ex}");
            }
        }

        public void Dispose()
        {
            if (ReferenceEquals(active, this)) { active = null; }
            harmony?.UnpatchSelf();
            harmony = null;
            ui?.Dispose();
            ui = null;
            renderer?.Reset();
            renderer = null;
        }

        [HarmonyPatch(typeof(GameScreen), nameof(GameScreen.AddToGUIUpdateList))]
        private static class GameScreenGuiPatch
        {
            private static void Postfix() => active?.ui.Register();
        }

        [HarmonyPatch(typeof(GameScreen), nameof(GameScreen.Deselect))]
        private static class GameScreenDeselectPatch
        {
            private static void Postfix()
            {
                active?.ui.Dispose();
                active?.renderer.Reset();
            }
        }

        [HarmonyPatch(typeof(GUI), nameof(GUI.TogglePauseMenu), new Type[0])]
        private static class PauseMenuPatch
        {
            private static bool Prefix() => active?.ui.TryHandleEscape() != true;
        }

        [HarmonyPatch(typeof(RepairTool), "FixStructureProjSpecific",
            typeof(Character), typeof(float), typeof(Structure), typeof(int))]
        private static class RepairToolWallPatch
        {
            private static void Postfix(Character user, Structure targetStructure, int sectionIndex) =>
                active?.renderer.TrackRepairBar(user, targetStructure, sectionIndex);
        }

        [HarmonyPatch(typeof(CharacterHUD), nameof(CharacterHUD.Draw),
            typeof(SpriteBatch), typeof(Character), typeof(Camera))]
        private static class CharacterHudPatch
        {
            private static void Prefix(SpriteBatch spriteBatch, Character character, Camera cam)
            {
                active?.renderer.UpdateRepairBarPositions(character);
                if (active?.ui.ShouldDrawBars == true)
                {
                    active.renderer.Draw(spriteBatch, character, cam);
                }
            }
        }
    }
}
