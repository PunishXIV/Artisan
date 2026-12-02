using Artisan.CraftingLogic.Solvers;
using Artisan.RawInformation;
using Dalamud.Bindings.ImGui;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using OtterGui.Table;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using TerraFX.Interop.Windows;
using static System.Net.Mime.MediaTypeNames;

namespace Artisan.UI.Tables
{
    // todo: ideally this would highlight the entire row as a single Selectable instead of every cell separately
    internal class ClickableColumn : ColumnString<RaphaelOptions>
    {
        public override void DrawColumn(RaphaelOptions key, int _)
        {
            if (ImGui.Selectable(this.ToName(key)))
            {
                var m = RaphaelCache.CurrentCache[key];
                if (!P.ws.Windows.Any(x => x.WindowName.Contains(m.ID.ToString())))
                {
                    new MacroEditor(m, true);
                }
            }
        }
    }

    internal class RaphaelCacheTable : Table<RaphaelOptions>, IDisposable
    {
        private static float _colWidthCraftLevel;
        private static float _colWidthProgress;
        private static float _colWidthQuality;
        private static float _colWidthDurability;
        private static float _colWidthStatLevel;
        private static float _colWidthCraftsmanship;
        private static float _colWidthControl;
        private static float _colWidthCP;
        private static float _colWidthIsExpert;
        private static float _colWidthInitialQuality;
        private static float _colWidthSpecialist;
        private static float _colWidthSteadyHands;
        private static float _colWidthUseHeartAndSoul;
        private static float _colWidthUseQuickInno;
        private static float _colWidthHasManipulation;
        private static float _colWidthEnsureReliability;
        private static float _colWidthBackloadProgress;
        private static float _colWidthMacroSteps;
        private static float _scale;

        public readonly CraftLevelColumn _colCraftLevel = new() { Label = RaphaelCacheStrings.CraftLevel };
        public readonly ProgressColumn _colProgress = new() { Label = CommonStrings.Progress };
        public readonly QualityColumn _colQuality = new() { Label = RaphaelCacheStrings.Quality };
        public readonly DurabilityColumn _colDurability = new() { Label = CommonStrings.Durability2 };
        public readonly StatLevelColumn _colStatLevel = new() { Label = RaphaelCacheStrings.StatLevel };
        public readonly CraftsmanshipColumn _colCraftsmanship = new() { Label = RaphaelCacheStrings.Craftsmanship };
        public readonly ControlColumn _colControl = new() { Label = RaphaelCacheStrings.Control };
        public readonly CPColumn _colCP = new() { Label = CommonStrings.CP };
        public readonly IsExpertColumn _colIsExpert = new() { Label = RaphaelCacheStrings.Expert };
        public readonly InitialQualityColumn _colInitialQuality = new() { Label = RaphaelCacheStrings.InitialQuality };
        public readonly SpecialistColumn _colSpecialist = new() { Label = RaphaelCacheStrings.Specialist };
        public readonly SteadyHandsColumn _colSteadyHands = new() { Label = RaphaelCacheStrings.SteadyHand };
        public readonly UseHeartAndSoulColumn _colUseHeartAndSoul = new() { Label = RaphaelCacheStrings.HeartSoul };
        public readonly UseQuickInnoColumn _colUseQuickInno = new() { Label = RaphaelCacheStrings.QuickInnovation };
        public readonly HasManipulationColumn _colHasManipulation = new() { Label = RaphaelCacheStrings.Manipulation };
        public readonly EnsureReliabilityColumn _colEnsureReliability = new() { Label = RaphaelCacheStrings.EnsureReliability };
        public readonly BackloadProgressColumn _colBackloadProgress = new() { Label = RaphaelCacheStrings.BackloadProgress2 };
        public readonly MacroStepColumn _colMacroStep = new() { Label = RaphaelCacheStrings.MacroStepCount };

        private static float TextWidth(string text) => ImGui.CalcTextSize(text).X + ImGui.GetStyle().ItemSpacing.X;

