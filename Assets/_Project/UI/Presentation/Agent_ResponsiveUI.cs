using UnityEngine;
using UnityEngine.UIElements;

namespace PoSoccer
{
    /// <summary>
    /// Items 2, 3, 5, 7, 9, 10: Responsive Dual-Orientation Layout Manager & GPU-Composited
    /// Micro-Interaction Helper.
    ///
    /// Listens to UI Toolkit GeometryChangedEvent (never polled per frame) to toggle
    /// `.is-landscape` (desktop landscape, e.g. 1600x900) vs `.is-portrait` (mobile portrait,
    /// e.g. 450x800) on the root panel element for crisp, symmetrical layouts.
    ///
    /// Every transition helper strictly writes GPU-composited properties (`scale`, `translate`,
    /// `opacity`) and NEVER mutates layout-thrashing properties (`width`, `height`, `top`, `left`).
    /// </summary>
    public static class Agent_ResponsiveUI
    {
        public enum OrientationMode
        {
            Portrait = 0,
            Landscape = 1,
        }

        public const string CLASS_LANDSCAPE = "is-landscape";
        public const string CLASS_PORTRAIT = "is-portrait";
        public const float LANDSCAPE_ASPECT_THRESHOLD = 1.15f;

        /// <summary>Pure aspect classifier (450x800 -> Portrait, 1600x900 -> Landscape).</summary>
        public static OrientationMode ClassifyOrientation(float width, float height)
        {
            if (height <= 1f) return OrientationMode.Portrait;
            return (width / height) >= LANDSCAPE_ASPECT_THRESHOLD
                ? OrientationMode.Landscape
                : OrientationMode.Portrait;
        }

        /// <summary>
        /// Computes horizontal centering symmetry error in pixels between an element and its
        /// container (0 = perfectly centered horizontally).
        /// </summary>
        public static float ComputeHorizontalSymmetryError(Rect container, Rect child)
        {
            return Mathf.Abs(container.center.x - child.center.x);
        }

        /// <summary>
        /// Binds one-shot orientation classification to a root VisualElement using
        /// GeometryChangedEvent (zero Update polling, zero layout thrashing).
        /// </summary>
        public static void Bind(VisualElement root)
        {
            if (root == null) return;
            ApplyOrientation(root, Screen.width, Screen.height);
            root.RegisterCallback<GeometryChangedEvent>(ev =>
            {
                Rect r = ev.newRect;
                if (r.width > 1f && r.height > 1f)
                {
                    ApplyOrientation(root, r.width, r.height);
                }
            });
        }

        public static OrientationMode ApplyOrientation(VisualElement root, float width, float height)
        {
            OrientationMode mode = ClassifyOrientation(width, height);
            bool landscape = mode == OrientationMode.Landscape;
            root.EnableInClassList(CLASS_LANDSCAPE, landscape);
            root.EnableInClassList(CLASS_PORTRAIT, !landscape);
            return mode;
        }

        /// <summary>
        /// GPU-composited horizontal progress bar update using `scale` instead of `width`
        /// (zero Yoga layout recalculations during gameplay).
        /// </summary>
        public static void SetBarScaleX(VisualElement fill, float fraction01)
        {
            if (fill == null) return;
            float clamped = Mathf.Clamp(fraction01, 0.0001f, 1f);
            fill.style.scale = new Scale(new Vector3(clamped, 1f, 1f));
        }

        /// <summary>GPU-composited slide-and-fade state toggle (strictly `translate` + `opacity`).</summary>
        public static void SetSlideFade(VisualElement element, bool visible, float hiddenOffsetY = 20f)
        {
            if (element == null) return;
            element.style.opacity = visible ? 1f : 0f;
            element.style.translate = visible
                ? new Translate(0f, 0f, 0f)
                : new Translate(0f, hiddenOffsetY, 0f);
            element.pickingMode = visible ? PickingMode.Position : PickingMode.Ignore;
        }
    }
}
