// Pure-logic port of code/composition.h: capability probe, lowering planner,
// and CompositionDispatcher. The C++ file is frozen; this C# mirror is the
// reference the WinRT backend (a later step) lowers against. Transliterated
// line by line; behavior must match the C++ oracle exactly (DiffTest).
//
// Deliberate deviations from C++ value semantics, behavior-preserving for
// every ported use:
// - Capabilities and SpringMapping are classes (C++: structs). The planner
//   only reads them; the tests mutate them through SetCaps/MutableCaps.
// - SampleMap is a SortedDictionary (C++: std::map, ordered iteration).

namespace FluidMotion.Composition;

// ----------------------------------------------------------- capabilities ----

public sealed class Capabilities
{
    public bool SpringNaturalMotion { get; set; } = true; // NaturalMotion spring animations exist on this OS
    public bool CubicBezier { get; set; } = true; // CubicBezierEasingFunction usable
    public bool BezierOvershoot { get; set; } = true; // y control points outside [0,1] honored (K2)
    public ulong MaxKeyframes { get; set; } = 512;
}

public sealed class CompositorProperty
{
    public CompositorProperty(IReadOnlyList<string> paths)
    {
        Paths = paths;
    }

    public IReadOnlyList<string> Paths { get; } // e.g. ["Scale.X", "Scale.Y"] for scalar "scale"
}

public interface ICapabilityProbe
{
    Capabilities Caps();
    CompositorProperty? Map(string property);
}

// Default table + settable capabilities. Units by convention: rotation in degrees.
// Module 7 supplies a real probe (API presence checks via ApiInformation: unverified).
// NOTE: this mirror keeps the C++ defaults. The backend design supplies
// exercise-based values at runtime instead of replacing this table.
public sealed class StaticCapabilityProbe : ICapabilityProbe
{
    private Capabilities _caps = new();
    private readonly Dictionary<string, CompositorProperty> _table = new()
    {
        ["opacity"] = new CompositorProperty(new[] { "Opacity" }),
        ["offsetX"] = new CompositorProperty(new[] { "Offset.X" }),
        ["offsetY"] = new CompositorProperty(new[] { "Offset.Y" }),
        ["scale"] = new CompositorProperty(new[] { "Scale.X", "Scale.Y" }),
        ["scaleX"] = new CompositorProperty(new[] { "Scale.X" }),
        ["scaleY"] = new CompositorProperty(new[] { "Scale.Y" }),
        ["rotation"] = new CompositorProperty(new[] { "RotationAngleInDegrees" }),
    };

    public Capabilities Caps() => _caps;

    public CompositorProperty? Map(string p) =>
        _table.TryGetValue(p, out var v) ? v : null;

    public void SetCaps(Capabilities c) => _caps = c;
    public Capabilities MutableCaps() => _caps;

    public void Add(string property, IReadOnlyList<string> paths) =>
        _table[property] = new CompositorProperty(paths);

    public void Remove(string property) => _table.Remove(property);
}

// Mapping from our spring parameters to the compositor's (S1 v2, S2).
// SINGLE place where the convention lives (ruling A1, 2026-10-20):
//   Period       = response / (2*pi)   -- compositor uses omega0 = 1/Period.
//   DampingRatio = zeta                 -- S2, unchanged.
// response <= 0 is rejected: the planner gates on the AUTHORING response before
// spring.h clamps it (-> AppThread fallback); MapSpringToCompositor asserts it.
public sealed class SpringMapping
{
    public double PeriodScale { get; set; } = CompositionMath.KPeriodPerResponse; // compositorPeriod = response * periodScale
    public double DampingScale { get; set; } = 1.0; // compositorDampingRatio = damping * dampingScale

    public SpringParams ToCompositor(SpringParams p) =>
        CompositionMath.MapSpringToCompositor(p, PeriodScale, DampingScale);
}

public static class CompositionMath
{
    public const double KTwoPi = 6.283185307179586476925286766559;
    public const double KPeriodPerResponse = 1.0 / KTwoPi; // S1 v2

    // Knobs kept for hardware re-calibration (e.g. if #41b finds s off 1/(2*pi) by >1%):
    // change ONLY these factors; everything else goes through MapSpringToCompositor.
    public static SpringParams MapSpringToCompositor(SpringParams p, double periodScale = KPeriodPerResponse, double dampingScale = 1.0)
    {
        if (!(p.Response > 0.0)) throw new ArgumentException("spring response must be > 0 (gate before mapping)");
        return new SpringParams(p.Response * periodScale, p.Damping * dampingScale); // {Period, DampingRatio}
    }

