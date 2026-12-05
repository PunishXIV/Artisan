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
        }

        protected override AtkResNode* OnGetFocusNode(AtkComponentBase* thisPtr)
            => thisPtr->AtkResNode is not null ? thisPtr->AtkResNode : base.OnGetFocusNode(thisPtr);
    }
}
