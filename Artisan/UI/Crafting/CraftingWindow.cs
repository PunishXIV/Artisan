using Artisan.Autocraft;
using Artisan.CraftingLists;
using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using ECommons.Logging;
using Dalamud.Bindings.ImGui;
using System;
using System.Numerics;
using System.Threading.Tasks;
using ECommons;
using Lumina.Excel.Sheets;

namespace Artisan.UI
{
    internal class CraftingWindow : Window, IDisposable
    {
        public bool RepeatTrial;
        // The estimate is rebuilt at every step from where the craft really is, then corrected by how this
        // session has actually been going: how long actions take against what was predicted, and how long
        // the game spends between one craft and the next.

        /// <summary>Whether a solver is running a craft, and so whether there is anything to estimate.</summary>
        private bool _estimating;

        // The expert solver's crafts go however the conditions take them, so the time they'll take swings about from
        // one step to the next; no time is shown for them (or for a run or list while one is under way)
        private bool _noTime;

        // Estimates play the rest of a craft out with a copy of the solver, which takes as long as the solver does
        // (a first plan, a replan after a condition), so they're worked out off the game thread. A result only counts
        // if no newer estimate has been asked for since, in the same craft.
        private int _craftGeneration;
        private int _stepGeneration;
        private bool _haveStepEstimate;
        /// <summary>Time left in the craft in progress. Counted down only while an action is running or about to be run for the player.</summary>
        private TimeSpan _currentRemaining;
        /// <summary>Predicted length of one whole craft of this recipe, before correction.</summary>
        private TimeSpan _perCraft;
        /// <summary>The recipe <see cref="_perCraft"/> was worked out for.</summary>
        private uint _perCraftRecipe;
        /// <summary>Crafts still to come after the one in progress.</summary>
        private int _craftsAfterThis;
        // How actions and the gaps between crafts really go, learnt and kept between sessions
        private static double Pace => CraftTiming.Pace;
        private static TimeSpan Gap => CraftTiming.Gap;
        private long _finishedAt;
        private long _estimateTickedAt;
        /// <summary>Time spent acting since the last recommendation, and how long that action was predicted to take.</summary>
        private double _activeMs;
        private TimeSpan _stepPredicted;

        // The last craft's status, kept on show between the crafts of a run
        private string _shownSolver = string.Empty;

        // What the window shows as the solver's recommendation. Kept while the solver works out the next one, so the
        // window doesn't blank out for a moment every step.
        private Solver.Recommendation _shownRec;

        private StepState? _shownStep;
        private CraftState? _shownCraft;

        /// <summary>
        ///     The step the craft on show should end on if the solver's plan goes ahead, worked out again each step along
        ///     with the time left. Null until the first answer is back, or when the playout didn't reach the end.
        /// </summary>
        private StepState? _expected;
        private bool _shownMasterWarning;

        private static TimeSpan QuickEach => QuickSynthTiming.Item;

        /// <summary>
        ///     Whether Repeat Crafting is quick synthesising its recipe. A recipe that's never been crafted is
        ///     crafted normally the first time, so a run can start with one solved craft before the quick ones.
        /// </summary>
        private static bool EnduranceQuickSynth =>
            Endurance.Enable && P.Config.QuickSynthMode
            && LuminaSheets.RecipeSheet!.TryGetValue(Endurance.RecipeID, out var recipe) && recipe.CanQuickSynth;

        /// <summary>The quick synthesis batch under way, if there is one.</summary>
        private static bool InQuickBatch(out int cur, out int max)
        {
            (cur, max) = Crafting.QuickSynthState;
            return Crafting.CurState == Crafting.State.QuickCraft && max > 0;
        }

        /// <summary>The crafts of the list from <paramref name="index"/> onwards, at the pace this session is going.</summary>
        private TimeSpan ListTimeFrom(int index)
        {
            var (solved, solvedCount, quick, batches) = CraftingListUI.ScheduleFrom(index);
            return solved * Pace + solvedCount * Gap + quick * QuickEach + batches * QuickSynthTiming.Batch;
        }

        /// <summary>
        ///     Time left on the list being processed: what is left of the craft in progress, and every craft
        ///     after it at the pace and with the gaps this session has really had.
        /// </summary>
        internal TimeSpan ListRemaining
        {
            get
            {
                if (!CraftingListUI.Processing)
                    return TimeSpan.Zero;

                var index = CraftingListFunctions.CurrentIndex;
                if (_estimating)
                    return _currentRemaining + ListTimeFrom(index + 1);

                // A quick synthesis batch: what's left of it, then everything after it. The list moves on one
                // place with each result, so the batch ends as many places on as it has results still to come.
                if (InQuickBatch(out var cur, out var max))
                    return QuickSynthTiming.BatchLeft(cur, max) + ListTimeFrom(index + Math.Max(0, QuickSynthTiming.EffectiveMax(cur, max) - cur));

                // Nothing is being solved: everything from here on is still to come. It counts down through
                // getting the next craft going, for as long as that usually takes. Past that something else is
                // going on (repairs, food, a pause), and the estimate holds.
                var nextIsQuick = CraftingListUI.ScheduleFrom(index).QuickCount > CraftingListUI.ScheduleFrom(index + 1).QuickCount;
                var into = nextIsQuick
                    ? QuickSynthTiming.IntoBatchStart
                    : TimeSpan.FromMilliseconds(Math.Clamp(_finishedAt != 0 ? Environment.TickCount64 - _finishedAt : 0, 0, (long)Gap.TotalMilliseconds));

                var left = ListTimeFrom(index) - into;
                return left > TimeSpan.Zero ? left : TimeSpan.Zero;
            }
        }