    // Easing shapes the segment ENDING at this keyframe (K1) -- see EvaluateKeyframes.
    public static double EvaluateKeyframes(IReadOnlyList<KeyframeSpec> k, double t)
    {
        if (k.Count == 0) return 0.0;
        if (!(t > k[0].Time)) return k[0].Value;
        if (t >= k[^1].Time) return k[^1].Value;
        int i = 0;
        while (i < k.Count && !(t < k[i].Time)) ++i; // first key with time > t
        KeyframeSpec b = k[i];
        KeyframeSpec a = k[i - 1];
        double frac = (t - a.Time) / (b.Time - a.Time);
        double e = b.Bezier ? new CubicBezier(b.X1, b.Y1, b.X2, b.Y2).Ease(frac) : frac;
        return a.Value + (b.Value - a.Value) * e;
    }

    // Value `t` real seconds after Start; `before` is the value held until the delay ends.
    public static double SimulateKeyframes(KeyframeAnimation a, double t, double before)
    {
        if (t < a.Delay) return before;
        double adv = a.Elapsed + a.Rate * (t - a.Delay);
        double pos = a.Reversed ? Math.Max(a.Duration - adv, 0.0) : Math.Min(adv, a.Duration);
        return EvaluateKeyframes(a.Keys, pos);
    }

    public static double SimulateSpring(SpringAnimation a, double t, double before)
    {
        if (t < a.Delay) return before;
        // Compositor semantics (S1 v2): omega0 = 1/Period -> spring.h response = 2*pi*Period.
        return new Spring(new SpringParams(a.Period * KTwoPi, a.DampingRatio), a.From, a.Target, a.FromVelocity).At(t - a.Delay).Value;
    }
}

// ------------------------------------------------------------------ plans ----

public enum PlanKind { CompositorKeyframes, CompositorSpring, Hold, AppThread }

public static class PlanKindNames
{
    public static string ToString(PlanKind k) => k switch
    {
        PlanKind.CompositorKeyframes => "compositor-keyframes",
        PlanKind.CompositorSpring => "compositor-spring",
        PlanKind.Hold => "hold",
        PlanKind.AppThread => "app-thread",
        _ => "?",
    };
}

// Easing shapes the segment ENDING at this keyframe (K1).
public sealed class KeyframeSpec
{
    public double Time;
    public double Value; // seconds within the animation, [0, duration]
    public bool Bezier;
    public double X1, Y1, X2 = 1, Y2 = 1; // used when Bezier
}

public sealed class KeyframeAnimation
{
    public List<KeyframeSpec> Keys { get; } = new(); // first key at time 0
    public double Duration, Delay, Elapsed, Rate = 1;
    public bool Reversed;
    public double? PresetValue; // set immediately when delay > 0
}

public sealed class SpringAnimation
{
    // already in COMPOSITOR terms
    public double Period = 0.35 / CompositionMath.KTwoPi, DampingRatio = 0.8; // Period (= 1/omega0, seconds), ratio
    public double From, FromVelocity, Target; // velocity per real second
    public double Delay;
    public double? PresetValue;
}

public sealed class PropertyPlan
{
    public string Property = "";
    public List<string> Paths = new(); // compositor paths; empty if unmapped
    public PlanKind Kind = PlanKind.AppThread;
    public KeyframeAnimation Keyframes = new(); // CompositorKeyframes
    public SpringAnimation Spring = new(); // CompositorSpring
    public double HoldValue; // Hold
    public double FinalValue; // value when the animation completes
    public string Reason = ""; // why AppThread (empty otherwise)
}

public sealed class LoweringPlan
{
    public ulong Id;
    public ulong Target;
    public double ClockTime;
    public List<PropertyPlan> Props = new();

    public PropertyPlan? Find(string property)
    {
        foreach (var p in Props)
            if (p.Property == property) return p;
        return null;
    }

    public int Count(PlanKind k)
    {
        int n = 0;
        foreach (var p in Props) n += p.Kind == k ? 1 : 0;
        return n;
    }

    public bool FullyOffloaded() => Count(PlanKind.AppThread) == 0;

