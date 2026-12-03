using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace MoreInfoWalls
{
    internal sealed partial class WallHealthUI
    {
        private const int LegacyButtonWidth = 80;
        private const int LegacyButtonHeight = 22;
        private const int LegacyGearSize = 18;
        private const int LegacyGearGap = 4;
        private static readonly Color LegacyBorder = new Color(255, 255, 255, 80);
        private readonly Dictionary<int, GUIFont> legacyLabelFonts = new Dictionary<int, GUIFont>();
        private LanguageIdentifier legacyLabelLanguage;

        private GUIButton BuildLegacyToolbar(RectTransform canvas)
        {
            toolbar = new GUIFrame(new RectTransform(
                Size(LegacyGearSize + LegacyGearGap + LegacyButtonWidth, LegacyButtonHeight),
                canvas, isFixedSize: true), style: null, color: Color.Transparent)
            {
                CanBeFocused = false
            };

            var toggleTransform = new RectTransform(Size(LegacyButtonWidth, LegacyButtonHeight),
                toolbar.RectTransform, Anchor.CenterLeft, isFixedSize: true)
            {
                AbsoluteOffset = new Point(Pixels(LegacyGearSize + LegacyGearGap), 0)
            };
            wallsButton = LegacyControl(toggleTransform);
            wallsButton.Font = GUIStyle.SmallFont;
            wallsButton.TextBlock.OverflowClip = true;
            wallsButton.OutlineColor = LegacyBorder;

            GUIButton gear = LegacyControl(new RectTransform(Size(LegacyGearSize, LegacyGearSize),
                toolbar.RectTransform, Anchor.CenterLeft, isFixedSize: true));
            gear.Color = new Color(38, 38, 38, 210);
            gear.HoverColor = new Color(65, 105, 125, 220);
            gear.PressedColor = gear.HoverColor;
            gear.OutlineColor = LegacyBorder;
            new GUIImage(new RectTransform(new Vector2(0.72f), gear.RectTransform, Anchor.Center),
                style: "GUIButtonSettings", scaleToFit: true) { CanBeFocused = false };
            return gear;
        }

        private void ApplyLegacyButtonColors(ToolbarState state)
        {
            (Color color, Color hover) = state switch
            {
                ToolbarState.Enabled or ToolbarState.Hotkey => (new Color(30, 90, 50, 220), new Color(45, 120, 70, 240)),
                ToolbarState.Hidden => (new Color(90, 30, 30, 220), new Color(120, 45, 45, 240)),
                _ => (new Color(60, 60, 60, 220), new Color(80, 80, 80, 240))
            };
            wallsButton.Color = color;
            wallsButton.HoverColor = hover;
            wallsButton.PressedColor = hover;
        }

        private static GUIButton LegacyControl(RectTransform transform)
        {
            return new GUIButton(transform, LocalizedString.EmptyString, style: "GUIButtonSmallFreeScale");
        }

        private void SetLegacyLabel(LocalizedString text)
        {
            wallsButton.Font = GUIStyle.SmallFont;
            wallsButton.Text = text;
            GUITextBlock label = wallsButton.TextBlock;
            string caption = label.Text.SanitizedString.Value;
            float availableWidth = Math.Max(5f, label.Rect.Width - label.Padding.X - label.Padding.Z);
            if (label.TextSize.X <= availableWidth ||
                GUIStyle.SmallFont.GetFontForStr(caption) is not ScalableFont originalFont) { return; }

            // Match the stock button's fitted size with glyphs rasterized at whole pixels.
            float fittedScale = Math.Max(0.1f, availableWidth / label.TextSize.X) - 0.01f;
            int pixelSize = Math.Max(1, (int)Math.Round(originalFont.Size * fittedScale));
            for (; pixelSize > 0; pixelSize--)
            {
                if (!legacyLabelFonts.TryGetValue(pixelSize, out GUIFont font))
                {
                    font = CreateCompactFont(pixelSize);
                    if (font == null) { return; }
                    legacyLabelFonts.Add(pixelSize, font);
                }

                if (font.GetFontForStr(caption) is not ScalableFont face) { return; }
                // Set the native size before the dynamic font rasterizes this script's glyphs.
                if (face.Size != (uint)pixelSize) { face.Size = (uint)pixelSize; }
                if (face.MeasureString(caption).X <= availableWidth)
                {
                    wallsButton.Font = font;
                    return;
                }
            }
        }

        private void DisposeLegacyLabelFonts()
        {
            foreach (GUIFont font in legacyLabelFonts.Values)
            {
                if (font.Prefabs.ActivePrefab is GUIFontPrefab prefab) { font.Prefabs.Remove(prefab); }
            }
            legacyLabelFonts.Clear();
        }
    }
}
