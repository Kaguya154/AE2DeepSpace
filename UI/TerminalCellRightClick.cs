// per-cell right-click relay.
//
// A CustomUI button's onClick only handles the left button. This tiny component is attached to every
// cell root, INCLUDING empty cells (a cell with no stored variant still has to run the fluid gesture;
// before that change a right-click on an empty grid ran no handler at all). It forwards ONLY
// PointerEventData.InputButton.Right and deliberately ignores right-clicks while ItemMouseDragHandler
// is actively dragging, because the game uses that gesture to rotate/flip the held item
// (ItemMouseDragHandler.current 215736, IsDraggingItem 215803). Every received click is reported so
// the F9 "Probe Fluid Gesture" command can prove delivery.
using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace AE2DeepSpace.UI
{
    public sealed class TerminalCellRightClick : MonoBehaviour, IPointerClickHandler
    {
        private Action onRightClick;

        public void Configure(Action action)
        {
            onRightClick = action;
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData == null || eventData.button != PointerEventData.InputButton.Right)
            {
                return;
            }

            ItemMouseDragHandler handler = ItemMouseDragHandler.current;
            bool dragging = handler != null && handler.IsDraggingItem;
            TerminalWindow.NoteRightClickRelay(dragging);
            if (dragging)
            {
                return; // the game's rotate/flip gesture
            }

            onRightClick?.Invoke();
        }
    }
}
