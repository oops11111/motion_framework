// Differential tests for the C# port of code/composition.h.
// Mirrors the planner-only cases from code/composition_tests.cpp
// (TestPurePlans, TestFallbacks, TestTimingAndHolds, the planner parts of
// TestOverdampedGate / TestPeriodPositiveGate / TestS1RemapV2) with the
// same inputs, gates and tolerances, plus dispatcher-isolation tests with a
// SimBackend mirror. The MotionSystem-driven Rig scenarios stay C++-only:
// the controller core is not ported, and the dispatcher is driven here with
// hand-built snapshots instead.
//
// Run: dotnet run --project src/FluidMotion.Composition.DiffTest -c Release
// Exit 0 = all checks pass; any FAIL line + exit 1 otherwise.

using FluidMotion.Composition;

internal static class Program
{
    private static int _fail;
    private static int _checks;

    private static void Check(bool c, string name)
    {
        ++_checks;
        if (!c) { ++_fail; Console.WriteLine($"FAIL {name}"); }
    }

    private static void Near(double a, double b, double tol, string name)
    {
        ++_checks;
        if (!(Math.Abs(a - b) <= tol))
        {
            ++_fail;
            Console.WriteLine($"FAIL {name}: {a:G17} vs {b:G17} (tol {tol:G})");
        }
    }

    private static bool Has(string s, string sub) => s.Contains(sub, StringComparison.Ordinal);

    private static readonly Curve KEase = Curve.Bezier(0.4, 0, 0.2, 1);
    private static readonly SpringParams KSp = new(0.3, 0.8);

    private static Timeline TL(Node n) => new(n);

    private static ControllerSnapshot Snap(Timeline tl, double pos = 0, bool playing = true,
                                           double rate = 1, bool rev = false, int loops = 1)
    {
        var s = new ControllerSnapshot
        {
            Id = 1,
            Target = 1,
            Timeline = tl,
            Position = pos,
            Playing = playing,
            Rate = rate,
            Reversed = rev,
            Loops = loops,
        };
        foreach (var pt in tl.Tracks)
        {
            string p = pt.Track!.Property;
            if (!s.OwnedProperties.Contains(p)) s.OwnedProperties.Add(p);
        }
        return s;
    }

