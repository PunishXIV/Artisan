using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using ECommons.DalamudServices;
using System;
using System.Linq;
using System.Numerics;

namespace Artisan.UI
{
    /// <summary>
    ///     The "what's new" pop-up, holding a history of patch notes, newest first. Shown once, the first
    ///     time the plugin is loaded after an update that brought new notes; closing it by any means marks
    ///     them as read. Someone installing Artisan for the first time has nothing to compare against and
    ///     never sees it.
    ///
    ///     To add notes for a new release, add a <see cref="Release"/> to the top of <see cref="History"/>
    ///     with an <see cref="Release.Id"/> of its own. The window shows one release at a time, with a
    ///     dropdown to look back through every release. A release is current only while the plugin's
    ///     version is below its <see cref="Release.HideFrom"/>: the newest current release is the one the
    ///     pop-up announces and the window opens on. Past that, it stays in the dropdown as history.
    /// </summary>
    internal class PatchNotesWindow : Window
    {
        /// <summary>One release's notes.</summary>
        /// <param name="Id">Names this set of notes. Never change it once released: players who have read it are matched by it.</param>
        /// <param name="Version">The release's version, always shown to three parts (e.g. 5.0.1).</param>
        /// <param name="HideFrom">The notes are current (announced by the pop-up, opened by default) only while the plugin's version is lower than this.</param>
        /// <param name="Sections">
        ///     Headings, each with the changes beneath it. Each is a lookup into <see cref="PatchNotesStrings"/>
        ///     rather than the text itself, so it follows the language Artisan is set to, even after a change.
        /// </param>
        private sealed record Release(string Id, Version Version, Version HideFrom, Section[] Sections)
        {
            /// <summary>The version as shown: three parts, missing ones as 0, so 5.0 reads "v5.0.0".</summary>
            public string Label => $"v{Math.Max(0, Version.Major)}.{Math.Max(0, Version.Minor)}.{Math.Max(0, Version.Build)}";
        }

        /// <summary>A heading with the changes beneath it.</summary>
        /// <param name="Heading">The heading, looked up when drawn.</param>
        /// <param name="Changes">The changes, each with the setting it describes, if any.</param>
        private sealed record Section(Func<string> Heading, Change[] Changes)
        {
            /// <summary>A section whose changes have no setting of their own.</summary>
            public Section(Func<string> heading, Func<string>[] changes)
                : this(heading, changes.Select(c => new Change(c)).ToArray()) { }
        }

        /// <summary>One change.</summary>
        /// <param name="Text">The note, looked up when drawn.</param>
        /// <param name="Control">
        ///     Drawn right beneath the note, lined up with its text: a way to act on what it describes
        ///     (turn the new option on, say) without going to find it.
        /// </param>
        private sealed record Change(Func<string> Text, Action? Control = null);

        /// <summary>The running plugin's version.</summary>
        private static Version CurrentVersion => typeof(PatchNotesWindow).Assembly.GetName().Version ?? new Version(0, 0);

