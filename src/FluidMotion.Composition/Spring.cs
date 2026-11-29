// Pure-logic port of code/spring.h (closed-form damped spring). No OS deps.
// Transliterated line by line; behavior must match the C++ oracle exactly
// (see FluidMotion.Composition.DiffTest). Units: seconds and value units.

namespace FluidMotion.Composition;

public readonly struct SpringParams
{
    public SpringParams(double response, double damping)
    {
        Response = response;
        Damping = damping;
    }

    public double Response { get; }
    public double Damping { get; }
}

public readonly struct SpringState
{
    public SpringState(double value, double velocity)
    {
        Value = value;
        Velocity = velocity;
    }

    public double Value { get; }
    public double Velocity { get; }
}

public sealed class Spring
{
    private const double KEps = 1e-6;

    private readonly SpringParams _p;
    private readonly double _target;
    private readonly double _w0;
    private readonly double _x0;
    private readonly double _v0;

    // Starts at `from` with `velocity`, moving toward `target`.
    public Spring(SpringParams p, double from, double target, double velocity = 0.0)
    {
        _p = new SpringParams(Math.Max(p.Response, 1e-4), Math.Max(p.Damping, 0.0));
        _target = target;
        _w0 = 2.0 * Math.PI / _p.Response;
        _x0 = from - target;
        _v0 = velocity;
    }

    // Closed-form state at time t >= 0 since (re)start.
    public SpringState At(double t)
    {
        t = Math.Max(t, 0.0);
        double x, v;
        double z = _p.Damping;
        if (z < 1.0 - KEps)
        {
            // underdamped
            double a = z * _w0, wd = _w0 * Math.Sqrt(1.0 - z * z);
            double b = (_v0 + a * _x0) / wd;
            double e = Math.Exp(-a * t), c = Math.Cos(wd * t), s = Math.Sin(wd * t);
            x = e * (_x0 * c + b * s);
            v = e * (-a * (_x0 * c + b * s) + wd * (b * c - _x0 * s));
        }
        else if (z <= 1.0 + KEps)
        {
            // critically damped
            double c0 = _v0 + _w0 * _x0;
            double e = Math.Exp(-_w0 * t);
            x = e * (_x0 + c0 * t);
            v = e * (c0 - _w0 * (_x0 + c0 * t));
        }
        else
        {
            // overdamped
            Roots(out double r1, out double r2);
            double c2 = (_v0 - r1 * _x0) / (r2 - r1), c1 = _x0 - c2;
            double e1 = Math.Exp(r1 * t), e2 = Math.Exp(r2 * t);
            x = c1 * e1 + c2 * e2;
            v = c1 * r1 * e1 + c2 * r2 * e2;
        }
        return new SpringState(_target + x, v);
    }

    // O(1) conservative bound on the time after which |displacement| < posEps
    // and |velocity| < velEps for the rest of the motion, measured from the
    // last (re)start. It is an upper bound built from the decay envelope.
    // Undamped (or nearly) springs never settle and return `cap`.
    public double SettleTime(double posEps = 0.1, double velEps = 0.5, double cap = 10.0)
    {
        posEps = Math.Max(posEps, 1e-12);
        velEps = Math.Max(velEps, 1e-12);
        double z = _p.Damping;
        double t;
        if (z < 1.0 - KEps)
        {
            double a = z * _w0;
            if (a <= 1e-12) return cap;
            double wd = _w0 * Math.Sqrt(1.0 - z * z);
            double b = (_v0 + a * _x0) / wd;
            double a0 = Math.Sqrt(_x0 * _x0 + b * b); // |x| <= A e^{-at}, |v| <= w0 A e^{-at}
            t = Math.Max(DecayTime(a0, posEps, a), DecayTime(_w0 * a0, velEps, a));
        }
        else if (z <= 1.0 + KEps)
        {
            double c = Math.Abs(_v0 + _w0 * _x0), x = Math.Abs(_x0);
            t = Math.Max(CriticalTime(x, c, _w0, posEps),
                         CriticalTime(c + _w0 * x, _w0 * c, _w0, velEps));
        }
        else
        {
            Roots(out double r1, out double r2);
            double c2 = (_v0 - r1 * _x0) / (r2 - r1), c1 = _x0 - c2;
            double rate = -r1; // slow mode dominates the tail
            double k1 = Math.Abs(c1) + Math.Abs(c2);
            double k2 = Math.Abs(c1) * Math.Abs(r1) + Math.Abs(c2) * Math.Abs(r2);
            t = Math.Max(DecayTime(k1, posEps, rate), DecayTime(k2, velEps, rate));
        }
        return Math.Min(t, cap);
    }

    public double Target => _target;
    public SpringParams Params => _p;

    // Overdamped roots, both negative, |r1| < |r2|. Computed without
    // cancellation: r2 = -(z w0 + q), then r1 = w0^2 / r2 (product of roots).
    private void Roots(out double r1, out double r2)
    {
        double z = _p.Damping;
        double q = _w0 * Math.Sqrt(z * z - 1.0);
        r2 = -(z * _w0 + q);
        r1 = (_w0 * _w0) / r2;
    }

    private static double DecayTime(double k, double eps, double rate)
    {
        return k <= eps ? 0.0 : Math.Log(k / eps) / rate;
    }

    // Smallest t after which g(t) = e^{-w t}(p + q t) stays <= eps (p, q >= 0).
    private static double CriticalTime(double p, double q, double w, double eps)
    {
        double G(double t) => Math.Exp(-w * t) * (p + q * t);
        double tpeak = q > 0.0 ? Math.Max(0.0, 1.0 / w - p / q) : 0.0;
        if (G(tpeak) <= eps) return 0.0; // global max is already below eps
        double lo = tpeak, hi = tpeak + 1.0 / w;
        for (int i = 0; i < 64 && G(hi) > eps; ++i) hi *= 2.0;
        for (int i = 0; i < 80; ++i)
        {
            double mid = 0.5 * (lo + hi);
            if (G(mid) > eps) lo = mid; else hi = mid;
        }
        return hi;
    }
}