    private static void TestPurePlans()
    {
        var probe = new StaticCapabilityProbe();
        var pl = new CompositionLoweringPlanner(probe);
        var tl = TL(Nodes.Parallel(new Node[]
        {
            Nodes.Animate(new Track("opacity", 0).To(1, 0.5, KEase).Hold(0.1)),
            Nodes.Animate(new Track("offsetX", 0).To(100, 1.0)),
            Nodes.Animate(new Track("rotation", 0).To(90, 0.3, Curve.Bezier(new CubicBezier(0, 0, 1, 1)))),
        }));
        LoweringPlan plan = pl.Plan(Snap(tl));
        Check(plan.FullyOffloaded() && plan.Count(PlanKind.CompositorKeyframes) == 3 && plan.Props.Count == 3, "pure: 3 keyframe plans");
        PropertyPlan? o = plan.Find("opacity");
        Check(o is not null, "pure: opacity plan exists");
        if (o is not null)
        {
            Check(o.Paths.SequenceEqual(new[] { "Opacity" }) && o.Kind == PlanKind.CompositorKeyframes && o.Reason.Length == 0, "pure: opacity mapping/kind");
            var k = o.Keyframes;
            Check(k.Keys.Count == 3, "pure: opacity key count");
            Near(k.Keys[0].Time, 0, 0, "pure: k0 time"); Near(k.Keys[0].Value, 0, 0, "pure: k0 value"); Check(!k.Keys[0].Bezier, "pure: k0 linear");
            Near(k.Keys[1].Time, 0.5, 1e-12, "pure: k1 time"); Near(k.Keys[1].Value, 1, 0, "pure: k1 value");
            Check(k.Keys[1].Bezier, "pure: k1 bezier");
            Near(k.Keys[1].X1, 0.4, 0, "pure: k1 x1"); Near(k.Keys[1].Y1, 0, 0, "pure: k1 y1");
            Near(k.Keys[1].X2, 0.2, 0, "pure: k1 x2"); Near(k.Keys[1].Y2, 1, 0, "pure: k1 y2");
            Near(k.Keys[2].Time, 0.6, 1e-12, "pure: k2 time"); Check(!k.Keys[2].Bezier, "pure: k2 linear");
            Near(k.Duration, 0.6, 1e-12, "pure: duration"); Near(k.Delay, 0, 0, "pure: delay");
            Near(k.Elapsed, 0, 0, "pure: elapsed"); Near(k.Rate, 1, 0, "pure: rate");
            Check(!k.Reversed && k.PresetValue is null, "pure: no reverse/preset");
            Near(o.FinalValue, 1, 0, "pure: final value");
        }
        Check(!plan.Find("rotation")!.Keyframes.Keys[1].Bezier, "pure: linear bezier -> linear easing");
        // sampled keyframes reproduce Track.Eval (reference semantics K1)
        var tr = new Track("opacity", 0).To(1, 0.5, KEase).Hold(0.1).To(0.2, 0.4, Curve.Bezier(0.1, 0.9, 0.2, 1.0));
        var tl2 = TL(Nodes.Animate(tr));
        LoweringPlan p2 = pl.Plan(Snap(tl2));
        for (double t = 0; t <= tr.Duration + 0.1; t += 0.0137)
            Near(CompositionMath.EvaluateKeyframes(p2.Find("opacity")!.Keyframes.Keys, t), tr.Eval(t).Value, 1e-9, $"pure: sample t={t}");

        // spring-only track -> one NaturalMotion spring on both scale paths
        var sp = TL(Nodes.Animate(new Track("scale", 0.96).SpringTo(1, KSp)));
        LoweringPlan ps = pl.Plan(Snap(sp));
        PropertyPlan? s = ps.Find("scale");
        Check(s is not null && s.Kind == PlanKind.CompositorSpring, "pure: scale spring kind");
        if (s is not null)
        {
            Check(s.Paths.SequenceEqual(new[] { "Scale.X", "Scale.Y" }), "pure: scale paths");
            Near(s.Spring.Period, 0.3 / CompositionMath.KTwoPi, 1e-15, "pure: spring period"); Near(s.Spring.DampingRatio, 0.8, 0, "pure: spring damping");
            Near(s.Spring.From, 0.96, 0, "pure: spring from"); Near(s.Spring.FromVelocity, 0, 0, "pure: spring fromVelocity");
            Near(s.Spring.Target, 1, 0, "pure: spring target"); Near(s.Spring.Delay, 0, 0, "pure: spring delay");
            Near(s.FinalValue, 1, 0, "pure: spring final");
        }
        // the calibration knob is the single place that changes (periodScale overrides 1/(2pi))
        var scaled = new CompositionLoweringPlanner(probe, new SpringMapping { PeriodScale = 2.0, DampingScale = 1.0 });
        Near(scaled.Plan(Snap(sp)).Find("scale")!.Spring.Period, 0.6, 1e-12, "pure: scaled period");
        Near(scaled.Plan(Snap(sp)).Find("scale")!.Spring.DampingRatio, 0.8, 1e-12, "pure: scaled damping");
        // dampingScale that would push zeta>1 after ToCompositor -> v1 Fallback (not lowered)
        var hiMap = new CompositionLoweringPlanner(probe, new SpringMapping { PeriodScale = 1.0, DampingScale = 1.5 }); // 0.8*1.5=1.2
        Check(hiMap.Plan(Snap(sp)).Find("scale")!.Kind == PlanKind.AppThread, "pure: hiMap fallback kind");
        Check(Has(hiMap.Plan(Snap(sp)).Find("scale")!.Reason, "overdamped"), "pure: hiMap fallback reason");
        // rate folds into the spring: period / rate, velocity * rate; mid-flight seed from the closed form
        LoweringPlan pr = pl.Plan(Snap(sp, 0.1, true, 2.0));
        var @ref = new Spring(KSp, 0.96, 1.0, 0.0);
        SpringState st = @ref.At(0.1);
        Near(pr.Find("scale")!.Spring.From, st.Value, 1e-12, "pure: rate-fold from");
        Near(pr.Find("scale")!.Spring.FromVelocity, st.Velocity * 2.0, 1e-9, "pure: rate-fold velocity");
        Near(pr.Find("scale")!.Spring.Period, 0.15 / CompositionMath.KTwoPi, 1e-12, "pure: rate-fold period");
    }

    private static void ExpectFallback(CompositionLoweringPlanner pl, Timeline tl, string prop, string why,
                                       double pos = 0, bool playing = true, double rate = 1, bool rev = false, int loops = 1)
    {
        LoweringPlan p = pl.Plan(Snap(tl, pos, playing, rate, rev, loops));
        PropertyPlan? pp = p.Find(prop);
        ++_checks;
        if (pp is null || pp.Kind != PlanKind.AppThread || !Has(pp.Reason, why))
        {
            ++_fail;
            Console.WriteLine($"FAIL fallback: {prop} should fall back with '{why}'; plan:\n{p}");
        }
    }

