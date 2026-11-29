// Pure-logic port of the track/node/timeline model from code/timeline.h
// (clocks, Player, ETW and threading omitted: not needed for lowering).
// Transliterated line by line; SampleMap stays ordered (SortedDictionary)
// because the planner iterates it in property order.

namespace FluidMotion.Composition;

public readonly struct Sample
{
    public Sample(double value, double velocity)
    {
        Value = value;
        Velocity = velocity;
    }

    public double Value { get; }
    public double Velocity { get; } // d(value)/d(time) in the units of the time it was evaluated in
}

// Ordered: deterministic iteration (std::map in C++).
public sealed class SampleMap : SortedDictionary<string, Sample>
{
}

public static class TimelineMath
{
    public const double SpringPosEps = 0.1;
    public const double SpringVelEps = 0.5;

    public static double SpringPosEpsFor(double span) =>
        Math.Clamp(0.001 * Math.Abs(span), 1e-4, SpringPosEps);

    public static double SpringVelEpsFor(double span) =>
        Math.Clamp(0.005 * Math.Abs(span), 1e-3, SpringVelEps);

    // Settle time of a spring that moves from `from` to `target` (O(1) analytic bound).
    public static double SpringSettleTime(Spring s, double from, double target)
    {
        double span = Math.Abs(from - target);
        return s.SettleTime(SpringPosEpsFor(span), SpringVelEpsFor(span));
    }
}

// Scalar keyframe track for ONE property. Before t=0 it holds the initial
// value; after its end it holds the final value with zero velocity.
public sealed class Track
{
    public sealed class Segment
    {
        public double Start;
        public double Duration;
        public double From;
        public double To;
        public double EntryVelocity;
        public Curve Curve = Curve.Linear();
    }

    private readonly string _property;
    private readonly double _initial;
    private double _last;
    private double _end;
    private readonly List<Segment> _segs = new();

    public Track(string property, double from)
    {
        _property = property;
        _initial = from;
        _last = from;
    }

    // Linear/Bezier segment of fixed duration. A zero duration is an instant jump.
    // A Spring curve here is redirected to SpringTo (duration is derived).
    public Track To(double value, double duration, Curve? curve = null)
    {
        curve ??= Curve.Linear();
        if (curve.CurveKind == Curve.Kind.Spring) return SpringTo(value, curve.Spring);
        if (!(duration > 0.0)) duration = 0.0;
        Push(duration, value, 0.0, curve);
        return this;
    }

    // Spring segment. Duration = analytic settle time for this span (see
    // SpringSettleTime). With inheritVelocity the spring starts with the previous
    // segment's exit velocity. At the end the value snaps to `value` (error below
    // SpringPosEps(span) by construction).
    public Track SpringTo(double value, SpringParams p, bool inheritVelocity = false)
    {
        double v0 = inheritVelocity ? EndVelocity() : 0.0;
        var s = new Spring(p, _last, value, v0);
        Push(TimelineMath.SpringSettleTime(s, _last, value), value, v0, Curve.FromSpring(p));
        return this;
    }

    public Track Hold(double duration) => To(_last, duration);

    public string Property => _property;
    public double Duration => _end;
    public double InitialValue => _initial;
    public double FinalValue => _last;
    public IReadOnlyList<Segment> Segments => _segs;

    // Pure. t is local time in seconds.
    public Sample Eval(double t)
    {
        if (!(t >= 0.0)) return new Sample(_initial, 0.0); // negative or NaN
        foreach (var s in _segs)
        {
            if (t < s.Start + s.Duration) return EvalSegment(s, t - s.Start);
        }
        return new Sample(_last, 0.0);
    }

    public double EndVelocity() =>
        _segs.Count == 0 ? 0.0 : EvalSegment(_segs[^1], _segs[^1].Duration).Velocity;

    private void Push(double duration, double to, double entryV, Curve c)
    {
        _segs.Add(new Segment { Start = _end, Duration = duration, From = _last, To = to, EntryVelocity = entryV, Curve = c });
        _end += duration;
        _last = to;
    }

    private static Sample EvalSegment(Segment s, double local)
    {
        if (!(s.Duration > 0.0)) return new Sample(s.To, 0.0);
        double span = s.To - s.From;
        switch (s.Curve.CurveKind)
        {
            case Curve.Kind.Linear:
                return new Sample(s.From + span * (local / s.Duration), span / s.Duration);
            case Curve.Kind.Bezier:
                {
                    double x = local / s.Duration;
                    return new Sample(s.From + span * s.Curve.BezierCurve.Ease(x),
                                      span * s.Curve.BezierCurve.Slope(x) / s.Duration);
                }
            case Curve.Kind.Spring:
                {
                    SpringState st = new Spring(s.Curve.Spring, s.From, s.To, s.EntryVelocity).At(local);
                    return new Sample(st.Value, st.Velocity);
                }
        }
        return new Sample(s.To, 0.0);
    }
}

public sealed class MarkerEvent
{
    public string Name = "";
    public double Time;
}

public sealed class PlacedTrack
{
    public double Start;
    public Track? Track; // valid while the Timeline lives
}

// Immutable composition node. Evaluate() is pure.
//
// Conflict rule when several tracks drive one property (also what a compositor
// lowering must reproduce): a child that has started (t >= its start) overwrites
// earlier children and then holds its end value; a child that has NOT started
// only supplies its initial value if no earlier child has set the property.
public abstract class Node
{
    public abstract double Duration { get; }
    public abstract void Evaluate(double t, SampleMap output);
    public virtual void CollectMarkers(double offset, List<MarkerEvent> output)
    {
    }