        private TimeSpan EstimatedRemaining
        {
            get
            {
                if (CraftingListUI.Processing)
                    return ListRemaining;

                if (_estimating)
                {
                    // A craft that unlocks quick synthesis: everything after it is quick synthesised
                    if (EnduranceQuickSynth)
                        return _currentRemaining + _craftsAfterThis * QuickEach + QuickSynthTiming.BatchesFor(_craftsAfterThis) * QuickSynthTiming.Batch;
                    return _currentRemaining + _craftsAfterThis * (_perCraft * Pace + Gap);
                }

                // A "craft X times" run of quick syntheses, counting down through each as it goes
                if (Endurance.Enable && P.Config.CraftingX && P.Config.CraftX > 0 && EnduranceQuickSynth)
                {
                    // What's left of the batch under way, then the rest in batches of their own. The count goes
                    // down by one with each result, so the rest is what the batch won't cover.
                    if (InQuickBatch(out var cur, out var max))
                    {
                        var rest = Math.Max(0, P.Config.CraftX - (QuickSynthTiming.EffectiveMax(cur, max) - cur));
                        return QuickSynthTiming.BatchLeft(cur, max) + rest * QuickEach + QuickSynthTiming.BatchesFor(rest) * QuickSynthTiming.Batch;
                    }
                    var left = P.Config.CraftX * QuickEach + QuickSynthTiming.BatchesFor(P.Config.CraftX) * QuickSynthTiming.Batch - QuickSynthTiming.IntoBatchStart;
                    return left > TimeSpan.Zero ? left : TimeSpan.Zero;
                }

                // A quick synthesis on its own: what's left of it
                if (InQuickBatch(out var onItsOwnCur, out var onItsOwnMax))
                    return QuickSynthTiming.BatchLeft(onItsOwnCur, onItsOwnMax);

                // Between the crafts of a "craft X times" run: everything left is still to come
                if (Endurance.Enable && P.Config.CraftingX && P.Config.CraftX > 0 && _perCraft > TimeSpan.Zero && _perCraftRecipe == Endurance.RecipeID)
                {
                    // The gap itself counts down too, for as long as a gap usually lasts. Past that something
                    // else is going on (repairs, food, a pause), and the estimate holds until the next craft.
                    var sinceFinish = _finishedAt != 0 ? TimeSpan.FromMilliseconds(Environment.TickCount64 - _finishedAt) : TimeSpan.Zero;
                    var intoGap = sinceFinish < TimeSpan.Zero ? TimeSpan.Zero : sinceFinish > Gap ? Gap : sinceFinish;
                    return P.Config.CraftX * (_perCraft * Pace + Gap) - intoGap;
                }

                return TimeSpan.Zero;
            }
        }
        public int _delay;
        private int _doNextCounter;
        private int _doNextTotal;

        /// <summary>Wide enough for the solver's name and its note on the step, in every language, before "…" is needed.</summary>
        private const float WindowWidth = 340f;

        public CraftingWindow() : base("Artisan Crafting Window###MainCraftWindow", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar)
        {
            IsOpen = true;
            ShowCloseButton = false;
            RespectCloseHotkey = false;
            this.SizeConstraints = new()
            {
                // A fixed width, so everything inside can fill it; the height follows the content.
                // Dalamud scales these with the global scale.
                MinimumSize = new System.Numerics.Vector2(WindowWidth, 0f),
                MaximumSize = new System.Numerics.Vector2(WindowWidth, 600f)
            };

            CraftingProcessor.SolverStarted += OnSolverStarted;
            CraftingProcessor.SolverFailed += OnSolverFailed;
            CraftingProcessor.SolverFinished += OnSolverFinished;
            CraftingProcessor.RecommendationReady += OnRecommendationReady;
            Crafting.CraftFinished += OnCraftFinished;
            Crafting.CraftAdvanced += OnCraftAdvanced;

            _delay = P.Config.AutoDelay;
        }

        private void OnCraftAdvanced(Recipe? recipe, CraftState craft, StepState step)
        {
            _doNextCounter--;
        }

        private void OnCraftFinished(Recipe? recipe, CraftState craft, StepState finalStep, bool cancelled)
        {
            _doNextCounter = 0;
            // Nothing queued for this craft can still go off, and a delay left after its last action shouldn't hold up the next
            P.CTM.Abort();
            // A cancelled craft says nothing about how long the game takes between crafts
            _finishedAt = cancelled ? 0 : Environment.TickCount64;
            if (!cancelled)
                CraftTiming.Save();
        }

        public void Dispose()
        {
            CraftingProcessor.SolverStarted -= OnSolverStarted;
            CraftingProcessor.SolverFailed -= OnSolverFailed;
            CraftingProcessor.SolverFinished -= OnSolverFinished;
            CraftingProcessor.RecommendationReady -= OnRecommendationReady;
            Crafting.CraftFinished -= OnCraftFinished;
            Crafting.CraftAdvanced -= OnCraftAdvanced;
        }

        public override bool DrawConditions()
        {
            bool crafting = Crafting.CurState is Crafting.State.InProgress or Crafting.State.QuickCraft or Crafting.State.WaitAction;
            bool waitingForRaph = RaphaelCache.InProgressAny() && Crafting.CurState is Crafting.State.WaitStart;
            // A run of several crafts keeps the window up in the gaps between them, rather than blinking it away
            bool midRun = CraftingListUI.Processing || (Endurance.Enable && P.Config.CraftingX);
            if (crafting || waitingForRaph || midRun)
                return true;

            ForgetLastCraft();
            return false;
        }

        public override void PreDraw() => Theme.PushForWindow();

