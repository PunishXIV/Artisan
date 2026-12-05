using Artisan.Autocraft;
using Artisan.CraftingLists;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Game;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Artisan.QuestSync
{
    /// <summary>
    /// Everything the quest helper knows about tribal quests, read from the game's own sheets rather than
    /// hard-coded:
    /// <list type="bullet">
    /// <item>what to craft: the quest's script parameters name the item, and the Recipe sheet has one recipe per crafter for it;</item>
    /// <item>when to /say or emote: the quest's event listeners say which kind of event each quest step waits for;</item>
    /// <item>what to /say and which emote: the quest's own text sheet, in the client's language.</item>
    /// </list>
    /// </summary>
    internal static unsafe class QuestList
    {
        // Event type of a QuestListenerParams entry (the QuestUInt8A column).
        private const byte EmoteListener = 2;
        private const byte SayListener = 23;

        // One recipe per crafting class is what tells a quest craft apart from any other item a quest script mentions.
        private const int CrafterCount = 8;

        // How close (in yalms) the player must be to a step's target before the step is offered.
        private const float TargetRange = 20f;

        private static Dictionary<ushort, QuestInfo>? quests;
        private static HashSet<uint>? questRecipes;
        private static readonly Dictionary<ClientLanguage, List<EmoteNames>> EmotesByLanguage = new();

        internal readonly record struct CraftTask(ushort QuestId, uint RecipeId);

        internal readonly record struct EmoteTask(string Command, uint Icon, uint[] Targets);

        internal sealed class ActiveTasks
        {
            public readonly List<CraftTask> Crafts = new();
            public readonly List<string> Says = new();
            public readonly List<EmoteTask> Emotes = new();

            public bool Any => Crafts.Count > 0 || Says.Count > 0 || Emotes.Count > 0;
        }

        private sealed class QuestInfo(Quest row, uint[] craftItems)
        {
            public readonly Quest Row = row;
            public readonly uint[] CraftItems = craftItems;
            public readonly Dictionary<byte, QuestStep> Steps = new();
        }

        private sealed class QuestStep
        {
            public string SayPhrase = "";
            public readonly List<EmoteTask> Emotes = new();
        }

        private sealed record EmoteNames(uint RowId, string Name, string[] Commands);

        private static Dictionary<ushort, QuestInfo> Quests => quests ??= Build();

        /// <summary>True for recipes that only exist to be crafted for a tribal quest.</summary>
        public static bool IsQuestRecipe(uint recipeId)
        {
            questRecipes ??= Quests.Values
                .SelectMany(q => q.CraftItems)
                .SelectMany(item => LuminaSheets.RecipesByResultItem![item])
                .Select(r => r.RowId)
                .ToHashSet();

            return questRecipes.Contains(recipeId);
        }

        /// <summary>What the player can do right now for the tribal quests they have accepted.</summary>
        public static ActiveTasks GetActiveTasks()
        {
            var tasks = new ActiveTasks();

            foreach (var questId in ActiveQuests())
            {
                var info = Quests[questId];

                foreach (var item in info.CraftItems)
                {
                    var recipe = RecipeForCurrentJob(item);
                    if (recipe != 0 && CraftingListFunctions.HasItemsForRecipe(recipe))
                        tasks.Crafts.Add(new(questId, recipe));
                }

                var step = CurrentStep(info);
                if (step == null) continue;

                if (step.SayPhrase.Length > 0 && !tasks.Says.Contains(step.SayPhrase))
                    tasks.Says.Add(step.SayPhrase);

                // An emote aimed at someone is only offered once they are close enough to be targeted.
                tasks.Emotes.AddRange(step.Emotes.Where(e => e.Targets.Length == 0 || NearestTarget(e) != null));
            }

            return tasks;
        }

        /// <summary>Targets the nearest NPC the emote is meant for, then performs it.</summary>
        internal static void DoEmote(EmoteTask task)
        {
            if (task.Targets.Length > 0)
            {
                var npc = NearestTarget(task);
                if (npc == null) return;
                Svc.Targets.Target = npc;
            }

            CommandProcessor.ExecuteThrottled(task.Command);
        }

        /// <summary>The closest of the emote's targets within <see cref="TargetRange"/> of the player, if any.</summary>
        private static IGameObject? NearestTarget(EmoteTask task)
        {
            var player = Svc.Objects.LocalPlayer;
            if (player == null) return null;

            return Svc.Objects
                .Where(x => task.Targets.Contains(x.BaseId) && Vector3.DistanceSquared(x.Position, player.Position) <= TargetRange * TargetRange)
                .OrderBy(x => Vector3.DistanceSquared(x.Position, player.Position))
                .FirstOrDefault();
        }

        /// <summary>Display name of the first NPC or object an emote is aimed at, or empty if it has none.</summary>
        internal static string TargetName(EmoteTask task)
        {
            foreach (var target in task.Targets)
            {
                if (LuminaSheets.ENPCResidentSheet!.TryGetValue(target, out var npc))
                    return npc.Singular.ExtractText();

                if (LuminaSheets.Sheet<EObjName>().TryGetRow(target, out var obj) && !obj.Singular.IsEmpty)
                    return obj.Singular.ExtractText();
            }

            return "";
        }

        private static Dictionary<ushort, QuestInfo> Build()
        {
            var result = new Dictionary<ushort, QuestInfo>();

            foreach (var quest in Svc.Data.GetExcelSheet<Quest>())
            {
                if (quest.BeastTribe.RowId == 0) continue;

                var craftItems = quest.QuestParams
                    .Where(p => p.ScriptArg != 0 && p.ScriptInstruction.ExtractText().Contains("ITEM"))
                    .Select(p => p.ScriptArg)
                    .Distinct()
                    .Where(item => LuminaSheets.RecipesByResultItem![item].Select(r => r.CraftType.RowId).Distinct().Count() == CrafterCount)
                    .ToArray();

                var interactive = quest.QuestListenerParams.Any(l => l.Listener != 0 && l.QuestUInt8A is EmoteListener or SayListener);

                if (craftItems.Length > 0 || interactive)
                    result[(ushort)(quest.RowId & 0xFFFF)] = new QuestInfo(quest, craftItems);
            }

            return result;
        }

        private static List<ushort> ActiveQuests()
        {
            var active = new List<ushort>();
            var qm = QuestManager.Instance();
            if (qm == null) return active;

            foreach (var quest in qm->NormalQuests)
            {
                if (quest.QuestId != 0 && Quests.ContainsKey(quest.QuestId) && !active.Contains(quest.QuestId))
                    active.Add(quest.QuestId);
            }

            foreach (var quest in qm->DailyQuests)
            {
                if (quest.QuestId != 0 && !quest.IsCompleted && Quests.ContainsKey(quest.QuestId) && !active.Contains(quest.QuestId))
                    active.Add(quest.QuestId);
            }

            return active;
        }

        private static uint RecipeForCurrentJob(uint item)
        {
            var craftType = (int)CharacterInfo.JobID - 8;
            if (craftType is < 0 or >= CrafterCount) return 0;

            return LuminaSheets.RecipesByResultItem![item].FirstOrDefault(r => r.CraftType.RowId == craftType).RowId;
        }

        private static QuestStep? CurrentStep(QuestInfo info)
        {
            var sequence = QuestManager.GetQuestSequence(info.Row.RowId);
            if (sequence == 0) return null;

            if (!info.Steps.TryGetValue(sequence, out var step))
            {
                try
                {
                    step = ResolveStep(info.Row, sequence);
                }
                catch (Exception e)
                {
                    Svc.Log.Warning(e, $"Unable to read quest step {sequence} of {info.Row.Id.ExtractText()}");
                    step = new QuestStep();
                }

                info.Steps[sequence] = step;
            }

            return step;
        }

        private static QuestStep ResolveStep(Quest quest, byte sequence)
        {
            var step = new QuestStep();

            // A listener's first sequence column is the quest step during which it waits for its event.
            var listeners = quest.QuestListenerParams.Where(l => l.Listener != 0 && l.ActorSpawnSeq == sequence).ToList();
            var wantsSay = listeners.Any(l => l.QuestUInt8A == SayListener);
            var emoteTargets = listeners.Where(l => l.QuestUInt8A == EmoteListener).Select(l => l.Listener).Distinct().ToArray();
            if (!wantsSay && emoteTargets.Length == 0) return step;

            var todos = Enumerable.Range(0, quest.TodoParams.Count)
                .Where(i => quest.TodoParams[i].ToDoCompleteSeq == sequence && quest.TodoParams[i].ToDoQty != 0)
                .ToList();

            var clientLanguage = Svc.ClientState.ClientLanguage;
            var text = LoadText(quest, clientLanguage);
            if (text == null) return step;

            if (wantsSay)
            {
                // The phrase the game listens for is a row of its own in the quest text, and the objective quotes it.
                step.SayPhrase = todos
                    .Select(i => TodoText(text, i))
                    .SelectMany(todo => text.Where(row => !IsJournalRow(row.Key) && row.Value.Length > 0 && todo.Contains(row.Value)))
                    .Select(row => row.Value)
                    .OrderByDescending(phrase => phrase.Length)
                    .FirstOrDefault() ?? "";
            }

            if (emoteTargets.Length > 0)
            {
                // The English objective always names the emote by its text command, other languages only sometimes do.
                var english = clientLanguage == ClientLanguage.English ? text : LoadText(quest, ClientLanguage.English);

                foreach (var i in todos)
                {
                    var emote = (english != null ? MatchEmote(TodoText(english, i), ClientLanguage.English) : null)
                             ?? MatchEmote(TodoText(text, i), clientLanguage);
                    if (emote == null) continue;

                    var (command, icon) = EmoteCommand(emote.Value);
                    if (command.Length == 0) continue;

                    // Prefer the NPCs this objective points at; objectives that only mark an area fall back to every emote listener.
                    var targets = quest.TodoParams[i].ToDoLocation
                        .Select(l => l.ValueNullable?.Object.RowId ?? 0)
                        .Where(emoteTargets.Contains)
                        .Distinct()
                        .ToArray();
                    if (targets.Length == 0) targets = emoteTargets;

                    // Only NPCs and event objects can be targeted; anything else is a spot to emote at.
                    targets = targets.Where(t => t is >= 1_000_000 and < 3_000_000).ToArray();

                    if (!step.Emotes.Any(e => e.Command == command && e.Targets.SequenceEqual(targets)))
                        step.Emotes.Add(new(command, icon, targets));
                }
            }

            return step;
        }

        private static List<KeyValuePair<string, string>>? LoadText(Quest quest, ClientLanguage language)
        {
            // Quest text lives in quest/NNN/<Id>, where NNN is the first three digits of the five digit number ending the Id.
            var id = quest.Id.ExtractText();
            var number = id.LastIndexOf('_') + 1;
            if (number == 0 || id.Length < number + 3) return null;

            try
            {
                return Svc.Data.GetExcelSheet<RawRow>(language, $"quest/{id.Substring(number, 3)}/{id}")
                    .Select(row => new KeyValuePair<string, string>(row.ReadStringColumn(0).ExtractText(), Clean(row.ReadStringColumn(1).ExtractText())))
                    .ToList();
            }
            catch (Exception e)
            {
                Svc.Log.Debug($"No {language} quest text for {id}: {e.Message}");
                return null;
            }
        }

        private static string TodoText(List<KeyValuePair<string, string>> text, int todo)
        {
            var suffix = $"_TODO_{todo:00}";
            return text.FirstOrDefault(row => row.Key.EndsWith(suffix)).Value ?? "";
        }

        /// <summary>Journal summaries (SEQ) and objectives (TODO), as opposed to dialogue and system rows.</summary>
        private static bool IsJournalRow(string key)
        {
            var split = key.LastIndexOf('_');
            if (split <= 0 || split == key.Length - 1 || key.AsSpan(split + 1).ContainsAnyExceptInRange('0', '9')) return false;

            return key.AsSpan(0, split).EndsWith("_TODO") || key.AsSpan(0, split).EndsWith("_SEQ");
        }

        private static string Clean(string text) => text.Replace("­", "").Trim();

        private static uint? MatchEmote(string todo, ClientLanguage language)
        {
            if (todo.Length == 0) return null;

            (uint RowId, int Length)? best = null;

            foreach (var emote in EmoteNamesFor(language))
            {
                foreach (var command in emote.Commands)
                {
                    for (var at = todo.IndexOf(command, StringComparison.OrdinalIgnoreCase); at >= 0; at = todo.IndexOf(command, at + 1, StringComparison.OrdinalIgnoreCase))
                    {
                        // "/dance" must not match inside "/dancestep".
                        var end = at + command.Length;
                        if (end < todo.Length && char.IsAsciiLetterOrDigit(todo[end])) continue;

                        if (best == null || command.Length > best.Value.Length)
                            best = (emote.RowId, command.Length);
                        break;
                    }
                }
            }

            if (best != null) return best.Value.RowId;

            foreach (var emote in EmoteNamesFor(language))
            {
                if (todo.Contains(emote.Name, StringComparison.OrdinalIgnoreCase) && (best == null || emote.Name.Length > best.Value.Length))
                    best = (emote.RowId, emote.Name.Length);
            }

            return best?.RowId;
        }

        private static List<EmoteNames> EmoteNamesFor(ClientLanguage language)
        {
            if (EmotesByLanguage.TryGetValue(language, out var list)) return list;

            list = new();
            try
            {
                var commands = Svc.Data.GetExcelSheet<TextCommand>(language);
                foreach (var emote in Svc.Data.GetExcelSheet<Emote>(language))
                {
                    if (emote.TextCommand.RowId == 0 || emote.Name.IsEmpty || !commands.TryGetRow(emote.TextCommand.RowId, out var command)) continue;

                    var names = new[] { command.Command, command.ShortCommand, command.Alias, command.ShortAlias }
                        .Select(x => x.ExtractText())
                        .Where(x => x.Length > 1)
                        .ToArray();

                    list.Add(new(emote.RowId, emote.Name.ExtractText(), names));
                }
            }
            catch (Exception e)
            {
                Svc.Log.Debug($"No {language} emote names: {e.Message}");
            }

            return EmotesByLanguage[language] = list;
        }

        /// <summary>The emote's text command as the game client itself spells it, and its icon.</summary>
        private static (string Command, uint Icon) EmoteCommand(uint emoteId)
        {
            if (!Svc.Data.GetExcelSheet<Emote>().TryGetRow(emoteId, out var emote)) return ("", 0);
            if (!Svc.Data.GetExcelSheet<TextCommand>().TryGetRow(emote.TextCommand.RowId, out var command)) return ("", 0);

            return (command.Command.ExtractText(), emote.Icon);
        }
    }
}