    public override string ToString()
    {
        var s = "";
        foreach (var p in Props)
        {
            s += p.Property + ": " + PlanKindNames.ToString(p.Kind);
            if (p.Reason.Length != 0) s += " (" + p.Reason + ")";
            s += "\n";
        }
        return s;
    }
}

// ---------------------------------------------------------------- backend ----

// Everything a backend needs to (re)lower a controller to compositor animations.
// Submitted at every discontinuity: play, pause, seek, reverse, rate/loop change,
// retarget, ownership change, reduced-motion snap.
public sealed class SpringOverrideInfo
{
    public string Property = "";
    public SpringParams Params;
    public double From, FromVelocity, Target;
    public double StartClock; // clock time at which the spring started
}

public sealed class ControllerSnapshot
{
    public ulong Id;
    public ulong Target;
    public Timeline? Timeline; // the variant in use (full or reduced)
    public double Position; // timeline seconds at ClockTime
    public double Rate = 1;
    public bool Reversed, Playing;
    public int Loops = 1; // < 0: infinite
    public double ClockTime;
    public List<SpringOverrideInfo> Overrides = new();
    public List<string> OwnedProperties = new(); // only these may be applied for this controller
}

// The only thing module 7 has to implement against Windows.UI.Composition.
// Start* REPLACES any animation already running on (target, path).
public interface ICompositorBackend
{
    void StartKeyframes(ulong target, string path, KeyframeAnimation animation);
    void StartSpring(ulong target, string path, SpringAnimation animation);
    void Stop(ulong target, string path); // keeps current value (K5)
    // `key` is a compositor path when the property is mapped, else the property name.
    void SetValue(ulong target, string key, double value);
}

public enum EndReason { Completed, Cancelled, Superseded }

public interface IDispatcher
{
    // New or changed motion description (lowering opportunity).
    void Submit(ControllerSnapshot snapshot);
    // Release anything lowered for this controller (finished, cancelled, superseded).
    void Withdraw(ulong id, EndReason reason);
    // App-thread values, once per Tick, for the properties each controller owns.
    // A backend that lowered a property to the compositor may ignore it here.
    void Apply(ulong target, SampleMap values);
}

// ---------------------------------------------------------------- planner ----

public sealed class CompositionLoweringPlanner
{
    private readonly ICapabilityProbe _probe;
    private readonly SpringMapping _mapping;

    public CompositionLoweringPlanner(ICapabilityProbe probe, SpringMapping? mapping = null)
    {
        _probe = probe;
        _mapping = mapping ?? new SpringMapping();
    }

    public LoweringPlan Plan(ControllerSnapshot s)
    {
        var plan = new LoweringPlan();
        plan.Id = s.Id; plan.Target = s.Target; plan.ClockTime = s.ClockTime;
        Capabilities caps = _probe.Caps();
        var owned = new HashSet<string>(s.OwnedProperties);
        var handled = new HashSet<string>();
        foreach (var o in s.Overrides)
        {
            // overrides mask the graph
            if (!owned.Contains(o.Property)) continue;
            handled.Add(o.Property);
            plan.Props.Add(PlanOverride(o, s, caps));
        }
        if (s.Timeline is not null)
        {
            SampleMap pose = s.Timeline.Evaluate(s.Position);
            var byProp = new Dictionary<string, List<PlacedTrack>>();
            foreach (var pt in s.Timeline.Tracks)
            {
                string prop = pt.Track!.Property;
                if (!byProp.TryGetValue(prop, out var list)) { list = new List<PlacedTrack>(); byProp[prop] = list; }
                list.Add(pt);
            }
            foreach (var kv in pose)
            {
                if (!owned.Contains(kv.Key) || handled.Contains(kv.Key)) continue;
                byProp.TryGetValue(kv.Key, out var tracks);
                plan.Props.Add(PlanGraph(kv.Key, kv.Value.Value, tracks ?? new List<PlacedTrack>(), s, caps));
            }
        }
        return plan;
    }

    private static PropertyPlan Fallback(PropertyPlan pp, string why)
    {
        pp.Kind = PlanKind.AppThread; pp.Reason = why; return pp;
    }