    private static void TestFallbacks()
    {
        var probe = new StaticCapabilityProbe();
        var pl = new CompositionLoweringPlanner(probe);
        ExpectFallback(pl, TL(Nodes.Animate(new Track("item0.opacity", 0).To(1, 1.0))), "item0.opacity", "no compositor mapping");
        ExpectFallback(pl, TL(Nodes.Animate(new Track("scale", 1).To(0.96, 0.1).SpringTo(1, KSp))), "scale", "mixed spring and keyframe");
        // overshoot fallback when capability is OFF (default is now true after 派题 #20)
        {
            var pOff = new StaticCapabilityProbe();
            var cOff = new Capabilities();
            cOff.BezierOvershoot = false;
            pOff.SetCaps(cOff);
            LoweringPlan pOv = new CompositionLoweringPlanner(pOff).Plan(Snap(TL(Nodes.Animate(new Track("opacity", 0).To(1, 1.0, Curve.Bezier(0.3, -0.5, 0.7, 1.5))))));
            ++_checks;
            if (pOv.Find("opacity") is null || pOv.Find("opacity")!.Kind != PlanKind.AppThread || !Has(pOv.Find("opacity")!.Reason, "overshoot"))
            {
                ++_fail;
                Console.WriteLine("FAIL fallback: overshoot-off");
            }
        }
        ExpectFallback(pl, TL(Nodes.Sequence(new Node[] { Nodes.Animate(new Track("opacity", 0).To(1, 1.0)), Nodes.Animate(new Track("opacity", 1).To(0, 1.0)) })), "opacity", "2 tracks drive");
        ExpectFallback(pl, TL(Nodes.Animate(new Track("opacity", 0).To(1, 1.0))), "opacity", "looping", 0, true, 1, false, 3);
        ExpectFallback(pl, TL(Nodes.Animate(new Track("opacity", 0).To(1, 0.0).To(2, 1.0))), "opacity", "instant-jump");
        ExpectFallback(pl, TL(Nodes.Animate(new Track("scale", 0).SpringTo(1, KSp))), "scale", "cannot be played in reverse", 0.1, true, 1, true);
        // capability switches
        var p2 = new StaticCapabilityProbe();
        var c = new Capabilities();
        c.SpringNaturalMotion = false;
        p2.SetCaps(c);
        LoweringPlan a = new CompositionLoweringPlanner(p2).Plan(Snap(TL(Nodes.Animate(new Track("scale", 0).SpringTo(1, KSp)))));
        Check(a.Find("scale")!.Kind == PlanKind.AppThread && Has(a.Find("scale")!.Reason, "unavailable"), "fallback: spring capability off");
        c = new Capabilities();
        c.CubicBezier = false;
        p2.SetCaps(c);
        var nb = new CompositionLoweringPlanner(p2);
        Check(nb.Plan(Snap(TL(Nodes.Animate(new Track("opacity", 0).To(1, 1.0, KEase))))).Find("opacity")!.Kind == PlanKind.AppThread, "fallback: bezier capability off");
        Check(nb.Plan(Snap(TL(Nodes.Animate(new Track("opacity", 0).To(1, 1.0))))).Find("opacity")!.Kind == PlanKind.CompositorKeyframes, "fallback: linear still lowers");
        c = new Capabilities();
        c.MaxKeyframes = 2;
        p2.SetCaps(c);
        Check(Has(new CompositionLoweringPlanner(p2).Plan(Snap(TL(Nodes.Animate(new Track("opacity", 0).To(1, 1.0).To(0, 1.0))))).Find("opacity")!.Reason, "too many"), "fallback: too many keyframes");
        p2.MutableCaps().SpringNaturalMotion = true;
        p2.MutableCaps().CubicBezier = true;
        p2.MutableCaps().MaxKeyframes = 512;
        p2.MutableCaps().BezierOvershoot = true;
        LoweringPlan ov = new CompositionLoweringPlanner(p2).Plan(Snap(TL(Nodes.Animate(new Track("opacity", 0).To(1, 1.0, Curve.Bezier(0.3, -0.5, 0.7, 1.5))))));
        Check(ov.Find("opacity")!.Kind == PlanKind.CompositorKeyframes && ov.Find("opacity")!.Keyframes.Keys[1].Y1 == -0.5, "fallback: overshoot on lowers");
        // runtime-extensible mapping
        p2.Add("blur", new[] { "Effects.Blur" });
        p2.Remove("opacity");
        LoweringPlan mp = new CompositionLoweringPlanner(p2).Plan(Snap(TL(Nodes.Parallel(new Node[] { Nodes.Animate(new Track("blur", 0).To(1, 1.0)), Nodes.Animate(new Track("opacity", 0).To(1, 1.0)) }))));
        Check(mp.Find("blur")!.Kind == PlanKind.CompositorKeyframes && mp.Find("opacity")!.Kind == PlanKind.AppThread, "fallback: runtime mapping");
        // mixed plan
        var mix = TL(Nodes.Parallel(new Node[] { Nodes.Animate(new Track("opacity", 0).To(1, 1.0)), Nodes.Animate(new Track("foo", 0).To(1, 1.0)), Nodes.Animate(new Track("scale", 0.9).SpringTo(1, KSp)) }));
        LoweringPlan mx = pl.Plan(Snap(mix));
        Check(mx.Count(PlanKind.CompositorKeyframes) == 1 && mx.Count(PlanKind.CompositorSpring) == 1 &&
              mx.Count(PlanKind.AppThread) == 1 && !mx.FullyOffloaded() && Has(mx.ToString(), "foo: app-thread"), "fallback: mixed plan");
    }

