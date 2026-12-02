using Artisan.Autocraft;
using Artisan.CraftingLists;
using Artisan.CraftingLogic;
using Artisan.FCWorkshops;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Artisan.UI.KTK;
using Artisan.UI.Tables;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using ECommons;
using ECommons.Automation;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.ImGuiMethods;
using ECommons.WindowsFormsReflector;
using Lumina.Excel.Sheets;
using PunishLib.ImGuiMethods;
using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using TerraFX.Interop.Windows;
using ThreadLoadImageHandler = ECommons.ImGuiMethods.ThreadLoadImageHandler;

namespace Artisan.UI
{
    unsafe internal class PluginUI : Window
    {
        public event EventHandler<bool>? CraftingWindowStateChanged;
        public ExpertSolverSettingsUI ExpertSettingsUI = new();
        public RaphaelCacheUI RaphaelCacheUI = new();

        private bool visible = false;
        public OpenWindow OpenWindow { get; set; }

        public bool Visible
        {
            get { return this.visible; }
            set { this.visible = value; }
        }

        private bool settingsVisible = false;
        public bool SettingsVisible
        {
            get { return this.settingsVisible; }
            set { this.settingsVisible = value; }
        }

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

        public override void PreDraw()
        {
            if (!P.Config.DisableTheme)
            {
                P.Style.Push();
                P.StylePushed = true;
            }

        }

        public override void PostDraw()
        {
            if (P.StylePushed)
            {
                P.Style.Pop();
                P.StylePushed = false;
            }
        }

        public void Dispose()
        {

        }

