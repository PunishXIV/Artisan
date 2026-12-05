using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Nodes;

namespace Artisan.UI.KTK
{
    /// <summary>
    ///     A numeric input that behaves under the controller cursor the way the game's own do.
    ///
    ///     The game's numeric input has two nodes that can take focus. The collision node is the one a
    ///     mouse click lands on, and focusing it opens the input for typing. The value's text node is the
    ///     one the controller cursor is meant to land on: there the bumpers step the value, the game shows
    ///     its button prompts over the plus and minus buttons, and confirm goes on to edit the digits.
    ///
    ///     KamiToolKit hands the cursor the collision node for every component, which for this one meant
    ///     the cursor opened it for typing. This hands over the text node instead, as the game does.
    /// </summary>
    internal unsafe class NativeCounterNode : NumericInputNode
    {
        public NativeCounterNode()
        {
            // The prompts are only ever shown while the controller cursor is on the input
            Component->EnableOperationGuide = true;

            // While its digits are being edited the game draws the value in the input's focus colour, which
            // the game's own inputs get from their layout data. Ours has none, leaving it fully transparent,
            // so the value vanished for as long as it was selected. Use the ordinary text colour instead.
            var colour = Component->DefaultTextColor;
            if (colour.A == 0)
                colour = new FFXIVClientStructs.FFXIV.Client.Graphics.ByteColor { R = 255, G = 255, B = 255, A = 255 };
            Component->FocusColor = colour;
        }

        protected override AtkResNode* OnGetFocusNode(AtkComponentBase* thisPtr)
        {
            RestTimeline(thisPtr);
            return thisPtr->AtkResNode is not null ? thisPtr->AtkResNode : base.OnGetFocusNode(thisPtr);
        }

        /// <summary>
        ///     When the input is selected for editing, the game stops its animation where it stands and
        ///     redraws every part of it from that frame. The animation only ever starts on a mouse-over,
        ///     so under a controller it is still at frame zero, before the first frame anything is defined
        ///     for, and the box around the value was drawn from nothing. Putting it on its resting
        ///     animation (the one the game itself returns to after an edit) gives it a real frame to stop on.
        /// </summary>
        private static void RestTimeline(AtkComponentBase* component)
        {
            if (component->OwnerNode is null)
                return;

            var timeline = component->OwnerNode->AtkResNode.Timeline;
            if (timeline is not null && timeline->FrameTime <= 0f)
                timeline->PlayAnimation(AtkTimelineJumpBehavior.LoopForever, RestingLabel);
        }

        /// <summary>The label of the input's resting animation.</summary>
        private const ushort RestingLabel = 17;
    }
}
