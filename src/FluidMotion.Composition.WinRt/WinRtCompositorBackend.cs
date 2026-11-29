// Thin WinRT backend: realizes FluidMotion.Composition.ICompositorBackend
// with Microsoft.UI.Composition calls only. No lowering judgment lives here:
// spring/keyframe parameters arrive already in compositor terms from the
// pure-logic planner (Period = 1/omega0, S1 v2) and the mapping is never
// re-applied. All API shapes below are copied from in-repo precedents
// (CompSpring/CompBezier in MainPage, S1/S4/K1/K3 probes); the Windows
// build is the check, this file was not compiled on Linux (no WinRT SDK).
//
// Realization rules (evidence in parentheses):
// - Spring: FinalValue/InitialValue/InitialVelocity/Period/DampingRatio set
//   explicitly (CompSpring); DelayTime + DelayBehavior.SetInitialValueAfterDelay
//   when Delay > 0, with InitialValue holding the preset (S4 probe).
// - Keyframes: first key inserted without easing; later keys carry the
//   segment-ending easing (K1): bezier -> CubicBezierEasingFunction,
//   otherwise an explicit LinearEasingFunction, because a key without
//   easing evaluates by the warp g on the target OS, not linearly
//   (0042; lowering rule 0052). Key times are seconds; WinRT takes
//   normalized [0,1] progress, so time is divided by Duration.
// - Controller: Progress/PlaybackRate are set BEFORE StartAnimation and the
//   3-arg StartAnimation is used (K3-linear probe). Progress =
//   Elapsed/Duration forward, 1 - Elapsed/Duration reversed; PlaybackRate =
//   Rate forward, -Rate reversed. No controller when the animation starts
//   at rest with rate 1 (K1 pattern).
// - Delay + preset on keyframes: DelayTime/DelayBehavior as above, plus the
//   preset value is written to the property set before starting, so the
//   delay window holds the preset in both the forward and reversed cases
//   (SimulateKeyframes returns `before` while t < delay).
// - SetValue: vector sub-paths (Translation/Scale/Offset .X/.Y/.Z) go
//   through a read-modify-write of the Vector3 property, mirroring the
//   repo's InsertVector3/TryGetVector3 practice; anything else goes through
//   InsertScalar. The resolver failure is loud: no silent fallback.

using Microsoft.UI.Composition;
using System.Numerics;
using FluidMotion.Composition;

namespace FluidMotion.Composition.WinRt;

public sealed class WinRtCompositorBackend : ICompositorBackend
{
    private readonly Compositor _compositor;
    private readonly Func<ulong, Visual?> _resolve;

    public WinRtCompositorBackend(Compositor compositor, Func<ulong, Visual?> resolve)
    {
        _compositor = compositor;
        _resolve = resolve;
    }

    public void StartSpring(ulong target, string path, SpringAnimation spring)
    {
        Visual visual = Require(target);
        // Explicit type name does not resolve in this project (CS0246 on the
        // 0055 Windows build); every in-repo precedent uses var here.
        var a = _compositor.CreateSpringScalarAnimation();
        a.FinalValue = (float)spring.Target;
        a.InitialValue = (float)spring.From;
        a.InitialVelocity = (float)spring.FromVelocity;
        a.Period = TimeSpan.FromSeconds(spring.Period);
        a.DampingRatio = (float)spring.DampingRatio;
        if (spring.Delay > 0.0)
        {
            a.DelayTime = TimeSpan.FromSeconds(spring.Delay);
            a.DelayBehavior = AnimationDelayBehavior.SetInitialValueAfterDelay;
        }
        visual.StartAnimation(path, a);
    }

    public void StartKeyframes(ulong target, string path, KeyframeAnimation ka)
    {
        if (ka.Keys.Count == 0)
            throw new ArgumentException("KeyframeAnimation has no keys.", nameof(ka));
        Visual visual = Require(target);
        ScalarKeyFrameAnimation k = _compositor.CreateScalarKeyFrameAnimation();
        k.Duration = TimeSpan.FromSeconds(ka.Duration);
        for (int i = 0; i < ka.Keys.Count; ++i)
        {
            KeyframeSpec key = ka.Keys[i];
            float progress = ka.Duration > 0.0 ? (float)(key.Time / ka.Duration) : (key.Time == 0.0 ? 0f : 1f);
            float value = (float)key.Value;
            if (i == 0)
            {
                k.InsertKeyFrame(progress, value);
            }
            else if (key.Bezier)
            {
                k.InsertKeyFrame(progress, value, _compositor.CreateCubicBezierEasingFunction(
                    new Vector2((float)key.X1, (float)key.Y1),
                    new Vector2((float)key.X2, (float)key.Y2)));
            }
            else
            {
                // 0052: a linear segment must carry an explicit linear easing.
                k.InsertKeyFrame(progress, value, _compositor.CreateLinearEasingFunction());
            }
        }
        if (ka.Delay > 0.0)
        {
            k.DelayTime = TimeSpan.FromSeconds(ka.Delay);
            k.DelayBehavior = AnimationDelayBehavior.SetInitialValueAfterDelay;
        }
        if (ka.PresetValue is double preset)
            SetVisualValue(visual, path, preset);
        bool needsController = ka.Elapsed != 0.0 || ka.Rate != 1.0 || ka.Reversed;
        if (!needsController)
        {
            visual.StartAnimation(path, k);
            return;
        }
        AnimationController ctrl = _compositor.CreateAnimationController();
        double progress0 = ka.Duration > 0.0 ? ka.Elapsed / ka.Duration : 0.0;
        ctrl.Progress = (float)Math.Clamp(ka.Reversed ? 1.0 - progress0 : progress0, 0.0, 1.0);
        ctrl.PlaybackRate = (float)(ka.Reversed ? -ka.Rate : ka.Rate);
        visual.StartAnimation(path, k, ctrl);
    }

    public void Stop(ulong target, string path)
    {
        // K5: StopAnimation leaves the property at its current animated value.
        Require(target).StopAnimation(path);
    }

    public void SetValue(ulong target, string key, double value)
    {
        SetVisualValue(Require(target), key, value);
    }

    private Visual Require(ulong target) =>
        _resolve(target) ?? throw new InvalidOperationException($"No visual for target {target}.");

    private static void SetVisualValue(Visual visual, string path, double value)
    {
        int dot = path.IndexOf('.');
        if (dot > 0)
        {
            string root = path.Substring(0, dot);
            string component = path.Substring(dot + 1);
            if ((root == "Translation" || root == "Scale" || root == "Offset") &&
                (component == "X" || component == "Y" || component == "Z"))
            {
                // Read-modify-write: the property set holds the last inserted
                // static seed, which for these roots is always (x, 0, 0) here.
                Vector3 current = visual.Properties.TryGetVector3(root, out Vector3 v) == CompositionGetValueStatus.Succeeded
                    ? v : Vector3.Zero;
                if (component == "X") current.X = (float)value;
                else if (component == "Y") current.Y = (float)value;
                else current.Z = (float)value;
                visual.Properties.InsertVector3(root, current);
                return;
            }
        }
        visual.Properties.InsertScalar(path, (float)value);
    }
}
