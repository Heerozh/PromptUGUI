using UnityEngine;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// What a carousel decides for one card's look this frame, beyond its position and scale
    /// (spec 2026-12-13-carousel-tilt §6, §7): how far it turns, from how far it is seen, how bright it is,
    /// and the grid its graphics are cut on.
    /// </summary>
    internal struct CardTiltState
    {
        /// <summary>Degrees in card space: positive brings the card's +x edge toward the viewer.</summary>
        public float Angle;

        /// <summary>Eye distance in card-local units (&gt; 0).</summary>
        public float Distance;

        /// <summary>Brightness: the rgb multiplier of every vertex colour (1 = untouched).</summary>
        public float Dim;

        /// <summary>The subdivision grid laid over the card rect (1×1 = none).</summary>
        public int Cols;

        public int Rows;

        public static CardTiltState Identity => new CardTiltState { Distance = 1f, Dim = 1f, Cols = 1, Rows = 1 };

        /// <summary>Flat and at full brightness: nothing to draw differently.</summary>
        public bool IsIdentity => !IsTilted && Dim >= 0.9999f;

        public bool IsTilted => Mathf.Abs(Angle) >= 1e-3f;

        /// <summary>
        /// Whether a mesh built for <paramref name="o"/> is also right for this state: a flat card's mesh depends on its
        /// brightness alone — not on the eye distance or the grid it would be cut on.
        /// </summary>
        public bool DrawsSame(in CardTiltState o)
        {
            if (IsTilted != o.IsTilted) return false;
            return IsTilted ? Same(o) : Mathf.Abs(Dim - o.Dim) < 1e-4f;
        }

        public bool Same(in CardTiltState o)
            => Mathf.Abs(Angle - o.Angle) < 1e-4f
               && Mathf.Abs(Distance - o.Distance) < 1e-3f
               && Mathf.Abs(Dim - o.Dim) < 1e-4f
               && Cols == o.Cols && Rows == o.Rows;
    }
}
