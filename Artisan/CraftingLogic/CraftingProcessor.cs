using Artisan.Autocraft;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using ECommons.DalamudServices;
using ECommons.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using static Artisan.CraftingLogic.Solvers.ExpertSolverProfiles;

namespace Artisan.CraftingLogic;

// monitors crafting state changes and provides recommendation based on assigned solver algorithm
// TODO: toasts etc should be moved outside - this should provide events instead
public static class CraftingProcessor
{
    public static Solver.Recommendation NextRec => _nextRec;

    /// <summary>
    ///     A solver is working out the next action. Until it's done, <see cref="NextRec"/> is empty and
    ///     <see cref="RecommendationReady"/> hasn't fired for this step.
    /// </summary>
    public static bool Thinking { get; private set; }
    public static SolverRef ActiveSolver = new("");

    public delegate void SolverStartedDelegate(Lumina.Excel.Sheets.Recipe recipe, SolverRef solver, CraftState craft, StepState initialStep);
    public static event SolverStartedDelegate? SolverStarted;

    public delegate void SolverFailedDelegate(Lumina.Excel.Sheets.Recipe recipe, string reason);
    public static event SolverFailedDelegate? SolverFailed; // craft started, but solver couldn't

    public delegate void SolverFinishedDelegate(Lumina.Excel.Sheets.Recipe? recipe, SolverRef solver, CraftState craft, StepState finalStep);
    public static event SolverFinishedDelegate? SolverFinished;

    public delegate void RecommendationReadyDelegate(Lumina.Excel.Sheets.Recipe? recipe, SolverRef solver, CraftState craft, StepState step, Solver.Recommendation recommendation);
    public static event RecommendationReadyDelegate? RecommendationReady;

    public static List<ISolverDefinition> SolverDefinitions = new();
    private static Solver? _activeSolver; // solver for current or expected crafting session
    private static uint? _expectedRecipe; // non-null and equal to recipe id if we've requested start of a specific craft (with a specific solver) and are waiting for it to start
    private static Solver.Recommendation _nextRec;
    private static uint _progressOnlyNext; // recipe whose next craft uses the Progress Only solver whatever it's set to; cleared when any craft starts

    // Solvers that look ahead can take a good part of a frame or more, so they work off the game thread. Each step's
    // solve waits for the one before, since solvers keep track of the craft from one step to the next; a result that
    // arrives after its craft has moved on or ended is dropped.
    private static Task _solving = Task.CompletedTask;
    private static int _solveGeneration;

    /// <summary>
    ///     Whether a craft that was meant to be a quick synth has to be a normal one first, and should only aim to
    ///     finish: quick synthesis needs the recipe crafted once, and the setting to do that cheaply is on.
    /// </summary>
    public static bool UnlocksQuickSynth(Lumina.Excel.Sheets.Recipe recipe, bool wantsQuickSynth) =>
        P.Config.ProgressOnlyToUnlockQuickSynth && wantsQuickSynth && recipe.CanQuickSynth && !P.ri.HasRecipeCrafted(recipe.RowId);

    /// <summary>
    ///     Makes the next craft of the recipe use the Progress Only solver instead of the one set for it. Only the
    ///     next craft that starts: if it's a different recipe, or this one again later, the usual solver is used.
    /// </summary>
    public static void UseProgressOnlyForNextCraft(uint recipeId) => _progressOnlyNext = recipeId;

    public static void Setup()
    {
        SolverDefinitions.Add(new StandardSolverDefinition());
        SolverDefinitions.Add(new ProgressOnlySolverDefinition());
        SolverDefinitions.Add(new ExpertSolverDefinition());
        SolverDefinitions.Add(new MacroSolverDefinition());
        SolverDefinitions.Add(new RaphaelSolverDefintion());

        Crafting.CraftStarted += OnCraftStarted;
        Crafting.CraftAdvanced += OnCraftAdvanced;
        Crafting.CraftFinished += OnCraftFinished;
    }

    public static void Dispose()
    {
        Crafting.CraftStarted -= OnCraftStarted;
        Crafting.CraftAdvanced -= OnCraftAdvanced;
        Crafting.CraftFinished -= OnCraftFinished;
        SolverThreads.Stop();
    }

