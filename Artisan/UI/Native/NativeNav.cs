using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.BaseTypes.ComponentNode;
using System;
using System.Collections.Generic;
using Direction = FFXIVClientStructs.FFXIV.Component.GUI.AtkCursorNavigationDirection;

namespace Artisan.UI.KTK
{
    /// <summary>
    ///     Joins our native nodes into a game window's controller navigation.
    ///
    ///     Every component in a window has a navigation index, and for each direction the index of the
    ///     component the cursor moves to. Ours get indices the window isn't using, and the game's own
    ///     components next to them are pointed at ours. Those are the only changes made to the game's
    ///     components, and <see cref="Restore"/> undoes them.
    ///
    ///     The game may rewrite its own links at any time, so everything here is meant to be called every
    ///     frame: a link the game has changed is taken as the new way onwards and pointed at ours again.
    /// </summary>
    internal sealed unsafe class NativeNav
    {
        /// <summary>The index of a component that isn't part of the navigation, or a direction that leads nowhere.</summary>
        private const byte None = 0;
        /// <summary>The highest index we hand out; 255 is used by the game for components the cursor skips.</summary>
        private const byte HighestIndex = 250;
        private const int MaxDepth = 4;
        /// <summary>
        ///     The navigation mode of a list the cursor leaves from its first and last items, going on to
        ///     the list's up and down links. A list in mode 0 keeps the cursor to itself.
        /// </summary>
        private const byte LeaveAtEndsMode = 2;

        private struct Redirect
        {
            public AtkComponentBase* Component;
            public Direction Direction;
            public byte Original;
            public byte Target;
        }

        private readonly List<Redirect> redirects = new();

        /// <summary>The list whose navigation mode we changed, and the mode it had.</summary>
        private AtkComponentBase* openedList;
        private byte openedListMode;

        #region Lookups
        /// <summary>The component of the first of these nodes that is on show, or null.</summary>
        public static AtkComponentBase* Component(AtkUnitBase* addon, params ReadOnlySpan<uint> nodeIds)
        {
            foreach (var nodeId in nodeIds)
            {
                var node = addon->GetNodeById(nodeId);
                if (node is null || !IsShown(node))
                    continue;

                var componentNode = node->GetAsAtkComponentNode();
                if (componentNode is not null && componentNode->Component is not null)
                    return componentNode->Component;
            }

            return null;
        }

        /// <summary>The component on show with this navigation index, or null.</summary>
        public static AtkComponentBase* Find(AtkUnitBase* addon, byte index)
        {
            if (index == None)
                return null;

            ref var uld = ref addon->UldManager;
            for (var i = 0; i < uld.NodeListCount; i++)
            {
                var component = ComponentOf(uld.NodeList[i]);
                if (component is not null && component->CursorNavigationInfo.Index == index && IsShown(uld.NodeList[i]))
                    return component;
            }

            return null;
        }

        private static AtkComponentBase* ComponentOf(AtkResNode* node)
        {
            if (node is null)
                return null;

            var componentNode = node->GetAsAtkComponentNode();
            return componentNode is null ? null : componentNode->Component;
        }

        private static bool IsShown(AtkResNode* node)
        {
            for (var n = node; n is not null; n = n->ParentNode)
            {
                if (!n->IsVisible())
                    return false;
            }

            return true;
        }

        private static ref byte Slot(AtkComponentBase* component, Direction direction)
        {
            switch (direction)
            {
                case Direction.Up: return ref component->CursorNavigationInfo.UpIndex;
                case Direction.Down: return ref component->CursorNavigationInfo.DownIndex;
                case Direction.Left: return ref component->CursorNavigationInfo.LeftIndex;
                default: return ref component->CursorNavigationInfo.RightIndex;
            }
        }

        private static Direction Opposite(Direction direction) => direction switch
        {
            Direction.Up => Direction.Down,
            Direction.Down => Direction.Up,
            Direction.Left => Direction.Right,
            _ => Direction.Left,
        };
        #endregion

        #region Our nodes
        /// <summary>
        ///     Gives each node a navigation index nothing else in the window uses or leads to. Nodes left
        ///     without one (there are none to spare) stay out of the navigation.
        /// </summary>
        public static void AssignIndices(AtkUnitBase* addon, params ReadOnlySpan<ComponentNode?> nodes)
        {
            Span<bool> used = stackalloc bool[256];
            MarkUsed(ref addon->UldManager, used, 0);

            var next = (int)HighestIndex;
            foreach (var node in nodes)
            {
                if (node is null)
                    continue;

                while (next > None && used[next])
                    next--;
                if (next <= None)
                    return;

                node.NavIndex = next;
                used[next] = true;
            }
        }

