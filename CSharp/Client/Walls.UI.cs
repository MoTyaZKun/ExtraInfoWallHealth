using System;
using System.Linq;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.LuaCs.Data;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace MoreInfoWalls
{
    internal sealed partial class WallHealthUI : IDisposable
    {
        private const int ToolbarWidth = 132;
        private const int ToolbarHeight = 26;
        private const int PanelWidth = 284;
        private const int PanelHeight = 190;
        private const int PanelInset = 8;
        private const int PanelContentWidth = PanelWidth - 2 * PanelInset;
        private const float CompactFontRatio = 0.88f;
        private const float ToolbarButtonOpacity = 0.72f;
        private const float PanelButtonOpacity = 0.9f;

        private static readonly Color ToolbarSurface = new Color(12, 18, 16, 242);
        private static readonly Color PanelSurface = new Color(1, 2, 1, 242);
        private static readonly Color RowColor = new Color(31, 43, 35, 144);
        private static readonly Color Border = new Color(54, 72, 60);
        private static readonly Color Ink = new Color(228, 215, 169);
        private static readonly Color MutedInk = new Color(154, 167, 152);
        private static readonly Color EnabledInk = new Color(119, 222, 130);
        private static readonly Color HiddenInk = new Color(249, 118, 118);
        private static readonly Color Accent = new Color(171, 192, 161);
        private static readonly Color Highlight = new Color(238, 205, 135);

        private enum MoveMode { Off, Ready, Dragging }
        private enum ToolbarState { Enabled, Hidden, HotkeyReady, Hotkey, Move }

        private readonly WallHealthSettings settings;
        private readonly ISettingBase<string> hudButtonStyle;
        private bool legacyButton;
        private readonly bool repairModEnabled;
        private GUIFrame toolbar;
        private GUIFrame panel;
        private GUIButton wallsButton;
        private GUIButton keyButton;
        private GUIFont compactFont;
        private int compactFontBaseSize;
        private float gameTextScale;
        private ToolbarState? toolbarState;
        private MoveMode moveMode;
        private bool capturingKey;
        private bool wallsButtonPressed;
        private Point dragStart;
        private Point dragOrigin;
        private Point dragPosition;
        private float scale;
        private double escapeHandledAt = double.NaN;

        public WallHealthUI(WallHealthSettings settings, ISettingBase<string> hudButtonStyle)
        {
            this.settings = settings;
            this.hudButtonStyle = hudButtonStyle;
            repairModEnabled = ContentPackageManager.EnabledPackages.Regular.Any(package =>
                package.Name is "More Info Repair" or "Extra Info Repair Markers" or "Extra Info: Repair Markers");
        }

        public bool ShouldDrawBars =>
            CanUseHud && (settings.HotkeyMode ? IsShowKeyHeld : settings.BarsVisible);

        private static bool CanUseHud => !GUI.DisableHUD && !GUI.InputBlockingMenuOpen;
        private GUIFont BodyFont => compactFont ?? GUIStyle.SmallFont;

        private bool IsShowKeyHeld =>
            panel == null && moveMode == MoveMode.Off && GameMain.WindowActive &&
            GUI.KeyboardDispatcher?.Subscriber == null && PlayerInput.KeyDown(settings.ShowKey);

        public void Register()
        {
            if (!CanUseHud)
            {
                if (toolbar != null) { toolbar.Visible = false; }
                ClosePanel();
                moveMode = MoveMode.Off;
                return;
            }

            RectTransform canvas = GUI.Canvas;
            Rectangle bounds = canvas.Rect;
            if (bounds.Width <= 0 || bounds.Height <= 0) { return; }

            float nextScale = Math.Min(Math.Clamp(GUI.Scale, 0.72f, 2.25f),
                Math.Min(bounds.Width / (PanelWidth + 16f), bounds.Height / (PanelHeight + 16f)));
            float nextTextScale = GameSettings.CurrentConfig.Graphics.TextScale;
            float compactSize = GUIStyle.SmallFont.Size * CompactFontRatio / Math.Max(0.01f, nextTextScale);
            int nextFontBaseSize = Math.Max(8, (int)Math.Round(Math.Min(compactSize, 12f * nextScale)));
            bool nextLegacyButton = hudButtonStyle?.Value == "Legacy";

            if (toolbar == null || toolbar.RectTransform.Parent != canvas || Math.Abs(scale - nextScale) > 0.01f ||
                compactFontBaseSize != nextFontBaseSize || gameTextScale != nextTextScale ||
                legacyButton != nextLegacyButton ||
                (nextLegacyButton && legacyLabelLanguage != GameSettings.CurrentConfig.Language))
            {
                bool restorePanel = panel != null;
                Dispose();
                scale = nextScale;
                compactFontBaseSize = nextFontBaseSize;
                gameTextScale = nextTextScale;
                legacyButton = nextLegacyButton;
                legacyLabelLanguage = GameSettings.CurrentConfig.Language;
                compactFont = CreateCompactFont(nextFontBaseSize);
                BuildToolbar(canvas);
                if (restorePanel) { OpenPanel(); }
            }

            TryHandleEscape();
            if (!GameMain.WindowActive)
            {
                FinishKeyCapture();
                moveMode = MoveMode.Off;
            }

            toolbar.Visible = true;
            toolbar.RectTransform.AbsoluteOffset = GetToolbarPosition(bounds);
            UpdateMove(bounds);
            toolbar.RectTransform.AbsoluteOffset = GetToolbarPosition(bounds);
            UpdateKeyCapture();
            RefreshToolbar();

            toolbar.AddToGUIUpdateList(order: 1);
            if (panel != null)
            {
                PositionPanel(bounds);
                panel.AddToGUIUpdateList(order: 1);
            }
        }

        public bool TryHandleEscape()
        {
            if (!PlayerInput.KeyHit(Keys.Escape)) { return false; }
            if (escapeHandledAt == Timing.TotalTime) { return true; }

            if (capturingKey) { FinishKeyCapture(); }
            else if (moveMode != MoveMode.Off) { moveMode = MoveMode.Off; }
            else if (panel != null) { ClosePanel(); }
            else { return false; }

            escapeHandledAt = Timing.TotalTime;
            return true;
        }

        public void Dispose()
        {
            ClosePanel();
            RemoveFrame(ref toolbar);
            if (compactFont?.Prefabs.ActivePrefab is GUIFontPrefab prefab)
            {
                compactFont.Prefabs.Remove(prefab);
            }
            compactFont = null;
            DisposeLegacyLabelFonts();
            wallsButton = null;
            toolbarState = null;
            moveMode = MoveMode.Off;
            wallsButtonPressed = false;
            escapeHandledAt = double.NaN;
        }

        private static GUIFont CreateCompactFont(int size)
        {
            if (GUIStyle.SmallFont.Prefabs.ActivePrefab?.ContentFile is not UIStyleFile styleFile)
            {
                return null;
            }

            const string name = "MoreInfoWallsCompactFont";
            var definition = new XElement(name,
                new XAttribute("file", "Content/Fonts/Exo2-SemiBold.otf"),
                new XAttribute("dynamicloading", true),
                new XElement("override",
                    new XAttribute("language", "Simplified Chinese"),
                    new XAttribute("file", "Content/Fonts/NotoSans/NotoSansCJKsc-Medium.otf"),
                    new XAttribute("dynamicloading", true),
                    new XAttribute("iscjk", true)),
                new XElement("size", new XAttribute("size", size)));

            var font = new GUIFont(name);
            font.Prefabs.Add(new GUIFontPrefab(new ContentXElement(styleFile.ContentPackage, definition), styleFile),
                isOverride: false);
            return font;
        }

        private void BuildToolbar(RectTransform canvas)
        {
            GUIButton gear = legacyButton ? BuildLegacyToolbar(canvas) : BuildModernToolbar(canvas);
            wallsButton.ToolTip = Text("Hud.ToggleTip");
            wallsButton.OnButtonDown = () => wallsButtonPressed = moveMode == MoveMode.Off;
            wallsButton.OnClicked = (_, _) =>
            {
                if (!wallsButtonPressed || moveMode != MoveMode.Off || settings.HotkeyMode) { return false; }
                wallsButtonPressed = false;
                settings.BarsVisible = !settings.BarsVisible;
                settings.Save();
                RefreshToolbar();
                return true;
            };

            gear.ToolTip = Text("Hud.SettingsTip");
            gear.OnClicked = (_, _) =>
            {
                if (moveMode != MoveMode.Off) { moveMode = MoveMode.Off; }
                else if (panel == null) { OpenPanel(); }
                else { ClosePanel(); }
                return true;
            };
        }

        private GUIButton BuildModernToolbar(RectTransform canvas)
        {
            toolbar = new GUIFrame(new RectTransform(Size(ToolbarWidth, ToolbarHeight), canvas, isFixedSize: true),
                style: null, color: ToolbarSurface)
            {
                OutlineColor = Border,
                OutlineThickness = 1f
            };
            wallsButton = Button(toolbar.RectTransform, 2, 2, 102, 22, LocalizedString.EmptyString, ToolbarButtonOpacity);
            GUIButton gear = Button(toolbar.RectTransform, 108, 2, 22, 22, LocalizedString.EmptyString, ToolbarButtonOpacity);
            new GUIImage(new RectTransform(new Vector2(0.6f), gear.RectTransform, Anchor.Center),
                style: "GUIButtonSettings", scaleToFit: true) { CanBeFocused = false };
            return gear;
        }

        private void RefreshToolbar()
        {
            ToolbarState state = ToolbarState.Hidden;
            if (moveMode != MoveMode.Off) { state = ToolbarState.Move; }
            else if (settings.HotkeyMode) { state = IsShowKeyHeld ? ToolbarState.Hotkey : ToolbarState.HotkeyReady; }
            else if (settings.BarsVisible) { state = ToolbarState.Enabled; }

            if (state == toolbarState) { return; }

            toolbarState = state;
            LocalizedString label = state switch
            {
                ToolbarState.HotkeyReady => Text("Panel.Enable"),
                ToolbarState.Enabled when legacyButton => Text("Legacy.Enabled"),
                ToolbarState.Hidden when legacyButton => Text("Legacy.Hidden"),
                _ => Text("Hud." + state)
            };
            wallsButton.ToolTip = state switch
            {
                ToolbarState.Move => Text("Hud.MoveTip"),
                ToolbarState.HotkeyReady or ToolbarState.Hotkey => Text("Panel.EnableTip"),
                _ => Text("Hud.ToggleTip")
            };
            if (legacyButton)
            {
                SetLegacyLabel(label);
                ApplyLegacyButtonColors(state);
                return;
            }

            wallsButton.Text = label;
            Color textColor = state switch
            {
                ToolbarState.Enabled => EnabledInk,
                ToolbarState.Hidden => HiddenInk,
                ToolbarState.Hotkey or ToolbarState.Move => Highlight,
                _ => MutedInk
            };
            wallsButton.TextColor = textColor;
            wallsButton.HoverTextColor = textColor;
            wallsButton.SelectedTextColor = textColor;
        }

        private void OpenPanel()
        {
            panel = new GUIFrame(new RectTransform(Size(PanelWidth, PanelHeight), toolbar.RectTransform.Parent, isFixedSize: true),
                style: null, color: PanelSurface)
            {
                OutlineColor = Border,
                OutlineThickness = 1f
            };

            Frame(panel.RectTransform, 1, 1, PanelWidth - 2, 2, Accent);
            Label(panel.RectTransform, PanelInset, 4, 238, 22, Text("Panel.Title"), Ink, GUIStyle.Font);
            GUIButton close = Button(panel.RectTransform, PanelWidth - PanelInset - 22, 4, 22, 22, "×");
            close.ToolTip = TextManager.Get("Close");
            close.OnClicked = (_, _) => { ClosePanel(); return true; };

            AddToggle(30, "Panel.Enable", settings.HotkeyMode, settings.SetHotkeyMode);
            AddToggle(58, "Panel.FairPlay", settings.FairPlayMode, value => settings.FairPlayMode = value);
            AddToggle(86, "Panel.OnlySub", settings.OnlyOnSubmarine, value => settings.OnlyOnSubmarine = value);

            GUIFrame keyRow = Frame(panel.RectTransform, PanelInset, 114, PanelContentWidth, 28, RowColor);
            Label(keyRow.RectTransform, 8, 0, 106, 28, Text("Panel.Hotkey"), Ink, BodyFont);
            keyButton = Button(keyRow.RectTransform, 120, 3, PanelContentWidth - 124, 22, settings.ShowKey.ToString());
            keyButton.ToolTip = Text("Panel.HotkeyTip");
            keyButton.OnClicked = (_, _) =>
            {
                if (capturingKey) { FinishKeyCapture(); }
                else
                {
                    capturingKey = true;
                    keyButton.Text = Text("Panel.PressKey");
                }
                return true;
            };

            Frame(panel.RectTransform, PanelInset, 148, PanelContentWidth, 1, Border);
            const int actionGap = 6;
            const int actionWidth = (PanelContentWidth - actionGap) / 2;
            GUIButton move = Button(panel.RectTransform, PanelInset, 156, actionWidth, 26, Text("Panel.Move"));
            move.ToolTip = Text("Hud.MoveTip");
            move.OnClicked = (_, _) =>
            {
                ClosePanel();
                wallsButtonPressed = false;
                moveMode = MoveMode.Ready;
                return true;
            };

            GUIButton reset = Button(panel.RectTransform, PanelInset + actionWidth + actionGap, 156, actionWidth, 26,
                Text("Panel.Reset"));
            reset.OnClicked = (_, _) =>
            {
                settings.ToolbarAnchor = null;
                settings.Save();
                return true;
            };
        }

        private void AddToggle(int y, string tag, bool value, Action<bool> set)
        {
            GUIFrame row = Frame(panel.RectTransform, PanelInset, y, PanelContentWidth, 24, RowColor);
            RectTransform transform = At(row.RectTransform, 6, 1, PanelContentWidth - 12, 22);
            Point size = transform.NonScaledSize;
            var tick = new GUITickBox(transform, Text(tag), BodyFont)
            {
                Selected = value,
                TextColor = Ink,
                ToolTip = Text(tag + "Tip")
            };
            // Fit the stock checkbox into the compact settings row.
            tick.Box.RectTransform.MinSize = Point.Zero;
            tick.Box.RectTransform.MaxSize = new Point(size.Y, size.Y);
            transform.MinSize = Point.Zero;
            transform.MaxSize = size;
            transform.Resize(size);
            tick.TextBlock.AutoScaleHorizontal = true;
            tick.OnSelected = _ =>
            {
                set(tick.Selected);
                settings.Save();
                RefreshToolbar();
                return true;
            };
        }

        private void UpdateKeyCapture()
        {
            if (!capturingKey) { return; }

            foreach (Keys key in PlayerInput.GetKeyboardState.GetPressedKeys())
            {
                if (!WallHealthSettings.IsBindable(key) || !PlayerInput.KeyHit(key)) { continue; }
                settings.ShowKey = key;
                settings.Save();
                FinishKeyCapture();
                return;
            }
        }

        private void FinishKeyCapture()
        {
            if (!capturingKey) { return; }
            capturingKey = false;
            if (keyButton != null) { keyButton.Text = settings.ShowKey.ToString(); }
        }

        private void UpdateMove(Rectangle bounds)
        {
            if (moveMode == MoveMode.Off) { return; }
            if (PlayerInput.SecondaryMouseButtonClicked())
            {
                moveMode = MoveMode.Off;
                return;
            }

            Point mouse = PlayerInput.MousePosition.ToPoint();
            if (moveMode == MoveMode.Ready)
            {
                if (PlayerInput.PrimaryMouseButtonDown() && wallsButton.Rect.Contains(mouse))
                {
                    dragStart = mouse;
                    dragOrigin = toolbar.RectTransform.AbsoluteOffset;
                    dragPosition = dragOrigin;
                    moveMode = MoveMode.Dragging;
                }
                return;
            }

            dragPosition = ClampToCanvas(dragOrigin + mouse - dragStart, toolbar.Rect.Size, bounds);
            if (!PlayerInput.PrimaryMouseButtonHeld())
            {
                moveMode = MoveMode.Off;
                if (dragPosition == dragOrigin) { return; }

                Point screenPosition = dragPosition + bounds.Location;
                settings.ToolbarAnchor = new Vector2(
                    screenPosition.X / (float)Math.Max(1, GameMain.GraphicsWidth),
                    screenPosition.Y / (float)Math.Max(1, GameMain.GraphicsHeight));
                settings.Save();
            }
        }

        private Point GetToolbarPosition(Rectangle bounds)
        {
            if (moveMode == MoveMode.Dragging) { return dragPosition; }
            Point size = toolbar.Rect.Size;
            Point position;
            if (settings.ToolbarAnchor is Vector2 anchor)
            {
                position = new Point((int)Math.Round(anchor.X * GameMain.GraphicsWidth),
                    (int)Math.Round(anchor.Y * GameMain.GraphicsHeight)) - bounds.Location;
            }
            else
            {
                int rightInset = Pixels(8);
                if (repairModEnabled && !legacyButton)
                {
                    rightInset += size.X + Pixels(6);
                }
                position = new Point(bounds.Width - size.X - rightInset,
                    HUDLayoutSettings.ButtonAreaTop.Bottom - bounds.Top + Pixels(legacyButton ? 32 : 6));
            }

            return ClampToCanvas(position, size, bounds);
        }

        private void PositionPanel(Rectangle bounds)
        {
            Point position = toolbar.RectTransform.AbsoluteOffset;
            Point size = panel.Rect.Size;
            int gap = Pixels(7);
            int y = position.Y + toolbar.Rect.Height + gap;
            if (y + size.Y > bounds.Height) { y = position.Y - size.Y - gap; }
            panel.RectTransform.AbsoluteOffset = ClampToCanvas(
                new Point(position.X + toolbar.Rect.Width - size.X, y), size, bounds);
        }

        private static Point ClampToCanvas(Point position, Point size, Rectangle bounds) => new Point(
            Math.Clamp(position.X, 0, Math.Max(0, bounds.Width - size.X)),
            Math.Clamp(position.Y, 0, Math.Max(0, bounds.Height - size.Y)));

        private void ClosePanel()
        {
            capturingKey = false;
            keyButton = null;
            RemoveFrame(ref panel);
        }

        private static void RemoveFrame(ref GUIFrame frame)
        {
            if (frame == null) { return; }
            frame.Visible = false;
            frame.RemoveFromGUIUpdateList();
            frame.RectTransform.Parent = null;
            frame = null;
        }

        private GUIButton Button(RectTransform parent, int x, int y, int width, int height, LocalizedString text,
            float opacity = PanelButtonOpacity)
        {
            var button = new GUIButton(At(parent, x, y, width, height), text, style: "GUIButtonSmallFreeScale")
            {
                Font = BodyFont,
                TextColor = Ink
            };
            GUIFrame background = button.Frame;
            float activeOpacity = (1f + opacity) * 0.5f;
            background.Color = WithOpacity(background.Color, opacity);
            background.DisabledColor = WithOpacity(background.DisabledColor, opacity);
            background.HoverColor = WithOpacity(background.HoverColor, activeOpacity);
            background.PressedColor = WithOpacity(background.PressedColor, activeOpacity);
            background.SelectedColor = WithOpacity(background.SelectedColor, activeOpacity);

            int padding = Pixels(4);
            button.TextBlock.Padding = new Vector4(padding, 0f, padding, 0f);
            button.TextBlock.AutoScaleHorizontal = true;
            return button;
        }

        private static Color WithOpacity(Color color, float opacity) =>
            new Color(color.R, color.G, color.B, (byte)Math.Round(color.A * opacity));

        private GUIFrame Frame(RectTransform parent, int x, int y, int width, int height, Color color) =>
            new GUIFrame(At(parent, x, y, width, height), style: null, color: color) { CanBeFocused = false };

        private void Label(RectTransform parent, int x, int y, int width, int height,
            LocalizedString text, Color color, GUIFont font)
        {
            new GUITextBlock(At(parent, x, y, width, height), text, textColor: color, font: font,
                textAlignment: Alignment.CenterLeft)
            {
                CanBeFocused = false,
                AutoScaleHorizontal = true
            };
        }

        private RectTransform At(RectTransform parent, int x, int y, int width, int height) =>
            new RectTransform(Size(width, height), parent, isFixedSize: true) { AbsoluteOffset = Size(x, y) };

        private Point Size(int width, int height) => new Point(Pixels(width), Pixels(height));
        private int Pixels(int value) => (int)Math.Round(value * scale);
        private static LocalizedString Text(string tag) => TextManager.Get("MoreInfoWalls." + tag);
    }
}