    public static IEnumerable<ISolverDefinition.Desc> GetAvailableSolversForRecipe(CraftState craft, bool returnUnsupported, Type? skipSolver = null)
    {
        foreach (var solver in SolverDefinitions)
        {
            if (solver.GetType() == skipSolver)
                continue;

            foreach (var f in solver.Flavours(craft))
            {
                if (returnUnsupported || f.UnsupportedReason.Length == 0)
                {
                    yield return f;
                }
            }
        }
    }

    public static ISolverDefinition.Desc? FindSolver(CraftState craft, string type, int flavour)
    {
        var solver = type.Length > 0 ? SolverDefinitions.Find(s => s.GetType().FullName == type) : null;
        if (solver == null)
            return null;

        foreach (var f in solver.Flavours(craft).Where(f => f.Flavour == flavour))
            return f;
        return null;
    }

    public static ISolverDefinition.Desc GetSolverForRecipe(RecipeConfig? recipeConfig, CraftState craft)
    {
        var s = FindSolver(craft, recipeConfig?.CurrentSolverType ?? "", recipeConfig?.CurrentSolverFlavour ?? 0);
        if (s != null)
            return s.Value;

        var s2 = GetAvailableSolversForRecipe(craft, false);
        if (s2.Count() > 0)
                return s2.MinBy(x => x.Priority);

        return default;
    }

    public static ExpertProfile GetExpertProfileForRecipe(RecipeConfig? recipeConfig)
    {
        var profileID = recipeConfig?.ExpertProfileID ?? 0;
        foreach (var c in P.Config.ExpertSolverProfiles.GetExpertProfilesWithDefault().Where(c => c.ID == profileID))
            return c;

        return P.Config.ExpertSolverProfiles.GetDefaultProfile();
    }

    public static IEnumerable<ISolverDefinition.Desc> GetSolverDefinitions()
    {
        foreach (var solver in SolverDefinitions)
        {
            foreach (var f in solver.Flavours())
            {
                yield return f;
            }
        }
    }

    private static void OnCraftStarted(Lumina.Excel.Sheets.Recipe recipe, CraftState craft, StepState initialStep, bool trial)
    {
        Svc.Log.Debug($"[CProc] OnCraftStarted #{recipe.RowId} '{recipe.ItemResult.Localized().Name.ToDalamudString()}' (trial={trial}) (cosmic={craft.IsCosmic}) (IQ={craft.InitialQuality}) (PQ={craft.CraftProgress}/{craft.CraftQualityMax})");
        if (_expectedRecipe != null && _expectedRecipe.Value != recipe.RowId)
        {
            Svc.Log.Error($"Unexpected recipe started: expected {_expectedRecipe}, got {recipe.RowId}");
            _activeSolver = null; // something wrong has happened
            ActiveSolver = new("");
        }
        _expectedRecipe = null;
        // A one-off: used by this craft if it's the recipe asked for, and gone either way
        var progressOnly = _progressOnlyNext != 0 && _progressOnlyNext == recipe.RowId;
        _progressOnlyNext = 0;
        // we don't want any solvers running with broken gear
        if (RepairManager.GetMinEquippedPercent() == 0)
        {
            SolverFailed?.Invoke(recipe, "You have broken gear");
            _activeSolver = null;
            ActiveSolver = new("");
            return;
        }

        if (_activeSolver == null)
        {
            // if we didn't provide an explicit solver, create one - but make sure if we have manually assigned one, it is actually supported
            var recipeConfig = P.Config.RecipeConfigs.GetValueOrDefault(recipe.RowId);
            var autoSolver = progressOnly && FindSolver(craft, typeof(ProgressOnlySolverDefinition).FullName!, 0) is { } unlock
                ? unlock
                : GetSolverForRecipe(recipeConfig, craft);
            if (progressOnly)
                Svc.Log.Debug($"[CProc] Progress only for #{recipe.RowId}, to unlock quick synthesis");
            if (autoSolver.UnsupportedReason.Length > 0)
            {
                SolverFailed?.Invoke(recipe, autoSolver.UnsupportedReason);
                return;
            }
            _activeSolver = autoSolver.CreateSolver(craft);
            if (_activeSolver is null)
            {
                SolverFailed?.Invoke(recipe, "No active solver selected.");
                return;
            }
            if (_activeSolver.GetType().FullName.Contains("Expert"))
            {
                // A recipe nobody has changed the settings for has no config of its own yet
                var expertProfile = P.Config.ExpertSolverProfiles.FindExpertProfile(recipeConfig?.ExpertProfileID ?? 0) ?? P.Config.ExpertSolverProfiles.GetDefaultProfile();
                expertProfile.SetPerRecipeSettings(recipeConfig ?? new());
                _activeSolver.SetActiveProfile(expertProfile);
            }
            ActiveSolver = new(autoSolver.Name, _activeSolver);
        }

        if (_activeSolver is ICraftValidator validator)
        {
            Svc.Log.Information("Validation");
            var validation = validator.Validate(craft);
            if (!validation)
            {
                SolverFailed?.Invoke(recipe, "You have mismatched stats");
                _activeSolver = null;
                ActiveSolver = new("");
                return;
            }
        }

        SolverStarted?.Invoke(recipe, ActiveSolver, craft, initialStep);
        Solve(recipe, craft, initialStep);
    }