    public virtual void CollectTracks(double offset, List<PlacedTrack> output)
    {
    }
}

public sealed class TrackNode : Node
{
    private readonly Track _track;

    public TrackNode(Track track)
    {
        _track = track;
    }

    public override double Duration => _track.Duration;

    public override void Evaluate(double t, SampleMap output) =>
        output[_track.Property] = _track.Eval(t);

    public override void CollectTracks(double offset, List<PlacedTrack> output) =>
        output.Add(new PlacedTrack { Start = offset, Track = _track });
}

public sealed class DelayNode : Node
{
    private readonly double _d;

    public DelayNode(double d)
    {
        _d = d > 0.0 ? d : 0.0;
    }

    public override double Duration => _d;
    public override void Evaluate(double t, SampleMap output)
    {
    }
}

public sealed class MarkerNode : Node
{
    // zero duration; fires at its position
    private readonly string _name;

    public MarkerNode(string name)
    {
        _name = name;
    }

    public override double Duration => 0.0;
    public override void Evaluate(double t, SampleMap output)
    {
    }

    public override void CollectMarkers(double offset, List<MarkerEvent> output) =>
        output.Add(new MarkerEvent { Name = _name, Time = offset });
}

public sealed class GroupNode : Node
{
    public enum Kind { Sequence, Parallel, Stagger }

    private readonly List<Node> _children = new();
    private readonly List<double> _starts = new();
    private readonly List<double> _durs = new();
    private double _duration;

    public GroupNode(Kind kind, IReadOnlyList<Node?> children, double stagger = 0.0)
    {
        double cursor = 0.0;
        foreach (var c in children)
        {
            if (c is null) continue;
            double start = kind == Kind.Sequence ? cursor
                : kind == Kind.Parallel ? 0.0
                : _children.Count * Math.Max(stagger, 0.0);
            _children.Add(c);
            _starts.Add(start);
            double d = c.Duration;
            _durs.Add(d);
            _duration = Math.Max(_duration, start + d);
            cursor += d;
        }
    }

    public override double Duration => _duration;

    public override void Evaluate(double t, SampleMap output)
    {
        for (int i = 0; i < _children.Count; ++i)
        {
            if (t >= _starts[i])
            {
                // Once the child has finished, pass at least its exact duration so
                // float roundoff in (t - start) can never leave it just short of
                // its end (a spring would otherwise show up to kSpringPosEps of
                // residual error at Duration()). start + dur is the same
                // expression used for duration_, so t == Duration() hits this.
                bool done = t >= _starts[i] + _durs[i];
                _children[i].Evaluate(done ? Math.Max(t - _starts[i], _durs[i]) : t - _starts[i], output);
            }
            else
            {
                var initial = new SampleMap(); // negative time = initial values
                _children[i].Evaluate(-1.0, initial);
                foreach (var kv in initial)
                    if (!output.ContainsKey(kv.Key))
                        output[kv.Key] = kv.Value; // insert never overwrites
            }
        }
    }

    public override void CollectMarkers(double offset, List<MarkerEvent> output)
    {
        for (int i = 0; i < _children.Count; ++i)
            _children[i].CollectMarkers(offset + _starts[i], output);
    }

    public override void CollectTracks(double offset, List<PlacedTrack> output)
    {
        for (int i = 0; i < _children.Count; ++i)
            _children[i].CollectTracks(offset + _starts[i], output);
    }
}

public static class Nodes
{
    public static Node Animate(Track t) => new TrackNode(t);
    public static Node Delay(double seconds) => new DelayNode(seconds);
    public static Node Marker(string name) => new MarkerNode(name);
    public static Node Sequence(IReadOnlyList<Node?> children) => new GroupNode(GroupNode.Kind.Sequence, children);
    public static Node Parallel(IReadOnlyList<Node?> children) => new GroupNode(GroupNode.Kind.Parallel, children);
    public static Node Stagger(double delayPerChild, IReadOnlyList<Node?> children) =>
        new GroupNode(GroupNode.Kind.Stagger, children, delayPerChild);
}

public sealed class Timeline
{
    private readonly Node _root;
    private readonly double _duration;
    private readonly List<MarkerEvent> _markers = new();
    private readonly List<PlacedTrack> _tracks = new();

    public Timeline(Node? root)
    {
        _root = root ?? Nodes.Delay(0.0);
        _duration = _root.Duration;
        _root.CollectMarkers(0.0, _markers);
        // stable_sort by time (LINQ OrderBy is stable).
        var sorted = _markers.OrderBy(m => m.Time).ToList();
        _markers.Clear();
        _markers.AddRange(sorted);
        _root.CollectTracks(0.0, _tracks);
    }

    public double Duration => _duration;
    public Node Root => _root;
    public IReadOnlyList<MarkerEvent> Markers => _markers; // sorted by time
    public IReadOnlyList<PlacedTrack> Tracks => _tracks; // for lowering

    public double? MarkerTime(string name)
    {
        foreach (var m in _markers)
            if (m.Name == name) return m.Time;
        return null;
    }

    // Pure and side-effect free. t is clamped to [0, Duration()]; NaN -> 0.
    // Velocity is per timeline-second.
    public SampleMap Evaluate(double t)
    {
        if (!(t > 0.0)) t = 0.0;
        if (t > _duration) t = _duration;
        var m = new SampleMap();
        _root.Evaluate(t, m);
        return m;
    }
}
