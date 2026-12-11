using Artisan.CraftingLogic;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using ECommons;
using ECommons.ImGuiMethods;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Artisan.UI
{
    // The simulated craft: the steps taken so far, the solver following along, and the ways to change them.
    public static partial class SimulatorUI
    {
        /// <summary>One action in the simulated craft and the state it left behind.</summary>
        private sealed class SimStep
        {
            public required Skills Action;
            public required StepState State;
            /// <summary>The rolls the action was executed with, kept so the step can be replayed exactly.</summary>
            public float SuccessRoll, ConditionRoll;
            /// <summary>Added by hand, not chosen by the solver.</summary>
            public bool Manual;
            public bool Failed;
        }

        /// <summary>A stop for solvers that never finish, so a run can't loop forever.</summary>
        private const int MaxSteps = 500;

        private static CraftState? _craft;
        private static StepState? _initial;
        private static readonly List<SimStep> _steps = new();

        /// <summary>The selected solver, set up for the current craft. Cloned for every run.</summary>
        private static Solver? _solverTemplate;
        /// <summary>The clone following the current session, having seen every state so far.</summary>
        private static Solver? _solver;
        private static Solver.Recommendation _nextRec;

        private static int _seed;
        private static Random _rng = new();
        private static readonly Random _seedRng = new();

        /// <summary>Every step so far came from the solver, so the session can be rebuilt from its seed.</summary>
        private static bool _pure = true;
        private static bool _ranToEnd;

        private static StepState? Current => _steps.Count > 0 ? _steps[^1].State : _initial;
        private static StepState? StateBefore(int index) => index > 0 ? _steps[index - 1].State : _initial;

        private static bool SolverReady => _solverTemplate != null && (!SolverIsRaphael || _raphReady);

        private static Simulator.CraftStatus CurrentStatus =>
            _craft != null && Current is { } step ? Simulator.Status(_craft, step) : Simulator.CraftStatus.InProgress;

        // ---------------------------------------------------------------- solving, off the main thread

        /// <summary>What solving gave: the solver and its next action, and the session's steps, unless those weren't solved (null).</summary>
        private sealed record SolveResult(Solver Solver, Solver.Recommendation NextRec, List<SimStep>? Steps);

        /// <param name="Target">How many steps the session will have at most, for runs.</param>
        private sealed record SolveJob(Task<SolveResult> Task, CancellationTokenSource Cancel, bool IsRun, int Target);

        private static SolveJob? _job;

        /// <summary>The session's steps are being worked out, so they can't be changed by hand.</summary>
        private static bool Running => _job is { IsRun: true };

        private static void StartJob(bool isRun, int target, Func<CancellationToken, SolveResult> work)
        {
            CancelJob();
            var cancel = new CancellationTokenSource();
            _job = new(SolverThreads.Run(() => work(cancel.Token)), cancel, isRun, target);
        }

        private static void CancelJob()
        {
            _job?.Cancel.Cancel();
            _job = null;
        }

        private static void PollJob()
        {
            if (_job is not { Task.IsCompleted: true } job)
                return;

            _job = null;
            if (!job.Task.IsCompletedSuccessfully)
            {
                job.Task.Exception?.Log();
                return;
            }

            var result = job.Task.Result;
            _solver = result.Solver;
            _nextRec = result.NextRec;
            if (result.Steps != null)
            {
                _steps.Clear();
                _steps.AddRange(result.Steps);
            }
        }

        private static Solver.Recommendation SafeSolve(Solver solver, CraftState craft, StepState step, CancellationToken token)
        {
            if (token.IsCancellationRequested)
                return default;
            try
            {
                return solver.Solve(craft, step);
            }
            catch (Exception ex)
            {
                ex.Log();
                return default;
            }
        }

        /// <summary>Lets the solver act until the session has <paramref name="target"/> steps or it has nothing left to do.</summary>
        private static SolveResult Play(CraftState craft, Solver solver, StepState step, Solver.Recommendation nextRec, List<SimStep> steps, Random rng, int target, CancellationToken token)
        {
            while (steps.Count < target && nextRec.Action != Skills.None)
            {
                var successRoll = rng.NextSingle();
                var conditionRoll = rng.NextSingle();
                var (result, next) = Simulator.Execute(craft, step, nextRec.Action, successRoll, conditionRoll);
                if (result == Simulator.ExecuteResult.CantUse)
                    break;

                steps.Add(new SimStep
                {
                    Action = nextRec.Action,
                    State = next,
                    SuccessRoll = successRoll,
                    ConditionRoll = conditionRoll,
                    Failed = result == Simulator.ExecuteResult.Failed,
                });
                step = next;
                nextRec = Simulator.Status(craft, next) == Simulator.CraftStatus.InProgress ? SafeSolve(solver, craft, next, token) : default;
            }
            return new(solver, nextRec, steps);
        }

        /// <summary>
        ///     Back to the first step, with a fresh solver and the rolls that <paramref name="seed"/> gives, then on to
        ///     <paramref name="target"/> steps. The steps from before stay until the new ones are ready.
        /// </summary>
        private static void Restart(int seed, int target = 0, bool toEnd = false)
        {
            CancelJob();
            _seed = seed;
            _rng = new Random(seed);
            _pure = true;
            _ranToEnd = toEnd;
            _nextRec = default;
            _solver = null;
            _initial = _craft != null ? Simulator.CreateInitial(_craft, _startQuality) : null;

            if (_craft is not { } craft || _initial is not { } initial || !SolverReady)
            {
                _steps.Clear();
                return;
            }

            var solver = _solverTemplate!.Clone();
            var rng = _rng;
            StartJob(true, target, token => Play(craft, solver, initial, SafeSolve(solver, craft, initial, token), [], rng, target, token));
        }

        /// <summary>Carries the session on from where it stands.</summary>
        private static void Continue(int target, bool toEnd)
        {
            if (_job != null)
                return;

            if (_solver == null)
            {
                if (SolverReady && _steps.Count == 0)
                    Restart(_seedRng.Next(), target, toEnd);
                return;
            }

            _ranToEnd = toEnd;
            if (_craft is not { } craft || Current is not { } step || _nextRec.Action == Skills.None)
                return;

            var solver = _solver.Clone();
            var (nextRec, steps, rng) = (_nextRec, _steps.ToList(), _rng);
            StartJob(true, target, token => Play(craft, solver, step, nextRec, steps, rng, target, token));
        }

        private static void SolveAll() => Continue(MaxSteps, true);

        private static void StepOnce() => Continue(_steps.Count + 1, false);

        /// <summary>A whole craft by the solver, from the first step.</summary>
        private static void Run(int seed)
        {
            BuildSolverTemplate();
            Restart(seed, MaxSteps, true);
        }

        /// <summary>
        ///     Adds an action picked by hand. It always succeeds and leaves the condition at Normal, so a
        ///     sequence built this way plays out the same every time.
        /// </summary>
        private static void AddManual(Skills action)
        {
            if (Running || _craft == null || Current is not { } step)
                return;

            var (result, next) = Simulator.Execute(_craft, step, action, 0f, 1f);
            if (result == Simulator.ExecuteResult.CantUse)
            {
                Simulator.CannotUseAction(_craft, step, action, out var reason);
                var message = string.Format(SimulatorStrings.CannotUseX, action.NameOfAction());
                Notify.Error(reason.Length > 0 ? $"{message} {reason}" : message);
                return;
            }

            _steps.Add(new SimStep { Action = action, State = next, SuccessRoll = 0f, ConditionRoll = 1f, Manual = true });
            _pure = false;
            _ranToEnd = false;
            ResyncSolver();
        }

        /// <summary>
        ///     Starts a fresh solver and walks it through every state so far, so its next suggestion
        ///     follows on from where the session now stands.
        /// </summary>
        private static void ResyncSolver()
        {
            CancelJob();
            _solver = null;
            _nextRec = default;
            if (_craft is not { } craft || _initial is not { } initial || !SolverReady)
                return;

            var solver = _solverTemplate!.Clone();
            var states = _steps.Select(s => s.State).Prepend(initial).ToArray();
            StartJob(false, 0, token =>
            {
                Solver.Recommendation rec = default;
                foreach (var state in states)
                {
                    if (Simulator.Status(craft, state) != Simulator.CraftStatus.InProgress)
                    {
                        rec = default;
                        break;
                    }
                    rec = SafeSolve(solver, craft, state, token);
                }
                return new(solver, rec, null);
            });
        }

        /// <summary>Plays the given actions again from the first step with the rolls they had. Ones that can no longer be used are dropped.</summary>
        private static void Replay(List<SimStep> actions)
        {
            CancelJob();
            _steps.Clear();
            _ranToEnd = false;
            if (_craft == null)
                return;

            _initial = Simulator.CreateInitial(_craft, _startQuality);
            var state = _initial;
            foreach (var old in actions)
            {
                var (result, next) = Simulator.Execute(_craft, state, old.Action, old.SuccessRoll, old.ConditionRoll);
                if (result == Simulator.ExecuteResult.CantUse)
                    continue;

                _steps.Add(new SimStep
                {
                    Action = old.Action,
                    State = next,
                    SuccessRoll = old.SuccessRoll,
                    ConditionRoll = old.ConditionRoll,
                    Manual = old.Manual,
                    Failed = result == Simulator.ExecuteResult.Failed,
                });
                state = next;
            }
            ResyncSolver();
        }

        private static void RemoveStep(int index)
        {
            if (Running || index < 0 || index >= _steps.Count)
                return;

            var remaining = _steps.ToList();
            remaining.RemoveAt(index);
            _pure = false;
            Replay(remaining);
        }

        /// <summary>Drops everything after the given step.</summary>
        private static void RewindTo(int index)
        {
            if (Running || index < 0 || index >= _steps.Count - 1)
                return;

            if (_pure && SolverReady)
            {
                // Rebuilt from the seed, so solving on from here gives the same steps as before
                Restart(_seed, index + 1);
                return;
            }

            _steps.RemoveRange(index + 1, _steps.Count - index - 1);
            _ranToEnd = false;
            ResyncSolver();
        }

        private static void ClearSession()
        {
            CancelJob();
            _steps.Clear();
            _pure = true;
            _ranToEnd = false;
            _solver = null;
            _nextRec = default;
            _initial = _craft != null ? Simulator.CreateInitial(_craft, _startQuality) : null;
        }

        /// <summary>The recipe, stats or solver changed under a session: bring its steps in line with them.</summary>
        private static void OnSetupChanged()
        {
            if (_craft == null)
            {
                ClearSession();
                return;
            }

            if (_steps.Count == 0 && !Running)
            {
                ClearSession();
                return;
            }

            if (_pure)
            {
                // A solver run: the solver may well choose differently now, so run it again on the same seed
                if (!SolverReady)
                {
                    ClearSession();
                    return;
                }

                Restart(_seed, Running ? _job!.Target : _ranToEnd ? MaxSteps : _steps.Count, _ranToEnd);
                return;
            }

            Replay(_steps.ToList());
        }

        // ---------------------------------------------------------------- runs off the main thread

        /// <summary>One whole craft by a solver. Rolls are drawn in the same order as a session's, so a seed gives the same craft in both.</summary>
        private static StepState RunOnce(CraftState craft, Solver solver, Random rng, int startingQuality, out int steps)
        {
            var step = Simulator.CreateInitial(craft, startingQuality);
            steps = 0;
            while (steps < MaxSteps && Simulator.Status(craft, step) == Simulator.CraftStatus.InProgress)
            {
                var action = solver.Solve(craft, step).Action;
                if (action == Skills.None)
                    break;

                var successRoll = rng.NextSingle();
                var conditionRoll = rng.NextSingle();
                var (result, next) = Simulator.Execute(craft, step, action, successRoll, conditionRoll);
                if (result == Simulator.ExecuteResult.CantUse)
                    break;

                step = next;
                steps++;
            }
            return step;
        }

        private const int SearchAttempts = 100000;
        private static Task<int?>? _searchTask;
        private static CancellationTokenSource? _searchCts;

        private static bool Searching => _searchTask != null;

        /// <summary>Looks for a seed whose run ends with the given outcome, then loads that run.</summary>
        private static void StartSearch(Simulator.CraftStatus target)
        {
            BuildSolverTemplate();
            if (_craft == null || !SolverReady)
                return;

            var craft = _craft;
            var template = _solverTemplate!;
            var startingQuality = _startQuality;
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;
            _searchTask = Task.Run(() =>
            {
                var seeds = new Random();
                for (var i = 0; i < SearchAttempts && !token.IsCancellationRequested; i++)
                {
                    var seed = seeds.Next();
                    var final = RunOnce(craft, template.Clone(), new Random(seed), startingQuality, out _);
                    if (Simulator.Status(craft, final) == target)
                        return (int?)seed;
                }
                return null;
            });
        }

        private static void StopSearch()
        {
            _searchCts?.Cancel();
            _searchTask = null;
        }

        private static void PollSearch()
        {
            if (_searchTask is not { IsCompleted: true } task)
                return;

            _searchTask = null;
            var cancelled = _searchCts?.IsCancellationRequested == true;
            if (task.IsFaulted)
            {
                task.Exception?.Log();
                return;
            }

            if (task.Result is { } seed)
            {
                Restart(seed, MaxSteps, true);
            }
            else if (!cancelled)
            {
                Notify.Error(string.Format(SimulatorStrings.NoOutcomeFound, SearchAttempts.ToString("N0")));
            }
        }

        // ---------------------------------------------------------------- mass simulation

        private sealed class MassResult
        {
            public int Runs;
            public readonly int[] Outcomes = new int[(int)Simulator.CraftStatus.Count];
            public double QualityPercentSum;
            public double HqChanceSum;
            public long Steps;
            public float MinQuality = 100f;
            public float MaxQuality;

            // What the runs were made with
            public string Solver = "";
            public int SetupKey;
            public CraftState? Craft;
        }

        private static int _massIterations = 100000;
        private static readonly List<Task<MassResult>> _massTasks = new();
        private static CancellationTokenSource? _massCts;
        private static int _massDone;
        private static int _massTotal;
        private static MassResult? _mass;
        private static MassResult? _massPending;

        private static bool MassRunning => _massTasks.Count > 0;

        private static void StartMass()
        {
            BuildSolverTemplate();
            if (_craft == null || !SolverReady || MassRunning)
                return;

            var craft = _craft;
            var template = _solverTemplate!;
            var startingQuality = _startQuality;
            var total = Math.Clamp(_massIterations, 1, 10_000_000);

            _massCts = new CancellationTokenSource();
            var token = _massCts.Token;
            _massDone = 0;
            _massTotal = total;
            _mass = null;
            _massPending = new MassResult { Solver = _solverDesc?.Name ?? "", SetupKey = _solverKey, Craft = craft };

            var workers = Math.Clamp(Environment.ProcessorCount - 1, 1, 32);
            var share = total / workers;
            for (var w = 0; w < workers; w++)
            {
                var count = w == 0 ? total - share * (workers - 1) : share;
                if (count <= 0)
                    continue;
                _massTasks.Add(Task.Run(() => MassWorker(craft, template, count, startingQuality, token)));
            }
        }

        private static MassResult MassWorker(CraftState craft, Solver template, int count, int startingQuality, CancellationToken token)
        {
            var rng = new Random();
            var result = new MassResult();
            for (var i = 0; i < count && !token.IsCancellationRequested; i++)
            {
                var final = RunOnce(craft, template.Clone(), rng, startingQuality, out var steps);
                var quality = craft.CraftQualityMax > 0 ? Math.Min(final.Quality * 100f / craft.CraftQualityMax, 100f) : 0f;

                result.Runs++;
                result.Outcomes[(int)Simulator.Status(craft, final)]++;
                result.QualityPercentSum += quality;
                result.HqChanceSum += Calculations.GetHQChance(quality);
                result.Steps += steps;
                result.MinQuality = Math.Min(result.MinQuality, quality);
                result.MaxQuality = Math.Max(result.MaxQuality, quality);
                Interlocked.Increment(ref _massDone);
            }
            return result;
        }

        private static void StopMass() => _massCts?.Cancel();

        private static void PollMass()
        {
            if (_massTasks.Count == 0 || !_massTasks.All(t => t.IsCompleted))
                return;

            var total = _massPending ?? new MassResult();
            foreach (var task in _massTasks)
            {
                if (task.IsFaulted)
                {
                    task.Exception?.Log();
                    continue;
                }

                var part = task.Result;
                total.Runs += part.Runs;
                for (var i = 0; i < part.Outcomes.Length; i++)
                    total.Outcomes[i] += part.Outcomes[i];
                total.QualityPercentSum += part.QualityPercentSum;
                total.HqChanceSum += part.HqChanceSum;
                total.Steps += part.Steps;
                if (part.Runs > 0)
                {
                    total.MinQuality = Math.Min(total.MinQuality, part.MinQuality);
                    total.MaxQuality = Math.Max(total.MaxQuality, part.MaxQuality);
                }
            }

            _massTasks.Clear();
            _massPending = null;
            _mass = total.Runs > 0 ? total : null;
        }

        private static void ClearMass()
        {
            StopMass();
            _massTasks.Clear();
            _massPending = null;
            _mass = null;
        }
    }
}
