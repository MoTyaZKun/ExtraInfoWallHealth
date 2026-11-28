using System;
using System.Collections.Generic;
using Barotrauma;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MoreInfoWalls
{
    internal sealed class WallHealthRenderer
    {
        private const double WallRefreshSeconds = 0.5;
        private const double VisibilityRefreshSeconds = 0.1;
        private const double InsideConfirmationSeconds = 0.15;
        private const float DisplayThreshold = 0.9999f;
        private const float FadeStartDistance = 400f;
        private const float FadeEndDistance = 800f;
        private const float BarOpacity = 0.30f;
        private const float CursorFadeInnerDistance = 100f;
        private const float CursorFadeRange = 120f;
        private const float MinimumCursorOpacity = 0.15f;
        private const float ScreenMargin = 60f;
        private static readonly Vector2 BarSize = new Vector2(60f, 20f);

        private readonly WallHealthSettings settings;
        private readonly List<Structure> walls = new List<Structure>();
        private readonly List<TrackedRepairBar> repairBars = new List<TrackedRepairBar>();
        private readonly Dictionary<(Structure Wall, int Section, int Sample), bool> visibility = new();
        private readonly Predicate<Fixture> outsideOccluder;

        private Character repairBarOwner;
        private HUDProgressBar progressBar;
        private Submarine cachedSubmarine;
        private Character insideCharacter;
        private Submarine insideSubmarine;
        private double showInsideAfter;
        private ISpatialEntity visibilityObserver;
        private Submarine observerSubmarine;
        private double nextVisibilityRefresh;
        private int cachedWallCount;
        private double nextRefresh;
        private bool reportedDrawError;

        private readonly record struct TrackedRepairBar(int Key, Structure Wall, int Section, HUDProgressBar Bar);

        public WallHealthRenderer(WallHealthSettings settings)
        {
            this.settings = settings;
            outsideOccluder = fixture => fixture.Body.UserData != cachedSubmarine && BlocksSight(fixture);
        }

        public void TrackRepairBar(Character character, Structure wall, int section)
        {
            if (character == null || character != Character.Controlled || wall?.Submarine == null)
            {
                return;
            }

            int key = GetRepairBarKey(wall, section);
            if (!character.HUDProgressBars.TryGetValue(key, out HUDProgressBar bar)) { return; }

            if (repairBarOwner != character)
            {
                repairBars.Clear();
                repairBarOwner = character;
            }

            var tracked = new TrackedRepairBar(key, wall, section, bar);
            for (int index = 0; index < repairBars.Count; index++)
            {
                if (repairBars[index].Key != key) { continue; }
                repairBars[index] = tracked;
                return;
            }
            repairBars.Add(tracked);
        }

        public void UpdateRepairBarPositions(Character character)
        {
            if (repairBars.Count == 0) { return; }
            if (character != Character.Controlled || repairBarOwner != character)
            {
                repairBars.Clear();
                repairBarOwner = null;
                return;
            }

            for (int index = repairBars.Count - 1; index >= 0; index--)
            {
                TrackedRepairBar tracked = repairBars[index];
                Submarine submarine = tracked.Wall.Submarine;
                if (submarine == null || tracked.Wall.Removed || tracked.Section < 0 ||
                    tracked.Section >= tracked.Wall.SectionCount || tracked.Bar.FadeTimer <= 0f ||
                    !character.HUDProgressBars.TryGetValue(tracked.Key, out HUDProgressBar current) ||
                    !ReferenceEquals(current, tracked.Bar))
                {
                    repairBars.RemoveAt(index);
                    continue;
                }

                // The stock bar is created relative to the welder. Follow the repaired wall through fade-out.
                tracked.Bar.WorldPosition = tracked.Wall.SectionPosition(tracked.Section) + submarine.DrawPosition;
            }
        }

        private static int GetRepairBarKey(Structure wall, int section) => wall.ID * 1000 + section;

        public void Draw(SpriteBatch spriteBatch, Character character, Camera camera)
        {
            if (camera == null || character == null || character != Character.Controlled ||
                character.Removed || character.IsDead)
            {
                return;
            }

            Submarine submarine = character.Submarine;
            if (!CanDrawAtCharacterPosition(character, submarine)) { return; }
            submarine ??= Submarine.FindClosest(character.WorldPosition, ignoreOutposts: true, teamType: character.TeamID)
                ?? Submarine.MainSub;
            if (submarine == null) { return; }

            try
            {
                RefreshWalls(submarine);
                progressBar ??= new HUDProgressBar(Vector2.Zero, null, GUIStyle.Red, GUIStyle.Green, textTag: "")
                {
                    Size = BarSize
                };

                var viewport = new Rectangle(0, 0, GameMain.GraphicsWidth, GameMain.GraphicsHeight);
                Vector2 submarineDrawPosition = submarine.DrawPosition;
                Vector2 characterPositionInSubmarine = character.WorldPosition - submarine.Position;
                Vector2 cursorPosition = camera.ScreenToWorld(PlayerInput.MousePosition);
                var vanillaBars = character.HUDProgressBars;
                bool fairPlay = settings.FairPlayMode;
                ISpatialEntity observer = character;
                bool outside = character.Submarine != submarine;
                if (fairPlay)
                {
                    var head = character.AnimController?.GetLimb(LimbType.Head);
                    if (head is { IsSevered: false, Removed: false }) { observer = head; }
                    if (Timing.TotalTime >= nextVisibilityRefresh || visibilityObserver != observer ||
                        observerSubmarine != character.Submarine)
                    {
                        visibility.Clear();
                        visibilityObserver = observer;
                        observerSubmarine = character.Submarine;
                        nextVisibilityRefresh = Timing.TotalTime + VisibilityRefreshSeconds;
                    }
                }

                foreach (Structure wall in walls)
                {
                    if (wall.Removed || wall.Submarine != submarine || wall.Indestructible || !wall.HasDamage)
                    {
                        continue;
                    }

                    float damageRange = wall.MaxHealth - wall.Prefab.MinHealth;
                    if (!(damageRange > 0f)) { continue; }

                    for (int index = 0; index < wall.SectionCount; index++)
                    {
                        float damage = wall.SectionDamage(index);
                        if (!(damage > 0f)) { continue; }

                        float health = Math.Clamp(1f - damage / damageRange, 0f, 1f);
                        if (health >= DisplayThreshold) { continue; }

                        Vector2 section = wall.SectionPosition(index);
                        Vector2 position = section + submarineDrawPosition;
                        Vector2 screen = camera.WorldToScreen(position);
                        if (!(screen.X >= -ScreenMargin && screen.X < viewport.Width + ScreenMargin &&
                            screen.Y >= -ScreenMargin && screen.Y < viewport.Height + ScreenMargin))
                        {
                            continue;
                        }

                        float opacity = GetBarOpacity(Vector2.Distance(characterPositionInSubmarine, section));
                        if (opacity <= 0f) { continue; }

                        // RepairTool uses this key for the game's own bar for a wall section.
                        if (vanillaBars.Count > 0 &&
                            vanillaBars.TryGetValue(GetRepairBarKey(wall, index), out HUDProgressBar nativeBar) &&
                            nativeBar.FadeTimer > 0f)
                        {
                            continue;
                        }

                        if (fairPlay && !IsSectionVisible(observer, wall, index, section, camera, viewport, outside))
                        {
                            continue;
                        }

                        progressBar.WorldPosition = position;
                        progressBar.Progress = health;
                        progressBar.FadeTimer = opacity * GetCursorOpacity(Vector2.Distance(cursorPosition, position));
                        progressBar.Draw(spriteBatch, camera);
                    }
                }
            }
            catch (Exception ex)
            {
                if (!reportedDrawError)
                {
                    reportedDrawError = true;
                    LuaCsLogger.LogError($"[More Info Walls] Could not draw wall health bars: {ex}");
                }
            }
        }

        private static float GetBarOpacity(float distance) =>
            BarOpacity * Math.Clamp((FadeEndDistance - distance) / (FadeEndDistance - FadeStartDistance), 0f, 1f);

        private static float GetCursorOpacity(float distance) =>
            MathHelper.Lerp(MinimumCursorOpacity, 1f,
                Math.Clamp((distance - CursorFadeInnerDistance) / CursorFadeRange, 0f, 1f));

        private bool IsSectionVisible(ISpatialEntity observer, Structure wall, int index,
            Vector2 section, Camera camera, Rectangle viewport, bool outside)
        {
            Vector2 subPosition = wall.Submarine.Position;
            Vector2 subDrawPosition = wall.Submarine.DrawPosition;

            if (Visible(section, 0)) { return true; }

            Rectangle rect = wall.Rect;
            Rectangle segment = wall.GetSection(index).rect;
            bool horizontal = wall.IsHorizontal;
            float angle = -wall.BodyRotation + (horizontal ? 0f : MathHelper.PiOver2);
            Vector2 axis = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            Vector2 normal = new Vector2(-axis.Y, axis.X);
            float scale = horizontal ? wall.BodyWidth / Math.Max(1, rect.Width) :
                wall.BodyHeight / Math.Max(1, rect.Height);
            float sectionOffset = horizontal ? segment.Center.X - rect.Center.X :
                (segment.Y - segment.Height / 2f) - (rect.Y - rect.Height / 2f);
            if (horizontal ? wall.FlippedX : wall.FlippedY) { sectionOffset = -sectionOffset; }

            Vector2 bodyCenter = wall.Position + axis * (sectionOffset * scale) + wall.BodyOffset * wall.Scale;
            if (Vector2.Dot(observer.WorldPosition - subPosition - bodyCenter, normal) < 0f) { normal = -normal; }
            float thickness = horizontal ? wall.BodyHeight : wall.BodyWidth;

            // Aim just inside the facing surface so a grazing ray does not have to enter through the previous section.
            Vector2 face = bodyCenter + normal * MathF.Max(0f, thickness * 0.5f - 1f);
            Vector2 sideways = axis * ((horizontal ? segment.Width : segment.Height) * scale * 0.35f);
            return Visible(face, 1) || Visible(face - sideways, 2) || Visible(face + sideways, 3);

            bool Visible(Vector2 point, int sample)
            {
                if (!viewport.Contains(camera.WorldToScreen(point + subDrawPosition))) { return false; }
                var key = (wall, index, sample);
                if (!visibility.TryGetValue(key, out bool visible))
                {
                    visible = CanSeePoint(observer, wall, index, point, point + subPosition, outside ? outsideOccluder : null);
                    visibility[key] = visible;
                }
                return visible;
            }
        }

        private static bool CanSeePoint(ISpatialEntity observer, Structure wall, int index,
            Vector2 section, Vector2 worldPosition, Predicate<Fixture> outsideOccluder)
        {
            Vector2 direction = ConvertUnits.ToSimUnits(worldPosition - observer.WorldPosition);
            if (outsideOccluder != null &&
                Submarine.CheckVisibility(observer.SimPosition, observer.SimPosition + direction,
                    blocksVisibilityPredicate: outsideOccluder) != null)
            {
                return false;
            }

            // Submarine fixtures are in a separate physics space from the exterior.
            Vector2 target = ConvertUnits.ToSimUnits(section);
            Body hit = Submarine.CheckVisibility(target - direction, target, blocksVisibilityPredicate: BlocksSight);
            return hit == null || (ReferenceEquals(hit.UserData, wall) &&
                wall.FindSectionIndex(ConvertUnits.ToDisplayUnits(Submarine.LastPickedPosition), clamp: true) == index);
        }

        private static bool BlocksSight(Fixture fixture) => fixture.Body.UserData is not Structure { CastShadow: false };

        private bool CanDrawAtCharacterPosition(Character character, Submarine submarine)
        {
            if (!settings.OnlyOnSubmarine)
            {
                insideCharacter = null;
                insideSubmarine = null;
                return true;
            }

            // The physics attachment can outlast the character's presence in a room near an exit.
            if (submarine == null || Hull.FindHull(character.WorldPosition, character.CurrentHull)?.Submarine != submarine)
            {
                insideCharacter = null;
                insideSubmarine = null;
                return false;
            }

            double now = Timing.TotalTime;
            if (insideCharacter != character || insideSubmarine != submarine)
            {
                insideCharacter = character;
                insideSubmarine = submarine;
                showInsideAfter = now + InsideConfirmationSeconds;
            }
            return now >= showInsideAfter;
        }

        public void Reset()
        {
            walls.Clear();
            insideCharacter = null;
            insideSubmarine = null;
            repairBars.Clear();
            visibility.Clear();
            visibilityObserver = null;
            observerSubmarine = null;
            repairBarOwner = null;
            cachedSubmarine = null;
            nextRefresh = 0;
            progressBar = null;
        }

        private void RefreshWalls(Submarine submarine)
        {
            double now = Timing.TotalTime;
            int wallCount = Structure.WallList.Count;
            if (submarine == cachedSubmarine && wallCount == cachedWallCount && now < nextRefresh)
            {
                return;
            }

            walls.Clear();
            if (submarine != cachedSubmarine) { visibility.Clear(); }
            foreach (Structure wall in Structure.WallList)
            {
                if (wall.Submarine == submarine && !wall.Removed && !wall.Indestructible)
                {
                    walls.Add(wall);
                }
            }

            cachedSubmarine = submarine;
            cachedWallCount = wallCount;
            nextRefresh = now + WallRefreshSeconds;
        }
    }
}
