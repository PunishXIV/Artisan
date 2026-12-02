using Artisan.IPC;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using ECommons.ImGuiMethods;
using System;
using System.Numerics;

namespace Artisan.UI
{
    /// <summary>
    ///     Every "restock from retainers" action goes through <see cref="Restock"/>. Standing at a summoning
    ///     bell, the restock simply runs. Out of reach of one, but with one in sight and vnavmesh able to
    ///     path to it, the player is asked whether to walk over first; the restock then runs on arrival.
    /// </summary>
    internal class BellPromptWindow : Window
    {
        private const string Id = "###ArtisanBellPrompt";

        /// <summary>Give up if the bell hasn't been reached after this long.</summary>
        private const long WalkTimeoutMs = 90_000;

        private static BellPromptWindow? instance;

        private static Action? pending;
        private static bool walking;
        private static long walkStartedAt;
        private static long arrivedAt;
        private static Vector3 bellPosition;

        /// <summary>How close to the bell to walk, in yalms.</summary>
        private const float StopDistance = 1f;

        public BellPromptWindow() : base(Id, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse)
        {
            instance = this;
            IsOpen = false;
            RespectCloseHotkey = true;
        }

        /// <summary>Whether the player is being asked about, or is on the way to, a bell.</summary>
        public static bool Active => pending is not null;

        /// <summary>Whether a bell is in sight that vnavmesh could take the player to.</summary>
        private static bool CanWalkToBell => VNavmesh.IsEnabled() && VNavmesh.IsReady() && RetainerInfo.GetNearestRetainerBell() != null;

        /// <summary>Whether a restock could go ahead right now: at a bell, or able to walk to one.</summary>
        public static bool BellAvailable => !Player.Available || RetainerInfo.GetReachableRetainerBell() != null || CanWalkToBell;

        /// <summary>Runs a restock, offering to walk to the nearest bell first if the player isn't at one.</summary>
        public static void Restock(Action restock)
        {
            if (!Player.Available || RetainerInfo.GetReachableRetainerBell() != null)
            {
                restock();
                return;
            }

            if (instance is null || !CanWalkToBell)
            {
                Notify.Error(CraftingStrings.UnableToRestockFromRetainersNoSummoning);
                return;
            }

            Cancel();
            pending = restock;
            instance.WindowName = $"{ListsStrings.BellPromptTitle}{Id}";
            instance.Position = NearMouse(new Vector2(Theme.Px(420f), Theme.Px(150f)));
            instance.PositionCondition = ImGuiCond.Appearing;
            instance.IsOpen = true;
            instance.BringToFront();
        }

        /// <summary>
        ///     Where to open a prompt so that it sits by the thing that was just clicked, kept on screen.
        /// </summary>
        /// <param name="roughSize">About how big the window will be, for keeping it inside the screen.</param>
        internal static Vector2 NearMouse(Vector2 roughSize)
        {
            var viewport = ImGui.GetMainViewport();
            var wanted = ImGui.GetMousePos() - new Vector2(Theme.Px(24f), Theme.Px(16f));
            var max = viewport.Pos + viewport.Size - roughSize;
            return new Vector2(
                MathF.Max(viewport.Pos.X, MathF.Min(wanted.X, max.X)),
                MathF.Max(viewport.Pos.Y, MathF.Min(wanted.Y, max.Y)));
        }

        private static void StartWalking()
        {
            var bell = RetainerInfo.GetNearestRetainerBell();
            if (bell is null)
            {
                Fail();
                return;
            }

            bellPosition = bell.Position;
            if (!VNavmesh.PathfindAndMoveCloseTo(bellPosition, false, StopDistance))
            {
                Fail();
                return;
            }

            walking = true;
            walkStartedAt = Environment.TickCount64;
            arrivedAt = 0;
            Svc.Framework.Update -= Tick;
            Svc.Framework.Update += Tick;
        }

        private static void Tick(IFramework framework)
        {
            if (!walking)
            {
                Svc.Framework.Update -= Tick;
                return;
            }

            var now = Environment.TickCount64;
            // Arrived once within a yalm of the bell, or once vnavmesh has taken the player as close as the
            // mesh allows and the bell can be used from there
            var elapsedSoFar = now - walkStartedAt;
            var atBell = Player.Available && Vector3.Distance(Player.Position, bellPosition) <= StopDistance + 0.25f;
            var pathDone = elapsedSoFar > 1500 && !VNavmesh.IsBusy();
            if (Player.Available && RetainerInfo.GetReachableRetainerBell() != null && (atBell || pathDone || arrivedAt != 0))
            {
                // Stop, then give the character a moment to come to rest before using the bell
                if (arrivedAt == 0)
                {
                    VNavmesh.Stop();
                    arrivedAt = now;
                    return;
                }
                if (now - arrivedAt < 300)
                    return;

                var restock = pending;
                Cancel();
                restock?.Invoke();
                return;
            }

            arrivedAt = 0;
            var elapsed = now - walkStartedAt;
            // vnavmesh going idle short of the bell means the path failed or something else stopped it
            if (!Player.Available || elapsed > WalkTimeoutMs || (elapsed > 1500 && !VNavmesh.IsBusy()))
                Fail();
        }

        private static void Fail()
        {
            Cancel();
            Notify.Error(ListsStrings.CouldNotReachBell);
        }

        /// <summary>Stops any walk in progress and forgets the restock that was waiting on it.</summary>
        public static void Cancel()
        {
            if (walking)
                VNavmesh.Stop();

            walking = false;
            pending = null;
            Svc.Framework.Update -= Tick;
            if (instance is not null)
                instance.IsOpen = false;
        }

        public override void OnClose()
        {
            if (walking || pending is not null)
                Cancel();
        }

        public override void PreDraw() => Theme.PushForWindow();

        public override void PostDraw() => Theme.PopForWindow();

        public override void Draw()
        {
            if (pending is null)
            {
                IsOpen = false;
                return;
            }

            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Theme.Px(380f));
            if (walking)
            {
                ImGui.TextUnformatted(ListsStrings.WalkingToBell);
            }
            else
            {
                var bell = RetainerInfo.GetNearestRetainerBell();
                if (bell is null || !Player.Available)
                {
                    ImGui.PopTextWrapPos();
                    Cancel();
                    return;
                }

                var distance = Vector3.Distance(bell.Position, Player.Position);
                ImGui.TextUnformatted(string.Format(ListsStrings.BellPromptText, distance.ToString("0")));
            }
            ImGui.PopTextWrapPos();

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            if (!walking)
            {
                if (ImGui.Button(ListsStrings.WalkThere))
                    StartWalking();
                ImGui.SameLine();
            }

            if (ImGui.Button(ListsStrings.Cancel))
                Cancel();
        }
    }
}