    private static void TestTimingAndHolds()
    {
        var probe = new StaticCapabilityProbe();
        var pl = new CompositionLoweringPlanner(probe);
        var tl = TL(Nodes.Sequence(new Node[] { Nodes.Delay(0.2), Nodes.Animate(new Track("opacity", 0).To(1, 0.5)) })); // track: start 0.2, end 0.7
        PropertyPlan K(double pos, double rate, bool rev) => pl.Plan(Snap(tl, pos, true, rate, rev)).Find("opacity")!;
        var a = K(0.0, 2.0, false);
        Check(a.Kind == PlanKind.CompositorKeyframes, "timing: delayed kf kind");
        Near(a.Keyframes.Delay, 0.1, 1e-12, "timing: delayed kf delay"); Near(a.Keyframes.Elapsed, 0, 0, "timing: delayed kf elapsed");
        Near(a.Keyframes.PresetValue!.Value, 0, 0, "timing: delayed kf preset"); Near(a.Keyframes.Rate, 2, 0, "timing: delayed kf rate");
        var b = K(0.3, 1.0, false);
        Near(b.Keyframes.Delay, 0, 0, "timing: mid kf delay"); Near(b.Keyframes.Elapsed, 0.1, 1e-12, "timing: mid kf elapsed");
        Check(b.Keyframes.PresetValue is null, "timing: mid kf no preset");
        var cc = K(0.8, 1.0, false); // finished: hold the final value
        Check(cc.Kind == PlanKind.Hold, "timing: finished hold kind"); Near(cc.HoldValue, 1.0, 0, "timing: finished hold value");
        var d = K(0.5, 1.0, true); // reverse, in progress
        Near(d.Keyframes.Elapsed, 0.2, 1e-12, "timing: reverse elapsed"); Near(d.Keyframes.Delay, 0, 0, "timing: reverse delay");
        Check(d.Keyframes.Reversed, "timing: reverse flag"); Near(d.FinalValue, 0, 0, "timing: reverse final");
        var e = K(0.9, 2.0, true); // reverse, not yet reached
        Near(e.Keyframes.Delay, 0.1, 1e-12, "timing: reverse-delay delay"); Near(e.Keyframes.PresetValue!.Value, 1.0, 0, "timing: reverse-delay preset");
        Near(e.Keyframes.Elapsed, 0, 0, "timing: reverse-delay elapsed");
        var f = K(0.2, 1.0, true); // reverse, finished
        Check(f.Kind == PlanKind.Hold, "timing: reverse-finished hold kind"); Near(f.HoldValue, 0.0, 0, "timing: reverse-finished hold value");
        // paused/seeked pose -> Hold at Evaluate(position)
        PropertyPlan g = pl.Plan(Snap(tl, 0.35, false)).Find("opacity")!;
        Check(g.Kind == PlanKind.Hold, "timing: paused hold kind"); Near(g.HoldValue, 0.3, 1e-12, "timing: paused hold value");
        // delayed spring
        var ds = TL(Nodes.Sequence(new Node[] { Nodes.Delay(0.2), Nodes.Animate(new Track("scale", 0.5).SpringTo(1, KSp)) }));
        PropertyPlan h = pl.Plan(Snap(ds, 0.0, true, 2.0)).Find("scale")!;
        Check(h.Kind == PlanKind.CompositorSpring, "timing: delayed spring kind");
        Near(h.Spring.Delay, 0.1, 1e-12, "timing: delayed spring delay"); Near(h.Spring.PresetValue!.Value, 0.5, 0, "timing: delayed spring preset");
        Near(h.Spring.From, 0.5, 0, "timing: delayed spring from");

        // overrides: seed = state at the snapshot clock; settled -> Hold; unmapped -> app thread; mask the graph
        var p = new SpringParams(0.3, 0.8);
        var s = new ControllerSnapshot { Id = 1, Target = 1, ClockTime = 1.1 };
        s.Overrides.Add(new SpringOverrideInfo { Property = "opacity", Params = p, From = 0.2, FromVelocity = 5.0, Target = 1.0, StartClock = 1.0 });
        s.Overrides.Add(new SpringOverrideInfo { Property = "foo", Params = p, From = 0, FromVelocity = 0, Target = 1, StartClock = 1.0 });
        s.OwnedProperties = new List<string> { "opacity", "foo" };
        LoweringPlan op = pl.Plan(s);
        SpringState st = new Spring(p, 0.2, 1.0, 5.0).At(0.1);
        Check(op.Find("opacity")!.Kind == PlanKind.CompositorSpring, "timing: override spring kind");
        Near(op.Find("opacity")!.Spring.From, st.Value, 1e-12, "timing: override from");
        Near(op.Find("opacity")!.Spring.FromVelocity, st.Velocity, 1e-9, "timing: override velocity");
        Near(op.Find("opacity")!.Spring.Target, 1.0, 0, "timing: override target");
        Check(op.Find("foo")!.Kind == PlanKind.AppThread && Has(op.Find("foo")!.Reason, "no compositor mapping"), "timing: override unmapped");
        s.ClockTime = 30.0;
        LoweringPlan settled = pl.Plan(s);
        Check(settled.Find("opacity")!.Kind == PlanKind.Hold, "timing: override settled hold"); Near(settled.Find("opacity")!.HoldValue, 1.0, 0, "timing: override settled value");
        ControllerSnapshot m = Snap(TL(Nodes.Animate(new Track("opacity", 0).To(1, 1.0))), 0.1);
        m.ClockTime = 1.0;
        m.Overrides.Add(new SpringOverrideInfo { Property = "opacity", Params = p, From = 0.5, FromVelocity = 0, Target = 0.0, StartClock = 1.0 });
        LoweringPlan mp = pl.Plan(m);
        Check(mp.Props.Count == 1 && mp.Find("opacity")!.Kind == PlanKind.CompositorSpring, "timing: override masks graph");
        // properties that are owned but have no source produce no plan entry
        var e2 = new ControllerSnapshot();
        e2.OwnedProperties = new List<string> { "ghost" };
        Check(pl.Plan(e2).Props.Count == 0, "timing: ghost produces nothing");
    }

