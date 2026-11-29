// Pure-logic port of code/bezier.h (CSS-compatible cubic-bezier) and the
// Curve struct from code/timeline.h. Transliterated line by line.

namespace FluidMotion.Composition;

public sealed class CubicBezier
{
    private const double XEps = 1e-9;

    private readonly double _x1, _y1, _x2, _y2;
    private readonly double _cx, _bx, _ax, _cy, _by, _ay;
    private readonly bool _linear;

    public CubicBezier(double x1, double y1, double x2, double y2)
    {
        _x1 = x1; _y1 = y1; _x2 = x2; _y2 = y2;
        _cx = 3.0 * x1; _bx = 3.0 * (x2 - 2.0 * x1); _ax = 1.0 + 3.0 * x1 - 3.0 * x2;
        _cy = 3.0 * y1; _by = 3.0 * (y2 - 2.0 * y1); _ay = 1.0 + 3.0 * y1 - 3.0 * y2;
        _linear = x1 == y1 && x2 == y2;
    }

    // Control points as given (module 6 hands them to the compositor's easing function).
    public double X1 => _x1;
    public double Y1 => _y1;
    public double X2 => _x2;
    public double Y2 => _y2;
    public bool IsLinear => _linear;

    public static bool IsValid(double x1, double y1, double x2, double y2)
    {
        return double.IsFinite(x1) && double.IsFinite(y1) && double.IsFinite(x2) &&
               double.IsFinite(y2) && x1 >= 0.0 && x1 <= 1.0 && x2 >= 0.0 && x2 <= 1.0;
    }

    public double Ease(double x)
    {
        if (!(x > 0.0)) return 0.0;
        if (x >= 1.0) return 1.0;
        if (_linear) return x;
        return SampleY(SolveT(x));
    }

    public double Slope(double x)
    {
        if (_linear) return 1.0;
        x = Math.Clamp(x, 1e-6, 1.0 - 1e-6);
        double t = SolveT(x);
        double dx = Math.Max(DerivX(t), 1e-12);
        return DerivY(t) / dx;
    }

    private double SampleX(double t) => ((_ax * t + _bx) * t + _cx) * t;
    private double SampleY(double t) => ((_ay * t + _by) * t + _cy) * t;
    private double DerivX(double t) => (3.0 * _ax * t + 2.0 * _bx) * t + _cx;
    private double DerivY(double t) => (3.0 * _ay * t + 2.0 * _by) * t + _cy;

    private double SolveT(double x)
    {
        double t = x;
        for (int i = 0; i < 8; ++i)
        {
            double err = SampleX(t) - x;
            if (Math.Abs(err) < XEps) return t;
            double d = DerivX(t);
            if (Math.Abs(d) < 1e-6) break;
            t -= err / d;
            if (t < 0.0 || t > 1.0) break;
        }
        double lo = 0.0, hi = 1.0;
        t = x;
        for (int i = 0; i < 60; ++i)
        {
            double err = SampleX(t) - x;
            if (Math.Abs(err) < XEps) break;
            if (err > 0.0) hi = t; else lo = t;
            t = 0.5 * (lo + hi);
        }
        return t;
    }
}

// How one segment moves from its start value to its end value.
public sealed class Curve
{
    public enum Kind { Linear, Bezier, Spring }

    public Kind CurveKind { get; private set; } = Kind.Linear;
    public CubicBezier BezierCurve { get; private set; } = new CubicBezier(0.0, 0.0, 1.0, 1.0);
    public SpringParams Spring { get; private set; } = new SpringParams(0.35, 0.8);

    private Curve()
    {
    }

    public static Curve Linear() => new Curve();

    public static Curve Bezier(double x1, double y1, double x2, double y2)
    {
        var c = new Curve();
        c.CurveKind = Kind.Bezier;
        c.BezierCurve = new CubicBezier(Math.Clamp(x1, 0.0, 1.0), y1, Math.Clamp(x2, 0.0, 1.0), y2);
        return c;
    }

    public static Curve Bezier(CubicBezier b)
    {
        var c = new Curve();
        c.CurveKind = Kind.Bezier;
        c.BezierCurve = b;
        return c;
    }

    public static Curve FromSpring(SpringParams p)
    {
        var c = new Curve();
        c.CurveKind = Kind.Spring;
        c.Spring = p;
        return c;
    }
}