        private static void MarkUsed(ref AtkUldManager uld, Span<bool> used, int depth)
        {
            for (var i = 0; i < uld.NodeListCount; i++)
            {
                var component = ComponentOf(uld.NodeList[i]);
                if (component is null)
                    continue;

                ref var info = ref component->CursorNavigationInfo;
                used[info.Index] = true;
                used[info.UpIndex] = true;
                used[info.DownIndex] = true;
                used[info.LeftIndex] = true;
                used[info.RightIndex] = true;

                // List rows and the like carry their own components, whose indices count too
                if (depth < MaxDepth)
                    MarkUsed(ref component->UldManager, used, depth + 1);
            }
        }

        /// <summary>Sets where the cursor goes from one of our nodes.</summary>
        public static void Set(ComponentNode node, Direction direction, int index)
            => Slot(node.ComponentBase, direction) = (byte)index;

        /// <summary>Makes two of our nodes a row of their own: left and right from either one lands on the other.</summary>
        public static void Pair(ComponentNode left, ComponentNode right)
        {
            left.NavLeft = left.NavRight = right.NavIndex;
            right.NavLeft = right.NavRight = left.NavIndex;
        }
        #endregion

        #region The game's components
        /// <summary>
        ///     Points one direction of a game component at one of ours.
        /// </summary>
        /// <returns>Where the game had it pointing, which is where the cursor should carry on to from ours.</returns>
        public byte Point(AtkComponentBase* component, Direction direction, int target)
        {
            if (component is null || target == None)
                return None;

            ref var slot = ref Slot(component, direction);
            for (var i = 0; i < redirects.Count; i++)
            {
                var redirect = redirects[i];
                if (redirect.Component != component || redirect.Direction != direction)
                    continue;

                // The game has set this link again since we last looked
                if (slot != redirect.Target)
                    redirect.Original = slot;

                redirect.Target = (byte)target;
                redirects[i] = redirect;
                slot = redirect.Target;
                return redirect.Original;
            }

            var original = slot;
            redirects.Add(new Redirect { Component = component, Direction = direction, Original = original, Target = (byte)target });
            slot = (byte)target;
            return original;
        }

        /// <summary>
        ///     Slots our nodes in after a game component, so that the cursor moving in the direction given
        ///     passes through each of ours in turn before carrying on to wherever it went before, and the
        ///     same in reverse coming back.
        /// </summary>
        /// <returns>The index the cursor carries on to after the last of ours.</returns>
        public byte Insert(AtkUnitBase* addon, AtkComponentBase* after, Direction direction, params ReadOnlySpan<ComponentNode?> nodes)
        {
            if (after is null || nodes.Length == 0)
                return None;

            foreach (var node in nodes)
            {
                if (node is null || node.NavIndex == None)
                    return None;
            }

            var back = Opposite(direction);
            var from = after->CursorNavigationInfo.Index;
            var onwards = Point(after, direction, nodes[0]!.NavIndex);

            for (var i = 0; i < nodes.Length; i++)
            {
                Set(nodes[i]!, back, i == 0 ? from : nodes[i - 1]!.NavIndex);
                Set(nodes[i]!, direction, i == nodes.Length - 1 ? onwards : nodes[i + 1]!.NavIndex);
            }

            // Whatever we now lead on to used to lead back to the game's component; it has to come back through ours
            var next = Find(addon, onwards);
            if (next is not null && (IsPointed(next, back) || Slot(next, back) == from))
                Point(next, back, nodes[^1]!.NavIndex);

            return onwards;
        }

        /// <summary>
        ///     Lets the cursor out of a list from its first and last items. Without this, a list the game
        ///     never meant to be left ignores its up and down links, and nothing above or below it can be reached.
        /// </summary>
        public void LeaveAtEnds(AtkComponentBase* list)
        {
            if (list != openedList)
            {
                CloseList();
                if (list is null)
                    return;

                openedList = list;
                openedListMode = list->CursorNavigationInfo.NavigationMode;
            }

            if (list is not null)
                list->CursorNavigationInfo.NavigationMode = LeaveAtEndsMode;
        }

        private void CloseList()
        {
            if (openedList is not null && openedList->CursorNavigationInfo.NavigationMode == LeaveAtEndsMode)
                openedList->CursorNavigationInfo.NavigationMode = openedListMode;

            openedList = null;
        }

        private bool IsPointed(AtkComponentBase* component, Direction direction)
        {
            foreach (var redirect in redirects)
            {
                if (redirect.Component == component && redirect.Direction == direction)
                    return true;
            }

            return false;
        }

        /// <summary>
        ///     Puts the game's components back as they were. Must be called while the window still exists:
        ///     before our nodes are disposed, and when the window is finalized.
        /// </summary>
        public void Restore()
        {
            foreach (var redirect in redirects)
            {
                ref var slot = ref Slot(redirect.Component, redirect.Direction);
                if (slot == redirect.Target)
                    slot = redirect.Original;
            }

            redirects.Clear();
            CloseList();
        }
        #endregion
    }
}