        /// <summary>A version to three parts, missing ones as 0, so 5.0.2 and 5.0.2.0 compare as equal.</summary>
        private static Version ThreeParts(Version v) => new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));

        /// <summary>
        ///     The releases up to the running version, newest first. Notes written ahead of a release stay out of
        ///     sight until the plugin's version reaches them.
        /// </summary>
        private static Release[] Released => History.Where(r => ThreeParts(r.Version) <= ThreeParts(CurrentVersion)).ToArray();

        /// <summary>The newest release still current at the running version, or null when none is.</summary>
        private static Release? Latest => Released.FirstOrDefault(r => CurrentVersion < r.HideFrom);

        /// <summary>True while there is any release to look back on.</summary>
        public static bool HasNotes => Released.Length > 0;

        /// <summary>
        ///     Names the newest current notes. A player is shown the pop-up when the notes they last read are a
        ///     different set. Empty when no release is current, and then the pop-up never opens by itself.
        /// </summary>
        public static string NotesId => Latest?.Id ?? string.Empty;

        private static string LocalizedWindowName => $"{PatchNotesStrings.WindowTitle}###ArtisanPatchNotes";

        /// <summary>The label of the button in the main window that brings the notes back.</summary>
        public static string ButtonLabel => PatchNotesStrings.ButtonLabel;

        private static PatchNotesWindow? instance;

        /// <summary>Set when the notes were asked for by hand, so they show even at the title screen.</summary>
        private bool requested;

        /// <summary>The release being shown, as an index into <see cref="Released"/>.</summary>
        private int selected;

        /// <summary>Shows the notes again, whether or not they have been read.</summary>
        public static void Show()
        {
            if (instance is null || !HasNotes)
                return;

            instance.requested = true;
            instance.IsOpen = true;
            instance.BringToFront();
        }

        /// <summary>
        ///     Every release's notes, newest first. The text lives in <c>Resources/PatchNotes/PatchNotesStrings*.resx</c>,
        ///     one file per language. Where a note names something in Artisan's UI (a setting, a tab), the name is
        ///     passed in from that UI's own strings so the two can never disagree.
        /// </summary>
        private static readonly Release[] History =
        [
            new("5.0.3", new Version(5, 0, 3), new Version(5, 0, 4, 0),
            [
                new(() => PatchNotesStrings.HeadingCraftingLists,
                [
                    () => string.Format(PatchNotesStrings.V503Knightshopper, ListsStrings.Ingredients, ListsStrings.SendTo, ListsStrings.AddAllToKnightshopperList),
                    () => string.Format(PatchNotesStrings.V503SendTo, ListsStrings.Ingredients, ListsStrings.SendTo, ListsStrings.ExportMenu),
                ]),
            ]),
            new("5.0.2", new Version(5, 0, 2), new Version(5, 0, 3, 0),
            [
                new(() => PatchNotesStrings.HeadingCraftingLists,
                [
                    () => string.Format(PatchNotesStrings.V502IngredientsByLocation, ListsStrings.SortByLocation, ListsStrings.Gathered, ListsStrings.SourceFishing, ListsStrings.Ingredients),
                    () => string.Format(PatchNotesStrings.V502WhereToBuy, ListsStrings.WhereToBuy),
                    () => string.Format(PatchNotesStrings.V502DroppedBy, ListsStrings.DroppedBy),
                    () => string.Format(PatchNotesStrings.V502Desynthesis, ListsStrings.DesynthesisedFrom, ListsStrings.SourceDesynthesis),
                    () => string.Format(PatchNotesStrings.V502MoreSources, ListsStrings.SourceGardening, ListsStrings.SourceOther,
                        ListsStrings.SourceSpecialContent, ListsStrings.HowToGet),
                    () => string.Format(PatchNotesStrings.V502MoreVendors, ListsStrings.WhereToBuy, ListsStrings.SourceFishing),
                ]),
                new(() => PatchNotesStrings.HeadingWhileCrafting,
                [
                    new Change(() => string.Format(PatchNotesStrings.V502ExpectedResult, CraftingStrings.ExpectedResult, RaphaelCacheStrings.Quality)),
                    new Change(() => string.Format(PatchNotesStrings.V502StandardLookahead, SolversStrings.StandardRecipeSolver, CommonStrings.Settings,
                        SettingsStrings.StandardRecipeSolverSettings, SettingsStrings.StandardSolverLookahead), DrawStandardLookaheadToggle),
                    new Change(() => string.Format(PatchNotesStrings.V502DynamicOpener, SolversStrings.StandardRecipeSolver, CommonStrings.Settings,
                        SettingsStrings.StandardRecipeSolverSettings, SettingsStrings.StandardDynamicOpener, Skills.MuscleMemory.NameOfAction(), Skills.Reflect.NameOfAction(), SettingsStrings.StandardOpener),
                        DrawStandardOpener),
                    new Change(() => string.Format(PatchNotesStrings.V502ExpertLookahead, SolversStrings.ExpertRecipeSolver, CommonStrings.Settings,
                        SettingsStrings.ExpertRecipeSolverSettings, SettingsStrings.ExpertSolverLookahead), DrawExpertLookaheadToggle),
                    new Change(() => string.Format(PatchNotesStrings.V502ProgressOnlyUnlock, CommonStrings.Settings, SettingsStrings.GeneralSettings, SettingsStrings.ProgressOnlyToUnlockQuickSynth, CommonStrings.Endurance)),
                ]),
                new(() => PatchNotesStrings.HeadingLanguages,
                [
                    new Change(() => string.Format(PatchNotesStrings.V502GameLanguage, CommonStrings.Settings, SettingsStrings.GeneralSettings, SettingsStrings.Language, SettingsStrings.GameLanguage), DrawLanguages),
                ]),
                new(() => PatchNotesStrings.HeadingMisc,
                [
                    new Change(() => string.Format(PatchNotesStrings.V502CrystalHighlight, CommonStrings.Settings, SettingsStrings.UISettings, SettingsStrings.HighlightMissingCrystals)),
                    new Change(() => string.Format(PatchNotesStrings.V502ResetData, CommonStrings.Settings, SettingsStrings.ResetData,
                        SettingsStrings.ResetAllCosmicExplorationRecipeConfigs, SettingsStrings.GeneralSettings)),
                    new Change(() => string.Format(PatchNotesStrings.V502PatchNotesSetting, CommonStrings.Settings, SettingsStrings.UISettings,
                        SettingsStrings.ShowPatchNotesAfterUpdate, PatchNotesStrings.ButtonLabel), DrawShowOnUpdateToggle),
                ]),
            ]),
            new("5.0.1", new Version(5, 0, 1), new Version(5, 0, 2, 0),
            [
                new(() => PatchNotesStrings.HeadingNewLook,
                [
                    () => PatchNotesStrings.V501LightTheme,
                    () => string.Format(PatchNotesStrings.V501UISpacing, CommonStrings.Settings, SettingsStrings.UISettings, SettingsStrings.UISpacing,
                        SettingsStrings.UISpacingCompact, SettingsStrings.UISpacingDense),
                ]),
                new(() => PatchNotesStrings.HeadingCraftingLists,
                [
                    () => string.Format(PatchNotesStrings.V501ListProgressBars, CommonStrings.Settings, CommonStrings.ListSettings, SettingsStrings.ListProgressBarsFinishedOnly),
                ]),
            ]),
            new("ui-overhaul", new Version(5, 0, 0), new Version(5, 1, 0, 0),
            [
                new(() => PatchNotesStrings.HeadingNewLook,
                [
                    () => PatchNotesStrings.V500Redesign,
                    () => PatchNotesStrings.V500AccentColour,
                    () => PatchNotesStrings.V500SettingsSearch,
                    () => string.Format(PatchNotesStrings.V500Tabs, CommonStrings.ListBuilder, CommonStrings.FCWorkshops),
                ]),
                new(() => PatchNotesStrings.HeadingLanguages,
                [
                    () => PatchNotesStrings.V500Languages,
                    () => PatchNotesStrings.V500LanguageDefault,
                ]),
                new(() => PatchNotesStrings.HeadingCraftingLists,
                [
                    () => PatchNotesStrings.V500ListEditor,
                    () => string.Format(PatchNotesStrings.V500Ingredients, ListsStrings.Ingredients),
                    () => PatchNotesStrings.V500Preflight,
                    () => PatchNotesStrings.V500BellWalk,
                    () => PatchNotesStrings.V500TimeRemaining,
                ]),
                new(() => PatchNotesStrings.HeadingSimulator,
                [
                    () => string.Format(PatchNotesStrings.V500SimulatorMerged, SimulatorStrings.MassSimulation),
                ]),
                new(() => PatchNotesStrings.HeadingMacros,
                [
                    () => PatchNotesStrings.V500MacroSim,
                    () => string.Format(PatchNotesStrings.V500MacroSimAssumptions, MacrosStrings.Normal),
                    () => PatchNotesStrings.V500MacroSimNoRecipe,
                    () => PatchNotesStrings.V500MacroList,
                ]),
                new(() => PatchNotesStrings.HeadingWhileCrafting,
                [
                    () => string.Format(PatchNotesStrings.V500NextActionToast, SimulatorStrings.NextAction),
                    () => PatchNotesStrings.V500HotbarHighlight,
                    () => PatchNotesStrings.V500CompactCraftingWindow,
                ]),
                new(() => PatchNotesStrings.HeadingMisc,
                [
                    () => PatchNotesStrings.V500Controller,
                    () => PatchNotesStrings.V500EquipmentFix,
                    () => PatchNotesStrings.V500RestockSmarter,
                ]),
                new(() => PatchNotesStrings.HeadingRemoved,
                [
                    () => PatchNotesStrings.V500ScriptSolverRemoved,
                ]),
                new(() => PatchNotesStrings.HeadingForOtherPlugins,
                [
                    () => PatchNotesStrings.V500IpcEnglishNames,
                ]),
            ]),
        ];

        public PatchNotesWindow() : base(LocalizedWindowName, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings)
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
            IsOpen = P.Config.ShowPatchNotesOnUpdate && Latest is not null && P.Config.PatchNotesSeen != NotesId;
        }

        // Nothing to show it over at the title screen, and it would be gone again before anyone was playing
        public override bool DrawConditions() => HasNotes && (requested || Svc.ClientState.IsLoggedIn);

        public override void PreDraw()
        {
            // The title follows the language too; the ### part keeps the window the same one
            WindowName = LocalizedWindowName;
            Theme.PushForWindow();
        }

        public override void PostDraw() => Theme.PopForWindow();

        public override void OnOpen()
        {
            // Open on the newest current release, or the newest of all when none is current
            selected = Latest is { } latest ? Array.IndexOf(Released, latest) : 0;

            // In the middle of the screen, where a one-off announcement won't be missed
            var viewport = ImGui.GetMainViewport();
            Position = viewport.Pos + (viewport.Size - Size!.Value * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale) / 2f;
            PositionCondition = ImGuiCond.Appearing;
        }

        public override void OnClose()
        {
            requested = false;
            if (Latest is null || P.Config.PatchNotesSeen == NotesId)
                return;

            P.Config.PatchNotesSeen = NotesId;
            P.Config.Save();
        }

        public override void Draw()
        {
            using var content = Theme.WindowContent();
            Theme.TitleBarAccent();

            var released = Released;
            selected = Math.Clamp(selected, 0, released.Length - 1);
            DrawReleaseHeader(released);

            // The notes scroll; the header and the button stay put around them
            var footer = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y;
            if (ImGui.BeginChild("##PatchNotes", new Vector2(0, -footer)))
                DrawSections(released[selected]);
            ImGui.EndChild();

            ImGui.Separator();
            var width = Theme.Px(120f);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - width);
            if (ImGui.Button(CommonStrings.Close, new Vector2(width, 0)))
                IsOpen = false;
        }

        private static string ReleaseLabel(Release[] released, int index) =>
            index == 0 ? string.Format(PatchNotesStrings.LatestReleaseX, released[index].Label) : released[index].Label;

        /// <summary>The shown release's version as a heading, with a dropdown of every release beside it.</summary>
        private void DrawReleaseHeader(Release[] released)
        {
            var release = released[selected];

            // The version, larger than body text, in a font built at that size so it stays sharp
            var label = release.Label;
            Vector2 size;
            using (Fonts.Large.Push())
                size = ImGui.CalcTextSize(label);
            var rowHeight = MathF.Max(size.Y, ImGui.GetFrameHeight());
            var pos = ImGui.GetCursorScreenPos();
            using (Fonts.Large.Push())
                ImGui.GetWindowDrawList().AddText(pos + new Vector2(0, (rowHeight - size.Y) / 2f), Theme.U32(Theme.Text), label);
            ImGui.Dummy(new Vector2(size.X, rowHeight));

            if (released.Length > 1)
            {
                var comboWidth = Theme.Px(170f);
                ImGui.SameLine(ImGui.GetContentRegionMax().X - comboWidth);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (rowHeight - ImGui.GetFrameHeight()) / 2f);
                ImGui.SetNextItemWidth(comboWidth);
                if (ImGui.BeginCombo("###PatchNotesRelease", ReleaseLabel(released, selected)))
                {
                    for (var i = 0; i < released.Length; i++)
                    {
                        if (ImGui.Selectable(ReleaseLabel(released, i), i == selected))
                            selected = i;
                        if (i == selected)
                            ImGui.SetItemDefaultFocus();
                    }
                    ImGui.EndCombo();
                }
            }

            Theme.GradientDivider();
        }

        /// <summary>A release's sections, each heading with its changes beneath.</summary>
        private static void DrawSections(Release release)
        {
            foreach (var section in release.Sections)
            {
                Widgets.GroupLabel(section.Heading());
                foreach (var change in section.Changes)
                {
                    ImGui.Bullet();
                    ImGui.SameLine();
                    ImGui.TextWrapped(change.Text());
                    DrawControl(change.Control);
                }

                ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
            }
        }

        /// <summary>A note's setting, lined up with the text of the bullets above it.</summary>
        private static void DrawControl(Action? control)
        {
            if (control == null)
                return;
            var indent = ImGui.GetTreeNodeToLabelSpacing();
            ImGui.Indent(indent);
            control();
            ImGui.Unindent(indent);
        }

        // The settings below are the same ones as in their settings cards

        private static void DrawStandardLookaheadToggle()
        {
            if (Widgets.ToggleSwitchLabeled($"{SettingsStrings.StandardSolverLookahead}###patchNotesLookahead", ref P.Config.StandardSolverLookahead))
                P.Config.Save();
        }

        private static void DrawStandardOpener()
        {
            if (PluginUI.DrawStandardOpener("patchNotesStandardOpener"))
                P.Config.Save();
        }

        private static void DrawExpertLookaheadToggle()
        {
            if (Widgets.ToggleSwitchLabeled($"{SettingsStrings.ExpertSolverLookahead}###patchNotesExpertLookahead", ref P.Config.ExpertSolverLookahead))
                P.Config.Save();
        }

        private static void DrawLanguages()
        {
            if (PluginUI.DrawLanguages("patchNotesLanguage"))
                P.Config.Save();
        }

        private static void DrawShowOnUpdateToggle()
        {
            if (Widgets.ToggleSwitchLabeled($"{SettingsStrings.ShowPatchNotesAfterUpdate}###patchNotesShowOnUpdate", ref P.Config.ShowPatchNotesOnUpdate))
                P.Config.Save();
        }
    }
}