        public override void PostDraw() => Theme.PopForWindow();

        public override void Draw()
        {
            using var content = Theme.WindowContent();
            try
            {
                // Compact: nothing but the controls. Everything that only informs is left out.
                var compact = P.Config.CraftingWindowCompact;
                TickEstimate();
                RecommendationToast.Draw();
                DrawHeader();

                if (RaphaelCache.InProgressAny())
                {
                    if (!compact)
                        Callout(FontAwesomeIcon.HourglassHalf, Theme.Warning, CraftingStrings.RaphaelIsGeneratingPleaseWait);
                    if (DangerButton(CraftingStrings.EmergencyCancelButton))
                    {
                        foreach (var t in RaphaelCache.Tasks)
                        {
                            try
                            {
                                t.Value.Cancellation.Cancel();
                            }
                            catch (Exception e)
                            {
                                e.Log("Emergency button pushed but couldn't cancel?");
                            }
                        }
                        RaphaelCache.Tasks.Clear();
                    }
                    return;
                }

                if (!P.Config.DisableHighlightedAction)
                    Hotbars.MakeButtonsGlow(CraftingProcessor.NextRec.Action);

                // Held between crafts like the rest of the status, so it doesn't come and go
                if (Crafting.CurCraft != null)
                    _shownMasterWarning = !Crafting.CurCraft.CraftExpert && Crafting.CurRecipe?.SecretRecipeBook.RowId > 0 && Crafting.CurCraft?.CraftLevel == Crafting.CurCraft?.StatLevel && !CraftingProcessor.ActiveSolver.IsType<MacroSolver>();
                if (!compact && _shownMasterWarning)
                    Callout(FontAwesomeIcon.ExclamationTriangle, Theme.Warning, CraftingStrings.ThisIsACurrentLevelMasterRecipe);

                if (!compact)
                    DrawStatusCard();

                bool autoMode = P.Config.AutoMode;
                if (Widgets.ToggleSwitchLabeled(CommonStrings.AutoActionMode, ref autoMode, true))
                {
                    P.Config.AutoMode = autoMode;
                    P.Config.Save();
                }

                if (autoMode && !P.Config.ReplicateMacroDelay)
                {
                    // Compact drops the label and shows the value on the slider itself
                    if (!compact)
                        Muted($"{CraftingStrings.SetDelayMs}: {_delay}");
                    ImGui.SetNextItemWidth(-1);
                    ImGui.SliderInt("###autoDelay", ref _delay, 0, 1000, compact ? "%d ms" : string.Empty);
                    if (compact && ImGui.IsItemHovered())
                        ImGuiEx.SetTooltip(CraftingStrings.SetDelayMs);
                    if (ImGui.IsItemDeactivatedAfterEdit())
                    {
                        if (_delay < 0) _delay = 0;
                        if (_delay > 1000) _delay = 1000;

                        P.Config.AutoDelay = _delay;
                        P.Config.Save();
                    }
                }

                if (!Endurance.Enable && Crafting.IsTrial)
                    Widgets.ToggleSwitchLabeled(CraftingStrings.TrialCraftRepeat, ref RepeatTrial, true);

                if (Endurance.RecipeID != 0 && !CraftingListUI.Processing && Endurance.Enable)
                {
                    if (DangerButton(CraftingStrings.DisableEndurance))
                    {
                        Endurance.StopByPlayer();
                        P.TM.Abort();
                        CraftingListFunctions.CLTM.Abort();
                        PreCrafting.Tasks.Clear();
                    }
                }

                if (!P.Config.AutoMode)
                {
                    if (!compact)
                        Widgets.GroupLabel(CraftingStrings.SemiManualMode);

                    var action = CraftingProcessor.NextRec.Action;
                    using var disable = ImRaii.Disabled(action == Skills.None);
                    var width = ImGui.GetContentRegionAvail().X;

                    if (P.Config.UseDoNextX)
                    {
                        if (_doNextCounter <= 0)
                        {
                            if (MacroUI.ActionButton("###doNext", FontAwesomeIcon.Forward, string.Format(CraftingStrings.DoNextXActions, P.Config.DoNextXAmount), width, true))
                            {
                                _doNextCounter = P.Config.DoNextXAmount;
                                _doNextTotal = P.Config.DoNextXAmount;
                                ActionManagerEx.UseSkill(action);
                            }
                        }
                        else
                        {
                            if (MacroUI.ActionButton("###cancelQueue", FontAwesomeIcon.Stop, CraftingStrings.CancelQueue, width, false))
                            {
                                _doNextCounter = 0;
                                _doNextTotal = 0;
                            }
                        }

                        if (_doNextCounter > 0 && !compact)
                        {
                            var remaining = _doNextTotal - _doNextCounter;
                            Muted(string.Format(CraftingStrings.ProcessingActionXX, remaining, _doNextTotal));
                            ThinBar(_doNextTotal > 0 ? (float)remaining / _doNextTotal : 0f);
                        }
                    }
                    else
                    {
                        if (MacroUI.ActionButton("###execute", FontAwesomeIcon.Play, CraftingStrings.ExecuteRecommendedAction, width, true))
                        {
                            ActionManagerEx.UseSkill(action);
                        }
                    }
                    if (MacroUI.ActionButton("###fetch", FontAwesomeIcon.Lightbulb, CraftingStrings.FetchRecommendation, width, false))
                    {
                        ShowRecommendation(action);
                    }
                }
            }
            catch { } //Idaf about your error windows
        }

