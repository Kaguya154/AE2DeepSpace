// single input pump for terminal gestures.
//
// Attached to the terminal window root, so Unity destroys it together with the window. Its Update
// runs only while the terminal is open and delegates to two event-style checks:
// * Escape cancels an in-progress item drag (TerminalItemDrag).
// * The next mouse-up resolves virtual-fluid fill mode (TerminalFluidPending), which needs a
// global release because the target container can live in any inventory or in the world.
// Neither path polls game state; both early-out immediately when no gesture is active.
using UnityEngine;

namespace AE2DeepSpace.UI
{
    internal sealed class TerminalGestureWatcher : MonoBehaviour
    {
        private void Update()
        {
            TerminalWindow.TickGestures();
        }
    }
}