        public override void Draw()
        {
            try
            {
                if (DalamudInfo.IsOnStaging())
                {
                    var scale = ImGui.GetIO().FontGlobalScale;
                    ImGui.GetIO().FontGlobalScale = scale * 1.5f;
                    using (var f = ImRaii.PushFont(ImGui.GetFont()))
                    {
                        ImGuiEx.TextWrapped(CommonStrings.ListenBuddyYoureOnDalamudStagingTheres);
                        ImGui.Separator();

                        ImGui.Spacing();
                        ImGui.GetIO().FontGlobalScale = scale;
                    }

                }
                var region = ImGui.GetContentRegionAvail();
                var itemSpacing = ImGui.GetStyle().ItemSpacing;

                var topLeftSideHeight = region.Y;

                ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(5f.Scale(), 0));
                try
                {
                    ShowEnduranceMessage();

                    using (var table = ImRaii.Table($"ArtisanTableContainer", 2, ImGuiTableFlags.Resizable))
                    {
                        if (!table)
                            return;

                        ImGui.TableSetupColumn("##LeftColumn", ImGuiTableColumnFlags.WidthFixed, ImGui.GetWindowWidth() / 2);

                        ImGui.TableNextColumn();

                        var regionSize = ImGui.GetContentRegionAvail();

                        ImGui.PushStyleVar(ImGuiStyleVar.SelectableTextAlign, new Vector2(0.5f, 0.5f));
                        using (var leftChild = ImRaii.Child($"###ArtisanLeftSide", regionSize with { Y = topLeftSideHeight }, false, ImGuiWindowFlags.NoDecoration))
                        {
                            var imagePath = Path.Combine(Svc.PluginInterface.AssemblyLocation.DirectoryName!, "Images/artisan-icon.png");

                            if (ThreadLoadImageHandler.TryGetTextureWrap(imagePath, out var logo))
                            {
                                ImGuiEx.LineCentered("###ArtisanLogo", () =>
                                {
                                    ImGui.Image(logo.Handle, new(125f.Scale(), 125f.Scale()));
                                    if (ImGui.IsItemHovered())
                                    {
                                        ImGui.BeginTooltip();
                                        ImGui.Text(CommonStrings.YouAreThe69ThPersonTo);
                                        ImGui.EndTooltip();
                                    }
                                });

                            }
                            ImGui.Spacing();
                            ImGui.Separator();

                            if (ImGui.Selectable(CommonStrings.Overview, OpenWindow == OpenWindow.Overview))
                            {
                                OpenWindow = OpenWindow.Overview;
                            }
                            ImGui.Spacing();
                            if (ImGui.Selectable(CommonStrings.Settings, OpenWindow == OpenWindow.Main))
                            {
                                OpenWindow = OpenWindow.Main;
                            }
                            ImGui.Spacing();
                            if (ImGui.Selectable(CommonStrings.Endurance, OpenWindow == OpenWindow.Endurance))
                            {
                                OpenWindow = OpenWindow.Endurance;
                            }
                            ImGui.Spacing();
                            if (ImGui.Selectable(CommonStrings.Macros, OpenWindow == OpenWindow.Macro))
                            {
                                OpenWindow = OpenWindow.Macro;
                            }
                            if (P.Config.ExpertSolverConfig.EnableExpertProfiles)
                            {
                                ImGui.Spacing();
                                if (ImGui.Selectable(CommonStrings.ExpertProfiles, OpenWindow == OpenWindow.ExpertProfiles))
                                {
                                    OpenWindow = OpenWindow.ExpertProfiles;
                                }
                            }
                            ImGui.Spacing();
                            if (ImGui.Selectable(CommonStrings.RaphaelCache, OpenWindow == OpenWindow.RaphaelCache))
                            {
                                OpenWindow = OpenWindow.RaphaelCache;
                            }
                            ImGui.Spacing();
                            if (ImGui.Selectable(CommonStrings.RecipeAssigner, OpenWindow == OpenWindow.Assigner))
                            {
                                OpenWindow = OpenWindow.Assigner;
                            }
                            ImGui.Spacing();
                            if (ImGui.Selectable(CommonStrings.CraftingLists, OpenWindow == OpenWindow.Lists))
                            {
                                OpenWindow = OpenWindow.Lists;
                            }
                            ImGui.Spacing();
                            if (ImGui.Selectable(CommonStrings.ListBuilder, OpenWindow == OpenWindow.SpecialList))
                            {
                                OpenWindow = OpenWindow.SpecialList;
                            }
                            ImGui.Spacing();
                            if (ImGui.Selectable(CommonStrings.FCWorkshops, OpenWindow == OpenWindow.FCWorkshop))
                            {
                                OpenWindow = OpenWindow.FCWorkshop;
                            }
                            ImGui.Spacing();
                            if (ImGui.Selectable(CommonStrings.Simulator, OpenWindow == OpenWindow.Simulator))
                            {
                                OpenWindow = OpenWindow.Simulator;
                            }
                            ImGui.Spacing();
                            if (ImGui.Selectable(CommonStrings.About, OpenWindow == OpenWindow.About))
                            {
                                OpenWindow = OpenWindow.About;
                            }


#if DEBUG
                            drawDebugTab();
#else
                        if(GenericHelpers.IsKeyPressed(Keys.LControlKey) && GenericHelpers.IsKeyPressed(Keys.LShiftKey)) drawDebugTab();
#endif
                            void drawDebugTab()
                            {
                                ImGui.Spacing();
                                if (ImGui.Selectable(CommonStrings.DEBUG, OpenWindow == OpenWindow.Debug))
                                {
                                    OpenWindow = OpenWindow.Debug;
                                }
                                ImGui.Spacing();
                            }


                        }

                        ImGui.PopStyleVar();
                        ImGui.TableNextColumn();
                        using (var rightChild = ImRaii.Child($"###ArtisanRightSide", Vector2.Zero, false))
                        {
                            switch (OpenWindow)
                            {
                                case OpenWindow.Main:
                                    DrawMainWindow();
                                    break;
                                case OpenWindow.Endurance:
                                    Endurance.Draw();
                                    break;
                                case OpenWindow.Lists:
                                    CraftingListUI.Draw();
                                    break;
                                case OpenWindow.About:
                                    AboutTab.Draw("Artisan");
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

        private void DrawOverview()
        {
            var imagePath = Path.Combine(Svc.PluginInterface.AssemblyLocation.DirectoryName!, "Images/artisan.png");

            if (ThreadLoadImageHandler.TryGetTextureWrap(imagePath, out var logo))
            {
                ImGuiEx.LineCentered("###ArtisanTextLogo", () =>
                {
                    ImGui.Image(logo.Handle, new Vector2(logo.Width, 100f.Scale()));
                });
            }

            ImGuiEx.LineCentered("###ArtisanOverview", () =>
            {
                ImGuiEx.TextUnderlined(OverviewStrings.ArtisanOverview);
            });
            ImGui.Spacing();

            ImGuiEx.TextWrapped(OverviewStrings.IWouldFirstLikeToThankYou);
            ImGui.Spacing();
            ImGuiEx.TextWrapped(OverviewStrings.BeforeYouGetStartedWithArtisanWe);

            ImGui.Spacing();
            ImGuiEx.LineCentered("###ArtisanModes", () =>
            {
                ImGuiEx.TextUnderlined(OverviewStrings.CraftingModes);
            });
            ImGui.Spacing();

            ImGuiEx.TextWrapped(string.Format(OverviewStrings.ArtisanFeaturesAnAutomaticActionExecutionMode));

            var automode = Path.Combine(Svc.PluginInterface.AssemblyLocation.DirectoryName!, "Images/AutoMode.png");

            if (ThreadLoadImageHandler.TryGetTextureWrap(automode, out var example))
            {
                ImGuiEx.LineCentered("###AutoModeExample", () =>
                {
                    ImGui.Image(example.Handle, new Vector2(example.Width, example.Height));
                });
            }

            ImGuiEx.TextWrapped(string.Format(OverviewStrings.IfYouDoNotHaveTheAutomatic));

            var craftWindowExample = Path.Combine(Svc.PluginInterface.AssemblyLocation.DirectoryName!, "Images/ThemeCraftingWindowExample.png");

            if (ThreadLoadImageHandler.TryGetTextureWrap(craftWindowExample, out example))
            {
                ImGuiEx.LineCentered("###CraftWindowExample", () =>
                {
                    ImGui.Image(example.Handle, new Vector2(example.Width, example.Height));
                });
            }

            ImGuiEx.TextWrapped(string.Format(OverviewStrings.ByClickingTheExecuteRecommendedActionButton));

            var outlineExample = Path.Combine(Svc.PluginInterface.AssemblyLocation.DirectoryName!, "Images/OutlineExample.png");

            if (ThreadLoadImageHandler.TryGetTextureWrap(outlineExample, out example))
            {
                ImGuiEx.LineCentered("###OutlineExample", () =>
                {
                    ImGui.Image(example.Handle, new Vector2(example.Width, example.Height));
                });
            }

            ImGui.Spacing();
            ImGuiEx.LineCentered("###ArtisanSuggestions", () =>
            {
                ImGuiEx.TextUnderlined(OverviewStrings.SolversMacros);
            });
            ImGui.Spacing();

            ImGuiEx.TextWrapped(string.Format(OverviewStrings.ArtisanByDefaultWillProvideYouWith));

            ImGui.Spacing();
            ImGuiEx.TextUnderlined(OverviewStrings.ClickHereToBeTakenToThe);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
            if (ImGui.IsItemClicked())
            {
                OpenWindow = OpenWindow.Macro;
            }
            ImGui.Spacing();
            ImGuiEx.TextWrapped(OverviewStrings.OnceYouHaveCreatedAMacroYou);


            var recipeWindowExample = Path.Combine(Svc.PluginInterface.AssemblyLocation.DirectoryName!, "Images/RecipeWindowExample.png");

            if (ThreadLoadImageHandler.TryGetTextureWrap(recipeWindowExample, out example))
            {
                ImGuiEx.LineCentered("###RecipeWindowExample", () =>
                {
                    ImGui.Image(example.Handle, new Vector2(example.Width, example.Height));
                });
            }


            ImGuiEx.TextWrapped(string.Format(OverviewStrings.SelectAMacroYouHaveCreatedFrom));


            ImGui.Spacing();
            ImGuiEx.LineCentered("###Endurance", () =>
            {
                ImGuiEx.TextUnderlined(CommonStrings.Endurance);
            });
            ImGui.Spacing();

            ImGuiEx.TextWrapped(string.Format(OverviewStrings.ArtisanHasAModeTitledEnduranceMode));

            ImGui.Spacing();
            ImGuiEx.TextUnderlined(OverviewStrings.ClickHereToBeTakenToThe2);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
            if (ImGui.IsItemClicked())
            {
                OpenWindow = OpenWindow.Endurance;
            }

            ImGui.Spacing();
            ImGuiEx.LineCentered("###Lists", () =>
            {
                ImGuiEx.TextUnderlined(CommonStrings.CraftingLists);
            });
            ImGui.Spacing();

            ImGuiEx.TextWrapped(string.Format(OverviewStrings.ArtisanAlsoHasTheAbilityToCreate));

            ImGui.Spacing();
            ImGuiEx.TextUnderlined(OverviewStrings.ClickHereToBeTakenToThe3);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
            if (ImGui.IsItemClicked())
            {
                OpenWindow = OpenWindow.Lists;
            }

            ImGui.Spacing();
            ImGuiEx.LineCentered("###Questions", () =>
            {
                ImGuiEx.TextUnderlined(OverviewStrings.GotQuestions);
            });
            ImGui.Spacing();

            ImGuiEx.TextWrapped(OverviewStrings.IfYouHaveQuestionsAboutThingsNot);
            ImGui.SameLine(ImGui.GetCursorPosX(), 1.5f);
            ImGuiEx.TextUnderlined(OverviewStrings.DiscordServer);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (ImGui.IsItemClicked())
                {
                    Util.OpenLink("https://discord.gg/Zzrcc8kmvy");
                }
            }

            ImGuiEx.TextWrapped(OverviewStrings.YouCanAlsoRaiseIssuesOnOur);
            ImGui.SameLine(ImGui.GetCursorPosX(), 2f);
            ImGuiEx.TextUnderlined(OverviewStrings.GithubPage);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

                if (ImGui.IsItemClicked())
                {
                    Util.OpenLink("https://github.com/PunishXIV/Artisan");
                }
            }

        }

        public static void DrawMainWindow()
        {
            ImGui.TextWrapped(SettingsStrings.HereYouCanChangeSomeSettingsArtisan);
            ImGui.TextWrapped(SettingsStrings.InOrderToUseArtisansManualRecommendation);
            bool autoEnabled = P.Config.AutoMode;
            int maxQuality = P.Config.MaxPercentage;
            bool useSpecialist = P.Config.UseSpecialist;
            //bool showEHQ = P.Config.ShowEHQ;
            //bool useSimulated = P.Config.UseSimulatedStartingQuality;

            bool changed = false;

            ImGui.Dummy(new Vector2(0, 5f));
            ImGui.Separator();
            ImGui.Dummy(new Vector2(0, 5f));

            if (ImGui.CollapsingHeader(SettingsStrings.GeneralSettings))
            {
                ImGui.Indent();

                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(CommonStrings.AutoActionMode);
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                if (ImGui.Checkbox(SettingsStrings.AutomaticActionExecutionMode2, ref autoEnabled))
                {
                    P.Config.AutoMode = autoEnabled;
                    P.Config.Save();
                }
                ImGuiComponents.HelpMarker(SettingsStrings.AutomaticallyUseEachRecommendedActionInsteadOf);

                if (autoEnabled)
                {
                    ImGui.Indent();
                    changed |= ImGui.Checkbox(SettingsStrings.ReplicateMacroDelay, ref P.Config.ReplicateMacroDelay);
                    ImGuiComponents.HelpMarker(SettingsStrings.ThisSettingWillDelayEachAutomaticAction);

                    if (!P.Config.ReplicateMacroDelay)
                    {
                        var delay = P.Config.AutoDelay;
                        ImGui.PushItemWidth(250);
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
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(SettingsStrings.Consumables);
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                changed |= ImGui.Checkbox(SettingsStrings.EnforceConsumables, ref P.Config.AbortIfNoFoodPot);
                ImGuiComponents.HelpMarker(SettingsStrings.ArtisanWillRequireTheConfiguredFoodManual);

                changed |= ImGui.Checkbox(SettingsStrings.UseConsumablesForTrialCrafts, ref P.Config.UseConsumablesTrial);
                changed |= ImGui.Checkbox(SettingsStrings.UseConsumablesForQuickSynthCrafts, ref P.Config.UseConsumablesQuickSynth);

                ImGui.SetNextItemWidth(32f.Scale());
                if (ImGui.InputInt(SettingsStrings.DontUseConsumablesWhenLevelDifferenceWith, ref P.Config.ConsumableLevelGapDifference))
                {
                    if (P.Config.ConsumableLevelGapDifference < 0)
                        P.Config.ConsumableLevelGapDifference = 0;

                    P.Config.Save();
                }

                StringBuilder helper = new("You will not use consumables on crafts below this level for each of the following jobs:\n\n");
                for (uint i = (uint)Job.CRP; i <= (uint)Job.ALC; i++)
                {
                    var j = Svc.Data.GetExcelSheet<ClassJob>().GetRow(i).Abbreviation.ToString().ToUpper();
                    var l = CharacterInfo.JobLevel((Job)i);
                    var d = Math.Max(1, l - P.Config.ConsumableLevelGapDifference);
                    helper.Append($"{j} - {d}\n");
                }
                var maxLevel = Svc.Data.GetExcelSheet<RecipeLevelTable>().Max(x => x.ClassJobLevel);
                ImGuiComponents.HelpMarker(string.Format(SettingsStrings.SetThisToXToDisableX, maxLevel, helper));

                if (ImGui.CollapsingHeader(SettingsStrings.DefaultConsumables))
                {
                    ImGui.Indent();
                    changed |= P.Config.DefaultConsumables.DrawFood();
                    changed |= P.Config.DefaultConsumables.DrawPotion();
                    changed |= P.Config.DefaultConsumables.DrawManual();
                    changed |= P.Config.DefaultConsumables.DrawSquadronManual();
                    ImGui.Unindent();
                }

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(SettingsStrings.Repairs);
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                changed |= ImGui.Checkbox(SettingsStrings.PrioritizeNPCRepairsOverSelfRepairs, ref P.Config.PrioritizeRepairNPC);
                ImGuiComponents.HelpMarker(SettingsStrings.WhenRepairingIfARepairNPCIs);

                changed |= ImGui.Checkbox(SettingsStrings.DisableEnduranceIfUnableToRepair, ref P.Config.DisableEnduranceNoRepair);
                ImGuiComponents.HelpMarker(SettingsStrings.EnduranceIsWhatContinuesCraftingTheSame);

                changed |= ImGui.Checkbox(SettingsStrings.PauseListsIfUnableToRepair, ref P.Config.DisableListsNoRepair);

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(SettingsStrings.Sounds);
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                changed |= ImGui.Checkbox(SettingsStrings.PlaySoundAfterFinishingEndurance, ref P.Config.PlaySoundFinishEndurance);
                changed |= ImGui.Checkbox(SettingsStrings.PlaySoundAfterFinishingAList, ref P.Config.PlaySoundFinishList);
                changed |= ImGui.Checkbox(SettingsStrings.PlaySoundOnErrors, ref P.Config.PlaySoundError);

                if (P.Config.PlaySoundFinishEndurance || P.Config.PlaySoundFinishList || P.Config.PlaySoundError)
                {
                    ImGui.PushItemWidth(250);
                    changed |= ImGui.SliderFloat(SettingsStrings.Volume, ref P.Config.SoundVolume, 0f, 1f, "%.2f");
                }

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(SettingsStrings.Misc);
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                ImGui.PushItemWidth(250);
                var currentLanguage = Localization.SupportedLanguages.FirstOrDefault(x => x.Code == P.Config.Language).Name ?? SettingsStrings.LanguageAutomatic;
                if (ImGui.BeginCombo(SettingsStrings.Language + "###ArtisanLanguage", currentLanguage))
                {
                    if (ImGui.Selectable(SettingsStrings.LanguageAutomatic, string.IsNullOrEmpty(P.Config.Language)))
                    {
                        P.Config.Language = string.Empty;
                        Localization.Apply();
                        changed = true;
                    }

                    foreach (var (code, name) in Localization.SupportedLanguages)
                    {
                        if (ImGui.Selectable(name, P.Config.Language == code))
                        {
                            P.Config.Language = code;
                            Localization.Apply();
                            changed = true;
                        }
                    }

                    ImGui.EndCombo();
                }
                ImGuiComponents.HelpMarker(SettingsStrings.LanguageHelp);

                changed |= ImGui.Checkbox(SettingsStrings.DisableEnduranceAndPauseListsWhenDuty, ref P.Config.RequestToStopDuty);

                if (P.Config.RequestToStopDuty)
                {
                    changed |= ImGui.Checkbox(SettingsStrings.ResumeEnduranceAndUnpauseListsWhenDone, ref P.Config.RequestToResumeDuty);

                    if (P.Config.RequestToResumeDuty)
                    {
                        ImGui.PushItemWidth(250);
                        changed |= ImGui.SliderInt(SettingsStrings.DelayBeforeResumingSeconds, ref P.Config.RequestToResumeDelay, 5, 60);
                    }
                }

                changed |= ImGui.Checkbox(SettingsStrings.DisableAutoEquippingRequiredItemsForSpecial, ref P.Config.DontEquipItems);
                ImGuiComponents.HelpMarker(SettingsStrings.ExamplesIncludeTheIxalSocietyQuestAnd);

                ImGui.Dummy(new Vector2(0, 5f));
                if (ImGuiEx.ButtonCtrl(SettingsStrings.ResetAllCosmicExplorationRecipeConfigs))
                {
                    var copy = P.Config.RecipeConfigs;
                    foreach (var c in copy)
                    {
                        if (Svc.Data.GetExcelSheet<Recipe>().GetRow(c.Key).Number == 0)
                            P.Config.RecipeConfigs.Remove(c.Key);
                    }
                    P.Config.Save();
                }

                ImGui.Unindent();

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 10f));
            }

            if (ImGui.CollapsingHeader(SettingsStrings.MacroSettings))
            {
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                changed |= ImGui.Checkbox(SettingsStrings.SkipMacroStepIfUnableToUse, ref P.Config.SkipMacroStepIfUnable);
                changed |= ImGui.Checkbox(SettingsStrings.PreventArtisanFromAutoSolvingAfterMacro, ref P.Config.DisableMacroArtisanRecommendation);
                ImGuiComponents.HelpMarker(SettingsStrings.OnlyAppliesIfTheMacroDoesntFinish);

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 10f));
            }

            if (ImGui.CollapsingHeader(SettingsStrings.StandardRecipeSolverSettings))
            {
                string ProgressString = LuminaSheets.AddonSheet[213].Text.ToString();
                string QualityString = LuminaSheets.AddonSheet[216].Text.ToString();
                string ConditionString = LuminaSheets.AddonSheet[215].Text.ToString();

                ImGui.Indent();

                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(SettingsStrings.ActionUsage);
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                P.PluginUi.ExpertSettingsUI.DrawIconText(SettingsStrings.ForceSTricksOfTradeWhenXIs, [ConditionString.ToLower()]);
                P.PluginUi.ExpertSettingsUI.HelpMarkerWithIcons([SettingsStrings.TheseOptionsMakeTheSolverPrioritizeS, SettingsStrings.ThisIsOnlyInvokedWhenSPreciseTouch, SettingsStrings.STricksOfTradeWillBeUsedRegardlessWhen], [ConditionString.ToLower()]);
                ImGui.Indent();
                changed |= P.PluginUi.ExpertSettingsUI.CheckboxWithIcons("useTricksGood", ref P.Config.UseTricksGood, SettingsStrings.CGood);
                changed |= P.PluginUi.ExpertSettingsUI.CheckboxWithIcons("useTricksExcellent", ref P.Config.UseTricksExcellent, SettingsStrings.CExcellent);
                ImGui.Unindent();

                changed |= ImGui.Checkbox(SettingsStrings.UseSpecialistActions, ref P.Config.UseSpecialist);
                P.PluginUi.ExpertSettingsUI.HelpMarkerWithIcons([SettingsStrings.IfTheCurrentJobIsASpecialist, SettingsStrings.SCarefulObservationWillBeUsedWheneverThe, SettingsStrings.SHeartAndSoulWillBeUsedForAn]);

                changed |= P.PluginUi.ExpertSettingsUI.CheckboxWithIcons("useQualityStarter", ref P.Config.UseQualityStarter, SettingsStrings.StartCraftsWithSReflect);
                P.PluginUi.ExpertSettingsUI.HelpMarkerWithIcons([SettingsStrings.ThisTendsToBeMoreFavourableFor, SettingsStrings.IfDisabledEachCraftWillStartWith]);

                //if (ImGui.Checkbox("Low Stat Mode", ref P.Config.LowStatsMode))
                //    P.Config.Save();
                //ImGuiComponents.HelpMarker("This swaps out Waste Not II & Groundwork for Prudent Synthesis");

                ImGui.Dummy(new Vector2(0, 2f));
                P.PluginUi.ExpertSettingsUI.DrawIconText(SettingsStrings.UseSPreparatoryTouchAtOrBelowThis, [Buffs.InnerQuiet.NameOfBuff()]);
                ImGuiComponents.HelpMarker(SettingsStrings.ReducingThisCanHelpSaveCP);
                ImGui.PushItemWidth(250);
                changed |= ImGui.SliderInt($"###MaxIQStacksPrepTouch", ref P.Config.MaxIQPrepTouch, 0, 10);

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped($"{QualityString}");
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                ImGui.TextWrapped(string.Format(SettingsStrings.MaxXForNonCollectableRecipes, QualityString.ToLower()));
                ImGuiComponents.HelpMarker(SettingsStrings.OnceQualityHasReachedThisPercentageThe);
                ImGui.PushItemWidth(250);
                changed |= ImGui.SliderInt("###SliderMaxQuality", ref P.Config.MaxPercentage, 0, 100, $"%d%%");

                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(string.Format(SettingsStrings.XBreakpointForCollectables, QualityString));
                ImGuiComponents.HelpMarker(string.Format(SettingsStrings.TheSolverWillStopGoingForX, QualityString.ToLower()));

                if (ImGui.RadioButton(SettingsStrings.N1St, P.Config.SolverCollectibleMode == 1))
                {
                    P.Config.SolverCollectibleMode = 1;
                    P.Config.Save();
                }
                ImGui.SameLine();
                if (ImGui.RadioButton(SettingsStrings.N2Nd, P.Config.SolverCollectibleMode == 2))
                {
                    P.Config.SolverCollectibleMode = 2;
                    P.Config.Save();
                }
                ImGui.SameLine();
                if (ImGui.RadioButton(SettingsStrings.N3Rd, P.Config.SolverCollectibleMode == 3))
                {
                    P.Config.SolverCollectibleMode = 3;
                    P.Config.Save();
                }
                ImGui.SameLine();
                if (ImGui.RadioButton(SettingsStrings.Max, P.Config.SolverCollectibleMode == 4))
                {
                    P.Config.SolverCollectibleMode = 4;
                    P.Config.Save();
                }

                ImGui.Dummy(new Vector2(0, 2f));
                var thresholdImg = Path.Combine(Svc.PluginInterface.AssemblyLocation.DirectoryName!, "Images/CollectableThresholds.png");
                if (ThreadLoadImageHandler.TryGetTextureWrap(thresholdImg, out var img))
                {
                    ImGui.Image(img.Handle, new Vector2(img.Width, img.Height));
                }

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(CommonStrings.CosmicExploration);
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                ImGui.PushItemWidth(250);
                changed |= P.PluginUi.ExpertSettingsUI.SliderIntWithIcons("MaxMaterialMiracles", ref P.Config.MaxMaterialMiracles, 0, 3, SettingsStrings.MaxSMaterialMiracleUsesPerCraft);
                ImGuiComponents.HelpMarker(SettingsStrings.ThisWillSwitchTheStandardSolverOver);
                if (P.Config.MaxMaterialMiracles > 0)
                {
                    ImGui.PushItemWidth(250);
                    changed |= ImGui.SliderInt(SettingsStrings.UseAfterThisManySteps2 + $"###MinimumStepsBeforeMiracle", ref P.Config.MinimumStepsBeforeMiracle, 0, 20);
                }

                ImGui.Unindent();

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 10f));
            }