    private static void TestOverdampedGate()
    {
        var probe = new StaticCapabilityProbe();
        var pl = new CompositionLoweringPlanner(probe);
        // PlanGraph: underdamped / critical still lower
        var u = TL(Nodes.Animate(new Track("scale", 0.96).SpringTo(1, new SpringParams(0.3, 0.8))));
        Check(pl.Plan(Snap(u)).Find("scale")!.Kind == PlanKind.CompositorSpring, "overdamped: underdamped lowers");
        var crit = TL(Nodes.Animate(new Track("scale", 0.96).SpringTo(1, new SpringParams(0.3, 1.0))));
        Check(pl.Plan(Snap(crit)).Find("scale")!.Kind == PlanKind.CompositorSpring, "overdamped: critical lowers");
        Near(pl.Plan(Snap(crit)).Find("scale")!.Spring.DampingRatio, 1.0, 0, "overdamped: critical damping");
        // PlanGraph: overdamped -> Fallback
        var od = TL(Nodes.Animate(new Track("scale", 0.96).SpringTo(1, new SpringParams(0.3, 1.2))));
        LoweringPlan pod = pl.Plan(Snap(od));
        PropertyPlan? pp = pod.Find("scale");
        Check(pp is not null && pp.Kind == PlanKind.AppThread && Has(pp.Reason, "overdamped spring (zeta>1)"), "overdamped: graph fallback");
        // (The Rig/Retarget half of the C++ test needs MotionSystem and stays C++-only.)
    }