    // Gates on the MAPPED (compositor-side) values. Order: authoring response > 0 is
    // checked BEFORE mapping (spring.h clamps response to 1e-4, which would hide 0/neg);
    // after mapping we re-check Period > 0 (defends against a bad periodScale knob) and
    // apply the v1 zeta>1 gate to the DampingRatio actually sent to the compositor.
    private static string? MappedSpringGate(SpringParams c)
    {
        if (!(c.Response > 0.0)) return "spring Period/response must be > 0 (mapped Period)";
        // v1 product gate: overdamped (zeta>1) stays on AppThread / spring.h (S2: API accepts zeta>1; we still do not lower).
        if (c.Damping > 1.0) return "overdamped spring (zeta>1) not lowered in v1";
        return null;
    }

    private static PropertyPlan HoldAt(PropertyPlan pp, double v)
    {
        pp.Kind = PlanKind.Hold; pp.HoldValue = v; pp.FinalValue = v; return pp;
    }

    private PropertyPlan PlanOverride(SpringOverrideInfo o, ControllerSnapshot s, Capabilities caps)
    {
        var pp = new PropertyPlan();
        pp.Property = o.Property;
        var m = _probe.Map(o.Property);
        if (m is null) return Fallback(pp, "property '" + o.Property + "' has no compositor mapping");
        pp.Paths = new List<string>(m.Paths);
        // v1 product gate (#26): check authoring response before spring.h clamps to 1e-4; API throws on Period=0.
        if (!(o.Params.Response > 0.0)) return Fallback(pp, "spring Period/response must be > 0");
        var sp = new Spring(o.Params, o.From, o.Target, o.FromVelocity);
        double elapsed = Math.Max(0.0, s.ClockTime - o.StartClock);
        if (elapsed >= TimelineMath.SpringSettleTime(sp, o.From, o.Target)) return HoldAt(pp, o.Target);
        if (!caps.SpringNaturalMotion) return Fallback(pp, "NaturalMotion spring animation unavailable");
        SpringState st = sp.At(elapsed); // restart from the current state
        SpringParams c = _mapping.ToCompositor(sp.Params); // S1 v2: {Period = r/(2*pi), zeta}
        string? why = MappedSpringGate(c);
        if (why is not null) return Fallback(pp, why);
        pp.Kind = PlanKind.CompositorSpring;
        pp.Spring.Period = c.Response; pp.Spring.DampingRatio = c.Damping;
        pp.Spring.From = st.Value; pp.Spring.FromVelocity = st.Velocity; pp.Spring.Target = o.Target;
        pp.FinalValue = o.Target;
        return pp;
    }

