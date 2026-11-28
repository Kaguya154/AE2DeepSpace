// Shift-aware cell tooltip (store page, item AND fluid cells).
//
// The compact count/amount stays visible normally. While Shift is held, the tooltip shows the exact
// stored count (thousands separators) and fluid amounts in exact µL (UiKit.FormatExactFluid).
//
// The refresher is added BEFORE CustomUIElement.SetTooltip, so it appears before the game's
// CustomUITooltipTrigger on the same GameObject; it also explicitly refreshes the visible tooltip,
// because SetTooltip may add the trigger later and Unity does not guarantee component order for
// interface dispatch.
//
// Pointer-enter alone is not enough: pressing/releasing Shift WHILE hovering previously left the
// old compact text on screen (reported for fluid cells). Update therefore watches the hovered
// cell only and re-applies the tooltip when the Shift state changes. It early-outs immediately for
// every non-hovered cell, so the cost is one static bool comparison per cell per frame.
using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace AE2DeepSpace.UI
{
    public sealed class TerminalShiftTooltip : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        private Func<string> normalText;
        private Func<string> shiftedText;
        private bool hovered;
        private bool appliedShift;
        private string appliedText;

        public void Configure(Func<string> normal, Func<string> shifted)
        {
            normalText = normal;
            shiftedText = shifted;
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            hovered = true;
            Apply(force: true);
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            hovered = false;
        }

        private void Update()
        {
            if (!hovered)
            {
                return;
            }

            if (TerminalWindow.IsShiftHeld() != appliedShift)
            {
                Apply(force: false);
            }
        }

        private void OnDisable()
        {
            hovered = false;
        }

        private void Apply(bool force)
        {
            CustomUITooltipTrigger trigger = GetComponent<CustomUITooltipTrigger>();
            if (trigger == null)
            {
                return;
            }

            bool shift = TerminalWindow.IsShiftHeld();
            string text;
            try
            {
                text = shift && shiftedText != null
                    ? shiftedText()
                    : normalText?.Invoke();
            }
            catch (Exception)
            {
                return; // a localization failure must not break hovering
            }

            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            if (!force && shift == appliedShift && text == appliedText)
            {
                return;
            }

            appliedShift = shift;
            appliedText = text;
            trigger.tooltipText = text;
            CustomUIManager manager = CustomUIManager.Instance;
            if (manager != null)
            {
                manager.ShowTooltip(text, trigger); // 151265: replace whatever the trigger showed
            }
        }
    }
}