    /// <summary>Asks the active solver for the next action off the game thread, and hands it out on the game thread once it's ready.</summary>
    private static void Solve(Lumina.Excel.Sheets.Recipe? recipe, CraftState craft, StepState step)
    {
        var solver = _activeSolver!;
        var solverRef = ActiveSolver;
        var generation = ++_solveGeneration;
        _nextRec = new();
        Thinking = true;
        _solving = _solving.ContinueWith(_ =>
        {
            if (solver != _activeSolver)
                return; // the craft ended before its turn came
            Solver.Recommendation rec;
            try
            {
                rec = solver.Solve(craft, step);
            }
            catch (Exception e)
            {
                Svc.Log.Error(e, "The solver failed to pick an action");
                rec = new();
            }
            Svc.Framework.RunOnFrameworkThread(() => Deliver(generation, solver, recipe, solverRef, craft, step, rec));
        }, SolverThreads.Live);
    }

    private static void Deliver(int generation, Solver solver, Lumina.Excel.Sheets.Recipe? recipe, SolverRef solverRef, CraftState craft, StepState step, Solver.Recommendation rec)
    {
        if (generation != _solveGeneration || solver != _activeSolver)
            return; // the craft has moved on, or ended

        Thinking = false;
        _nextRec = rec;
        Svc.Log.Debug($"Next rec is: {_nextRec.Action} on {_nextRec.Comment}");
        if (Simulator.CannotUseAction(craft, step, _nextRec.Action, out string reason))
            DuoLog.Error(string.Format(SolversStrings.UnableToUseXX, _nextRec.Action.NameOfAction(), reason));
        if (_nextRec.Action != Skills.None)
            RecommendationReady?.Invoke(recipe, solverRef, craft, step, _nextRec);
    }

    private static void OnCraftAdvanced(Lumina.Excel.Sheets.Recipe? recipe, CraftState craft, StepState step)
    {
        Svc.Log.Debug($"[CProc] OnCraftAdvanced #{recipe?.RowId} (solver={ActiveSolver.Name}): {step}");
        if (_activeSolver == null)
            return;
        if (_nextRec.Action != Skills.None && _nextRec.Action != step.PrevComboAction)
            Svc.Log.Warning($"Previous action was different from recommendation: recommended {_nextRec.Action}, used {step.PrevComboAction}");

        if (P.Config.DebugTrackConditionData && craft.CraftExpert && step.PrevComboAction != Skills.FinalAppraisal && step.PrevComboAction != Skills.HeartAndSoul && step.PrevCondition != CraftData.Condition.Robust && step.PrevCondition != CraftData.Condition.GoodOmen)
        {
            P.Config.DebugTrackConditions.AddRecipeCondition(craft, step);
        }

        Solve(recipe, craft, step);
    }

    private static void OnCraftFinished(Lumina.Excel.Sheets.Recipe? recipe, CraftState craft, StepState finalStep, bool cancelled)
    {
        Svc.Log.Debug($"[CProc] OnCraftFinished #{recipe?.RowId} (cancel={cancelled}, solver={ActiveSolver.Name}): {finalStep}");
        if (_activeSolver == null)
            return;
        if (!cancelled && _nextRec.Action != Skills.None && _nextRec.Action != finalStep.PrevComboAction)
            Svc.Log.Warning($"Previous action was different from recommendation: recommended {_nextRec.Action}, used {finalStep.PrevComboAction}");

        SolverFinished?.Invoke(recipe, ActiveSolver, craft, finalStep);
        _activeSolver = null;
        ActiveSolver = new("");
        _nextRec = new();
        ++_solveGeneration;
        Thinking = false;
    }
}