    private PropertyPlan PlanGraph(string p, double pose, IReadOnlyList<PlacedTrack> tracks,
                                   ControllerSnapshot s, Capabilities caps)
    {
        var pp = new PropertyPlan();
        pp.Property = p;
        var m = _probe.Map(p);
        if (m is null) return Fallback(pp, "property '" + p + "' has no compositor mapping");
        pp.Paths = new List<string>(m.Paths);
        if (!s.Playing) return HoldAt(pp, pose); // paused or seeked pose
        if (s.Loops != 1) return Fallback(pp, "looping timelines are not lowered (v1)");
        if (tracks.Count != 1)
            return Fallback(pp, tracks.Count + " tracks drive '" + p +
                                "'; the overwrite/backfill conflict rule is not lowered (v1)");
        Track tr = tracks[0].Track!;
        double start = tracks[0].Start, d = tr.Duration, pos = s.Position, rate = s.Rate;
        bool done = s.Reversed ? pos <= start : pos >= start + d;
        if (done || tr.Segments.Count == 0) return HoldAt(pp, pose);

        bool hasSpring = false, hasZero = false, anyBezier = false, overshoot = false;
        foreach (var sg in tr.Segments)
        {
            if (!(sg.Duration > 0.0)) hasZero = true;
            if (sg.Curve.CurveKind == Curve.Kind.Spring) hasSpring = true;
            if (sg.Curve.CurveKind == Curve.Kind.Bezier && !sg.Curve.BezierCurve.IsLinear)
            {
                anyBezier = true;
                CubicBezier b = sg.Curve.BezierCurve;
                if (b.Y1 < 0 || b.Y1 > 1 || b.Y2 < 0 || b.Y2 > 1) overshoot = true;
            }
        }
        if (hasZero) return Fallback(pp, "instant-jump segment (duration 0) is not representable as keyframes");

        if (hasSpring)
        {
            if (tr.Segments.Count != 1) return Fallback(pp, "mixed spring and keyframe segments are not lowered (v1)");
            if (!caps.SpringNaturalMotion) return Fallback(pp, "NaturalMotion spring animation unavailable");
            if (s.Reversed) return Fallback(pp, "spring segments cannot be played in reverse");
            var sg = tr.Segments[0];
            // v1 product gate (#26): authoring response > 0 (spring.h would clamp; API rejects Period=0).
            if (!(sg.Curve.Spring.Response > 0.0) || !(rate > 0.0))
                return Fallback(pp, "spring Period/response must be > 0");
            var sp = new Spring(sg.Curve.Spring, sg.From, sg.To, sg.EntryVelocity);
            SpringParams c = _mapping.ToCompositor(sp.Params); // S1 v2: {Period = r/(2*pi), zeta}
            string? why = MappedSpringGate(c);
            if (why is not null) return Fallback(pp, why);
            pp.Kind = PlanKind.CompositorSpring;
            pp.Spring.Target = sg.To;
            pp.Spring.Period = c.Response / rate; // rate folded into the spring
            pp.Spring.DampingRatio = c.Damping;
            double local = pos - start;
            if (local <= 0.0)
            {
                pp.Spring.Delay = (start - pos) / rate;
                pp.Spring.From = sg.From; pp.Spring.FromVelocity = sg.EntryVelocity * rate;
                pp.Spring.PresetValue = sg.From;
            }
            else
            {
                SpringState st = sp.At(local);
                pp.Spring.From = st.Value; pp.Spring.FromVelocity = st.Velocity * rate;
            }
            pp.FinalValue = sg.To;
            return pp;
        }

        if (anyBezier && !caps.CubicBezier) return Fallback(pp, "cubic-bezier easing unavailable");
        if (overshoot && !caps.BezierOvershoot)
            return Fallback(pp, "bezier overshoot (y outside [0,1]) disabled by Capabilities");
        if (tr.Segments.Count + 1 > (long)caps.MaxKeyframes) return Fallback(pp, "too many keyframes");

        var ka = new KeyframeAnimation();
        ka.Keys.Add(new KeyframeSpec { Time = 0.0, Value = tr.InitialValue, Bezier = false, X1 = 0, Y1 = 0, X2 = 1, Y2 = 1 });
        foreach (var sg in tr.Segments)
        {
            var k = new KeyframeSpec();
            k.Time = sg.Start + sg.Duration; k.Value = sg.To;
            if (sg.Curve.CurveKind == Curve.Kind.Bezier && !sg.Curve.BezierCurve.IsLinear)
            {
                CubicBezier b = sg.Curve.BezierCurve;
                k.Bezier = true; k.X1 = b.X1; k.Y1 = b.Y1; k.X2 = b.X2; k.Y2 = b.Y2;
            }
            ka.Keys.Add(k);
        }
        ka.Duration = d; ka.Rate = rate; ka.Reversed = s.Reversed;
        if (!s.Reversed)
        {
            if (pos >= start) ka.Elapsed = pos - start;
            else { ka.Delay = (start - pos) / rate; ka.PresetValue = tr.InitialValue; }
        }
        else
        {
            if (pos < start + d) ka.Elapsed = d - (pos - start);
            else { ka.Delay = (pos - (start + d)) / rate; ka.PresetValue = tr.FinalValue; }
        }
        pp.Kind = PlanKind.CompositorKeyframes;
        pp.Keyframes = ka;
        pp.FinalValue = s.Reversed ? tr.InitialValue : tr.FinalValue;
        return pp;
    }
}

// ------------------------------------------------------------- dispatcher ----

public sealed class CompositionDispatcher : IDispatcher
{
    private readonly CompositionLoweringPlanner _planner;
    private readonly ICompositorBackend _backend;
    private readonly Dictionary<ulong, State> _states = new();
    private readonly Dictionary<(ulong, string), ulong> _live = new(); // running compositor animations by (target, path)
    private readonly Dictionary<(ulong, string), AppEntry> _app = new(); // app-thread properties by (target, property)

    private sealed class State
    {
        public LoweringPlan Plan = new();
        public HashSet<string> LivePaths = new();
        public HashSet<string> AppProps = new();
        public ulong Target;
    }