    private static void TestPeriodPositiveGate()
    {
        var probe = new StaticCapabilityProbe();
        var pl = new CompositionLoweringPlanner(probe);
        var ok = TL(Nodes.Animate(new Track("scale", 0.96).SpringTo(1, new SpringParams(0.3, 0.8))));
        Check(pl.Plan(Snap(ok)).Find("scale")!.Kind == PlanKind.CompositorSpring, "period: normal lowers");
        var z = TL(Nodes.Animate(new Track("scale", 0.96).SpringTo(1, new SpringParams(0.0, 0.8))));
        LoweringPlan pz = pl.Plan(Snap(z));
        PropertyPlan? p = pz.Find("scale");
        Check(p is not null && p.Kind == PlanKind.AppThread && Has(p.Reason, "Period/response must be > 0"), "period: zero fallback");
        var neg = TL(Nodes.Animate(new Track("scale", 0.96).SpringTo(1, new SpringParams(-0.01, 0.8))));
        LoweringPlan pn = pl.Plan(Snap(neg));
        PropertyPlan? q = pn.Find("scale");
        Check(q is not null && q.Kind == PlanKind.AppThread && Has(q.Reason, "Period/response must be > 0"), "period: negative fallback");
    }

    private static void TestS1RemapV2()
    {
        // the free function and the default SpringMapping agree
        foreach (double r in new[] { 0.001, 0.05, 0.3, 0.32, 1.0, 10.0 })
            foreach (double z in new[] { 0.0, 0.5, 0.78, 1.0, 1.3 })
            {
                SpringParams c = CompositionMath.MapSpringToCompositor(new SpringParams(r, z));
                Near(c.Response, r / CompositionMath.KTwoPi, 1e-15, $"s1: map r={r} z={z}");
                Near(c.Damping, z, 0, $"s1: map damping r={r} z={z}");
                SpringParams d = new SpringMapping().ToCompositor(new SpringParams(r, z));
                Near(d.Response, c.Response, 0, $"s1: mapping agree r={r} z={z}");
                Near(d.Damping, c.Damping, 0, $"s1: mapping agree damping r={r} z={z}");
            }
        Near(CompositionMath.KPeriodPerResponse * CompositionMath.KTwoPi, 1.0, 1e-15, "s1: knob identity");
        Near(CompositionMath.KPeriodPerResponse, 0.159154943, 1e-9, "s1: knob value");
        // compositor-side reference (omega0 = 1/Period) reproduces spring.h(r, zeta) exactly after the remap
        var probe = new StaticCapabilityProbe();
        var pl = new CompositionLoweringPlanner(probe);
        var P = new SpringParams(0.32, 0.78);
        var tl = TL(Nodes.Animate(new Track("scale", 0.0).SpringTo(1, P)));
        LoweringPlan planS = pl.Plan(Snap(tl));
        PropertyPlan? s = planS.Find("scale");
        Check(s is not null && s.Kind == PlanKind.CompositorSpring, "s1: spring lowers");
        if (s is not null)
        {
            Near(s.Spring.Period, 0.32 / CompositionMath.KTwoPi, 1e-15, "s1: period");
            var @ref = new Spring(P, 0.0, 1.0, 0.0);
            for (double t = 0; t <= 1.0; t += 0.01)
                Near(CompositionMath.SimulateSpring(s.Spring, t, 0.0), @ref.At(t).Value, 1e-12, $"s1: simulate t={t}");
            // the superseded v1 mapping (Period = r) would be ~2pi slower: clearly different mid-flight
            var v1 = new SpringAnimation
            {
                Period = 0.32, DampingRatio = s.Spring.DampingRatio, From = s.Spring.From,
                FromVelocity = s.Spring.FromVelocity, Target = s.Spring.Target, Delay = s.Spring.Delay,
            };
            Check(Math.Abs(CompositionMath.SimulateSpring(v1, 0.1, 0.0) - @ref.At(0.1).Value) > 0.2, "s1: v1 mapping differs");
        }
        // gates still hold after the remap: zeta <= 1 lowers, zeta > 1 does not (mapped DampingRatio = zeta)
        var z1 = TL(Nodes.Animate(new Track("scale", 0.0).SpringTo(1, new SpringParams(0.32, 1.0))));
        Check(pl.Plan(Snap(z1)).Find("scale")!.Kind == PlanKind.CompositorSpring, "s1: zeta 1 lowers");
        var z2 = TL(Nodes.Animate(new Track("scale", 0.0).SpringTo(1, new SpringParams(0.32, 1.0001))));
        Check(Has(pl.Plan(Snap(z2)).Find("scale")!.Reason, "overdamped"), "s1: zeta 1.0001 falls back");
        // tiny authoring response still lowers (mapped Period = 0.001/(2pi) > 0)
        var tiny = TL(Nodes.Animate(new Track("scale", 0.0).SpringTo(1, new SpringParams(0.001, 0.8))));
        LoweringPlan planTiny = pl.Plan(Snap(tiny));
        PropertyPlan? pt = planTiny.Find("scale");
        Check(pt is not null && pt.Kind == PlanKind.CompositorSpring && pt.Spring.Period > 0.0, "s1: tiny response lowers");
        // post-mapping Period gate: a bad calibration knob (periodScale <= 0) falls back instead of sending Period <= 0
        var bad = new CompositionLoweringPlanner(probe, new SpringMapping { PeriodScale = 0.0, DampingScale = 1.0 });
        LoweringPlan planBad = bad.Plan(Snap(tl));
        PropertyPlan? pb = planBad.Find("scale");
        Check(pb is not null && pb.Kind == PlanKind.AppThread && Has(pb.Reason, "mapped Period"), "s1: bad knob fallback");
    }

