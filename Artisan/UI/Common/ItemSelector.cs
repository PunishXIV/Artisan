using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Artisan.UI
{
    /// <summary>
    ///     A bordered list of items with one selected, and optional buttons beneath it to add, duplicate
    ///     and delete. Subclasses say how a row is drawn and what each button does. Rows can be dragged to
    ///     reorder them.
    /// </summary>
    public class ItemSelector<T>
    {
        public event EventHandler<bool>? ItemAdded;
        public event EventHandler<bool>? ItemDeleted;
        public event EventHandler<bool>? ItemSkipTriggered;

        [Flags]
        public enum Flags : byte
        {
            None = 0x00,
            /// <summary>A delete button for the selected item (hold Ctrl); calls <see cref="OnDelete"/>.</summary>
            Delete = 0x01,
            /// <summary>An add button that asks for a name; calls <see cref="OnAdd"/>.</summary>
            Add = 0x02,
            /// <summary>A duplicate button that asks for a name; calls <see cref="OnDuplicate"/>.</summary>
            Duplicate = 0x08,
            /// <summary>A search box above the list; rows are hidden when <see cref="Filtered"/> says so.</summary>
            Filter = 0x10,
            /// <summary>Rows can be dragged to reorder; calls <see cref="OnMove"/>.</summary>
            Move = 0x20,
        }

        public IList<T> Items;
        public Flags ListFlags;

        protected string Filter = string.Empty;

        public int CurrentIdx;
        public T? Current { get; set; }

        private const string NamePopup = "###itemSelectorName";
        private enum NameUse { Add, Duplicate }
        private NameUse nameUse;
        private string newName = string.Empty;
        private bool focusName;

        public ItemSelector(IList<T> items, Flags flags = Flags.None)
        {
            Items = items;
            ListFlags = flags;
            SetCurrent(0);
        }

        // ------------------------------------------------------------ selection

        public void TryRestoreCurrent()
        {
            CurrentIdx = Current == null ? -1 : Items.IndexOf(Current);
            if (CurrentIdx == -1)
                Current = default;
        }

        public void SetCurrent(int idx)
        {
            if (idx >= 0 && idx < Items.Count)
            {
                CurrentIdx = idx;
                Current = Items[idx];
            }
            else if (Items.Count > 0 && idx >= Items.Count)
            {
                CurrentIdx = Items.Count - 1;
                Current = Items[^1];
            }
            else
            {
                CurrentIdx = -1;
                Current = default;
            }
        }

        // ------------------------------------------------------------ for subclasses

        /// <summary>Draws one row, ending with its Selectable. True when the row was clicked; sets <paramref name="changes"/> when it altered the item.</summary>
        protected virtual bool OnDraw(int idx, out bool changes) => throw new NotImplementedException();

        /// <summary>True to hide the row at <paramref name="idx"/>.</summary>
        protected virtual bool Filtered(int idx) => false;

        /// <summary>
        ///     Called once a frame before any row is drawn, for work the rows share. Rows are only drawn while
        ///     on screen, so per-row work in <see cref="OnDraw"/> mustn't be needed by the others.
        /// </summary>
        protected virtual void BeforeRows() { }

        protected virtual bool OnDelete(int idx) => throw new NotImplementedException();

        protected virtual bool OnAdd(string name) => throw new NotImplementedException();

        protected virtual bool OnMove(int idx1, int idx2) => throw new NotImplementedException();

        protected virtual bool OnDuplicate(string name, int idx) => throw new NotImplementedException();

        protected virtual string AddButtonTooltip() => string.Empty;

        protected virtual string DeleteButtonTooltip() => string.Empty;

        // ------------------------------------------------------------ drawing

        public void Draw(float width)
        {
            using var id = ImRaii.PushId("###itemSelector");
            using var group = ImRaii.Group();

            var hasButtons = (ListFlags & (Flags.Add | Flags.Duplicate | Flags.Delete)) != Flags.None;
            var buttonsHeight = hasButtons ? ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y : 0f;

            using (ImRaii.PushColor(ImGuiCol.ChildBg, Theme.Surface))
            using (ImRaii.PushColor(ImGuiCol.Border, Theme.Border))
            using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Theme.Px(Theme.Space.Xs, Theme.Space.Xs)))
            using (var child = ImRaii.Child("###items", new Vector2(width, -buttonsHeight), true))
            {
                if (child)
                {
                    if (ListFlags.HasFlag(Flags.Filter))
                    {
                        Widgets.SearchBox("###filter", CommonStrings.Search, ref Filter, ImGui.GetContentRegionAvail().X, 100);
                        ImGui.Spacing();
                    }

                    DrawRows();
                }
            }

            if (hasButtons)
                DrawButtons(width);
        }

        /// <summary>The rows the filter lets through, rebuilt only when the filter or the items change.</summary>
        private readonly List<int> shown = new();
        private string shownFilter = string.Empty;
        private int shownCount = -1;
        private long shownAt;

        private void DrawRows()
        {
            BeforeRows();

            // With no filter every row shows, so the clipper can index the items directly. With one, the matches
            // are found again when it changes, and twice a second in case the items were edited
            var filtering = ListFlags.HasFlag(Flags.Filter) && Filter.Length > 0;
            if (filtering)
            {
                var now = Environment.TickCount64;
                if (Filter != shownFilter || Items.Count != shownCount || now - shownAt > 500)
                {
                    shown.Clear();
                    for (var idx = 0; idx < Items.Count; idx++)
                        if (!Filtered(idx))
                            shown.Add(idx);
                    shownFilter = Filter;
                    shownCount = Items.Count;
                    shownAt = now;
                }
            }

            // Only the rows on screen are drawn, so a list of thousands costs no more than a short one
            var count = filtering ? shown.Count : Items.Count;
            var clipper = ImGui.ImGuiListClipper();
            clipper.Begin(count);
            try
            {
                while (clipper.Step())
                {
                    for (var row = clipper.DisplayStart; row < clipper.DisplayEnd; row++)
                    {
                        var idx = filtering ? shown[row] : row;
                        if (idx >= Items.Count)
                            break;
                        DrawRow(idx);
                    }
                }
            }
            finally
            {
                clipper.End();
                clipper.Destroy();
            }
        }

        private void DrawRow(int idx)
        {
            var canMove = ListFlags.HasFlag(Flags.Move);
            using var rowId = ImRaii.PushId(idx);
            if (OnDraw(idx, out var changes) && idx != CurrentIdx)
            {
                CurrentIdx = idx;
                Current = Items[idx];
            }

            if (changes)
                ItemSkipTriggered?.Invoke(this, true);

            // Drag to reorder: once the pointer leaves the held row, swap with the neighbour it moved towards
            if (canMove && ImGui.IsItemActive() && !ImGui.IsItemHovered())
            {
                var next = idx + (ImGui.GetMouseDragDelta(ImGuiMouseButton.Left).Y < 0f ? -1 : 1);
                if (next >= 0 && next < Items.Count && OnMove(idx, next))
                {
                    if (CurrentIdx == idx)
                        SetCurrent(next);
                    else if (CurrentIdx == next)
                        SetCurrent(idx);
                    ImGui.ResetMouseDragDelta();
                }
            }
        }

        private void DrawButtons(float width)
        {
            var buttons = new List<(FontAwesomeIcon Icon, Flags Flag)>();
            if (ListFlags.HasFlag(Flags.Add)) buttons.Add((FontAwesomeIcon.Plus, Flags.Add));
            if (ListFlags.HasFlag(Flags.Duplicate)) buttons.Add((FontAwesomeIcon.Clone, Flags.Duplicate));
            if (ListFlags.HasFlag(Flags.Delete)) buttons.Add((FontAwesomeIcon.Trash, Flags.Delete));

            var gap = Theme.Px(Theme.Space.Xs);
            var buttonWidth = (width - gap * (buttons.Count - 1)) / buttons.Count;
            var hasSelection = CurrentIdx >= 0 && CurrentIdx < Items.Count;

            for (var i = 0; i < buttons.Count; i++)
            {
                if (i > 0) ImGui.SameLine(0, gap);
                var (icon, flag) = buttons[i];
                var needsSelection = flag != Flags.Add;
                var danger = flag == Flags.Delete;

                bool clicked;
                using (ImRaii.Disabled(needsSelection && !hasSelection))
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Danger, danger))
                using (ImRaii.PushFont(UiBuilder.IconFont))
                    clicked = ImGui.Button($"{icon.ToIconString()}###button{flag}", new Vector2(buttonWidth, 0));

                var tooltip = flag switch
                {
                    Flags.Add => AddButtonTooltip(),
                    Flags.Delete => DeleteButtonTooltip(),
                    _ => string.Empty,
                };
                if (tooltip.Length > 0 && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(tooltip);

                if (!clicked)
                    continue;

                switch (flag)
                {
                    case Flags.Add:
                        OpenNamePopup(NameUse.Add);
                        break;
                    case Flags.Duplicate:
                        OpenNamePopup(NameUse.Duplicate);
                        break;
                    case Flags.Delete when ImGui.GetIO().KeyCtrl && hasSelection:
                        if (OnDelete(CurrentIdx))
                        {
                            SetCurrent(CurrentIdx > 0 ? CurrentIdx - 1 : CurrentIdx);
                            ItemDeleted?.Invoke(this, true);
                        }
                        break;
                }
            }

            DrawNamePopup();
        }

        private void OpenNamePopup(NameUse use)
        {
            nameUse = use;
            newName = string.Empty;
            focusName = true;
            ImGui.OpenPopup(NamePopup);
        }

        private void DrawNamePopup()
        {
            using var popup = ImRaii.Popup(NamePopup);
            if (!popup)
                return;

            if (focusName)
            {
                ImGui.SetKeyboardFocusHere();
                focusName = false;
            }

            ImGui.SetNextItemWidth(Theme.Px(260f));
            if (!ImGui.InputText("###name", ref newName, 100, ImGuiInputTextFlags.EnterReturnsTrue))
                return;

            var name = newName.Trim();
            ImGui.CloseCurrentPopup();
            if (name.Length == 0)
                return;

            if (nameUse == NameUse.Add)
            {
                if (OnAdd(name))
                {
                    TryRestoreCurrent();
                    ItemAdded?.Invoke(this, true);
                }
            }
            else if (CurrentIdx >= 0 && CurrentIdx < Items.Count && OnDuplicate(name, CurrentIdx))
            {
                TryRestoreCurrent();
            }
        }
    }

    internal static class ListMoveExtensions
    {
        /// <summary>Moves the item at <paramref name="from"/> to <paramref name="to"/>, shifting the ones in between. True when anything moved.</summary>
        public static bool Move<T>(this IList<T> list, int from, int to)
        {
            if (from < 0 || to < 0 || from >= list.Count || to >= list.Count || from == to)
                return false;

            var item = list[from];
            list.RemoveAt(from);
            list.Insert(to, item);
            return true;
        }
    }
}
