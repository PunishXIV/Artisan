using Artisan.Autocraft;
using Artisan.CraftingLists;
using Artisan.CraftingLogic;
using Artisan.FCWorkshops;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.ImGuiMethods;
using Lumina.Excel.Sheets;
using PunishLib.ImGuiMethods;
using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using ThreadLoadImageHandler = ECommons.ImGuiMethods.ThreadLoadImageHandler;

namespace Artisan.UI
{
    unsafe internal class PluginUI : Window
    {
        public event EventHandler<bool>? CraftingWindowStateChanged;
        public ExpertSolverSettingsUI ExpertSettingsUI = new();
        public RaphaelCacheUI RaphaelCacheUI = new();
        public OpenWindow OpenWindow { get; set; }

        private bool craftingVisible = false;
        public bool CraftingVisible
        {
            get { return this.craftingVisible; }
            set { if (this.craftingVisible != value) CraftingWindowStateChanged?.Invoke(this, value); this.craftingVisible = value; }
        }

        public PluginUI() : base($"{P.Name} {P.GetType().Assembly.GetName().Version}###Artisan")
        {
            this.RespectCloseHotkey = false;
            this.SizeConstraints = new()
            {
                MinimumSize = new(250, 100),
                MaximumSize = new(9999, 9999)
            };
            this.TitleBarButtons.Add(new()
            {
                Icon = FontAwesomeIcon.Cog,
                ShowTooltip = () => ImGuiEx.SetTooltip(CommonStrings.OpenConfig),
                Click = (x) => P.PluginUi.IsOpen = true,
            });
            P.ws.AddWindow(this);
        }

        public override void PreDraw() => Theme.PushForWindow();

        public override void PostDraw() => Theme.PopForWindow();

        public void Dispose()
        {

        }

        /// <summary>The sidebar pages in display order, with their icons.</summary>
        private System.Collections.Generic.IEnumerable<(OpenWindow Window, FontAwesomeIcon Icon, string Label)> NavEntries()
        {
            yield return (OpenWindow.Overview, FontAwesomeIcon.Home, CommonStrings.Overview);
            yield return (OpenWindow.Main, FontAwesomeIcon.Cog, CommonStrings.Settings);
            yield return (OpenWindow.Endurance, FontAwesomeIcon.Redo, CommonStrings.Endurance);
            yield return (OpenWindow.Macro, FontAwesomeIcon.ListOl, CommonStrings.Macros);
            if (P.Config.ExpertSolverConfig.EnableExpertProfiles)
                yield return (OpenWindow.ExpertProfiles, FontAwesomeIcon.UserCog, CommonStrings.ExpertProfiles);
            yield return (OpenWindow.RaphaelCache, FontAwesomeIcon.Database, CommonStrings.RaphaelCache);
            yield return (OpenWindow.Assigner, FontAwesomeIcon.Tasks, CommonStrings.RecipeAssigner);
            yield return (OpenWindow.Lists, FontAwesomeIcon.ClipboardList, CommonStrings.CraftingLists);
            yield return (OpenWindow.SpecialList, FontAwesomeIcon.Magic, CommonStrings.ListBuilder);
            yield return (OpenWindow.FCWorkshop, FontAwesomeIcon.Industry, CommonStrings.FCWorkshops);
            yield return (OpenWindow.Simulator, FontAwesomeIcon.Flask, CommonStrings.Simulator);
            yield return (OpenWindow.About, FontAwesomeIcon.InfoCircle, CommonStrings.About);

#if DEBUG
            yield return (OpenWindow.Debug, FontAwesomeIcon.Bug, CommonStrings.DEBUG);
#else
            // Fully qualified: a using for it would look unused in Debug builds and get tidied away
            if (GenericHelpers.IsKeyPressed(ECommons.WindowsFormsReflector.Keys.LControlKey) && GenericHelpers.IsKeyPressed(ECommons.WindowsFormsReflector.Keys.LShiftKey))
                yield return (OpenWindow.Debug, FontAwesomeIcon.Bug, CommonStrings.DEBUG);
#endif
        }

        /// <summary>
        ///     A fixed width that fits the longest page name in the current language, so nothing is cut off
        ///     and the column never needs resizing.
        /// </summary>
        private float SidebarWidth()
        {
            var longest = 0f;
            foreach (var (_, _, label) in NavEntries())
                longest = MathF.Max(longest, ImGui.CalcTextSize(label).X);

            // panel padding + row padding + icon slot + gap + label + row padding + panel padding
            var width = Theme.Px(Theme.Space.Sm) * 2f + Theme.Px(Theme.Space.Md) * 2f + Theme.Px(22f) + Theme.Px(Theme.Space.Sm) + longest;
            return Math.Clamp(width, Theme.Px(170f), Theme.Px(300f));
        }

        /// <summary>The sidebar's own surface: a darker rounded panel with a border and a faint top highlight.</summary>
        private static void DrawSidebarPanel()
        {
            var min = ImGui.GetWindowPos();
            var max = min + ImGui.GetWindowSize();
            var rounding = Theme.Px(Theme.Radius.Lg);
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(min, max, Theme.U32(Theme.Sidebar), rounding);

            // A soft wash of the accent behind the header. It fades in from nothing at the top edge and
            // back out below, so there is no hard line and nothing shows past the rounded corners.
            var washPeak = min.Y + MathF.Min(Theme.Px(56f), (max.Y - min.Y) / 3f);
            var washEnd = min.Y + MathF.Min(Theme.Px(170f), max.Y - min.Y);
            var washClear = Theme.U32(Theme.Accent with { W = 0f });
            var washFull = Theme.U32(Theme.Accent with { W = 0.08f });
            draw.AddRectFilledMultiColor(
                new Vector2(min.X + 1f, min.Y + 1f), new Vector2(max.X - 1f, washPeak),
                washClear, washClear, washFull, washFull);
            draw.AddRectFilledMultiColor(
                new Vector2(min.X + 1f, washPeak), new Vector2(max.X - 1f, washEnd),
                washFull, washFull, washClear, washClear);

            draw.AddRect(min, max, Theme.U32(Theme.Border), rounding, ImDrawFlags.None, 1f);
            Widgets.TopHighlight(draw, min, max, rounding);
        }

        private static bool logoHovered;