            bool openExpert = false;
            if (ImGui.CollapsingHeader(SettingsStrings.ExpertRecipeSolverSettings))
            {
                openExpert = true;
                if (P.PluginUi.ExpertSettingsUI.expertIcon is not null)
                {
                    ImGui.SameLine();
                    ImGui.Image(P.PluginUi.ExpertSettingsUI.expertIcon.Handle, new(P.PluginUi.ExpertSettingsUI.expertIcon.Width * ImGuiHelpers.GlobalScale, ImGui.GetItemRectSize().Y), new(0, 0), new Vector2(1, 1), new(0.94f, 0.57f, 0f, 1f));
                }
                if (P.PluginUi.ExpertSettingsUI.DrawGlobalSettings(P.Config.ExpertSolverConfig))
                    P.Config.Save();
            }
            if (!openExpert)
            {
                if (P.PluginUi.ExpertSettingsUI.expertIcon is not null)
                {
                    ImGui.SameLine();
                    ImGui.Image(P.PluginUi.ExpertSettingsUI.expertIcon.Handle, new(P.PluginUi.ExpertSettingsUI.expertIcon.Width * ImGuiHelpers.GlobalScale, ImGui.GetItemRectSize().Y), new(0, 0), new Vector2(1, 1), new(0.94f, 0.57f, 0f, 1f));
                }
            }

