using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;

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
                    UpdateDrag();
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
            anchorRow = -1;
            var lastRow = -1;
            var lastY = 0f;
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

                        // Where the rows sit, so a drag can tell which row the pointer is level with
                        var y = ImGui.GetCursorScreenPos().Y;
                        if (anchorRow < 0)
                            (anchorRow, anchorY) = (row, y);
                        if (lastRow == row - 1 && y > lastY)
                            rowStep = y - lastY;
                        (lastRow, lastY) = (row, y);

                        DrawRow(idx, filtering);
                    }
                }
            }
            finally
            {
                clipper.End();
                clipper.Destroy();
            }
        }

        private void DrawRow(int idx, bool filtering)
        {
            // Keyed on the item rather than its place, so the row being dragged stays the held one as it moves
            var item = Items[idx];
            using var rowId = ImRaii.PushId(item is not null && !typeof(T).IsValueType ? RuntimeHelpers.GetHashCode(item) : idx);
            if (OnDraw(idx, out var changes) && idx != CurrentIdx)
            {
                CurrentIdx = idx;
                Current = Items[idx];
            }

            if (changes)
                ItemSkipTriggered?.Invoke(this, true);

            // A row held and pulled past the drag threshold starts a reorder; the search hides rows, so not while filtering
            if (dragIdx < 0 && ListFlags.HasFlag(Flags.Move) && !filtering && ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                dragIdx = idx;
                dragCount = Items.Count;
            }
        }

        // ------------------------------------------------------------ drag to reorder

        /// <summary>The row being dragged, or -1. Kept here rather than read from ImGui, as the held row can scroll out of view.</summary>
        private int dragIdx = -1;
        private int dragCount;
        /// <summary>A row drawn this frame and its top, and the distance from one row to the next.</summary>
        private int anchorRow = -1;
        private float anchorY, rowStep;

        /// <summary>
        ///     Moves the dragged row to the row the pointer is level with. Only the height counts, so wandering out
        ///     to the side changes nothing; above or below the list it scrolls, at a speed that grows with the distance.
        /// </summary>
        private void UpdateDrag()
        {
            if (dragIdx < 0)
                return;
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) || Items.Count != dragCount || dragIdx >= Items.Count
                || (ListFlags.HasFlag(Flags.Filter) && Filter.Length > 0))
            {
                dragIdx = -1;
                return;
            }

            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNs);
            if (anchorRow < 0 || rowStep <= 0f)
                return;

            var mouseY = ImGui.GetMousePos().Y;
            var top = ImGui.GetWindowPos().Y + ImGui.GetStyle().WindowPadding.Y;
            var bottom = ImGui.GetWindowPos().Y + ImGui.GetWindowSize().Y - ImGui.GetStyle().WindowPadding.Y;
            var beyond = mouseY < top ? mouseY - top : mouseY > bottom ? mouseY - bottom : 0f;
            if (beyond != 0f)
            {
                var speed = MathF.Min(MathF.Abs(beyond) * 12f, rowStep * 40f) + rowStep * 4f;
                ImGui.SetScrollY(Math.Clamp(ImGui.GetScrollY() + MathF.Sign(beyond) * speed * ImGui.GetIO().DeltaTime, 0f, ImGui.GetScrollMaxY()));
            }

            // The row level with the pointer, the pointer held inside the list's edges
            var y = Math.Clamp(mouseY, top, bottom);
            var target = Math.Clamp((int)MathF.Floor((y - (anchorY - anchorRow * rowStep)) / rowStep), 0, Items.Count - 1);
            if (target == dragIdx || !OnMove(dragIdx, target))
                return;

            // The rows between shifted by one, so the selection may have too
            if (CurrentIdx == dragIdx)
                CurrentIdx = target;
            else if (dragIdx < target && CurrentIdx > dragIdx && CurrentIdx <= target)
                CurrentIdx--;
            else if (target < dragIdx && CurrentIdx >= target && CurrentIdx < dragIdx)
                CurrentIdx++;
            dragIdx = target;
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
