using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Bindings.ImGui;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using ECommons.Logging;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Artisan.UI
{
    internal static class MacroUI
    {
        private static string _newMacroName = string.Empty;
        private static bool _keyboardFocus;
        private const string MacroNamePopupLabel = "Macro Name";
        private static bool reorderMode = false;

        private static List<int> quickAssignPossibleDifficulties = new();
        private static int quickAssignMaxDifficulty => quickAssignPossibleDifficulties.LastOrDefault();
        private static int quickAssignMinDifficulty => quickAssignPossibleDifficulties.FirstOrDefault();

        private static List<int> quickAssignPossibleQualities = new();
        private static int quickAssignMaxQuality => quickAssignPossibleQualities.LastOrDefault();
        private static int quickAssignMinQuality => quickAssignPossibleQualities.FirstOrDefault();

        private static bool[] quickAssignJobs = new bool[8];
        private static Dictionary<int, bool> quickAssignDurabilities = new();

        internal static void Draw()
        {
            try
            {
                ImGui.TextWrapped(MacrosStrings.ThisTabWillAllowYouToAdd);
                ImGui.Separator();

                if (Svc.ClientState.IsLoggedIn && Crafting.CurState is not Crafting.State.IdleNormal and not Crafting.State.IdleBetween)
                {
                    ImGui.Text(CommonStrings.CraftingInProgressMacroSettingsWillBe);
                    return;
                }
                ImGui.Spacing();
                if (ImGui.Button(MacrosStrings.ImportMacroFromClipboard))
                    OpenMacroNamePopup(MacroNameUse.FromClipboard);

                if (ImGui.Button(MacrosStrings.ImportMacroFromClipboardArtisanExport))
                {
                    try
                    {
                        var import = JsonConvert.DeserializeObject<MacroSolverSettings.Macro>(ImGui.GetClipboardText());
                        if (import != null)
                        {
                            P.Config.MacroSolverConfig.AddNewMacro(import);
                            P.Config.Save();
                        }
                    }
                    catch (Exception ex)
                    {
                        ex.Log();
                        Notify.Error(MacrosStrings.UnableToImport);
                    }
                }

                if (ImGui.Button(MacrosStrings.NewMacro))
                    OpenMacroNamePopup(MacroNameUse.NewMacro);

                DrawMacroNamePopup(MacroNameUse.FromClipboard);
                DrawMacroNamePopup(MacroNameUse.NewMacro);

                if (P.Config.MacroSolverConfig.Macros.Count > 0)
                {
                    if (P.Config.MacroSolverConfig.Macros.Count > 1)
                        ImGui.Checkbox(MacrosStrings.ReorderModeClickAndDragToReorder, ref reorderMode);
                    else
                        reorderMode = false;

                    if (reorderMode)
                        ImGuiEx.CenterColumnText(MacrosStrings.ReorderMode);
                    else
                        ImGuiEx.CenterColumnText(MacrosStrings.MacroEditorSelect);

                    if (ImGui.BeginChild("##selector", new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetContentRegionAvail().Y), true))
                    {
                        for (int i = 0; i < P.Config.MacroSolverConfig.Macros.Count; i++)
                        {
                            var m = P.Config.MacroSolverConfig.Macros[i];
                            int cpCost = GetCPCost(m);
                            var selected = ImGui.Selectable(string.Format(MacrosStrings.XCPCostXIDX, m.Name, cpCost, m.ID) + $"###{m.ID}");

                            if (ImGui.IsItemActive() && !ImGui.IsItemHovered() && reorderMode)
                            {
                                int i_next = i + (ImGui.GetMouseDragDelta(ImGuiMouseButton.Left).Y < 0f ? -1 : 1);
                                if (i_next >= 0 && i_next < P.Config.MacroSolverConfig.Macros.Count)
                                {
                                    P.Config.MacroSolverConfig.Macros[i] = P.Config.MacroSolverConfig.Macros[i_next];
                                    P.Config.MacroSolverConfig.Macros[i_next] = m;
                                    P.Config.Save();
                                    ImGui.ResetMouseDragDelta();
                                }
                            }

                            if (selected && !reorderMode && !P.ws.Windows.Any(x => x.WindowName.Contains(m.ID.ToString())))
                            {
                                new MacroEditor(m);
                            }
                        }

                    }
                    ImGui.EndChild();
                }
            }
            catch { }
        }

        public static int GetCPCost(MacroSolverSettings.Macro m)
        {
            Skills previousAction = Skills.None;
            int output = 0;
            int tcr = 0;
            foreach (var step in m.Steps)
            {
                if (step.Action == Skills.TouchCombo)
                {
                    output += 18;
                }
                if (step.Action == Skills.TouchComboRefined)
                {
                    if (tcr % 2 == 1)
                        output += 18;
                    else
                        output += 24;

                    tcr++;

                }
                output += Simulator.GetBaseCPCost(step.Action, previousAction);
                previousAction = step.Action;
            }
            return output;
        }

        public static double GetMacroLength(MacroSolverSettings.Macro m)
        {
            double output = 0;
            var delay = (double)P.Config.AutoDelay + (P.Config.DelayRecommendation ? P.Config.RecommendationDelay : 0);
            var delaySeconds = delay / 1000;

            foreach (var step in m.Steps)
            {
                if (step.Action.ActionIsLengthyAnimation())
                {
                    output += 2.5 + delaySeconds;
                }
                else
                {
                    output += 1.25 + delaySeconds;
                }
            }

            return Math.Round(output, 2);

        }

        public static float GetTeamcraftMacroLength(MacroSolverSettings.Macro m)
        {
            float output = 0;
            foreach (var step in m.Steps)
            {
                if (step.Action.ActionIsLengthyAnimation())
                {
                    output += 3f;
                }
                else
                {
                    output += 2f;
                }
            }

            return output;

        }

        private static void DrawMacroNamePopup(MacroNameUse use)
        {
            if (ImGui.BeginPopup($"{MacroNamePopupLabel}{use}"))
            {
                if (_keyboardFocus)
                {
                    ImGui.SetKeyboardFocusHere();
                    _keyboardFocus = false;
                }

                if (ImGui.InputText(CommonStrings.MacroName + "##macroName", ref _newMacroName, 64, ImGuiInputTextFlags.EnterReturnsTrue) && _newMacroName.Any())
                {
                    switch (use)
                    {
                        case MacroNameUse.NewMacro:
                            MacroSolverSettings.Macro newMacro = new();
                            newMacro.Name = _newMacroName;
                            P.Config.MacroSolverConfig.AddNewMacro(newMacro);
                            P.Config.Save();
                            new MacroEditor(newMacro);
                            break;
                        case MacroNameUse.FromClipboard:
                            try
                            {
                                var steps = ParseMacro(ImGui.GetClipboardText(), false);
                                if (steps.Count > 0)
                                {
                                    var macro = new MacroSolverSettings.Macro();
                                    macro.Name = _newMacroName;
                                    macro.Steps = steps;
                                    P.Config.MacroSolverConfig.AddNewMacro(macro);
                                    P.Config.Save();
                                    DuoLog.Information(string.Format(MacrosStrings.XHasBeenSaved, macro.Name));
                                }
                                else
                                {
                                    DuoLog.Error(MacrosStrings.UnableToParseClipboardPleaseCheckYour);
                                }
                            }
                            catch (Exception e)
                            {
                                Svc.Log.Information($"Could not save new Macro from Clipboard:\n{e}");
                            }

                            break;
                    }

                    _newMacroName = string.Empty;
                    ImGui.CloseCurrentPopup();
                }

                ImGui.EndPopup();
            }
        }

        public static List<MacroSolverSettings.MacroStep> ParseMacro(string text, bool raphParseEN = false)
        {
            var res = new List<MacroSolverSettings.MacroStep>();
            if (string.IsNullOrWhiteSpace(text))
            {
                return res;
            }

            using (System.IO.StringReader reader = new System.IO.StringReader(text))
            {
                string line = "";
                while ((line = reader.ReadLine()!) != null)
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 1) continue;

                    var iStart = 0;
                    if (parts[0].Equals("/ac", StringComparison.CurrentCultureIgnoreCase) || parts[0].Equals("/action", StringComparison.CurrentCultureIgnoreCase))
                        ++iStart;
                    else if (parts[0].Contains("/", StringComparison.CurrentCultureIgnoreCase))
                        continue;

                    var builder = new StringBuilder();
                    for (int i = iStart; i < parts.Length; i++)
                    {
                        if (parts[i].Contains("<")) continue;
                        builder.Append(parts[i]);
                        builder.Append(" ");
                    }
                    var action = builder.ToString().Trim();
                    action = action.Replace("\"", "");
                    if (string.IsNullOrEmpty(action)) continue;

                    if (action.Equals("Artisan Recommendation", StringComparison.CurrentCultureIgnoreCase) || action.Equals("*"))
                    {
                        res.Add(new() { Action = Skills.None });
                        continue;
                    }

                    // Accept names in Artisan's language as well as the game client's, since in-game macros are always written in the latter.
                    var clientLanguage = Svc.ClientState.ClientLanguage;
                    var alsoClient = !raphParseEN && clientLanguage != LuminaSheets.Language;
                    bool Matches(Skills s, Func<string, string> normalise)
                        => normalise(s.NameOfAction(raphParseEN)).Equals(action, StringComparison.CurrentCultureIgnoreCase)
                        || (alsoClient && normalise(s.NameOfAction(clientLanguage)).Equals(action, StringComparison.CurrentCultureIgnoreCase));

                    var act = Enum.GetValues(typeof(Skills)).Cast<Skills>().FirstOrDefault(s => Matches(s, n => n));
                    if (act == default)
                    {
                        act = Enum.GetValues(typeof(Skills)).Cast<Skills>().FirstOrDefault(s => Matches(s, n => n.Replace(" ", "").Replace("'", "")));
                        if (act == default)
                        {
                            DuoLog.Error(string.Format(MacrosStrings.UnableToParseActionX, action));
                            continue;
                        }
                    }
                    res.Add(new() { Action = act });
                }
            }
            return res;
        }

        private static void OpenMacroNamePopup(MacroNameUse use)
        {
            _newMacroName = string.Empty;
            _keyboardFocus = true;
            ImGui.OpenPopup($"{MacroNamePopupLabel}{use}");
        }

        internal static List<MacroSolverSettings.MacroStep> ParseMacro(IEnumerable<int> skillIds, CraftState craft)
        {
            var res = new List<MacroSolverSettings.MacroStep>();
            if (skillIds.Count() == 0)
            {
                return res;
            }

            var dura = craft.CraftDurability;
            var step = Simulator.CreateInitial(craft, 0);
            for (int i = 0; i < skillIds.Count(); i++)
            {
                var secondPrevAct = (Skills)skillIds.ElementAtOrDefault(i - 2);
                var prevAct = (Skills)skillIds.ElementAtOrDefault(i - 1);
                var act = (Skills)skillIds.ElementAt(i);
                var nextAct = (Skills)skillIds.ElementAtOrDefault(i + 1);

                var nextStep = Simulator.Execute(craft, step, act, 0, 1);

                res.Add(new() { Action = act });

                if (act == Skills.GreatStrides && nextAct == Skills.ByregotsBlessing && step.Durability > 10)
                {
                    res[i].ExcludeExcellent = true;
                    res[i].ReplacementAction = Skills.ByregotsBlessing;
                    res[i].ReplaceOnExclude = true;
                }

                if (i > 0 && res[i - 1].ExcludeExcellent && act == Skills.ByregotsBlessing)
                {
                    res[i].ExcludePoor = true;
                    res[i].ReplacementAction = Skills.Observe;
                    res[i].ReplaceOnExclude = true;
                }

                step = nextStep.Item2;
            }

            return res;
        }

        internal enum MacroNameUse
        {
            SaveCurrent,
            NewMacro,
            DuplicateMacro,
            FromClipboard,
        }
    }
}
