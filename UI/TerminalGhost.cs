// floating cursor ghost shared by drag-extraction and virtual-fluid fill mode.
//
// The ghost is a plain Unity UI Image (no TreeNodeRender), so it is invisible to the game's own
// RenderHandler.RaycastElement / RaycastFindParentElement loops: those skip GameObjects without a
// TreeNodeRender. It therefore cannot become a drop target or block a game raycast. It is parented to
// the terminal hierarchy's root canvas and positioned in world space from the pointer position.
using UnityEngine;
using UnityEngine.UI;

namespace AE2DeepSpace.UI
{
    internal static class TerminalGhost
    {
        private const float GhostSize = 56f;

        /// <summary>Nearest canvas of the hierarchy that owns <paramref name="from"/>.</summary>
        public static RectTransform CanvasRoot(Transform from)
        {
            if (from == null)
            {
                return null;
            }

            Canvas canvas = from.GetComponentInParent<Canvas>();
            return canvas != null ? canvas.transform as RectTransform : null;
        }

        /// <summary>Creates a ghost icon under the canvas root. Returns null when unavailable.</summary>
        public static RectTransform Create(Transform canvasRoot, Sprite sprite, Color color)
        {
            RectTransform parent = canvasRoot as RectTransform;
            if (parent == null)
            {
                return null;
            }

            GameObject go = new GameObject("AE2 Terminal Gesture Ghost",
                typeof(RectTransform), typeof(Image), typeof(CanvasGroup));
            RectTransform rect = go.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.SetAsLastSibling();
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(GhostSize, GhostSize);
            rect.localScale = Vector3.one;
            rect.localRotation = Quaternion.identity;

            Image image = go.GetComponent<Image>();
            image.sprite = sprite;
            image.color = color;
            image.type = Image.Type.Simple;
            image.preserveAspect = true;
            image.raycastTarget = false;

            CanvasGroup group = go.GetComponent<CanvasGroup>();
            group.alpha = 0.85f;
            group.interactable = false;
            group.blocksRaycasts = false;

            go.SetActive(true);
            return rect;
        }

        /// <summary>Moves the ghost to a screen-space pointer position.</summary>
        public static void Move(RectTransform ghost, Vector2 screenPosition)
        {
            if (ghost == null)
            {
                return;
            }

            Canvas canvas = ghost.GetComponentInParent<Canvas>();
            if (canvas == null)
            {
                return;
            }

            RectTransform canvasRect = canvas.transform as RectTransform;
            if (canvasRect == null)
            {
                return;
            }

            Camera camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay
                ? null
                : canvas.worldCamera;
            if (RectTransformUtility.ScreenPointToWorldPointInRectangle(canvasRect,
                    screenPosition, camera, out Vector3 world))
            {
                ghost.position = world;
            }
        }

        public static void Destroy(RectTransform ghost)
        {
            if (ghost != null)
            {
                Object.Destroy(ghost.gameObject);
            }
        }
    }
}