    // Simulates the compositor under the assumptions documented in composition.h.
    private sealed class SimBackend : ICompositorBackend
    {
        private sealed class Anim
        {
            public bool IsSpring;
            public KeyframeAnimation Kf = new();
            public SpringAnimation Sp = new();
            public double Start, Before;
        }

        public double Clock;
        private readonly Dictionary<(ulong, string), Anim> _anims = new();
        private readonly Dictionary<(ulong, string), double> _values = new();
        public List<string> Log = new();
        public int StartKf, StartSp, Stops, Sets;

        public double Value(ulong t, string k)
        {
            if (_anims.TryGetValue((t, k), out var a))
            {
                double el = Clock - a.Start;
                return a.IsSpring
                    ? CompositionMath.SimulateSpring(a.Sp, el, a.Before)
                    : CompositionMath.SimulateKeyframes(a.Kf, el, a.Before);
            }
            return _values.TryGetValue((t, k), out var v) ? v : double.NaN;
        }

        private void Begin(ulong t, string path, Anim a, double? preset)
        {
            double cur = preset ?? Value(t, path);
            a.Before = cur;
            a.Start = Clock;
            _anims[(t, path)] = a;
        }

        public void StartKeyframes(ulong t, string path, KeyframeAnimation k)
        {
            ++StartKf;
            Log.Add("start-kf " + path);
            Begin(t, path, new Anim { Kf = k }, k.PresetValue);
        }

        public void StartSpring(ulong t, string path, SpringAnimation s)
        {
            ++StartSp;
            Log.Add("start-spring " + path);
            Begin(t, path, new Anim { IsSpring = true, Sp = s }, s.PresetValue);
        }

        public void Stop(ulong t, string path)
        {
            ++Stops;
            Log.Add("stop " + path);
            _values[(t, path)] = Value(t, path);
            _anims.Remove((t, path));
        }

        public void SetValue(ulong t, string key, double v)
        {
            ++Sets;
            Log.Add("set " + key);
            _anims.Remove((t, key));
            _values[(t, key)] = v;
        }

        public int Count(string entry)
        {
            int n = 0;
            foreach (var l in Log) n += l == entry ? 1 : 0;
            return n;
        }

        public int IndexOf(string entry, int from = 0)
        {
            for (int i = from; i < Log.Count; ++i)
                if (Log[i] == entry) return i;
            return -1;
        }
    }

    private static Timeline OpacityKf(double d = 1.0) =>
        TL(Nodes.Animate(new Track("opacity", 0).To(1, d, KEase)));