        /// <summary>The logo on a soft accent halo, with the plugin name and version beneath it.</summary>
        private static void DrawSidebarHeader()
        {
            var size = Theme.Row(92f) * Theme.RowScale; // shrinks faster than rows: it is only decoration
            var avail = ImGui.GetContentRegionAvail().X;
            // Room above the logo for the halo, which would otherwise be clipped by the top of the panel
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xl)));
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail - size) / 2f));

            var pos = ImGui.GetCursorScreenPos();
            var centre = pos + new Vector2(size / 2f);
            var glow = Anim.Ease(ImGui.GetID("###ArtisanLogoGlow"), logoHovered ? 1f : 0f, 10f);

            // Halo: two offset stacks of translucent discs, one per gradient end, growing on hover
            var draw = ImGui.GetWindowDrawList();
            const int layers = 10;
            var offset = size * 0.10f;
            // Never let a disc reach the panel's edges: a clipped halo shows as a hard line
            var room = MathF.Min(centre.Y - offset - ImGui.GetWindowPos().Y, MathF.Min(centre.X - offset - ImGui.GetWindowPos().X, ImGui.GetWindowPos().X + ImGui.GetWindowSize().X - centre.X - offset)) - Theme.Px(2f);
            var baseRadius = size * 0.18f;
            var reach = MathF.Max(0f, MathF.Min(size * (0.34f + 0.08f * glow), room - baseRadius));
            for (var i = layers; i >= 1; i--)
            {
                var radius = reach * i / layers + baseRadius;
                var alpha = (0.022f + 0.014f * glow) * (1f - (i - 1f) / layers * 0.5f);
                draw.AddCircleFilled(centre + new Vector2(-offset, -offset), radius, Theme.U32(Theme.AccentFrom with { W = alpha }), 48);
                draw.AddCircleFilled(centre + new Vector2(offset, offset), radius, Theme.U32(Theme.AccentTo with { W = alpha }), 48);
            }

            var imagePath = Path.Combine(Svc.PluginInterface.AssemblyLocation.DirectoryName!, "Images/artisan-icon.png");
            if (ThreadLoadImageHandler.TryGetTextureWrap(imagePath, out var logo))
            {
                ImGui.Image(AccentLogo.Get(logo).Handle, new Vector2(size));
                logoHovered = ImGui.IsItemHovered();
                if (logoHovered)
                {
                    ImGui.BeginTooltip();
                    ImGui.Text(CommonStrings.YouAreThe69ThPersonTo);
                    ImGui.EndTooltip();
                }
            }
            else
            {
                ImGui.Dummy(new Vector2(size));
                logoHovered = false;
            }

            // Name, then the version as a badge, both centred
            var name = P.Name;
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail - ImGui.CalcTextSize(name).X) / 2f));
            ImGui.TextUnformatted(name);

            var version = $"v{P.GetType().Assembly.GetName().Version}";
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail - Widgets.BadgeWidth(version)) / 2f));
            Widgets.Badge(version);
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        /// <summary>A row of preset accent colours; clicking one recolours the whole theme. A light/dark toggle ends the row.</summary>
        private static void DrawAccentSwatches()
        {
            var size = Theme.Px(14f);
            var gap = Theme.Px(Theme.Space.Xs);
            var modeGap = Theme.Px(Theme.Space.Sm);
            var total = Theme.AccentPresets.Length * size + (Theme.AccentPresets.Length - 1) * gap + modeGap + size;
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (ImGui.GetContentRegionAvail().X - total) / 2f));
            var dl = ImGui.GetWindowDrawList();
            for (var i = 0; i < Theme.AccentPresets.Length; i++)
            {
                var colour = Theme.AccentPresets[i];
                var pos = ImGui.GetCursorScreenPos();
                if (ImGui.InvisibleButton($"###accent{i}", new Vector2(size, size)))
                {
                    P.Config.AccentColor = colour;
                    P.Config.Save();
                }
                var selected = P.Config.AccentColor == colour;
                var c = ImGui.IsItemHovered() ? Vector4.Lerp(colour, Vector4.One, 0.17f) : colour;
                dl.AddCircleFilled(pos + new Vector2(size / 2f), size / 2f, Theme.U32(c));
                if (selected)
                    dl.AddCircle(pos + new Vector2(size / 2f), size / 2f + Theme.Px(2f), Theme.U32(Theme.Text), 0, Theme.Px(1.5f));
                if (i < Theme.AccentPresets.Length - 1) ImGui.SameLine(0, gap);
            }

            ImGui.SameLine(0, modeGap);
            DrawThemeModeToggle(size);
            ImGui.Spacing();
        }

        /// <summary>A sun (in dark mode) or moon (in light mode) that flips between the light and dark palettes.</summary>
        private static void DrawThemeModeToggle(float size)
        {
            var pos = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton("###themeMode", new Vector2(size, size)))
            {
                P.Config.LightMode = !P.Config.LightMode;
                P.Config.Save();
            }
            var hovered = ImGui.IsItemHovered();
            if (hovered)
                ImGui.SetTooltip(P.Config.LightMode ? CommonStrings.SwitchToDarkTheme : CommonStrings.SwitchToLightTheme);

            var glyph = (P.Config.LightMode ? FontAwesomeIcon.Moon : FontAwesomeIcon.Sun).ToIconString();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var fontSize = ImGui.GetFontSize() * 0.85f;
                var glyphSize = ImGui.CalcTextSize(glyph) * 0.85f;
                var colour = hovered ? Theme.Text : Theme.TextMuted;
                ImGui.GetWindowDrawList().AddText(UiBuilder.IconFont, fontSize, pos + (new Vector2(size) - glyphSize) / 2f, Theme.U32(colour), glyph);
            }
        }

        /// <summary>
        ///     The banner across the top of the main window while Dalamud is on staging: an amber card with a
        ///     warning icon, so it can't be mistaken for anything else or missed.
        /// </summary>
        private static void DrawStagingWarning(string branch)
        {
            var stripe = Theme.Px(4f);

            using (Widgets.Card("stagingWarning", Theme.Space.Md, Theme.Warning with { W = 0.08f }, Theme.Warning with { W = 0.45f }, raised: false))
            {
                // A solid amber stripe down the left edge, over the card's tint, rounded to match its corners
                var cardMin = ImGui.GetWindowPos();
                ImGui.GetWindowDrawList().AddRectFilled(cardMin, cardMin + new Vector2(stripe, ImGui.GetWindowSize().Y),
                    Theme.U32(Theme.Warning), Theme.Px(Theme.Radius.Md), ImDrawFlags.RoundCornersLeft);

                // Clear of the stripe
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + stripe);

                // The icon in a soft amber disc
                var glyph = FontAwesomeIcon.ExclamationTriangle.ToIconString();
                Vector2 glyphSize;
                using (Fonts.LargeIcon.Push())
                    glyphSize = ImGui.CalcTextSize(glyph);
                var disc = MathF.Max(glyphSize.X, glyphSize.Y) * 1.7f;
                var discPos = ImGui.GetCursorScreenPos();
                var draw = ImGui.GetWindowDrawList();
                var centre = discPos + new Vector2(disc / 2f);
                draw.AddCircleFilled(centre, disc / 2f, Theme.U32(Theme.Warning with { W = 0.18f }), 32);
                using (Fonts.LargeIcon.Push())
                    draw.AddText(centre - glyphSize / 2f, Theme.U32(Theme.Warning), glyph);
                ImGui.Dummy(new Vector2(disc));

                // The message beside it, larger than body text, its first line level with the middle of the disc
                ImGui.SameLine(0, Theme.Px(Theme.Space.Md));
                using (Fonts.Large.Push())
                {
                    ImGui.SetCursorPosY(ImGui.GetCursorPosY() + MathF.Max(0f, (disc - ImGui.GetTextLineHeight()) / 2f));
                    using (ImRaii.PushColor(ImGuiCol.Text, Theme.Text))
                    {
                        ImGui.PushTextWrapPos(0f);
                        ImGui.TextUnformatted(string.Format(CommonStrings.DalamudTestingBranchWarning, branch));
                        ImGui.PopTextWrapPos();
                    }
                }
            }

            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        public override void Draw()
        {
            using var content = Theme.WindowContent();
            try
            {
                Theme.TitleBarAccent();

                if (DalamudInfo.TestingBranch is { } branch)
                    DrawStagingWarning(branch);

                var region = ImGui.GetContentRegionAvail();
                var itemSpacing = ImGui.GetStyle().ItemSpacing;

                var topLeftSideHeight = region.Y;

                ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(5f.Scale(), 0));
                try
                {
                    ShowEnduranceMessage();

                    using (var table = ImRaii.Table($"ArtisanTableContainer", 2, ImGuiTableFlags.NoSavedSettings))
                    {
                        if (!table)
                            return;

                        ImGui.TableSetupColumn("##LeftColumn", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize, SidebarWidth());
                        ImGui.TableSetupColumn("##RightColumn", ImGuiTableColumnFlags.WidthStretch);

                        ImGui.TableNextColumn();

                        var regionSize = ImGui.GetContentRegionAvail();

                        var sidebarPad = Theme.Px(Theme.Space.Sm);
                        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(sidebarPad));
                        using (var leftChild = ImRaii.Child($"###ArtisanLeftSide", regionSize with { Y = topLeftSideHeight }, false,
                                   ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.AlwaysUseWindowPadding))
                        {
                            DrawSidebarPanel();
                            DrawSidebarHeader();
                            Theme.GradientDivider();

                            // The nav list scrolls on its own, so the patch notes button and the accent swatches
                            // stay pinned to the bottom
                            var footerHeight = Theme.Px(14f) + ImGui.GetStyle().ItemSpacing.Y * 4f + Theme.Px(1f) + (PatchNotesWindow.HasNotes ? Widgets.NavRowHeight : 0f);
                            using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero))
                            using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(0, Theme.Px(2f))))
                            using (var navChild = ImRaii.Child("###ArtisanNav", new Vector2(0, -footerHeight), false))
                            {
                                var navWidth = ImGui.GetContentRegionAvail().X;
                                foreach (var (window, icon, label) in NavEntries())
                                {
                                    if (Widgets.NavItem($"###nav{window}", icon, label, OpenWindow == window, navWidth))
                                        OpenWindow = window;
                                }

                                Widgets.DrawNavIndicator();
                            }

                            // Not a page of its own: it brings back the pop-up shown after an update. Gone once every
                            // release's notes have dropped out.
                            if (PatchNotesWindow.HasNotes && Widgets.NavItem("###navPatchNotes", FontAwesomeIcon.Bullhorn, PatchNotesWindow.ButtonLabel, false, ImGui.GetContentRegionAvail().X))
                                PatchNotesWindow.Show();

                            // A hairline above the swatches, fading out towards both edges
                            {
                                var p = ImGui.GetCursorScreenPos();
                                var w = ImGui.GetContentRegionAvail().X;
                                var edge = Theme.U32(Theme.BorderStrong with { W = 0f });
                                var mid = Theme.U32(Theme.BorderStrong);
                                var dl = ImGui.GetWindowDrawList();
                                dl.AddRectFilledMultiColor(p, p + new Vector2(w / 2f, Theme.Px(1f)), edge, mid, mid, edge);
                                dl.AddRectFilledMultiColor(p + new Vector2(w / 2f, 0), p + new Vector2(w, Theme.Px(1f)), mid, edge, edge, mid);
                                ImGui.Dummy(new Vector2(w, Theme.Px(1f)));
                            }

                            DrawAccentSwatches();
                        }

                        ImGui.PopStyleVar();
                        ImGui.TableNextColumn();
                        using (var rightChild = ImRaii.Child($"###ArtisanRightSide", Vector2.Zero, false))
                        {
                            switch (OpenWindow)
                            {
                                case OpenWindow.Main:
                                    try
                                    {
                                        DrawMainWindow();
                                    }
                                    finally
                                    {
                                        SettingsSearch.End();
                                    }
                                    break;
                                case OpenWindow.Endurance:
                                    Endurance.Draw();
                                    break;
                                case OpenWindow.Lists:
                                    CraftingListUI.Draw();
                                    break;
                                case OpenWindow.About:
                                    // Drawn by a library component, so it can't be restyled directly; a card gives it
                                    // the same surface as the rest. No side padding: it centres its lines from the
                                    // window's left edge, so any would put them off centre.
                                    using (Widgets.Card("about", 0f))
                                    {
                                        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Lg)));
                                        AboutTab.Draw("Artisan");
                                        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Lg)));
                                    }
                                    break;
                                case OpenWindow.Debug:
                                    DebugTab.Draw();
                                    break;
                                case OpenWindow.Macro:
                                    MacroUI.Draw();
                                    break;
                                case OpenWindow.ExpertProfiles:
                                    ExpertProfilesUI.Draw();
                                    break;
                                case OpenWindow.RaphaelCache:
                                    RaphaelCacheUI.Draw();
                                    break;
                                case OpenWindow.Assigner:
                                    AssignerUI.Draw();
                                    break;
                                case OpenWindow.FCWorkshop:
                                    FCWorkshopUI.Draw();
                                    break;
                                case OpenWindow.SpecialList:
                                    SpecialLists.Draw();
                                    break;
                                case OpenWindow.Overview:
                                    DrawOverview();
                                    break;
                                case OpenWindow.Simulator:
                                    SimulatorUI.Draw();
                                    break;
                                case OpenWindow.None:
                                    break;
                                default:
                                    break;
                            }
                            ;
                        }
                    }
                }
                catch (Exception ex)
                {
                    ex.Log();
                }
                ImGui.PopStyleVar();
            }
            catch { }
        }

        private static string UiSpacingName(UiSpacing spacing) => spacing switch
        {
            UiSpacing.Compact => SettingsStrings.UISpacingCompact,
            UiSpacing.Dense => SettingsStrings.UISpacingDense,
            _ => SettingsStrings.UISpacingComfortable,
        };

        private static string StandardOpenerName(StandardOpener opener) => opener switch
        {
            StandardOpener.Reflect => string.Format(ExpertSolverStrings.SetAlwaysUseX, Skills.Reflect.NameOfAction()),
            StandardOpener.Dynamic => SettingsStrings.StandardDynamicOpener,
            _ => string.Format(ExpertSolverStrings.SetAlwaysUseX, Skills.MuscleMemory.NameOfAction()),
        };

        /// <summary>The standard solver's opener choice, shared by its settings card and the patch notes. True when it changed.</summary>
        internal static bool DrawStandardOpener(string id)
        {
            bool changed = false;
            ImGui.SetNextItemWidth(Theme.Px(250f));
            if (ImGui.BeginCombo($"{SettingsStrings.StandardOpener}###{id}", StandardOpenerName(P.Config.StandardOpener)))
            {
                foreach (var opener in Enum.GetValues<StandardOpener>())
                {
                    if (ImGui.Selectable(StandardOpenerName(opener), P.Config.StandardOpener == opener))
                    {
                        P.Config.StandardOpener = opener;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            ImGuiComponents.HelpMarker(string.Format(SettingsStrings.StandardOpenerHelp, Skills.MuscleMemory.NameOfAction(), Skills.Reflect.NameOfAction(), SettingsStrings.StandardDynamicOpener));
            return changed;
        }

        /// <summary>The language choices, shared by their settings card and the patch notes. True when one changed.</summary>
        internal static bool DrawLanguages(string id)
        {
            SettingsSearch.Row(SettingsStrings.Language);
            var changed = DrawLanguageCombo(SettingsStrings.Language, $"{id}Artisan", SettingsStrings.LanguageAutomatic,
                SettingsStrings.LanguageHelp, Localization.SupportedLanguages, ref P.Config.Language);

            // Regional clients only have game data in their own language, so there is nothing to choose
            if (Localization.SupportedGameLanguages.Any())
            {
                SettingsSearch.Row(SettingsStrings.GameLanguage);
                changed |= DrawLanguageCombo(SettingsStrings.GameLanguage, $"{id}Game", SettingsStrings.GameLanguageAutomatic,
                    SettingsStrings.GameLanguageHelp, Localization.SupportedGameLanguages, ref P.Config.GameLanguage);
            }

            return changed;
        }

        /// <summary>A language dropdown: an automatic choice, then <paramref name="languages"/>. Applies a new choice straight away, and is true when it changed.</summary>
        private static bool DrawLanguageCombo(string label, string id, string automatic, string help,
            System.Collections.Generic.IEnumerable<(string Code, string Name)> languages, ref string selected)
        {
            var current = selected;
            var picked = current;
            ImGui.SetNextItemWidth(Theme.Px(250f));
            if (ImGui.BeginCombo($"{label}###{id}", languages.FirstOrDefault(x => x.Code == current).Name ?? automatic))
            {
                if (ImGui.Selectable(automatic, string.IsNullOrEmpty(current)))
                    picked = string.Empty;

                foreach (var (code, name) in languages)
                {
                    if (ImGui.Selectable(name, current == code))
                        picked = code;
                }

                ImGui.EndCombo();
            }
            ImGuiComponents.HelpMarker(help);

            if (picked == current)
                return false;

            selected = picked;
            Localization.Apply();
            return true;
        }

        private void DrawOverview()
        {
            // Hero: the wordmark, then the welcome text
            using (Widgets.Card("overviewHero", Theme.Space.Lg))
            {
                var wordmark = Path.Combine(Svc.PluginInterface.AssemblyLocation.DirectoryName!, "Images/artisan.png");
                if (ThreadLoadImageHandler.TryGetTextureWrap(wordmark, out var logo) && logo.Height > 0)
                {
                    var height = Theme.Row(90f) * Theme.RowScale;
                    var size = new Vector2(logo.Width * (height / logo.Height), height);
                    var avail = ImGui.GetContentRegionAvail().X;
                    if (size.X > avail) size *= avail / size.X;
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail - size.X) / 2f));
                    ImGui.Image(logo.Handle, size);
                }

                Theme.GradientDivider();
                ImGui.TextWrapped(OverviewStrings.IWouldFirstLikeToThankYou);
                ImGui.Spacing();
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                ImGui.TextWrapped(OverviewStrings.BeforeYouGetStartedWithArtisanWe);
                ImGui.PopStyleColor();
            }

            using (Widgets.Card("overviewModes"))
            {
                OverviewHeader(FontAwesomeIcon.Hammer, OverviewStrings.CraftingModes);
                ImGui.TextWrapped(OverviewStrings.ArtisanFeaturesAnAutomaticActionExecutionMode);
                OverviewImage(Theme.IsLight ? "Images/AutoModeLight.png" : "Images/AutoMode.png");
                ImGui.TextWrapped(OverviewStrings.IfYouDoNotHaveTheAutomatic);
                ImGui.TextWrapped(OverviewStrings.ByClickingTheExecuteRecommendedActionButton);
            }

            using (Widgets.Card("overviewSolvers"))
            {
                OverviewHeader(FontAwesomeIcon.ListOl, OverviewStrings.SolversMacros);
                ImGui.TextWrapped(OverviewStrings.ArtisanByDefaultWillProvideYouWith);
                ImGui.Spacing();
                if (OverviewLink("macro", OverviewStrings.ClickHereToBeTakenToThe))
                    OpenWindow = OpenWindow.Macro;
                ImGui.Spacing();
                ImGui.TextWrapped(OverviewStrings.OnceYouHaveCreatedAMacroYou);
                OverviewImage(Theme.IsLight ? "Images/RecipeWindowExampleLight.png" : "Images/RecipeWindowExample.png");
                ImGui.TextWrapped(OverviewStrings.SelectAMacroYouHaveCreatedFrom);
            }

            using (Widgets.Card("overviewEndurance"))
            {
                OverviewHeader(FontAwesomeIcon.Redo, CommonStrings.Endurance);
                ImGui.TextWrapped(OverviewStrings.ArtisanHasAModeTitledEnduranceMode);
                ImGui.Spacing();
                if (OverviewLink("endurance", OverviewStrings.ClickHereToBeTakenToThe2))
                    OpenWindow = OpenWindow.Endurance;
            }

            using (Widgets.Card("overviewLists"))
            {
                OverviewHeader(FontAwesomeIcon.ClipboardList, CommonStrings.CraftingLists);
                ImGui.TextWrapped(OverviewStrings.ArtisanAlsoHasTheAbilityToCreate);
                ImGui.Spacing();
                if (OverviewLink("lists", OverviewStrings.ClickHereToBeTakenToThe3))
                    OpenWindow = OpenWindow.Lists;
            }

            using (Widgets.Card("overviewQuestions"))
            {
                OverviewHeader(FontAwesomeIcon.QuestionCircle, OverviewStrings.GotQuestions);

                ImGui.TextWrapped(OverviewStrings.IfYouHaveQuestionsAboutThingsNot);
                if (OverviewLink("discord", OverviewStrings.DiscordServer, FontAwesomeIcon.ExternalLinkAlt))
                    Util.OpenLink("https://discord.gg/Zzrcc8kmvy");

                ImGui.Spacing();
                ImGui.TextWrapped(OverviewStrings.YouCanAlsoRaiseIssuesOnOur);
                if (OverviewLink("github", OverviewStrings.GithubPage, FontAwesomeIcon.ExternalLinkAlt))
                    Util.OpenLink("https://github.com/PunishXIV/Artisan");
            }
        }

        /// <summary>A section title with an accent icon and a hairline beneath it.</summary>
        private static void OverviewHeader(FontAwesomeIcon icon, string title)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent))
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(icon.ToIconString());
            }
            ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(title);
            ImGui.Separator();
            ImGui.Spacing();
        }

        /// <summary>
        ///     An example screenshot, centred with a rounded border. Shown at its own size, or scaled down to fit when the window is narrower than the image.
        /// </summary>
        private static void OverviewImage(string relativePath)
        {
            var path = Path.Combine(Svc.PluginInterface.AssemblyLocation.DirectoryName!, relativePath);
            if (!ThreadLoadImageHandler.TryGetTextureWrap(path, out var image) || image.Width <= 0)
                return;

            ImGui.Spacing();
            var size = new Vector2(image.Width, image.Height);
            var avail = ImGui.GetContentRegionAvail().X;
            if (size.X > avail) size *= avail / size.X;
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail - size.X) / 2f));

            var min = ImGui.GetCursorScreenPos();
            var rounding = Theme.Px(Theme.Radius.Sm);
            ImGui.Dummy(size);
            var draw = ImGui.GetWindowDrawList();
            draw.AddImageRounded(image.Handle, min, min + size, Vector2.Zero, Vector2.One, 0xFFFFFFFF, rounding);
            draw.AddRect(min, min + size, Theme.U32(Theme.BorderStrong), rounding, ImDrawFlags.None, 1f);
            ImGui.Spacing();
        }

        /// <summary>A line of accent-coloured text that acts as a link; true on the frame it is clicked.</summary>
        private static bool OverviewLink(string id, string text, FontAwesomeIcon icon = FontAwesomeIcon.ArrowRight)
        {
            var hover = Anim.Ease(ImGui.GetID($"###overviewLink{id}"), overviewLinkHovered == id ? 1f : 0f);
            var colour = Theme.Lerp(Theme.Accent, Theme.AccentHover, hover);

            ImGui.BeginGroup();
            using (ImRaii.PushColor(ImGuiCol.Text, colour))
            {
                using (ImRaii.PushFont(UiBuilder.IconFont))
                    ImGui.TextUnformatted(icon.ToIconString());
                ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                ImGui.TextWrapped(text);
            }
            ImGui.EndGroup();

            var hovered = ImGui.IsItemHovered();
            if (hovered)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                overviewLinkHovered = id;
                var min = ImGui.GetItemRectMin();
                var max = ImGui.GetItemRectMax();
                ImGui.GetWindowDrawList().AddLine(new Vector2(min.X, max.Y), max, Theme.U32(colour with { W = 0.6f }), 1f);
            }
            else if (overviewLinkHovered == id)
            {
                overviewLinkHovered = null;
            }

            return hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        }

        private static string? overviewLinkHovered;

        public static void DrawMainWindow()
        {
            // Stays put while searching, so the search box beneath it doesn't move as you type
            Widgets.PageHeader(Dalamud.Interface.FontAwesomeIcon.Cog, CommonStrings.Settings, SettingsStrings.HereYouCanChangeSomeSettingsArtisan);

            SettingsSearch.Begin();

            // Nested groups are indented twice; a smaller step keeps them from eating the width
            using var indentStep = ImRaii.PushStyle(ImGuiStyleVar.IndentSpacing, Theme.Px(12f));
            bool autoEnabled = P.Config.AutoMode;
            int maxQuality = P.Config.MaxPercentage;
            bool useSpecialist = P.Config.UseSpecialist;
            //bool showEHQ = P.Config.ShowEHQ;
            //bool useSimulated = P.Config.UseSimulatedStartingQuality;

            bool changed = false;

            if (SettingsSearch.Section("settingsGeneral", SettingsStrings.GeneralSettings))
            using (var settingsGeneral = Widgets.CollapsibleCard("settingsGeneral", FontAwesomeIcon.Cog, SettingsStrings.GeneralSettings, forceOpen: SettingsSearch.ForceOpen))
            if (settingsGeneral.Open)
            {
                ImGui.Indent();

                Widgets.GroupLabel(CommonStrings.AutoActionMode);
                ImGui.Indent();

                if (Widgets.ToggleSwitchLabeled(SettingsStrings.AutomaticActionExecutionMode2, ref autoEnabled))
                {
                    P.Config.AutoMode = autoEnabled;
                    P.Config.Save();
                }
                ImGuiComponents.HelpMarker(SettingsStrings.AutomaticallyUseEachRecommendedActionInsteadOf);

                if (autoEnabled)
                {
                    ImGui.Indent();
                    changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.ReplicateMacroDelay, ref P.Config.ReplicateMacroDelay);
                    ImGuiComponents.HelpMarker(SettingsStrings.ThisSettingWillDelayEachAutomaticAction);

                    if (!P.Config.ReplicateMacroDelay)
                    {
                        var delay = P.Config.AutoDelay;
                        ImGui.PushItemWidth(250);
                        SettingsSearch.Row(SettingsStrings.ExecutionDelayMs);
                        if (ImGui.SliderInt(SettingsStrings.ExecutionDelayMs + "###ActionDelay", ref delay, 0, 1000))
                        {
                            if (delay < 0) delay = 0;
                            if (delay > 1000) delay = 1000;

                            P.Config.AutoDelay = delay;
                            P.Config.Save();
                        }
                    }
                    ImGui.Unindent();
                }

                ImGui.Unindent();
                Widgets.GroupLabel(SettingsStrings.Consumables);
                ImGui.Indent();

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.EnforceConsumables, ref P.Config.AbortIfNoFoodPot);
                ImGuiComponents.HelpMarker(SettingsStrings.ArtisanWillRequireTheConfiguredFoodManual);

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.UseConsumablesForTrialCrafts, ref P.Config.UseConsumablesTrial);
                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.UseConsumablesForQuickSynthCrafts, ref P.Config.UseConsumablesQuickSynth);

                ImGui.SetNextItemWidth(32f.Scale());
                SettingsSearch.Row(SettingsStrings.DontUseConsumablesWhenLevelDifferenceWith);
                if (ImGui.InputInt(SettingsStrings.DontUseConsumablesWhenLevelDifferenceWith, ref P.Config.ConsumableLevelGapDifference))
                {
                    if (P.Config.ConsumableLevelGapDifference < 0)
                        P.Config.ConsumableLevelGapDifference = 0;

                    P.Config.Save();
                }

                StringBuilder helper = new("You will not use consumables on crafts below this level for each of the following jobs:\n\n");
                for (uint i = (uint)Job.CRP; i <= (uint)Job.ALC; i++)
                {
                    var j = LuminaSheets.Sheet<ClassJob>().GetRow(i).Abbreviation.ToString().ToUpper();
                    var l = CharacterInfo.JobLevel((Job)i);
                    var d = Math.Max(1, l - P.Config.ConsumableLevelGapDifference);
                    helper.Append($"{j} - {d}\n");
                }
                var maxLevel = LuminaSheets.Sheet<RecipeLevelTable>().Max(x => x.ClassJobLevel);
                ImGuiComponents.HelpMarker(string.Format(SettingsStrings.SetThisToXToDisableX, maxLevel, helper));

                if (SettingsSearch.Header(SettingsStrings.DefaultConsumables))
                {
                    ImGui.Indent();
                    changed |= P.Config.DefaultConsumables.DrawFood();
                    changed |= P.Config.DefaultConsumables.DrawPotion();
                    changed |= P.Config.DefaultConsumables.DrawManual();
                    changed |= P.Config.DefaultConsumables.DrawSquadronManual();
                    ImGui.Unindent();
                }

                ImGui.Unindent();
                Widgets.GroupLabel(SettingsStrings.Repairs);
                ImGui.Indent();

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.PrioritizeNPCRepairsOverSelfRepairs, ref P.Config.PrioritizeRepairNPC);
                ImGuiComponents.HelpMarker(SettingsStrings.WhenRepairingIfARepairNPCIs);

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.DisableEnduranceIfUnableToRepair, ref P.Config.DisableEnduranceNoRepair);
                ImGuiComponents.HelpMarker(SettingsStrings.EnduranceIsWhatContinuesCraftingTheSame);

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.PauseListsIfUnableToRepair, ref P.Config.DisableListsNoRepair);

                ImGui.Unindent();
                Widgets.GroupLabel(SettingsStrings.Sounds);
                ImGui.Indent();

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.PlaySoundAfterFinishingEndurance, ref P.Config.PlaySoundFinishEndurance);
                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.PlaySoundAfterFinishingAList, ref P.Config.PlaySoundFinishList);
                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.PlaySoundOnErrors, ref P.Config.PlaySoundError);

                if (P.Config.PlaySoundFinishEndurance || P.Config.PlaySoundFinishList || P.Config.PlaySoundError)
                {
                    ImGui.PushItemWidth(250);
                    SettingsSearch.Row(SettingsStrings.Volume);
                    changed |= ImGui.SliderFloat(SettingsStrings.Volume, ref P.Config.SoundVolume, 0f, 1f, "%.2f");
                }

                ImGui.Unindent();
                Widgets.GroupLabel(SettingsStrings.Misc);
                ImGui.Indent();

                // Lists and Repeat Crafting both quick synth, so it lives here rather than with either
                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.ProgressOnlyToUnlockQuickSynth, ref P.Config.ProgressOnlyToUnlockQuickSynth);
                ImGuiComponents.HelpMarker(string.Format(SettingsStrings.ProgressOnlyToUnlockQuickSynthHelp, CommonStrings.Endurance, EnduranceStrings.UseQuickSynthesisWherePossible));

                ImGui.PushItemWidth(250);
                changed |= DrawLanguages("settingsLanguage");

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.DisableEnduranceAndPauseListsWhenDuty, ref P.Config.RequestToStopDuty);

                if (P.Config.RequestToStopDuty)
                {
                    changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.ResumeEnduranceAndUnpauseListsWhenDone, ref P.Config.RequestToResumeDuty);

                    if (P.Config.RequestToResumeDuty)
                    {
                        ImGui.PushItemWidth(250);
                        SettingsSearch.Row(SettingsStrings.DelayBeforeResumingSeconds);
                        changed |= ImGui.SliderInt(SettingsStrings.DelayBeforeResumingSeconds, ref P.Config.RequestToResumeDelay, 5, 60);
                    }
                }

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.DisableAutoEquippingRequiredItemsForSpecial, ref P.Config.DontEquipItems);
                ImGuiComponents.HelpMarker(SettingsStrings.ExamplesIncludeTheIxalSocietyQuestAnd);

                ImGui.Unindent();

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 10f));
            }

            if (SettingsSearch.Section("settingsMacro", SettingsStrings.MacroSettings))
            using (var settingsMacro = Widgets.CollapsibleCard("settingsMacro", FontAwesomeIcon.ListOl, SettingsStrings.MacroSettings, forceOpen: SettingsSearch.ForceOpen))
            if (settingsMacro.Open)
            {
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.SkipMacroStepIfUnableToUse, ref P.Config.SkipMacroStepIfUnable);
                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.PreventArtisanFromAutoSolvingAfterMacro, ref P.Config.DisableMacroArtisanRecommendation);
                ImGuiComponents.HelpMarker(SettingsStrings.OnlyAppliesIfTheMacroDoesntFinish);

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 10f));
            }

            if (SettingsSearch.Section("settingsStandard", SettingsStrings.StandardRecipeSolverSettings))
            using (var settingsStandard = Widgets.CollapsibleCard("settingsStandard", FontAwesomeIcon.Calculator, SettingsStrings.StandardRecipeSolverSettings, forceOpen: SettingsSearch.ForceOpen))
            if (settingsStandard.Open)
            {
                string ProgressString = LuminaSheets.AddonSheet[213].Text.ToString();
                string QualityString = LuminaSheets.AddonSheet[216].Text.ToString();
                string ConditionString = LuminaSheets.AddonSheet[215].Text.ToString();

                ImGui.Indent();

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.StandardSolverLookahead, ref P.Config.StandardSolverLookahead);
                ImGuiComponents.HelpMarker(SettingsStrings.StandardSolverLookaheadHelp);
                ImGui.Dummy(new Vector2(0, 2f));

                Widgets.GroupLabel(SettingsStrings.ActionUsage);
                ImGui.Indent();

                P.PluginUi.ExpertSettingsUI.DrawIconText(SettingsStrings.ForceSTricksOfTradeWhenXIs, [ConditionString.ToLower()]);
                P.PluginUi.ExpertSettingsUI.HelpMarkerWithIcons([SettingsStrings.TheseOptionsMakeTheSolverPrioritizeS, SettingsStrings.ThisIsOnlyInvokedWhenSPreciseTouch, SettingsStrings.STricksOfTradeWillBeUsedRegardlessWhen], [ConditionString.ToLower()]);
                ImGui.Indent();
                changed |= P.PluginUi.ExpertSettingsUI.CheckboxWithIcons("useTricksGood", ref P.Config.UseTricksGood, SettingsStrings.CGood);
                changed |= P.PluginUi.ExpertSettingsUI.CheckboxWithIcons("useTricksExcellent", ref P.Config.UseTricksExcellent, SettingsStrings.CExcellent);
                ImGui.Unindent();

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.UseSpecialistActions, ref P.Config.UseSpecialist);
                P.PluginUi.ExpertSettingsUI.HelpMarkerWithIcons([SettingsStrings.IfTheCurrentJobIsASpecialist, SettingsStrings.SCarefulObservationWillBeUsedWheneverThe, SettingsStrings.SHeartAndSoulWillBeUsedForAn]);

                SettingsSearch.Row(SettingsStrings.StandardOpener);
                SettingsSearch.Row(SettingsStrings.StandardDynamicOpener);
                changed |= DrawStandardOpener("settingsStandardOpener");

                //if (Widgets.ToggleSwitchLabeled("Low Stat Mode", ref P.Config.LowStatsMode))
                //    P.Config.Save();
                //ImGuiComponents.HelpMarker("This swaps out Waste Not II & Groundwork for Prudent Synthesis");

                ImGui.Dummy(new Vector2(0, 2f));
                P.PluginUi.ExpertSettingsUI.DrawIconText(SettingsStrings.UseSPreparatoryTouchAtOrBelowThis, [Buffs.InnerQuiet.NameOfBuff()]);
                ImGuiComponents.HelpMarker(SettingsStrings.ReducingThisCanHelpSaveCP);
                ImGui.PushItemWidth(250);
                changed |= ImGui.SliderInt($"###MaxIQStacksPrepTouch", ref P.Config.MaxIQPrepTouch, 0, 10);

                ImGui.Unindent();
                Widgets.GroupLabel($"{QualityString}");
                ImGui.Indent();

                SettingsSearch.Row(string.Format(SettingsStrings.MaxXForNonCollectableRecipes, QualityString.ToLower()));
                ImGui.TextWrapped(string.Format(SettingsStrings.MaxXForNonCollectableRecipes, QualityString.ToLower()));
                ImGuiComponents.HelpMarker(SettingsStrings.OnceQualityHasReachedThisPercentageThe);
                ImGui.PushItemWidth(250);
                changed |= ImGui.SliderInt("###SliderMaxQuality", ref P.Config.MaxPercentage, 0, 100, $"%d%%");

                ImGui.Dummy(new Vector2(0, 2f));
                SettingsSearch.Row(string.Format(SettingsStrings.XBreakpointForCollectables, QualityString));
                ImGui.TextWrapped(string.Format(SettingsStrings.XBreakpointForCollectables, QualityString));
                ImGuiComponents.HelpMarker(string.Format(SettingsStrings.TheSolverWillStopGoingForX, QualityString.ToLower()));

                if (Widgets.Chip("###collectableMode1", SettingsStrings.N1St, P.Config.SolverCollectibleMode == 1))
                {
                    P.Config.SolverCollectibleMode = 1;
                    P.Config.Save();
                }
                ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
                if (Widgets.Chip("###collectableMode2", SettingsStrings.N2Nd, P.Config.SolverCollectibleMode == 2))
                {
                    P.Config.SolverCollectibleMode = 2;
                    P.Config.Save();
                }
                ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
                if (Widgets.Chip("###collectableMode3", SettingsStrings.N3Rd, P.Config.SolverCollectibleMode == 3))
                {
                    P.Config.SolverCollectibleMode = 3;
                    P.Config.Save();
                }
                ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
                if (Widgets.Chip("###collectableMode4", SettingsStrings.Max, P.Config.SolverCollectibleMode == 4))
                {
                    P.Config.SolverCollectibleMode = 4;
                    P.Config.Save();
                }

                ImGui.Dummy(new Vector2(0, 2f));
                var thresholdImg = Path.Combine(Svc.PluginInterface.AssemblyLocation.DirectoryName!, "Images/CollectableThresholds.png");
                if (ThreadLoadImageHandler.TryGetTextureWrap(thresholdImg, out var img))
                {
                    var imgSize = new Vector2(img.Width, img.Height);
                    var imgAvail = ImGui.GetContentRegionAvail().X;
                    if (imgSize.X > imgAvail) imgSize *= imgAvail / imgSize.X;
                    ImGui.Image(img.Handle, imgSize);
                }

                ImGui.Unindent();
                Widgets.GroupLabel(CommonStrings.CosmicExploration);
                ImGui.Indent();

                ImGui.PushItemWidth(250);
                changed |= P.PluginUi.ExpertSettingsUI.SliderIntWithIcons("MaxMaterialMiracles", ref P.Config.MaxMaterialMiracles, 0, 3, SettingsStrings.MaxSMaterialMiracleUsesPerCraft);
                ImGuiComponents.HelpMarker(SettingsStrings.ThisWillSwitchTheStandardSolverOver);
                if (P.Config.MaxMaterialMiracles > 0)
                {
                    ImGui.PushItemWidth(250);
                    SettingsSearch.Row(SettingsStrings.UseAfterThisManySteps2);
                    changed |= ImGui.SliderInt(SettingsStrings.UseAfterThisManySteps2 + $"###MinimumStepsBeforeMiracle", ref P.Config.MinimumStepsBeforeMiracle, 0, 20);
                }

                ImGui.Unindent();

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 10f));
            }

            if (SettingsSearch.Section("settingsExpert", SettingsStrings.ExpertRecipeSolverSettings))
            using (var settingsExpert = Widgets.CollapsibleCard("settingsExpert", FontAwesomeIcon.Star, SettingsStrings.ExpertRecipeSolverSettings, P.PluginUi.ExpertSettingsUI.expertIcon, forceOpen: SettingsSearch.ForceOpen))
            {
                if (settingsExpert.Open && P.PluginUi.ExpertSettingsUI.DrawGlobalSettings(P.Config.ExpertSolverConfig))
                    P.Config.Save();
            }

            if (SettingsSearch.Section("settingsRaphael", CommonStrings.RaphaelSolverSettings))
            using (var settingsRaphael = Widgets.CollapsibleCard("settingsRaphael", FontAwesomeIcon.Magic, CommonStrings.RaphaelSolverSettings, forceOpen: SettingsSearch.ForceOpen))
            if (settingsRaphael.Open)
            {
                if (P.Config.RaphaelSolverConfig.Draw())
                    P.Config.Save();
            }

            if (SettingsSearch.Section("settingsUi", SettingsStrings.UISettings))
            using (var settingsUi = Widgets.CollapsibleCard("settingsUi", FontAwesomeIcon.WindowMaximize, SettingsStrings.UISettings, forceOpen: SettingsSearch.ForceOpen))
            if (settingsUi.Open)
            {
                ImGui.Indent();

                Widgets.GroupLabel(CommonStrings.General);
                ImGui.Indent();

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.DisableHighlightingBox, ref P.Config.DisableHighlightedAction);
                ImGuiComponents.HelpMarker(SettingsStrings.ThisIsTheBoxThatHighlightsThe);

                if (!P.Config.DisableHighlightedAction)
                {
                    // What the highlights need to work, beside the setting that turns them off
                    using (Widgets.Card("highlightNote", Theme.Space.Sm, Theme.Info with { W = 0.08f }, Theme.Info with { W = 0.35f }, raised: false))
                    {
                        using (ImRaii.PushColor(ImGuiCol.Text, Theme.Info))
                        using (ImRaii.PushFont(UiBuilder.IconFont))
                            ImGui.TextUnformatted(FontAwesomeIcon.InfoCircle.ToIconString());
                        ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                        ImGui.TextWrapped(SettingsStrings.InOrderToUseArtisansManualRecommendation);
                    }

                    // Shown as a percentage: 100% is the standard animation, 0% a still frame
                    var intensity = P.Config.HighlightIntensity * 100f;
                    ImGui.SetNextItemWidth(Theme.Px(200f));
                    SettingsSearch.Row(SettingsStrings.HighlightIntensity);
                    if (ImGui.SliderFloat(SettingsStrings.HighlightIntensity, ref intensity, 0f, KTK.NativeActionHighlight.MaxIntensity * 100f, "%.0f%%"))
                        P.Config.HighlightIntensity = Math.Clamp(intensity / 100f, 0f, KTK.NativeActionHighlight.MaxIntensity);
                    if (ImGui.IsItemDeactivatedAfterEdit())
                        changed = true;
                }

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.DisableRecommendationToasts, ref P.Config.DisableToasts);
                ImGuiComponents.HelpMarker(SettingsStrings.TheseAreThePopUpsWheneverA);

                if (!P.Config.DisableToasts)
                {
                    // Shows the toast in place so it can be dragged to wherever suits the player's HUD
                    SettingsSearch.Row($"{SettingsStrings.MoveRecommendationToast} {SettingsStrings.ResetToastPosition}");
                    if (ImGui.Button(RecommendationToast.Positioning ? SettingsStrings.DoneMovingToast : SettingsStrings.MoveRecommendationToast))
                        RecommendationToast.Positioning = !RecommendationToast.Positioning;
                    ImGui.SameLine();
                    using (ImRaii.Disabled(P.Config.ToastAnchor == RecommendationToast.DefaultAnchor))
                    {
                        if (ImGui.Button(SettingsStrings.ResetToastPosition))
                        {
                            P.Config.ToastAnchor = RecommendationToast.DefaultAnchor;
                            changed = true;
                        }
                    }
                    RecommendationToast.DrawPositioning();

                    ImGui.SetNextItemWidth(Theme.Px(200f));
                    SettingsSearch.Row(SettingsStrings.ToastDurationSeconds);
                    ImGui.SliderFloat(SettingsStrings.ToastDurationSeconds, ref P.Config.ToastDuration, RecommendationToast.MinHold, RecommendationToast.MaxHold, "%.1f");
                    if (ImGui.IsItemDeactivatedAfterEdit())
                    {
                        P.Config.ToastDuration = Math.Clamp(P.Config.ToastDuration, RecommendationToast.MinHold, RecommendationToast.MaxHold);
                        changed = true;
                    }
                }
                else
                {
                    RecommendationToast.Positioning = false;
                }

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.UseQueueNextXButtonInsteadOf, ref P.Config.UseDoNextX);
                ImGuiComponents.HelpMarker(SettingsStrings.ReplacesTheButtonWhenNotUsingAuto);

                if (P.Config.UseDoNextX)
                {
                    ImGui.Indent();
                    ImGui.PushItemWidth(50);
                    SettingsSearch.Row(SettingsStrings.NumberOfActionsToQueueUp);
                    changed |= ImGui.InputInt(SettingsStrings.NumberOfActionsToQueueUp, ref P.Config.DoNextXAmount);
                    ImGui.Unindent();
                }

                ImGui.Unindent();
                Widgets.GroupLabel(SettingsStrings.ArtisanWindows);
                ImGui.Indent();

                ImGui.SetNextItemWidth(Theme.Px(200f));
                SettingsSearch.Row(SettingsStrings.UISpacing);
                if (ImGui.BeginCombo(SettingsStrings.UISpacing + "###ArtisanUiSpacing", UiSpacingName(P.Config.UiSpacing)))
                {
                    foreach (var spacing in Enum.GetValues<UiSpacing>())
                    {
                        if (ImGui.Selectable(UiSpacingName(spacing), P.Config.UiSpacing == spacing))
                        {
                            P.Config.UiSpacing = spacing;
                            changed = true;
                        }
                    }

                    ImGui.EndCombo();
                }
                ImGuiComponents.HelpMarker(SettingsStrings.UISpacingHelp);

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.ShowPatchNotesAfterUpdate, ref P.Config.ShowPatchNotesOnUpdate);
                ImGuiComponents.HelpMarker(string.Format(SettingsStrings.ShowPatchNotesAfterUpdateHelp, PatchNotesWindow.ButtonLabel));

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.DockMiniMenuPositionToCraftingLog, ref P.Config.LockMiniMenuR);

                ImGui.Indent();
                if (!P.Config.LockMiniMenuR)
                {
                    changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.LockCurrentMiniMenuPosition, ref P.Config.PinMiniMenu);
                }
                SettingsSearch.Row(SettingsStrings.ResetMiniMenuPosition);
                if (ImGui.Button(SettingsStrings.ResetMiniMenuPosition))
                {
                    AtkResNodeFunctions.ResetPosition = true;
                }
                ImGui.Unindent();

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.CompactMiniMenu, ref P.Config.CompactMiniMenu);
                ImGuiComponents.HelpMarker(SettingsStrings.CompactMiniMenuHelp);

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.HideMiniMenuSimulatorResults, ref P.Config.HideRecipeWindowSimulator);

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.HideQuestHelper, ref P.Config.HideQuestHelper);
                ImGuiComponents.HelpMarker(SettingsStrings.IfNotDisabledTheQuestHelperIs);

                ImGui.Unindent();
                Widgets.GroupLabel(SettingsStrings.NativeUIReplacements);
                ImGui.Indent();

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.ExpandedCraftingLogSearchBar, ref P.Config.ReplaceSearch);
                ImGuiComponents.HelpMarker(SettingsStrings.ExpandsTheSearchBarInTheCrafting);

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.HighlightMissingCrystals, ref P.Config.HighlightMissingCrystals);
                ImGuiComponents.HelpMarker(SettingsStrings.HighlightMissingCrystalsHelp);

                //changed |= Widgets.ToggleSwitchLabeled("Use Native Craft-X Buttons in Recipe Log", ref P.Config.UseNativeButtons);
                //ImGuiComponents.HelpMarker("This will change the Craft-X button interface to one using native game assets.");

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.ShowLevelingCategoryCompletionInCraftingLog, ref P.Config.ShowLevelingRecipeProgress);
                ImGuiComponents.HelpMarker(SettingsStrings.ShowsATotalOfCompletedRecipesIn);
                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.ShowOtherCategoriesCompletionInCraftingLog, ref P.Config.ShowOtherRecipeProgress);
                ImGuiComponents.HelpMarker(SettingsStrings.ShowsATotalOfCompletedRecipesOr);

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.DisableContextMenuOptions, ref P.Config.HideContextMenus);
                ImGuiComponents.HelpMarker(SettingsStrings.TheseAreTheArtisanAddedOptionsWhen);

                if (!P.Config.HideContextMenus)
                {
                    ImGui.Indent();
                    ImGui.PushItemWidth(50);
                    SettingsSearch.Row(SettingsStrings.AddNewItemsToListsThisMany);
                    if (ImGui.InputInt(SettingsStrings.AddNewItemsToListsThisMany, ref P.Config.ContextMenuLoops))
                    {
                        if (P.Config.ContextMenuLoops <= 0)
                            P.Config.ContextMenuLoops = 1;

                        P.Config.Save();
                    }
                    ImGui.Unindent();
                }

                ImGui.Unindent();
                Widgets.GroupLabel(SettingsStrings.OtherPlugins);
                ImGui.Indent();

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.DisableAllaganToolsIntegrationWithCrafting, ref P.Config.DisableAllaganTools);

                ImGui.Unindent();
                Widgets.GroupLabel(SettingsStrings.SimulatorUI);
                ImGuiComponents.HelpMarker(SettingsStrings.TheseSettingsApplyToArtisansSimulatorTab);
                ImGui.Indent();

                ImGui.PushItemWidth(250);
                SettingsSearch.Row(SettingsStrings.SimulatorActionImageSize);
                changed |= ImGui.SliderFloat(SettingsStrings.SimulatorActionImageSize, ref P.Config.SimulatorActionSize, 5f, 70f);
                ImGuiComponents.HelpMarker(SettingsStrings.SetsTheScaleOfTheActionImages);

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.EnableHoverPreviewInManualMode, ref P.Config.SimulatorHoverMode);
                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.HideActionTooltipsInManualMode, ref P.Config.DisableSimulatorActionTooltips);

                ImGui.Unindent();

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 10f));
            }

            if (SettingsSearch.Section("settingsList", CommonStrings.ListSettings))
            using (var settingsList = Widgets.CollapsibleCard("settingsList", FontAwesomeIcon.ClipboardList, CommonStrings.ListSettings, forceOpen: SettingsSearch.ForceOpen))
            if (settingsList.Open)
            {
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(SettingsStrings.TheseSettingsWillAutomaticallyBeAppliedWhen);

                ImGui.Indent();

                Widgets.GroupLabel(CommonStrings.General);
                ImGui.Indent();

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.SkipCraftingItemsYouAlreadyHaveEnough, ref P.Config.DefaultListSkip);
                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.SetNewItemsAddedToListAs2, ref P.Config.DefaultListQuickSynth);
                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.AutomaticallyAdjustAllSubCraftsAfterChanging, ref P.Config.DefaultAdjustQuantities);
                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.ResetNumberOfTimesToAddAfter, ref P.Config.ResetTimesToAdd);
                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.ListProgressBarsFinishedOnly, ref P.Config.ListProgressBarsFinishedOnly);

                ImGui.Unindent();
                Widgets.GroupLabel(SettingsStrings.Automation);
                ImGui.Indent();

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.AutomaticallyExtractMateriaFromSpiritbonded, ref P.Config.DefaultListMateria);

                changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.AutomaticallyRepairGear, ref P.Config.DefaultListRepair);

                if (P.Config.DefaultListRepair)
                {
                    SettingsSearch.Row($"{SettingsStrings.RepairAt} {SettingsStrings.Durability}");
                    ImGui.TextWrapped(SettingsStrings.RepairAt);
                    ImGui.SameLine();
                    ImGui.PushItemWidth(250);
                    changed |= ImGui.SliderInt(SettingsStrings.Durability + "###SliderRepairDefault", ref P.Config.DefaultListRepairPercent, 0, 100, $"%d%%");
                }

                ImGui.PushItemWidth(250);
                SettingsSearch.Row(SettingsStrings.DelayBetweenListCraftsSeconds);
                if (ImGui.SliderFloat(SettingsStrings.DelayBetweenListCraftsSeconds, ref P.Config.ListCraftThrottle2, 0f, 2f, "%.1f"))
                {
                    if (P.Config.ListCraftThrottle2 < 0f)
                        P.Config.ListCraftThrottle2 = 0f;

                    if (P.Config.ListCraftThrottle2 > 2f)
                        P.Config.ListCraftThrottle2 = 2f;

                    P.Config.Save();
                }

                ImGui.Unindent();

                ImGui.Dummy(new Vector2(0, 5f));
                if (SettingsSearch.Header(SettingsStrings.IngredientTableSettings))
                {

                    changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.DefaultEnableOnlyShowHQCrafts, ref P.Config.DefaultHQCrafts);

                    ImGui.Dummy(new Vector2(0, 5f));
                    changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.FetchPricesFromUniversalis, ref P.Config.UseUniversalis);
                    if (P.Config.UseUniversalis)
                    {
                        changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.OnlyFetchPricesWhenRequested, ref P.Config.UniversalisOnDemand);
                        ImGuiComponents.HelpMarker(SettingsStrings.IfEnabledYouWillHaveToClick);
                    }
                }

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 10f));
            }

            if (SettingsSearch.Section("settingsReset", SettingsStrings.ResetData))
            using (var settingsReset = Widgets.CollapsibleCard("settingsReset", FontAwesomeIcon.Undo, SettingsStrings.ResetData, forceOpen: SettingsSearch.ForceOpen))
            if (settingsReset.Open)
                DrawResetData();

            if (changed)
            {
                P.Config.Save();
            }
        }

        /// <summary>
        ///     Buttons that put a setting back to the default on every recipe that has its own, all in one place. Each says
        ///     how many recipes it would change, and needs Ctrl held to click, as none of them can be undone.
        /// </summary>
        private static void DrawResetData()
        {
            ImGui.Dummy(new Vector2(0, 2f));
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                ImGui.TextWrapped(SettingsStrings.ResetDataHelp);
            ImGui.Spacing();

            var configs = P.Config.RecipeConfigs;
            var defaultsPath = $"{CommonStrings.Settings} > {SettingsStrings.GeneralSettings} > {SettingsStrings.DefaultConsumables}";

            ResetRow("resetFood", SettingsStrings.ResetFoodAllRecipes, string.Format(SettingsStrings.ResetConsumableHelp, defaultsPath),
                configs.Where(c => c.Value.requiredFood != RecipeConfig.Default).Select(c => c.Key),
                c => { c.requiredFood = RecipeConfig.Default; c.requiredFoodHQ = true; });

            ResetRow("resetMedicine", SettingsStrings.ResetMedicineAllRecipes, string.Format(SettingsStrings.ResetConsumableHelp, defaultsPath),
                configs.Where(c => c.Value.requiredPotion != RecipeConfig.Default).Select(c => c.Key),
                c => { c.requiredPotion = RecipeConfig.Default; c.requiredPotionHQ = true; });

            ResetRow("resetManuals", SettingsStrings.ResetManualsAllRecipes, string.Format(SettingsStrings.ResetConsumableHelp, defaultsPath),
                configs.Where(c => c.Value.requiredManual != RecipeConfig.Default || c.Value.requiredSquadronManual != RecipeConfig.Default).Select(c => c.Key),
                c => { c.requiredManual = RecipeConfig.Default; c.requiredSquadronManual = RecipeConfig.Default; });

            ResetRow("resetSolvers", SettingsStrings.ResetSolversAllRecipes, SettingsStrings.ResetSolversHelp,
                configs.Where(c => c.Value.SolverType != "" || c.Value.SolverFlavour != 0).Select(c => c.Key),
                c => { c.SolverType = ""; c.SolverFlavour = 0; });

            // Cosmic Exploration recipes lose their settings altogether, as they always have
            var cosmic = configs.Keys.Where(k => LuminaSheets.Sheet<Recipe>().GetRowOrDefault(k)?.Number == 0).ToList();
            ResetRow("resetCosmic", SettingsStrings.ResetAllCosmicExplorationRecipeConfigs, SettingsStrings.ResetCosmicHelp, cosmic, null);

            ResetRow("resetAllRecipes", SettingsStrings.ResetAllRecipeConfigs, SettingsStrings.ResetAllRecipeConfigsHelp, configs.Keys, null);

            ImGui.Dummy(new Vector2(0, 5f));
        }

        /// <summary>
        ///     One reset: a Ctrl-click button naming how many recipes it would change (greyed out if none), and what it does
        ///     on hover. <paramref name="reset"/> is applied to each of those recipes' settings, or, if null, they're removed.
        /// </summary>
        private static void ResetRow(string id, string label, string help, System.Collections.Generic.IEnumerable<uint> recipes, Action<RecipeConfig>? reset)
        {
            var ids = recipes.ToList();
            SettingsSearch.Row(label);
            using (ImRaii.Disabled(ids.Count == 0))
            {
                if (ImGuiEx.ButtonCtrl($"{label} ({ids.Count})###{id}"))
                {
                    foreach (var key in ids)
                    {
                        if (reset == null)
                            P.Config.RecipeConfigs.Remove(key);
                        else if (P.Config.RecipeConfigs.TryGetValue(key, out var config))
                            reset(config);
                    }
                    P.Config.Save();
                    Notify.Success(string.Format(SettingsStrings.ResetDone, ids.Count));
                }
            }
            ImGui.SameLine();
            Widgets.HelpMarker(help);
        }

        private void ShowEnduranceMessage()
        {
            if (!P.Config.ViewedEnduranceMessage)
            {
                P.Config.ViewedEnduranceMessage = true;
                P.Config.Save();

                ImGui.OpenPopup("EndurancePopup");

                var windowSize = new Vector2(512 * ImGuiHelpers.GlobalScale,
                    ImGui.GetTextLineHeightWithSpacing() * 13 + 2 * ImGui.GetFrameHeightWithSpacing() * 2f);
                ImGui.SetNextWindowSize(windowSize);
                ImGui.SetNextWindowPos((ImGui.GetIO().DisplaySize - windowSize) / 2);

                using var popup = ImRaii.Popup("EndurancePopup",
                    ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.Modal);
                if (!popup)
                    return;

                ImGui.TextWrapped(string.Format(EnduranceStrings.IHaveBeenReceivingQuiteANumber));
                ImGui.Dummy(new Vector2(0));

                var imagePath = Path.Combine(Svc.PluginInterface.AssemblyLocation.DirectoryName!, "Images/EnduranceNewSetting.png");

                if (ThreadLoadImageHandler.TryGetTextureWrap(imagePath, out var img))
                {
                    ImGuiEx.LineCentered("###EnduranceNewSetting", () =>
                    {
                        ImGui.Image(img.Handle, new Vector2(img.Width, img.Height));
                    });
                }

                ImGui.Spacing();

                ImGui.TextWrapped(EnduranceStrings.ThisChangeWasMadeToBringBack);

                ImGui.SetCursorPosY(windowSize.Y - ImGui.GetFrameHeight() - ImGui.GetStyle().WindowPadding.Y);
                if (ImGui.Button(CommonStrings.Close, -Vector2.UnitX))
                {
                    ImGui.CloseCurrentPopup();
                }
            }
        }
    }

    public enum OpenWindow
    {
        None = 0,
        Main = 1,
        Endurance = 2,
        Macro = 3,
        Lists = 4,
        About = 5,
        Debug = 6,
        FCWorkshop = 7,
        SpecialList = 8,
        Overview = 9,
        Simulator = 10,
        RaphaelCache = 11,
        Assigner = 12,
        ExpertProfiles = 13,
    }
}