        protected override void PreDraw()
        {
            if (_scale != ImGuiHelpers.GlobalScale)
            {
                _scale = ImGuiHelpers.GlobalScale;
                _colWidthCraftLevel = TextWidth(_colCraftLevel.Label) / _scale + Table.ArrowWidth;
                _colWidthProgress = TextWidth(_colProgress.Label) / _scale + Table.ArrowWidth;
                _colWidthQuality = TextWidth(_colQuality.Label) / _scale + Table.ArrowWidth;
                _colWidthStatLevel = TextWidth(_colStatLevel.Label) / _scale + Table.ArrowWidth;
                _colWidthDurability = TextWidth(_colDurability.Label) / _scale + Table.ArrowWidth;
                _colWidthCraftsmanship = TextWidth(_colCraftsmanship.Label) / _scale + Table.ArrowWidth;
                _colWidthControl = TextWidth(_colControl.Label) / _scale + Table.ArrowWidth;
                _colWidthCP = Items.Count == 0 ? 0 : Items.Max(i => TextWidth(i.MinCP.ToString())) / _scale + Table.ArrowWidth;
                _colWidthIsExpert = TextWidth("Expert") / _scale + Table.ArrowWidth;
                _colWidthInitialQuality = TextWidth(_colInitialQuality.Label) / _scale + Table.ArrowWidth;
                _colWidthSpecialist = TextWidth("Yes") / _scale + Table.ArrowWidth;
                _colWidthSteadyHands = TextWidth("0") / _scale + Table.ArrowWidth;
                _colWidthUseHeartAndSoul = TextWidth("Yes") / _scale + Table.ArrowWidth;
                _colWidthUseQuickInno = TextWidth("Yes") / _scale + Table.ArrowWidth;
                _colWidthHasManipulation = TextWidth("Yes") / _scale + Table.ArrowWidth;
                _colWidthEnsureReliability = TextWidth("Yes") / _scale + Table.ArrowWidth;
                _colWidthBackloadProgress = TextWidth("Yes") / _scale + Table.ArrowWidth;
                _colWidthMacroSteps = TextWidth(_colMacroStep.Label) / _scale + Table.ArrowWidth;
            }
        }

        public RaphaelCacheTable(List<RaphaelOptions> cacheList) : base("RaphaelCacheTable", cacheList)
        {
            List<Column<RaphaelOptions>> headers = [_colCraftLevel, _colProgress, _colQuality, _colDurability, _colStatLevel, _colCraftsmanship, _colControl, _colCP, _colIsExpert, _colInitialQuality, _colSpecialist, _colSteadyHands, _colUseHeartAndSoul, _colUseQuickInno, _colHasManipulation, _colEnsureReliability, _colBackloadProgress, _colMacroStep];
            this.Headers = [.. headers];

            Sortable = true;
            Flags |= ImGuiTableFlags.Hideable | ImGuiTableFlags.Reorderable | ImGuiTableFlags.Resizable;
        }

        public void Dispose()
        {

        }

        public void ClickableCell(RaphaelOptions key, string text)
        {
            if (ImGui.Selectable(text))
            {
                var m = RaphaelCache.CurrentCache[key];
                if (!P.ws.Windows.Any(x => x.WindowName.Contains(m.ID.ToString())))
                {
                    new MacroEditor(m, true);
                }
            }
        }

        public sealed class CraftLevelColumn : ClickableColumn
        {
            public CraftLevelColumn() => Flags |= ImGuiTableColumnFlags.NoHide;

            public override string ToName(RaphaelOptions m) => m.Level.ToString();
            public override float Width => _colWidthCraftLevel * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs) => lhs.Level.CompareTo(rhs.Level);
    }