        /// <summary>
        ///     Counts the estimate down by the time since the last frame, but only while something is
        ///     happening: an action is playing out, or Artisan is about to use the next one itself. While the
        ///     craft sits waiting for the player to act, the estimate holds still.
        /// </summary>
        private void TickEstimate()
        {
            var now = Environment.TickCount64;
            var elapsed = now - _estimateTickedAt;
            _estimateTickedAt = now;

            // A long gap means the window wasn't being drawn, not that a second-long frame went by
            if (!_estimating || elapsed <= 0 || elapsed > 1000)
                return;

            var actionRunning = Crafting.CurState is Crafting.State.WaitAction or Crafting.State.WaitFinish;
            var actionComing = Crafting.CurState == Crafting.State.InProgress && (P.Config.AutoMode || Endurance.IPCOverride || _doNextCounter > 0);
            if (!actionRunning && !actionComing)
                return;

            _activeMs += elapsed;
            _currentRemaining -= TimeSpan.FromMilliseconds(elapsed);
            if (_currentRemaining < TimeSpan.Zero)
                _currentRemaining = TimeSpan.Zero;
        }

        /// <summary>The window has no title bar, so it gets a small one of its own: name, settings cog, accent rule.</summary>
        private static void DrawHeader()
        {
            var height = ImGui.GetFrameHeight();
            var pos = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            var draw = ImGui.GetWindowDrawList();

            var glyph = FontAwesomeIcon.Hammer.ToIconString();
            float glyphWidth;
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var g = ImGui.CalcTextSize(glyph);
                glyphWidth = g.X;
                draw.AddText(new Vector2(pos.X, pos.Y + (height - g.Y) / 2f), Theme.U32(Theme.Accent), glyph);
            }
            var nameX = pos.X + glyphWidth + Theme.Px(Theme.Space.Sm);
            draw.AddText(new Vector2(nameX, pos.Y + (height - ImGui.GetTextLineHeight()) / 2f), Theme.U32(Theme.TextMuted), "Artisan");

            // Which mode the craft is running in, at a glance
            {
                var auto = P.Config.AutoMode;
                var badgeHeight = ImGui.GetTextLineHeight() + Theme.Px(4f);
                ImGui.SetCursorScreenPos(new Vector2(nameX + ImGui.CalcTextSize("Artisan").X + Theme.Px(Theme.Space.Sm), pos.Y + (height - badgeHeight) / 2f));
                Widgets.Badge(auto ? CraftingStrings.ModeAuto : CraftingStrings.ModeSemiManual, auto ? Theme.Accent : Theme.Info);
            }

            // Collapse to the status card, or expand again
            var expanded = !P.Config.CraftingWindowCompact;
            ImGui.SetCursorScreenPos(new Vector2(pos.X + width - height * 2f, pos.Y));
            if (Widgets.ChevronButton("###compact", ref expanded))
            {
                P.Config.CraftingWindowCompact = !expanded;
                P.Config.Save();
            }