    private static void TestDispatcherIsolated()
    {
        { // start, finish exactly on the final value, nothing left running
            var be = new SimBackend();
            var probe = new StaticCapabilityProbe();
            var disp = new CompositionDispatcher(probe, be);
            disp.Submit(Snap(OpacityKf(0.5)));
            Check(be.StartKf == 1 && disp.LiveAnimationCount() == 1 && disp.PlanFor(1) is not null, "disp: start");
            be.Clock = 0.75;
            disp.Withdraw(1, EndReason.Completed);
            Check(disp.LiveAnimationCount() == 0 && disp.PlanFor(1) is null, "disp: withdrawn");
            Near(be.Value(1, "Opacity"), 1.0, 0, "disp: final value");
            Check(be.Stops == 1 && be.Sets == 1, "disp: stop+set counts");
        }
        { // a changed snapshot REPLACES the animation, never duplicates it; pause = hold the pose
            var be = new SimBackend();
            var probe = new StaticCapabilityProbe();
            var disp = new CompositionDispatcher(probe, be);
            disp.Submit(Snap(OpacityKf()));
            be.Clock = 0.3;
            disp.Submit(Snap(OpacityKf(), 0.3, true, 2.0));
            Check(be.StartKf == 2 && disp.LiveAnimationCount() == 1, "disp: replace");
            disp.Submit(Snap(OpacityKf(), 0.3, false));
            Check(disp.LiveAnimationCount() == 0 && be.Stops == 1, "disp: pause holds");
            double held = be.Value(1, "Opacity");
            be.Clock = 0.8;
            Near(be.Value(1, "Opacity"), held, 0, "disp: held frozen");
            Near(held, OpacityKf().Evaluate(0.3)["opacity"].Value, 1e-9, "disp: held equals pose");
        }
        { // ownership handoff: the old animation stops before the new one starts; no jump
            var be = new SimBackend();
            var probe = new StaticCapabilityProbe();
            var disp = new CompositionDispatcher(probe, be);
            var tlA = TL(Nodes.Parallel(new Node[] { Nodes.Animate(new Track("opacity", 0).To(1, 1.0)), Nodes.Animate(new Track("offsetX", 0).To(10, 1.0)) }));
            var snapA = Snap(tlA);
            snapA.Id = 1;
            disp.Submit(snapA);
            be.Clock = 0.2;
            double beforeV = be.Value(1, "Opacity");
            // A loses opacity: resubmit A owning only offsetX (the controller core's
            // ownership change, emulated here with a hand-built snapshot).
            var snapA2 = Snap(tlA, 0.2);
            snapA2.Id = 1;
            snapA2.OwnedProperties = new List<string> { "offsetX" };
            disp.Submit(snapA2);
            // B retargets opacity, seeded from the current compositor value.
            var snapB = new ControllerSnapshot { Id = 2, Target = 1, ClockTime = be.Clock };
            snapB.OwnedProperties = new List<string> { "opacity" };
            snapB.Overrides.Add(new SpringOverrideInfo
            {
                Property = "opacity", Params = KSp, From = beforeV, FromVelocity = 0, Target = 0.0, StartClock = be.Clock,
            });
            disp.Submit(snapB);
            int stopIdx = be.IndexOf("stop Opacity");
            int startIdx = be.IndexOf("start-spring Opacity");
            Check(stopIdx >= 0 && startIdx > stopIdx, "disp: stop before start");
            Near(be.Value(1, "Opacity"), beforeV, 1e-9, "disp: no jump at handoff");
            Check(disp.LiveAnimationCount() == 2, "disp: A keeps offsetX, B owns opacity");
            disp.Withdraw(2, EndReason.Cancelled);
            disp.Withdraw(1, EndReason.Cancelled);
            Check(disp.LiveAnimationCount() == 0, "disp: all withdrawn");
        }
        { // Apply() writes only app-thread properties; compositor paths are never written by Apply
            var be = new SimBackend();
            var probe = new StaticCapabilityProbe();
            var disp = new CompositionDispatcher(probe, be);
            var tl = TL(Nodes.Parallel(new Node[]
            {
                Nodes.Animate(new Track("foo", 0).To(10, 0.5, KEase).Hold(0.2)),
                Nodes.Animate(new Track("opacity", 0).To(1, 1.0)),
            }));
            disp.Submit(Snap(tl));
            var golden = tl.Evaluate(0.25);
            disp.Apply(1, golden);
            Check(be.Count("set foo") == 1, "disp: Apply writes app-thread key");
            Check(be.Count("set Opacity") == 0, "disp: Apply never writes compositor path");
            Near(be.Value(1, "foo"), golden["foo"].Value, 1e-9, "disp: Apply value equals golden");
            disp.Withdraw(1, EndReason.Completed);
            Check(be.Count("set Opacity") == 1, "disp: completion sets the final value once");
        }
    }

    private static int Main()
    {
        TestPurePlans();
        TestFallbacks();
        TestTimingAndHolds();
        TestOverdampedGate();
        TestPeriodPositiveGate();
        TestS1RemapV2();
        TestDispatcherIsolated();
        Console.WriteLine($"{_checks} checks, {_fail} failures");
        return _fail == 0 ? 0 : 1;
    }
}