    private sealed class AppEntry
    {
        public ulong Id;
        public List<string> Keys = new();
    }

    public CompositionDispatcher(ICapabilityProbe probe, ICompositorBackend backend, SpringMapping? mapping = null)
    {
        _planner = new CompositionLoweringPlanner(probe, mapping);
        _backend = backend;
    }

    // Replace this controller's plan: (re)start what is lowered, stop what no longer is.
    public void Submit(ControllerSnapshot snap)
    {
        if (!_states.TryGetValue(snap.Id, out var st))
        {
            st = new State();
            _states[snap.Id] = st;
        }
        LoweringPlan plan = _planner.Plan(snap);
        ulong t = plan.Target;
        var newLive = new HashSet<string>();
        var newApp = new HashSet<string>();
        foreach (var pp in plan.Props)
        {
            switch (pp.Kind)
            {
                case PlanKind.CompositorKeyframes:
                    foreach (var path in pp.Paths)
                    {
                        _backend.StartKeyframes(t, path, pp.Keyframes);
                        _live[(t, path)] = snap.Id; newLive.Add(path);
                    }
                    break;
                case PlanKind.CompositorSpring:
                    foreach (var path in pp.Paths)
                    {
                        _backend.StartSpring(t, path, pp.Spring);
                        _live[(t, path)] = snap.Id; newLive.Add(path);
                    }
                    break;
                case PlanKind.Hold:
                    foreach (var path in pp.Paths) { StopIfOwned(t, path, snap.Id); _backend.SetValue(t, path, pp.HoldValue); }
                    break;
                case PlanKind.AppThread:
                    foreach (var path in pp.Paths) StopIfOwned(t, path, snap.Id);
                    _app[(t, pp.Property)] = new AppEntry { Id = snap.Id, Keys = pp.Paths.Count == 0 ? new List<string> { pp.Property } : new List<string>(pp.Paths) };
                    newApp.Add(pp.Property);
                    break;
            }
        }
        foreach (var path in st.LivePaths) if (!newLive.Contains(path)) StopIfOwned(t, path, snap.Id);
        foreach (var prop in st.AppProps) if (!newApp.Contains(prop)) EraseAppIfOwned(t, prop, snap.Id);
        st.LivePaths = newLive; st.AppProps = newApp;
        st.Target = t; st.Plan = plan;
    }

    // Completed: the controller finished what it was doing, so end exactly on the
    // final value. Cancelled/Superseded: just stop (the value stays where the
    // compositor has it, K5).
    public void Withdraw(ulong id, EndReason reason)
    {
        if (!_states.TryGetValue(id, out var st)) return;
        var finals = new Dictionary<string, double>();
        foreach (var pp in st.Plan.Props)
            if (pp.Kind == PlanKind.CompositorKeyframes || pp.Kind == PlanKind.CompositorSpring)
                foreach (var path in pp.Paths) finals[path] = pp.FinalValue;
        foreach (var path in st.LivePaths)
        {
            if (!StopIfOwned(st.Target, path, id)) continue;
            if (reason == EndReason.Completed) _backend.SetValue(st.Target, path, finals.TryGetValue(path, out var v) ? v : 0.0);
        }
        foreach (var prop in st.AppProps) EraseAppIfOwned(st.Target, prop, id);
        _states.Remove(id);
    }

    // App-thread values: only for properties some plan left on the app thread.
    // Compositor-driven and held properties are ignored (the compositor owns them).
    public void Apply(ulong target, SampleMap values)
    {
        foreach (var kv in values)
        {
            if (!_app.TryGetValue((target, kv.Key), out var entry)) continue;
            foreach (var key in entry.Keys) _backend.SetValue(target, key, kv.Value.Value);
        }
    }

    public LoweringPlan? PlanFor(ulong id) =>
        _states.TryGetValue(id, out var st) ? st.Plan : null;

    public int LiveAnimationCount() => _live.Count;

    private bool StopIfOwned(ulong t, string path, ulong id)
    {
        if (!_live.TryGetValue((t, path), out var owner) || owner != id) return false;
        _backend.Stop(t, path);
        _live.Remove((t, path));
        return true;
    }

    private void EraseAppIfOwned(ulong t, string prop, ulong id)
    {
        if (_app.TryGetValue((t, prop), out var entry) && entry.Id == id) _app.Remove((t, prop));
    }
}