            // Settings cog at the right
            var cogPos = new Vector2(pos.X + width - height, pos.Y);
            ImGui.SetCursorScreenPos(cogPos);
            if (ImGui.InvisibleButton("###openConfig", new Vector2(height)))
                P.PluginUi.IsOpen = true;
            var hovered = ImGui.IsItemHovered();
            var hoverT = Anim.ForItem(Anim.Hover, hovered);
            if (hovered)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                ImGuiEx.SetTooltip(CommonStrings.OpenConfig);
            }
            if (hoverT > 0.01f)
                draw.AddRectFilled(cogPos, cogPos + new Vector2(height), Theme.U32(Theme.SurfaceActive with { W = hoverT }), Theme.Px(Theme.Radius.Sm));
            var cog = FontAwesomeIcon.Cog.ToIconString();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var g = ImGui.CalcTextSize(cog);
                draw.AddText(cogPos + (new Vector2(height) - g) / 2f, Theme.U32(Theme.Lerp(Theme.TextMuted, Theme.Text, hoverT)), cog);
            }

            Theme.GradientDivider();
        }

        /// <summary>What the solver wants next, which solver that is, and how far along the craft and the run are.</summary>
        private void DrawStatusCard()
        {
            var hasSolver = (bool)CraftingProcessor.ActiveSolver;
            if (!CraftingProcessor.Thinking)
                _shownRec = CraftingProcessor.NextRec;
            var showRemaining = P.Config.CraftingX && Endurance.Enable;
            var listRun = CraftingListUI.Processing;
            // The estimate assumes Artisan is pressing the buttons; with the player doing it at their own
            // pace it means little, so semi-manual mode goes without
            // Quick syntheses are the game's own doing, so the estimate holds for those in either mode
            var timed = P.Config.AutoMode || OnlyQuickSynthLeft;
            var showEta = timed && !_noTime && EstimatedRemaining > TimeSpan.Zero;
            var quickOnItsOwn = !listRun && !showRemaining && Crafting.CurState == Crafting.State.QuickCraft && Crafting.QuickSynthState.Max > 0;

            // What the last craft looked like is kept on show in the gap before the next one, so the card
            // (and the window with it) stays the same size all the way through a run
            if (Crafting.CurState == Crafting.State.QuickCraft)
                ForgetLastCraft();
            if (hasSolver)
                _shownSolver = CraftingProcessor.ActiveSolver.Name;
            if (Crafting.CurStep is not null && Crafting.CurCraft is not null)
                (_shownStep, _shownCraft) = (Crafting.CurStep, Crafting.CurCraft);

            var showSolver = _shownSolver.Length > 0;
            var step = _shownStep;
            var craft = _shownCraft;
            if (!showSolver && !showRemaining && !listRun && !showEta && !quickOnItsOwn)
                return;

            using var card = Widgets.Card("craftingStatus");
            ImGui.PushTextWrapPos(0f);

            if (showSolver)
            {
                // The row is always there, with a dash while there is nothing to recommend
                var action = hasSolver ? _shownRec.Action : Skills.None;
                var tight = new Vector2(ImGui.GetStyle().ItemSpacing.X, Theme.Px(2f));
                var iconSize = ImGui.GetTextLineHeight() * 2f + tight.Y;

                var p = ImGui.GetCursorScreenPos();
                ImGui.Dummy(new Vector2(iconSize));
                var draw = ImGui.GetWindowDrawList();
                if (action != Skills.None && ActionIcon(action) is { } icon)
                    draw.AddImageRounded(icon.Handle, p, p + new Vector2(iconSize), Vector2.Zero, Vector2.One, 0xFFFFFFFF, Theme.Px(Theme.Radius.Sm));
                else
                    draw.AddRectFilled(p, p + new Vector2(iconSize), Theme.U32(Theme.Input), Theme.Px(Theme.Radius.Sm));
                ImGui.SameLine(0, Theme.Px(Theme.Space.Md));

                using (ImRaii.Group())
                using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, tight))
                {
                    MutedLine(SimulatorStrings.NextAction);
                    SingleLine(action != Skills.None ? action.NameOfAction() : "-");
                }

                FittedLine(_shownSolver, Theme.TextMuted);
            }

            if (step is not null && craft is not null)
            {
                if (showSolver)
                    ImGui.Spacing();

                Vital(CommonStrings.Progress, step.Progress, craft.CraftProgress, Theme.Success);
                if (craft.CraftQualityMax > 0)
                    Vital(RaphaelCacheStrings.Quality, step.Quality, craft.CraftQualityMax, Theme.Info, _expected?.Quality);
                // Durability turns red once another action or two would break the item
                Vital(CommonStrings.Durability2, step.Durability, craft.CraftDurability, step.Durability <= 20 ? Theme.Danger : Theme.Warning);
                Vital(CommonStrings.CP, step.RemainingCP, craft.StatCP, Theme.Accent);
                DrawExpected(craft);

                ImGui.Spacing();
            }

            if (listRun)
            {
                DrawListCountdown(showEta);
            }
            else if (showRemaining)
            {
                DrawRunCountdown(showEta);
            }
            else if (quickOnItsOwn)
            {
                DrawQuickSynthCountdown();
            }
            else if (!_noTime && (showEta || (timed && showSolver)))
            {
                DrawCraftCountdown();
            }

            ImGui.PopTextWrapPos();
        }

        private void ForgetLastCraft()
        {
            _shownSolver = string.Empty;
            _shownStep = null;
            _shownCraft = null;
            _expected = null;
            _shownMasterWarning = false;
            _noTime = false; // a quick synthesis takes as long as it takes, whatever solver came before
        }

        /// <summary>Text on one line, cut off at the edge rather than wrapped, so its height never changes.</summary>
        private static void SingleLine(string text)
        {
            ImGui.PushTextWrapPos(-1f);
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
        }

        /// <summary>
        ///     Text on one line that ends in "…" when it doesn't fit, so its height never changes; the whole of it
        ///     shows on hover.
        /// </summary>
        private static void FittedLine(string text, Vector4 colour)
        {
            const string ellipsis = "…";
            var room = ImGui.GetContentRegionAvail().X;
            var shown = text;
            if (ImGui.CalcTextSize(text).X > room)
            {
                // The longest start of the text that still fits with the ellipsis after it
                var fit = room - ImGui.CalcTextSize(ellipsis).X;
                int lo = 0, hi = text.Length;
                while (lo < hi)
                {
                    var mid = (lo + hi + 1) / 2;
                    if (ImGui.CalcTextSize(text[..mid]).X <= fit)
                        lo = mid;
                    else
                        hi = mid - 1;
                }
                shown = text[..lo].TrimEnd() + ellipsis;
            }

            using (ImRaii.PushColor(ImGuiCol.Text, colour))
                SingleLine(shown);
            if (!ReferenceEquals(shown, text) && ImGui.IsItemHovered())
            {
                using (ImRaii.Tooltip())
                using (ImRaii.TextWrapPos(ImGui.GetFontSize() * 35f))
                    ImGui.TextUnformatted(text);
            }
        }

        private static void MutedLine(string text)
        {
            using var colour = ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted);
            SingleLine(text);
        }

        private static IDalamudTextureWrap? ActionIcon(Skills action)
        {
            try
            {
                var id = action.IconOfAction(CharacterInfo.JobID);
                return id == 0 ? null : P.Icons.TryLoadIconAsync(id).Result;
            }
            catch
            {
                return null;
            }
        }

        private static void Muted(string text)
        {
            using var colour = ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted);
            ImGui.PushTextWrapPos(0f);
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
        }

        /// <summary>
        ///     A "craft X times" run: which craft this is out of how many, the time left on the whole run, and
        ///     a bar that drains as the run goes. Without an estimate the bar follows the crafts left instead.
        /// </summary>
        private void DrawRunCountdown(bool hasEstimate)
        {
            var left = Math.Max(0, P.Config.CraftX);
            // The count can be raised mid-run; the run is then that much longer
            var total = Endurance.RunTotal = Math.Max(Endurance.RunTotal, left);
            if (total <= 0)
                return;

            // The whole run, at the pace it is going
            // A run's first batch doesn't wait between, as nothing came before it
            var whole = EnduranceQuickSynth
                ? total * QuickEach + QuickSynthTiming.BatchesFor(total) * QuickSynthTiming.Batch - QuickSynthTiming.Between
                : total * (_perCraft * Pace + Gap) - Gap;
            Countdown(left, total, whole, hasEstimate);
        }

        /// <summary>
        ///     A quick synthesis that isn't part of a list or a "craft X times" run (started by the player, or
        ///     by Repeat Crafting with no count): which one of how many, and the time left on them.
        /// </summary>
        private void DrawQuickSynthCountdown()
        {
            var (cur, max) = Crafting.QuickSynthState;
            Countdown(Math.Clamp(max - cur, 0, max), max, max * QuickEach + QuickSynthTiming.Tail, true);
        }

        /// <summary>Whether everything still to do is quick synthesis, with nothing for a solver (or the player) to craft.</summary>
        private bool OnlyQuickSynthLeft
        {
            get
            {
                if (_estimating)
                    return false;
                if (CraftingListUI.Processing)
                    return CraftingListUI.ScheduleFrom(CraftingListFunctions.CurrentIndex).SolvedCount == 0;
                if (Endurance.Enable && P.Config.CraftingX)
                    return EnduranceQuickSynth && Crafting.CurState == Crafting.State.QuickCraft;
                return Crafting.CurState == Crafting.State.QuickCraft;
            }
        }

        /// <summary>
        ///     A craft on its own, shown the same way: the time left on it at the right, where there is
        ///     always room for it, and a bar that drains as the craft goes.
        /// </summary>
        private void DrawCraftCountdown()
        {
            var remaining = EstimatedRemaining;
            var whole = _perCraft * Pace;
            // The craft can turn out longer than first predicted; the bar is then simply full for a while
            var fraction = whole > TimeSpan.Zero ? Math.Clamp((float)(remaining / whole), 0f, 1f) : 0f;
            var time = remaining.TotalHours >= 1
                ? string.Format("{0}h {1:D2}m {2:D2}s", (int)remaining.TotalHours, remaining.Minutes, remaining.Seconds)
                : string.Format("{0:D2}m {1:D2}s", remaining.Minutes, remaining.Seconds);

            LabelledBar(CraftingStrings.TimeLeft, time, fraction, null);
        }

        /// <summary>A list being processed, shown the same way: which craft of the list this is, the time left on it, and the draining bar.</summary>
        private void DrawListCountdown(bool hasEstimate)
        {
            var total = CraftingListUI.selectedList.ExpandedList.Count;
            if (total <= 0)
                return;

            var left = Math.Clamp(total - CraftingListFunctions.CurrentIndex, 0, total);
            // Nor does a list's, if it starts with a quick synthesis
            var whole = ListTimeFrom(0);
            if (CraftingListUI.ScheduleFrom(0).QuickCount > CraftingListUI.ScheduleFrom(1).QuickCount)
                whole -= QuickSynthTiming.Between;
            Countdown(left, total, whole, hasEstimate);
        }

        /// <param name="left">Crafts still to do, counting the one in progress.</param>
        /// <param name="whole">How long all <paramref name="total"/> crafts take together.</param>
        private void Countdown(int left, int total, TimeSpan whole, bool hasEstimate)
        {
            var label = string.Format(CraftingStrings.CraftXOfY, Math.Clamp(total - left + 1, 1, total), total);
            var fraction = (float)left / total;
            var time = string.Empty;

            if (hasEstimate)
            {
                var remaining = EstimatedRemaining;
                time = remaining.TotalHours >= 1
                    ? string.Format("{0}h {1:D2}m {2:D2}s", (int)remaining.TotalHours, remaining.Minutes, remaining.Seconds)
                    : string.Format("{0:D2}m {1:D2}s", remaining.Minutes, remaining.Seconds);

                if (whole > TimeSpan.Zero)
                    fraction = (float)(remaining / whole);
            }

            LabelledBar(label, time, fraction, null);
        }

        /// <summary>One of the craft's numbers: its name, "now / most" at the right, and a slim bar underneath.</summary>
        private static void Vital(string label, int value, int max, Vector4 colour, int? ahead = null)
        {
            if (max <= 0)
                return;

            LabelledBar(label, $"{Math.Max(0, value)} / {max}", (float)value / max, colour, ahead is { } a ? (float)a / max : null);
        }

        /// <summary>
        ///     Where the solver's plan should take the craft: one line, the same height whatever it says, so the card
        ///     doesn't jump about. The result is in words as well as colour; hovering explains it and gives the quality.
        /// </summary>
        private void DrawExpected(CraftState craft)
        {
            var (text, colour) = ExpectedText(craft, _expected);
            var label = CraftingStrings.ExpectedResult;
            var pos = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            var textWidth = ImGui.CalcTextSize(text).X;

            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(pos, new Vector2(pos.X + width - textWidth - Theme.Px(Theme.Space.Sm), pos.Y + ImGui.GetTextLineHeight()), true);
            draw.AddText(pos, Theme.U32(Theme.TextMuted), label);
            draw.PopClipRect();
            draw.AddText(new Vector2(pos.X + width - textWidth, pos.Y), Theme.U32(colour), text);
            ImGui.Dummy(new Vector2(width, ImGui.GetTextLineHeight()));

            if (ImGui.IsItemHovered())
            {
                using (ImRaii.Tooltip())
                using (ImRaii.TextWrapPos(ImGui.GetFontSize() * 25f))
                {
                    ImGui.TextUnformatted(CraftingStrings.ExpectedResultHelp);
                    if (_expected is { } end && craft.CraftQualityMax > 0)
                    {
                        ImGui.Spacing();
                        ImGui.TextUnformatted($"{RaphaelCacheStrings.Quality}: {end.Quality} / {craft.CraftQualityMax}");
                    }
                }
            }
        }

        /// <summary>How the craft should end, in a few words, and the status colour that goes with it.</summary>
        private static (string Text, Vector4 Colour) ExpectedText(CraftState craft, StepState? end)
        {
            if (end is null)
                return ("-", Theme.TextMuted);

            var hq = craft.CraftQualityMax > 0 ? Calculations.GetHQChance(end.Quality * 100.0 / craft.CraftQualityMax) : 100;
            return Simulator.Status(craft, end) switch
            {
                Simulator.CraftStatus.FailedDurability or Simulator.CraftStatus.FailedMinQuality => (CraftingStrings.ExpectedFails, Theme.Danger),
                Simulator.CraftStatus.SucceededMaxQuality => (CraftingStrings.ExpectedMaxQuality, Theme.Success),
                Simulator.CraftStatus.SucceededSomeQuality => (string.Format(CraftingStrings.ExpectedHQ, hq), hq >= P.Config.MaxPercentage ? Theme.Success : Theme.Warning),
                Simulator.CraftStatus.SucceededQ1 => (string.Format(CraftingStrings.ExpectedTier, 1), Theme.Warning),
                Simulator.CraftStatus.SucceededQ2 => (string.Format(CraftingStrings.ExpectedTier, 2), Theme.Warning),
                Simulator.CraftStatus.SucceededQ3 => (string.Format(CraftingStrings.ExpectedTier, 3), Theme.Success),
                Simulator.CraftStatus.SucceededMetQualityReq => (CraftingStrings.ExpectedQualityMet, Theme.Success),
                Simulator.CraftStatus.SucceededNoQualityReq => (CraftingStrings.ExpectedCompletes, Theme.Success),
                _ => ("-", Theme.TextMuted),
            };
        }

        /// <summary>A muted label at the left, a value at the right, and a slim bar underneath.</summary>
        private static void LabelledBar(string label, string numbers, float fraction, Vector4? colour, float? ahead = null)
        {
            using var tight = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, Theme.Px(3f)));
            var pos = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            var numbersWidth = ImGui.CalcTextSize(numbers).X;

            var draw = ImGui.GetWindowDrawList();
            // The label gives way to the numbers if the two would collide
            draw.PushClipRect(pos, new Vector2(pos.X + width - numbersWidth - Theme.Px(Theme.Space.Sm), pos.Y + ImGui.GetTextLineHeight()), true);
            draw.AddText(pos, Theme.U32(Theme.TextMuted), label);
            draw.PopClipRect();
            draw.AddText(new Vector2(pos.X + width - numbersWidth, pos.Y), Theme.U32(Theme.Text), numbers);
            ImGui.Dummy(new Vector2(width, ImGui.GetTextLineHeight()));

            ThinBar(fraction, colour, ahead);
            ImGui.Dummy(new Vector2(0, Theme.Px(2f)));
        }

        /// <summary>A slim progress bar across the available width, in the accent gradient unless given a colour.</summary>
        /// <remarks><paramref name="ahead"/>, if given, is where the bar should get to: drawn as a fainter fill beyond the real one.</remarks>
        private static void ThinBar(float fraction, Vector4? colour = null, float? ahead = null)
        {
            var pos = ImGui.GetCursorScreenPos();
            var size = new Vector2(ImGui.GetContentRegionAvail().X, Theme.Px(5f));
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.Input), size.Y / 2f);
            if (ahead is { } a && a > fraction)
            {
                draw.PushClipRect(pos, pos + new Vector2(size.X * Math.Clamp(a, 0f, 1f), size.Y), true);
                draw.AddRectFilled(pos, pos + size, Theme.U32((colour ?? Theme.Accent) with { W = 0.35f }), size.Y / 2f);
                draw.PopClipRect();
            }
            var fill = size.X * Math.Clamp(fraction, 0f, 1f);
            if (fill > 0f)
            {
                draw.PushClipRect(pos, pos + new Vector2(fill, size.Y), true);
                if (colour is { } solid)
                    draw.AddRectFilled(pos, pos + size, Theme.U32(solid), size.Y / 2f);
                else
                    draw.AddRectFilledMultiColor(pos, pos + size, Theme.U32(Theme.AccentFrom), Theme.U32(Theme.AccentTo), Theme.U32(Theme.AccentTo), Theme.U32(Theme.AccentFrom));
                draw.PopClipRect();
            }
            ImGui.Dummy(size);
        }

        /// <summary>An icon and a wrapped line of text in a status colour, for things the player should notice.</summary>
        private static void Callout(FontAwesomeIcon icon, Vector4 colour, string text)
        {
            using var c = ImRaii.PushColor(ImGuiCol.Text, colour);
            using (ImRaii.PushFont(UiBuilder.IconFont))
                ImGui.TextUnformatted(icon.ToIconString());
            ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            ImGui.PushTextWrapPos(0f);
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
        }

        /// <summary>A full-width red-tinted button, for stopping things.</summary>
        private static bool DangerButton(string label)
        {
            using var colours = ImRaii.PushColor(ImGuiCol.Button, Theme.Danger with { W = 0.16f })
                .Push(ImGuiCol.ButtonHovered, Theme.Danger with { W = 0.30f })
                .Push(ImGuiCol.ButtonActive, Theme.Danger with { W = 0.42f })
                .Push(ImGuiCol.Border, Theme.Danger with { W = 0.45f })
                .Push(ImGuiCol.Text, Theme.Danger);
            return ImGui.Button(label, new Vector2(-1, Theme.LineRow(30f)));
        }

        private void ShowRecommendation(Skills action)
        {
            if (!P.Config.DisableToasts)
                RecommendationToast.Show(action);
        }

        private void OnSolverStarted(Lumina.Excel.Sheets.Recipe recipe, SolverRef solver, CraftState craft, StepState initialStep)
        {
            _estimating = false;
            _expected = null;
            if (!solver)
                return;

            // How long the game took to get from the last craft to this one
            if (_finishedAt != 0)
            {
                CraftTiming.LearnGap(Environment.TickCount64 - _finishedAt);
                _finishedAt = 0;
            }

            _noTime = solver.IsType<ExpertSolver>();
            if (_noTime)
            {
                ++_craftGeneration; // nor is any estimate from an earlier craft wanted
                return;
            }

            // Copied here, before the solver is first asked anything
            var copy = solver.Clone()!;
            var generation = ++_craftGeneration;
            var quality = initialStep.Quality;
            var rowId = recipe.RowId;
            _haveStepEstimate = false;
            _activeMs = 0;
            _stepPredicted = TimeSpan.Zero;
            InBackground(() => SolverUtils.EstimateCraftTime(copy, craft, quality), perCraft =>
            {
                if (generation != _craftGeneration)
                    return;
                _perCraft = perCraft;
                _perCraftRecipe = rowId;
                var count = P.Config.CraftingX && Endurance.Enable ? P.Config.CraftX : 1;
                _craftsAfterThis = Math.Max(0, count - 1);
                if (!_haveStepEstimate) // a step's estimate, from where the craft really is, beats this one
                    _currentRemaining = _perCraft * Pace;
                _estimating = true;
            });
        }

        /// <summary>Works something out off the game thread, then hands the answer over on the game thread. Failures are dropped.</summary>
        private static void InBackground<T>(Func<T> work, Action<T> done)
        {
            SolverThreads.Run(work).ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully)
                    Svc.Framework.RunOnFrameworkThread(() => done(t.Result));
            }, TaskScheduler.Default);
        }

        private void OnSolverFailed(Lumina.Excel.Sheets.Recipe recipe, string reason)
        {
            var text = $"{reason}. Artisan will not continue.";
            Svc.Toasts.ShowError(text);
            DuoLog.Error(text);
        }

        /// <summary>
        ///     A new step: learn from how long the last action really took, then work out afresh how long
        ///     the rest of this craft should take from the state it is actually in.
        /// </summary>
        private void UpdateEstimate(SolverRef solver, CraftState craft, StepState step, Skills action)
        {
            // The expert solver's crafts get no time (see _noTime), but where they should end is still worth showing
            var timed = !_noTime;
            if (timed)
            {
                if (_estimating && _stepPredicted > TimeSpan.Zero && _activeMs > 0)
                {
                    CraftTiming.LearnPace(_activeMs / _stepPredicted.TotalMilliseconds);
                }
                _activeMs = 0;
                _stepPredicted = SolverUtils.ActionDuration(action);
            }

            // Copied now, between the solver answering for this step and being asked about the next. Until the answer
            // is back, or if working it out fails, the countdown and the expected result stay as they were.
            var copy = solver.Clone()!;
            var craftGeneration = _craftGeneration;
            var generation = ++_stepGeneration;
            InBackground(() => SolverUtils.PlayOut(copy, craft, step, action), result =>
            {
                if (craftGeneration != _craftGeneration || generation != _stepGeneration)
                    return;
                _expected = result.Final;
                if (timed)
                {
                    _currentRemaining = result.Time * Pace;
                    _haveStepEstimate = true;
                }
            });
        }

        private void OnSolverFinished(Lumina.Excel.Sheets.Recipe? recipe, SolverRef solver, CraftState craft, StepState finalStep)
        {
            _estimating = false;
            ++_craftGeneration; // estimates still being worked out are for a craft that's over
        }

        private void OnRecommendationReady(Lumina.Excel.Sheets.Recipe? recipe, SolverRef solver, CraftState craft, StepState step, Solver.Recommendation recommendation)
        {
            if (!Simulator.CanUseAction(craft, step, recommendation.Action))
            {
                return;
            }
            UpdateEstimate(solver, craft, step, recommendation.Action);
            ShowRecommendation(recommendation.Action);
            // The do-next count has already gone down for the step this is for (the first of them was pressed by hand)
            if (P.Config.AutoMode || Endurance.IPCOverride || _doNextCounter > 0)
            {
                Svc.Log.Debug($"{_doNextCounter} donext");

                // Pressed only while this step is waiting for an action. While one is going off the game would queue it
                // up for the step after; and if something else was used instead (a Material Miracle by hand, say), the
                // craft is past this step and it's out of date, so it's dropped rather than landing a step late.
                var forStep = step;
                var action = recommendation.Action;
                if (!P.Config.ReplicateMacroDelay)
                    P.CTM.DelayNext(P.Config.AutoDelay);
                // Steps are records, so this is by reference: the next craft's first step can equal this one in every value
                P.CTM.Enqueue(() => !ReferenceEquals(Crafting.CurStep, forStep) || Crafting.CurState == Crafting.State.InProgress, 3000, true, "WaitForStateToUseAction");
                P.CTM.Enqueue(() =>
                {
                    // Out of date, or the player has since turned off whatever was pressing actions for them
                    if (!ReferenceEquals(Crafting.CurStep, forStep) || !(P.Config.AutoMode || Endurance.IPCOverride || _doNextCounter > 0))
                        return true;
                    return Crafting.CurState == Crafting.State.InProgress && ActionManagerEx.UseSkill(action);
                }, "UseRecommendedAction");
                if (P.Config.ReplicateMacroDelay)
                    P.CTM.DelayNext(Calculations.ActionIsLengthyAnimation(action) ? 3000 : 2000);
            }
        }
    }
}
