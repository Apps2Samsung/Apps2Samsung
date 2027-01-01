using System;
using Avalonia.Animation.Easings;

namespace Apps2Samsung.Views.Controls
{
    /// <summary>
    /// A sine ease in and out that moves in <see cref="Steps"/> jumps instead of every frame, for
    /// the endless pulses (the busy LED, the loading skeleton). A property that changes every frame
    /// makes the whole window render and present at the display rate for as long as it runs, which
    /// on Windows cost about 15 % of the graphics card for one 10 px dot (#1228). Between two jumps
    /// the value stays the same, so no frame is drawn.
    /// </summary>
    public sealed class SteppedSineEasing : Easing
    {
        /// <summary>The number of jumps over one run of the animation, first key frame to last.</summary>
        public int Steps { get; set; } = 12;

        public override double Ease(double progress)
        {
            var eased = -(Math.Cos(Math.PI * progress) - 1) / 2;
            var steps = Math.Max(1, Steps);
            return Math.Round(eased * steps) / steps;
        }
    }
}