            if (ImGui.CollapsingHeader(CommonStrings.RaphaelSolverSettings))
            {
                if (P.Config.RaphaelSolverConfig.Draw())
                    P.Config.Save();
            }

            using (ImRaii.Disabled())
            {
                if (ImGui.CollapsingHeader(SettingsStrings.ScriptSolverSettingsCurrentlyDisabled))
                {
                    if (P.Config.ScriptSolverConfig.Draw())
                        P.Config.Save();
                }
            }
            if (ImGui.CollapsingHeader(SettingsStrings.UISettings))
            {
                ImGui.Indent();

                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(CommonStrings.General);
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                changed |= ImGui.Checkbox(SettingsStrings.DisableHighlightingBox, ref P.Config.DisableHighlightedAction);
                ImGuiComponents.HelpMarker(SettingsStrings.ThisIsTheBoxThatHighlightsThe);

                changed |= ImGui.Checkbox(SettingsStrings.DisableRecommendationToasts, ref P.Config.DisableToasts);
                ImGuiComponents.HelpMarker(SettingsStrings.TheseAreThePopUpsWheneverA);

                changed |= ImGui.Checkbox(SettingsStrings.UseQueueNextXButtonInsteadOf, ref P.Config.UseDoNextX);
                ImGuiComponents.HelpMarker(SettingsStrings.ReplacesTheButtonWhenNotUsingAuto);

                if (P.Config.UseDoNextX)
                {
                    ImGui.Indent();
                    ImGui.PushItemWidth(50);
                    changed |= ImGui.InputInt(SettingsStrings.NumberOfActionsToQueueUp, ref P.Config.DoNextXAmount);
                    ImGui.Unindent();
                }

                changed |= ImGui.Checkbox(SettingsStrings.DisableCustomTheme, ref P.Config.DisableTheme);
                ImGui.SameLine();
                if (IconButtons.IconTextButton(FontAwesomeIcon.Clipboard, "Copy Theme"))
                {
                    ImGui.SetClipboardText("DS1H4sIAAAAAAAACq1YS3PbNhD+Kx2ePR6AeJG+xXYbH+KOJ3bHbW60REusaFGlKOXhyX/v4rEACEqumlY+ECD32/cuFn7NquyCnpOz7Cm7eM1+zy5yvfnDPL+fZTP4at7MHVntyMi5MGTwBLJn+HqWLZB46Ygbx64C5kQv/nRo8xXQ3AhZZRdCv2jdhxdHxUeqrJO3Ftslb5l5u/Fa2rfEvP0LWBkBPQiSerF1Cg7wApBn2c5wOMv2juNn9/zieH09aP63g+Kqyr1mI91mHdj5mj3UX4bEG+b5yT0fzRPoNeF1s62e2np+EuCxWc+7z5cLr1SuuCBlkTvdqBCEKmaQxCHJeZmXnFKlgMHVsmnnEZ5IyXMiFUfjwt6yCHvDSitx1212m4gHV0QURY4saMEYl6Q4rsRl18/rPuCZQ+rFJxeARwyAJb5fVmD4NBaJEK3eL331UscuAgflOcY0J5zLUioHpHmhCC0lCuSBwU23r3sfF/0N0wKdoxcGFqHezYZmHypJIkgiSCJIalc8NEM7Utb6ErWlwngt9aUoFRWSB3wilRUl5SRwISUFvhJt9lvDrMgLIjgLzK66tq0228j0H+R3W693l1UfmUd9kqA79MKn9/2sB9lPI8hbofb073vdh1BbQYRgqKzfGbTfTWVqHmnMOcXUpI6BXhzGJjEQCNULmy4x9GpZz1a3Vb8KqaIDz4RPVGZin6dlZPKDSS29baAyRqYfzVGnr0ekaaowTbEw9MLjLnfD0GGT1unHSSlKr2lRyqLA2qU5ESovi6m+lkvqYiZ1/ygxyqrgjDKF8Yr2lp1pd4R7dokhvOBUQk37TCVKQbX4TMVtyuymruKWJCURVEofClYWbNpWCQfFifDwsWnYyXXS8ZxDOI+H0uLToPzrhKg3VV8N3amt1dP/t5goW/E85pg2pB8N8sd623yr3/dNOPYVstELg9cLA8zFCJKapQpEYkPVi9CMA/L/Uv8hrk1hmg9WKKMQXyIxnGFrm6i06MkhBHlIiQ8rI0xx4k/rsLWBsWpbTmmhqFIypcvUHTRgQ859V/bbKaPf1s/dbBcfD0R6NnCWwg/dS3lB4MfQMSrnCY9EK8qEw9uUl4YdHjRQRVFTuu5mq2a9uOvrfVOH0SDHqtXxMjDfi1RA/fyyGb7G5y5KdJg8EnTXdsOHZl1vQyJJQrlCQTDsEBi80HdhO+VwrEP48hwdTRp202yHbgGzhRfu03/UCA4gjglDd44mUT2D2i4UH9coSy8mfjEYN54NfbcOOIZnn15M7YqAH5rFEmdl3eJ8r0N5E9zH0fz71nQQyN+1/zSP6yR2A/l93dazoY6n5DdyiumWc91Xi+u+2zxU/aI+Jipq2QD5tdrfgO3t2P5jcqz9gLEXAEjgFHzcMJUgr5uXyDQsNSxZtCvX81s3r1qLOw0EztC3ORiEs4vssu9W9fqn2263HqpmncFF016PqklGjh1kjQ2NUyUJH08mcIk9gSrqn+jg0XFoqeqTrmDPwQv+PDEr6wl3oljaxcRSRTCyMc/lJJ/lAcnNhMr3WWZ+ES3exrXE+HJ2yNOrowkb97A2cExdXcrYjaFToVDfGSMqnCaDa0pi/vzNMyLG/wQEyzmzfhx7KAwJUn93Fz6v5shD8B+DRAG4Oh+QHYapovAd3/OEQzuiDSdE4c8wjJHh7iiBFFozvP3+NxT8RWGlEQAA");
                    Notify.Success(SettingsStrings.ThemeCopiedToClipboard);
                }

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(SettingsStrings.ArtisanWindows);
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                changed |= ImGui.Checkbox(SettingsStrings.DockMiniMenuPositionToCraftingLog, ref P.Config.LockMiniMenuR);

                ImGui.Indent();
                if (!P.Config.LockMiniMenuR)
                {
                    changed |= ImGui.Checkbox(SettingsStrings.LockCurrentMiniMenuPosition, ref P.Config.PinMiniMenu);
                }
                if (ImGui.Button(SettingsStrings.ResetMiniMenuPosition))
                {
                    AtkResNodeFunctions.ResetPosition = true;
                }
                ImGui.Unindent();

                changed |= ImGui.Checkbox(SettingsStrings.HideMiniMenuSimulatorResults, ref P.Config.HideRecipeWindowSimulator);

                changed |= ImGui.Checkbox(SettingsStrings.HideQuestHelper, ref P.Config.HideQuestHelper);
                ImGuiComponents.HelpMarker(SettingsStrings.IfNotDisabledTheQuestHelperIs);

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(SettingsStrings.NativeUIReplacements);
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                changed |= ImGui.Checkbox(SettingsStrings.ExpandedCraftingLogSearchBar, ref P.Config.ReplaceSearch);
                ImGuiComponents.HelpMarker(SettingsStrings.ExpandsTheSearchBarInTheCrafting);

                //changed |= ImGui.Checkbox("Use Native Craft-X Buttons in Recipe Log", ref P.Config.UseNativeButtons);
                //ImGuiComponents.HelpMarker("This will change the Craft-X button interface to one using native game assets.");

                changed |= ImGui.Checkbox(SettingsStrings.ShowLevelingCategoryCompletionInCraftingLog, ref P.Config.ShowLevelingRecipeProgress);
                ImGuiComponents.HelpMarker(SettingsStrings.ShowsATotalOfCompletedRecipesIn);
                changed |= ImGui.Checkbox(SettingsStrings.ShowOtherCategoriesCompletionInCraftingLog, ref P.Config.ShowOtherRecipeProgress);
                ImGuiComponents.HelpMarker(SettingsStrings.ShowsATotalOfCompletedRecipesOr);

                changed |= ImGui.Checkbox(SettingsStrings.DisableContextMenuOptions, ref P.Config.HideContextMenus);
                ImGuiComponents.HelpMarker(SettingsStrings.TheseAreTheArtisanAddedOptionsWhen);

                if (!P.Config.HideContextMenus)
                {
                    ImGui.Indent();
                    ImGui.PushItemWidth(50);
                    if (ImGui.InputInt(SettingsStrings.AddNewItemsToListsThisMany, ref P.Config.ContextMenuLoops))
                    {
                        if (P.Config.ContextMenuLoops <= 0)
                            P.Config.ContextMenuLoops = 1;

                        P.Config.Save();
                    }
                    ImGui.Unindent();
                }

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(SettingsStrings.OtherPlugins);
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                changed |= ImGui.Checkbox(SettingsStrings.DisableAllaganToolsIntegrationWithCrafting, ref P.Config.DisableAllaganTools);

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(SettingsStrings.SimulatorUI);
                ImGuiComponents.HelpMarker(SettingsStrings.TheseSettingsApplyToArtisansSimulatorTab);
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                ImGui.PushItemWidth(250);
                changed |= ImGui.SliderFloat(SettingsStrings.SimulatorActionImageSize, ref P.Config.SimulatorActionSize, 5f, 70f);
                ImGuiComponents.HelpMarker(SettingsStrings.SetsTheScaleOfTheActionImages);

                changed |= ImGui.Checkbox(SettingsStrings.EnableHoverPreviewInManualMode, ref P.Config.SimulatorHoverMode);
                changed |= ImGui.Checkbox(SettingsStrings.HideActionTooltipsInManualMode, ref P.Config.DisableSimulatorActionTooltips);

                ImGui.Unindent();

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 10f));
            }

            if (ImGui.CollapsingHeader(CommonStrings.ListSettings))
            {
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(SettingsStrings.TheseSettingsWillAutomaticallyBeAppliedWhen);

                ImGui.Indent();

                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(CommonStrings.General);
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                changed |= ImGui.Checkbox(SettingsStrings.SkipCraftingItemsYouAlreadyHaveEnough, ref P.Config.DefaultListSkip);
                changed |= ImGui.Checkbox(SettingsStrings.SetNewItemsAddedToListAs2, ref P.Config.DefaultListQuickSynth);
                changed |= ImGui.Checkbox(SettingsStrings.AutomaticallyAdjustAllSubCraftsAfterChanging, ref P.Config.DefaultAdjustQuantities);
                changed |= ImGui.Checkbox(SettingsStrings.ResetNumberOfTimesToAddAfter, ref P.Config.ResetTimesToAdd);

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.TextWrapped(SettingsStrings.Automation);
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.Indent();

                changed |= ImGui.Checkbox(SettingsStrings.AutomaticallyExtractMateriaFromSpiritbonded, ref P.Config.DefaultListMateria);

                changed |= ImGui.Checkbox(SettingsStrings.AutomaticallyRepairGear, ref P.Config.DefaultListRepair);

                if (P.Config.DefaultListRepair)
                {
                    ImGui.TextWrapped(SettingsStrings.RepairAt);
                    ImGui.SameLine();
                    ImGui.PushItemWidth(250);
                    changed |= ImGui.SliderInt(SettingsStrings.Durability + "###SliderRepairDefault", ref P.Config.DefaultListRepairPercent, 0, 100, $"%d%%");
                }

                ImGui.PushItemWidth(250);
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
                if (ImGui.CollapsingHeader(SettingsStrings.IngredientTableSettings))
                {
                    ImGuiEx.TextWrapped(ImGuiColors.DalamudYellow, SettingsStrings.ColumnSettingsWillOnlyTakeEffectIf);

                    changed |= ImGui.Checkbox(SettingsStrings.DefaultHideInventoryColumn, ref P.Config.DefaultHideInventoryColumn);
                    changed |= ImGui.Checkbox(SettingsStrings.DefaultHideRetainersColumn, ref P.Config.DefaultHideRetainerColumn);
                    changed |= ImGui.Checkbox(SettingsStrings.DefaultHideRemainingNeededColumn, ref P.Config.DefaultHideRemainingColumn);
                    changed |= ImGui.Checkbox(SettingsStrings.DefaultHideSourcesColumn, ref P.Config.DefaultHideCraftableColumn);
                    changed |= ImGui.Checkbox(SettingsStrings.DefaultHideNumberCraftableColumn, ref P.Config.DefaultHideCraftableCountColumn);
                    changed |= ImGui.Checkbox(SettingsStrings.DefaultHideUsedToCraftColumn, ref P.Config.DefaultHideCraftItemsColumn);
                    changed |= ImGui.Checkbox(SettingsStrings.DefaultHideCategoryColumn, ref P.Config.DefaultHideCategoryColumn);
                    changed |= ImGui.Checkbox(SettingsStrings.DefaultHideGatheredZoneColumn, ref P.Config.DefaultHideGatherLocationColumn);
                    changed |= ImGui.Checkbox(SettingsStrings.DefaultHideIDColumn, ref P.Config.DefaultHideIdColumn);
                    changed |= ImGui.Checkbox(SettingsStrings.DefaultEnableOnlyShowHQCrafts, ref P.Config.DefaultHQCrafts);
                    changed |= ImGui.Checkbox(SettingsStrings.DefaultEnableColourValidation, ref P.Config.DefaultColourValidation);

                    ImGui.Dummy(new Vector2(0, 5f));
                    changed |= ImGui.Checkbox(SettingsStrings.FetchPricesFromUniversalis, ref P.Config.UseUniversalis);
                    if (P.Config.UseUniversalis)
                    {
                        changed |= ImGui.Checkbox(SettingsStrings.OnlyFetchPricesWhenRequested, ref P.Config.UniversalisOnDemand);
                        ImGuiComponents.HelpMarker(SettingsStrings.IfEnabledYouWillHaveToClick);
                    }
                }

                ImGui.Unindent();
                ImGui.Dummy(new Vector2(0, 10f));
            }

            if (changed)
            {
                P.Config.Save();
            }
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