        public sealed class ProgressColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.Progress.ToString();
            public override float Width => _colWidthProgress * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs) => lhs.Progress.CompareTo(rhs.Progress);
        }

        public sealed class QualityColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.QualityMax.ToString();
            public override float Width => _colWidthQuality * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return lhs.QualityMax - rhs.QualityMax;
            }
        }

        public sealed class DurabilityColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.Durability.ToString();
            public override float Width => _colWidthDurability * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return lhs.Durability - rhs.Durability;
            }
        }

        public sealed class StatLevelColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.StatLevel.ToString();
            public override float Width => _colWidthStatLevel * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return lhs.StatLevel - rhs.StatLevel;
            }
        }

        public sealed class CraftsmanshipColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.MinCraftsmanship.ToString();
            public override float Width => _colWidthCraftsmanship * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return lhs.MinCraftsmanship - rhs.MinCraftsmanship;
            }
        }

        public sealed class ControlColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.MinControl.ToString();
            public override float Width => _colWidthControl * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return lhs.MinControl - rhs.MinControl;
            }
        }

        public sealed class CPColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.MinCP.ToString();
            public override float Width => _colWidthCP * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return lhs.MinCP - rhs.MinCP;
            }
        }

        public sealed class IsExpertColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.IsExpert ? "Yes" : "No";
            public override float Width => _colWidthIsExpert * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return lhs.IsExpert && !rhs.IsExpert ? -1 : !lhs.IsExpert && rhs.IsExpert ? 1 : 0;
            }
        }

        public sealed class InitialQualityColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.InitialQuality.ToString();
            public override float Width => _colWidthInitialQuality * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return lhs.InitialQuality - rhs.InitialQuality;
            }
        }

        public sealed class SpecialistColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.IsSpecialist.ToString();
            public override float Width => _colWidthSpecialist * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return lhs.IsSpecialist && !rhs.IsSpecialist ? -1 : !lhs.IsSpecialist && rhs.IsSpecialist ? 1 : 0;
            }
        }

        public sealed class SteadyHandsColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.SteadyHandUses.ToString();
            public override float Width => _colWidthSteadyHands * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return lhs.SteadyHandUses - rhs.SteadyHandUses;
            }
        }

        public sealed class UseHeartAndSoulColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.SolutionConfig.UseHeartAndSoul.ToString();
            public override float Width => _colWidthUseHeartAndSoul * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return lhs.SolutionConfig.UseHeartAndSoul && !rhs.SolutionConfig.UseHeartAndSoul ? -1 : !lhs.SolutionConfig.UseHeartAndSoul && rhs.SolutionConfig.UseHeartAndSoul ? 1 : 0;
            }
        }

        public sealed class UseQuickInnoColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.SolutionConfig.UseQuickInno.ToString();
            public override float Width => _colWidthUseQuickInno * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return lhs.SolutionConfig.UseQuickInno && !rhs.SolutionConfig.UseQuickInno ? -1 : !lhs.SolutionConfig.UseQuickInno && rhs.SolutionConfig.UseQuickInno ? 1 : 0;
            }
        }

        public sealed class HasManipulationColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.SolutionConfig.HasManipulation.ToString();
            public override float Width => _colWidthHasManipulation * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return lhs.SolutionConfig.HasManipulation && !rhs.SolutionConfig.HasManipulation ? -1 : !lhs.SolutionConfig.HasManipulation && rhs.SolutionConfig.HasManipulation ? 1 : 0;
            }
        }

        public sealed class EnsureReliabilityColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.SolutionConfig.EnsureReliability.ToString();
            public override float Width => _colWidthEnsureReliability * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return lhs.SolutionConfig.EnsureReliability && !rhs.SolutionConfig.EnsureReliability ? -1 : !lhs.SolutionConfig.EnsureReliability && rhs.SolutionConfig.EnsureReliability ? 1 : 0;
            }
        }

        public sealed class BackloadProgressColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => m.SolutionConfig.BackloadProgress.ToString();
            public override float Width => _colWidthBackloadProgress * ImGuiHelpers.GlobalScale;
            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return lhs.SolutionConfig.BackloadProgress && !rhs.SolutionConfig.BackloadProgress ? -1 : !lhs.SolutionConfig.BackloadProgress && rhs.SolutionConfig.BackloadProgress ? 1 : 0;
            }
        }

        public sealed class MacroStepColumn : ClickableColumn
        {
            public override string ToName(RaphaelOptions m) => RaphaelCache.CurrentCache[m].Steps.Count().ToString();

            public override float Width => _colWidthMacroSteps * ImGuiHelpers.GlobalScale;

            public override int Compare(RaphaelOptions lhs, RaphaelOptions rhs)
            {
                return RaphaelCache.CurrentCache[lhs].Steps.Count() - RaphaelCache.CurrentCache[rhs].Steps.Count();
            }
        }
    }
}
