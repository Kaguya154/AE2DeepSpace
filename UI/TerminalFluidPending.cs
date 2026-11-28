// virtual-fluid fill mode ("click a container with the fluid").
//
// Right-clicking a fluid cell calls Begin; a ghost of the tinted fluid icon follows the cursor. The
// next mouse-up anywhere resolves through TerminalWindow.ResolveFluidPending, which raycasts the real
// game item under the cursor (RenderHandler.RaycastElement<GameItem>, 213368) and fills it only when
// it is a LIQUID_CONTAINER_TAG item. Any other click cancels with a localized status. The state is
// cleared on Escape and when the terminal closes.
//
// Only a tiny frame guard is needed: the right-click that starts the mode is reported to
// IPointerClickHandler on the same frame's mouse-up, so the very first Tick must ignore that button
// release (otherwise it would immediately cancel the mode it just entered).
using UnityEngine;

namespace AE2DeepSpace.UI
{
    internal static class TerminalFluidPending
    {
        private static bool active;
        private static string liquidId;
        private static RectTransform ghost;
        private static int startedFrame = -1;

        public static bool IsActive => active;

        public static string LiquidId => liquidId;

        public static void Begin(string id, Sprite sprite, Color tint, Transform canvasRoot)
        {
            ClearInternal();
            active = true;
            liquidId = id;
            startedFrame = Time.frameCount;
            ghost = TerminalGhost.Create(canvasRoot, sprite, tint);
            MoveGhost();
        }

        /// <summary>Called once per frame by TerminalGestureWatcher while the mode is active.</summary>
        public static void Tick()
        {
            if (!active)
            {
                return;
            }

            MoveGhost();
            if (Time.frameCount == startedFrame)
            {
                return;
            }

            try
            {
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    TerminalWindow.CancelFluidPending();
                    return;
                }

                bool released = Input.GetMouseButtonUp(0) || Input.GetMouseButtonUp(1);
                if (released)
                {
                    TerminalWindow.ResolveFluidPending(Input.mousePosition);
                }
            }
            catch (System.Exception)
            {
                // Input is unavailable during scene teardown; the window close path clears the state.
            }
        }

        public static void Clear()
        {
            ClearInternal();
        }

        private static void ClearInternal()
        {
            active = false;
            liquidId = null;
            startedFrame = -1;
            if (ghost != null)
            {
                TerminalGhost.Destroy(ghost);
                ghost = null;
            }
        }

        private static void MoveGhost()
        {
            if (ghost == null)
            {
                return;
            }

            try
            {
                TerminalGhost.Move(ghost, Input.mousePosition);
            }
            catch (System.Exception)
            {
                // Ignore teardown-time input errors; the ghost is cosmetic.
            }
        }
    }
}
