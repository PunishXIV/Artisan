using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using ECommons.DalamudServices;
using System.Numerics;

namespace Artisan.UI
{
    /// <summary>
    ///     The "what's new" pop-up. Shown once, the first time the plugin is loaded after an update that
    ///     brought new notes; closing it by any means marks them as read. Someone installing Artisan for
    ///     the first time has nothing to compare against and never sees it.
    ///
    ///     To show notes for a new release, replace <see cref="Sections"/> and change <see cref="NotesId"/>.
    /// </summary>
    internal class PatchNotesWindow : Window
    {
        /// <summary>Names this set of notes. A player is shown the notes when the one they last read is a different one.</summary>
        public const string NotesId = "ui-overhaul";

        private const string Title = "What's new in Artisan";

        /// <summary>The label of the button in the main window that brings the notes back.</summary>
        public const string ButtonLabel = "What's new";

        private static PatchNotesWindow? instance;

        /// <summary>Set when the notes were asked for by hand, so they show even at the title screen.</summary>
        private bool requested;

        /// <summary>Shows the notes again, whether or not they have been read.</summary>
        public static void Show()
        {
            if (instance is null)
                return;

            instance.requested = true;
            instance.IsOpen = true;
            instance.BringToFront();
        }

        private static readonly (string Heading, string[] Changes)[] Sections =
        [
            ("New look",
            [
                "Artisan's windows have been redesigned with a new dark theme: cards, toggle switches, section headings and a single accent colour.",
                "Choose your accent colour from six presets in settings.",
                "Settings now has a search box that filters the page down to matching options.",
                "All tabs have been updated to fit a better layout, with notable mentions going to List Builder and FC Workshops that have been completely redesigned.",
            ]),
            ("Languages",
            [
                "Artisan is now available in German, French, Japanese, Korean, Simplified Chinese and Traditional Chinese.",
                "By default it follows Dalamud's language; you can pick a different one in settings.",
            ]),
            ("Crafting lists",
            [
                "The list editor has been reworked.",
                "The Ingredients tab now shows what you still need and where to get it, grouped by source, with anything already covered folded away. The classic table is still available as an option.",
                "Starting a list that would run out of a crafted ingredient part-way through now warns you first, and offers to add the missing crafts.",
                "Restocking from retainers when you're away from a summoning bell now offers to walk you to one in sight (requires vnavmesh).",
                "The window shown while a list is running has a time-remaining estimate based on your actual pace.",
            ]),
            ("Simulator",
            [
                "The simulator's old GUI mode and Mass Sims are now merged together."
            ]),
            ("Macros",
            [
                "You can now simulate a macro while you build it: pick a recipe in the macro editor and each step shows the CP and durability it leaves behind.",
                "The simulation assumes Normal condition throughout and that every action succeeds, so it shows the macro's baseline rather than a lucky or unlucky run.",
                "Without a recipe selected, each step shows the CP spent so far.",
                "The macro list shows each macro's step count and CP cost at a glance, and macros can be dragged to reorder.",
            ]),
            ("While crafting",
            [
                "New \"Next Action\" pop-up in Artisan's own style, replacing the game's toasts. You can move it and set how long it stays.",
                "The hotbar highlight for the next action has been completely reworked to be visually more appealing and modern.",
                "The crafting window has a compact mode showing only the header and status.",
            ]),
            ("Misc",
            [
                "Better controller support is available, you can now navigate the native buttons and inputs in the crafting log and other windows.",
                "Fixed an issue where crafts requiring a piece of equipment would not be filled automatically.",
                "Restocking will be a little bit smarter about reducing trips to retainers, looking to withdraw everything from one retainer before going to the next.",
            ]),
            ("Removed",
            [
                "The script solver has been removed. It was broken and too complicated for average users.",
            ]),
            ("For other plugins",
            [
                "IPC calls that take a solver name still accept the English names, whatever language Artisan is displayed in.",
            ]),
        ];

        public PatchNotesWindow() : base($"{Title}###ArtisanPatchNotes", ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings)
        {
            Size = new Vector2(560f, 620f);
            SizeCondition = ImGuiCond.Appearing;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(380f, 300f),
                MaximumSize = new Vector2(900f, 1200f),
            };
            instance = this;
            RespectCloseHotkey = true;
            IsOpen = P.Config.PatchNotesSeen != NotesId;
        }

        // Nothing to show it over at the title screen, and it would be gone again before anyone was playing
        public override bool DrawConditions() => requested || Svc.ClientState.IsLoggedIn;

        public override void PreDraw() => Theme.PushForWindow();

        public override void PostDraw() => Theme.PopForWindow();

        public override void OnOpen()
        {
            // In the middle of the screen, where a one-off announcement won't be missed
            var viewport = ImGui.GetMainViewport();
            Position = viewport.Pos + (viewport.Size - Size!.Value * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale) / 2f;
            PositionCondition = ImGuiCond.Appearing;
        }

        public override void OnClose()
        {
            requested = false;
            if (P.Config.PatchNotesSeen == NotesId)
                return;

            P.Config.PatchNotesSeen = NotesId;
            P.Config.Save();
        }

        public override void Draw()
        {
            Theme.TitleBarAccent();

            // The notes scroll; the button stays put beneath them
            var footer = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y;
            if (ImGui.BeginChild("##PatchNotes", new Vector2(0, -footer)))
            {
                foreach (var (heading, changes) in Sections)
                {
                    Widgets.GroupLabel(heading);
                    foreach (var change in changes)
                    {
                        ImGui.Bullet();
                        ImGui.SameLine();
                        ImGui.TextWrapped(change);
                    }

                    ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
                }
            }
            ImGui.EndChild();

            ImGui.Separator();
            var width = Theme.Px(120f);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - width);
            if (ImGui.Button(CommonStrings.Close, new Vector2(width, 0)))
                IsOpen = false;
        }
    }
}
