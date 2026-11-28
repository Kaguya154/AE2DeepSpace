// drag-only item extraction from a terminal storage cell.
//
// Rules (3B-2 feedback round 2):
// * left-drag = 1 unit
// * right-drag = half the stored count, rounded up, minimum 1
// * Shift+left-drag = the whole variant
// * a plain click (movement < 4 px) does nothing: no extraction and no insertion.
// The amount is resolved on pointer-up, after raycasting the real game inventory under the cursor
// (RenderHandler.RaycastFindParentElement<GameInventory>, 213349). TerminalWindow puts exactly that
// amount into the target and returns anything the target refuses to the network.
//
// This component only handles pointer events; it never polls game state. The single per-frame escape
// check lives in TerminalGestureWatcher and only runs while this component reports an active drag.
using System;
using AE2DeepSpace.Core;
using UnityEngine;
using UnityEngine.EventSystems;

namespace AE2DeepSpace.UI
{
    public sealed class TerminalItemDrag : MonoBehaviour,
        IPointerDownHandler, IPointerUpHandler, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        private const float ClickMoveThreshold = 4f;

        private static TerminalItemDrag active;

        private ItemVariantView variant;
        private Sprite icon;
        private Action<ItemVariantView> onClick;
        private Action<ItemVariantView, Vector2> onDragRelease;
        private Vector2 downPosition;
        private bool pressed;
        private bool moving;
        private RectTransform ghost;

        public void Configure(ItemVariantView itemVariant, Sprite itemIcon)
        {
            Configure(itemVariant, itemIcon, null, null);
        }

        /// <summary>
        /// the 样板 page reuses this drag component. With callbacks supplied, a plain
        /// click calls <paramref name="clickHandler"/> and a drag release calls
        /// <paramref name="releaseHandler"/> instead of extracting from the network; the storage page
        /// keeps the no-callback extraction behavior.
        /// </summary>
        public void Configure(ItemVariantView itemVariant, Sprite itemIcon,
            Action<ItemVariantView> clickHandler, Action<ItemVariantView, Vector2> releaseHandler)
        {
            variant = itemVariant;
            icon = itemIcon;
            onClick = clickHandler;
            onDragRelease = releaseHandler;
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (variant == null || eventData == null)
            {
                return;
            }

            if (eventData.button != PointerEventData.InputButton.Left &&
                eventData.button != PointerEventData.InputButton.Right)
            {
                return;
            }

            // Never compete with the game's own item drag (rotate/flip/stack gestures).
            if (GameIsDragging())
            {
                pressed = false;
                return;
            }

            pressed = true;
            moving = false;
            downPosition = eventData.position;
            active = this;
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            if (!pressed || eventData == null)
            {
                return;
            }

            if ((eventData.position - downPosition).magnitude < ClickMoveThreshold)
            {
                return;
            }

            BeginGhost(eventData.position);
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (!pressed || eventData == null)
            {
                return;
            }

            if (GameIsDragging())
            {
                CancelDrag();
                return;
            }

            if (!moving)
            {
                if ((eventData.position - downPosition).magnitude < ClickMoveThreshold)
                {
                    return;
                }

                BeginGhost(eventData.position);
            }

            TerminalGhost.Move(ghost, eventData.position);
        }

        public void OnEndDrag(PointerEventData eventData)
        {
            // Pointer-up performs the actual extraction; this only keeps the ghost alive until then.
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (!pressed)
            {
                return;
            }

            pressed = false;
            Vector2 position = eventData != null ? eventData.position : (Vector2)Input.mousePosition;
            bool moved = moving || (position - downPosition).magnitude >= ClickMoveThreshold;
            PointerEventData.InputButton button = eventData != null
                ? eventData.button
                : PointerEventData.InputButton.Left;

            EndGhost();
            active = null;

            if (!moved || variant == null)
            {
                if (!moved && onClick != null)
                {
                    onClick(variant); // 样板 page: click adds to the focused input/output list
                }

                return; // plain click on the storage page remains intentionally inert
            }

            if (GameIsDragging())
            {
                return;
            }

            if (onDragRelease != null)
            {
                onDragRelease(variant, position); // 样板 page: drop onto a list/slot decides
                return;
            }

            // the standalone encoder window accepts drops on its rows / input and
            // output lists. It returns false over the two real pattern slots (the default extraction
            // below performs the native insert) and when the encoder is closed.
            if (PatternEditorWindow.TryAcceptTerminalDrag(variant, position))
            {
                return;
            }

            int amount;
            if (button == PointerEventData.InputButton.Right)
            {
                amount = Math.Max(1, (variant.Count + 1) / 2); // half, rounded up, min 1
            }
            else
            {
                amount = TerminalWindow.IsShiftHeld() ? variant.Count : 1;
            }

            TerminalWindow.ResolveItemDragDrop(variant, amount, position);
        }

        private void BeginGhost(Vector2 position)
        {
            moving = true;
            ghost = TerminalGhost.Create(TerminalGhost.CanvasRoot(transform), icon, Color.white);
            TerminalGhost.Move(ghost, position);
        }

        private void EndGhost()
        {
            moving = false;
            if (ghost != null)
            {
                TerminalGhost.Destroy(ghost);
                ghost = null;
            }
        }

        /// <summary>Escape / window close cancels the pending drag without extracting anything.</summary>
        internal void CancelDrag()
        {
            bool wasPressed = pressed || moving;
            pressed = false;
            EndGhost();
            if (ReferenceEquals(active, this))
            {
                active = null;
            }

            if (wasPressed)
            {
                CellStore.Log?.Log("Drag extract: cancelled");
            }
        }

        internal static void CancelActive()
        {
            TerminalItemDrag drag = active;
            if (drag != null)
            {
                drag.CancelDrag();
            }
        }

        /// <summary>Called by TerminalGestureWatcher; the only escape check (no per-cell Update).</summary>
        internal static void TickEscape()
        {
            TerminalItemDrag drag = active;
            if (drag == null)
            {
                return;
            }

            try
            {
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    drag.CancelDrag();
                }
            }
            catch (Exception)
            {
                // Input is unavailable during scene teardown; window close clears the drag anyway.
            }
        }

        private static bool GameIsDragging()
        {
            try
            {
                ItemMouseDragHandler handler = ItemMouseDragHandler.current;
                return handler != null && handler.IsDraggingItem;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void OnDisable()
        {
            CancelDrag();
        }
    }
}
