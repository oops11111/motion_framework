// MF-02 backend-specific checks (design §9 step 5): the dispatcher paths
// no hand-written probe can exercise — fallback gates, ownership,
// Withdraw semantics, and controller readback through the real WinRT
// backend. Backend-only by nature: there is no direct counterpart, so
// this probe runs in one mode only (no dual-run).
//
// Cells (single run, no re-runs, FAILs retained):
//   FB1 unmapped property -> AppThread, no animation, Apply writes scalar
//   FB2 512 segments (513 keys) -> AppThread, no animation, Apply writes
//   FB3 spring response<=0 -> AppThread, no animation, Apply writes
//   HOLD paused snapshot -> Hold, SetValue writes the pose, no animation
//   OWN1 handoff: B's override replaces A's on the same path (count stays 1)
//   OWN2 withdrawing a controller that does not own the path is a no-op
//   WD1 Withdraw(Completed) ends exactly on the final value
//   WD2 Withdraw(Cancelled) freezes the value mid-flight (K5)
//   CTRL P/R/V: TryGetAnimationController readback matches the assigned
//     Progress/PlaybackRate (tolerance 0.05 on Progress: it advances)
//   CTRL0 record-only: the no-controller plan still exposes the
//     compositor's default controller (0059 finding); no gate.
//
// Verdict: PASS iff all 11 gated checks pass. Calibration failure
// (no cx0) => INVALID, as in the other probes.
// Artifact: win_backend_raw.txt.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using FluidMotion.Composition;
using FluidMotion.Composition.WinRt;

namespace MotionSoftDemo;

public sealed partial class MainPage
{
    private async Task RunBackendProbe()
    {
        if (_suiteRunning || _comp is null || _visual is null) return;
        _suiteRunning = true; MeasureButton.IsEnabled = false;
        string artDir = DevLog.Directory();
        Directory.CreateDirectory(artDir);
        string artPath = Path.Combine(artDir, "win_backend_raw.txt");
        var art = new StreamWriter(artPath, false, new UTF8Encoding(false));
        void Both(string s) { Log(s); art.WriteLine(s); art.Flush(); }
        Both("# win_backend_raw.txt — MF-02 backend-specific checks probe");
        Both("# wall=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "; OS=" + Environment.OSVersion.Version);
        Both("# CELLS FB1 unmapped / FB2 513 keys / FB3 response<=0 / HOLD paused / OWN1 handoff / OWN2 withdraw-other no-op / WD1 Withdraw(Completed) / WD2 Withdraw(Cancelled) / CTRL P,R,V readback / CTRL0 default-controller record-only");
        Both("# VERDICT rule: all 11 gated checks pass; no-calibration => INVALID");
        Both("# MODE backend-only (dispatcher + WinRT backend; no direct counterpart)");
        try
        {
            var hwnd = Process.GetCurrentProcess().MainWindowHandle;
            if (hwnd != IntPtr.Zero) { ShowWindow(hwnd, 9); SetForegroundWindow(hwnd); }
            await DwmFlushProbe(120);
            Both($"DwmFlushVerdict={_dwmFlushVerdict}");
            SetMode(true, "backend-probe");
            CompReset(0, "backend start"); await Task.Delay(300);
            hwnd = Process.GetCurrentProcess().MainWindowHandle;
            Both($"WGC start hr=0x{MfProbe.mf_cap_start(hwnd):X8}");
            // Settle AFTER capture start so pre-calibration captures exist
            // (patch 0023 lesson).
            CompReset(0, "backend cal settle"); await Task.Delay(400);
            // px/dip calibration, same as MAPTEST/S1/S2/S3/S4/S5/K2/K1: 0 -> 37 dips,
            // medians of the last few captures in each window (patch 0026).
            var calQ0 = Qpc; CompReset(37, "backend cal"); await Task.Delay(400); var calQ1 = Qpc;
            CompReset(0, "backend cal end"); await Task.Delay(500);
            var cc = ReadCaptures().Where(c => c.N > 50).ToList();
            var preCal = cc.Where(c => c.QpcArrive < calQ0).Select(c => c.Cx).ToList();
            var midCal = cc.Where(c => c.QpcArrive >= calQ0 && c.QpcArrive < calQ1).Select(c => c.Cx).ToList();
            double cx0 = preCal.Count > 0 ? MedianS1(preCal.Skip(Math.Max(0, preCal.Count - 5)).ToList()) : double.NaN;
            double cx37 = midCal.Count > 0 ? MedianS1(midCal.Skip(Math.Max(0, midCal.Count - 5)).ToList()) : double.NaN;
            double pxPerDip = (double.IsNaN(cx0) || double.IsNaN(cx37)) ? double.NaN : (cx37 - cx0) / 37.0;
            Both($"cal cx0={F(cx0, 3)} cx37={F(cx37, 3)} pxPerDip={F(pxPerDip, 4)} nPre={preCal.Count} nMid={midCal.Count}");

            int passes = 0, total = 0;
            if (double.IsNaN(cx0) || pxPerDip <= 0)
            {
                Both("BACKEND VERDICT=INVALID reason=no-calibration");
            }
            else
            {
                var probe = new StaticCapabilityProbe();
                probe.Add("offsetX", new[] { "Translation.X" });
                probe.Add("opacity", new[] { "Opacity" });
                var planner = new CompositionLoweringPlanner(probe);
                var dispatcher = new CompositionDispatcher(probe, new WinRtCompositorBackend(_comp!, _ => _visual));

                void Check(string name, bool ok, string detail)
                {
                    total++;
                    Both($"CHECK {name} {detail} {(ok ? "PASS" : "FAIL")}");
                    if (ok) passes++;
                }

                double MedWindow(long qFrom, long qTo)
                {
                    var xs = ReadCaptures().Where(c => c.N > 50 && c.QpcArrive > qFrom && c.QpcArrive <= qTo)
                        .Select(c => (c.Cx - cx0) / pxPerDip).ToList();
                    return xs.Count > 0 ? MedianS1(xs) : double.NaN;
                }

                string RawWindow(long qFrom, long qTo)
                {
                    var ps = ReadCaptures().Where(c => c.N > 50 && c.QpcArrive > qFrom && c.QpcArrive <= qTo)
                        .Select(c => (t: SecSince(qFrom, c.QpcArrive), x: (c.Cx - cx0) / pxPerDip)).OrderBy(p => p.t).ToList();
                    return ps.Count > 0 ? string.Join(" ", ps.Select(p => $"{F(p.t * 1000, 0)}:{F(p.x, 2)}")) : "(no samples)";
                }

                double PropX()
                {
                    if (_visual!.Properties.TryGetVector3("Translation", out var v) == CompositionGetValueStatus.Succeeded) return v.X;
                    return double.NaN;
                }

                double PropScalar(string name)
                {
                    if (_visual!.Properties.TryGetScalar(name, out var v) == CompositionGetValueStatus.Succeeded) return v;
                    return double.NaN;
                }

                ControllerSnapshot SnapOverride(ulong id, double from, double target)
                {
                    var s = new ControllerSnapshot { Id = id, Target = 1, ClockTime = 0, Playing = true };
                    s.OwnedProperties.Add("offsetX");
                    s.Overrides.Add(new SpringOverrideInfo { Property = "offsetX", Params = new FluidMotion.Composition.SpringParams(0.5, 0.78), From = from, FromVelocity = 0, Target = target, StartClock = 0 });
                    return s;
                }

                // FB1: unmapped property -> AppThread, no animation, Apply writes.
                {
                    var track = new Track("nope", 0);
                    track.To(240, 1.0);
                    var snap = new ControllerSnapshot { Id = 11, Target = 1, ClockTime = 0, Position = 0, Rate = 1, Playing = true };
                    snap.Timeline = new Timeline(new TrackNode(track));
                    snap.OwnedProperties.Add("nope");
                    LoweringPlan plan = planner.Plan(snap);
                    PropertyPlan? pp = plan.Find("nope");
                    dispatcher.Submit(snap);
                    var m = new SampleMap { ["nope"] = new Sample(123.0, 0.0) };
                    dispatcher.Apply(1, m);
                    double got = PropScalar("nope");
                    bool ok = pp is not null && pp.Kind == PlanKind.AppThread
                        && pp.Reason is not null && pp.Reason.Contains("no compositor mapping")
                        && dispatcher.LiveAnimationCount() == 0 && Math.Abs(got - 123.0) <= 0.01;
                    Check("fb-unmapped", ok, $"kind={pp?.Kind} reason={pp?.Reason} live={dispatcher.LiveAnimationCount()} scalar={F(got, 2)}");
                    dispatcher.Withdraw(11, EndReason.Cancelled);
                }

                // FB2: 512 segments (513 keys) -> AppThread, no animation, Apply writes.
                {
                    var track = new Track("offsetX", 0);
                    for (int i = 1; i <= 512; i++) track.To(i, 0.01);
                    var snap = new ControllerSnapshot { Id = 12, Target = 1, ClockTime = 0, Position = 0, Rate = 1, Playing = true };
                    snap.Timeline = new Timeline(new TrackNode(track));
                    snap.OwnedProperties.Add("offsetX");
                    LoweringPlan plan = planner.Plan(snap);
                    PropertyPlan? pp = plan.Find("offsetX");
                    dispatcher.Submit(snap);
                    var m = new SampleMap { ["offsetX"] = new Sample(77.0, 0.0) };
                    dispatcher.Apply(1, m);
                    double got = PropX();
                    bool ok = pp is not null && pp.Kind == PlanKind.AppThread
                        && pp.Reason is not null && pp.Reason.Contains("too many keyframes")
                        && dispatcher.LiveAnimationCount() == 0 && Math.Abs(got - 77.0) <= 0.01;
                    Check("fb-too-many-keyframes", ok, $"kind={pp?.Kind} reason={pp?.Reason} live={dispatcher.LiveAnimationCount()} propX={F(got, 2)}");
                    dispatcher.Withdraw(12, EndReason.Cancelled);
                }

                // FB3: spring response<=0 -> AppThread, no animation, Apply writes.
                {
                    var snap = new ControllerSnapshot { Id = 13, Target = 1, ClockTime = 0, Playing = true };
                    snap.OwnedProperties.Add("offsetX");
                    snap.Overrides.Add(new SpringOverrideInfo { Property = "offsetX", Params = new FluidMotion.Composition.SpringParams(0, 0.78), From = 0, FromVelocity = 0, Target = 240, StartClock = 0 });
                    LoweringPlan plan = planner.Plan(snap);
                    PropertyPlan? pp = plan.Find("offsetX");
                    dispatcher.Submit(snap);
                    var m = new SampleMap { ["offsetX"] = new Sample(55.0, 0.0) };
                    dispatcher.Apply(1, m);
                    double got = PropX();
                    bool ok = pp is not null && pp.Kind == PlanKind.AppThread
                        && pp.Reason is not null && pp.Reason.Contains("must be > 0")
                        && dispatcher.LiveAnimationCount() == 0 && Math.Abs(got - 55.0) <= 0.01;
                    Check("fb-response-zero", ok, $"kind={pp?.Kind} reason={pp?.Reason} live={dispatcher.LiveAnimationCount()} propX={F(got, 2)}");
                    dispatcher.Withdraw(13, EndReason.Cancelled);
                }

                // HOLD: paused snapshot -> Hold, SetValue writes the pose, no animation.
                {
                    var track = new Track("offsetX", 0);
                    track.To(240, 1.0);
                    var snap = new ControllerSnapshot { Id = 14, Target = 1, ClockTime = 0, Position = 0.5, Rate = 1, Playing = false };
                    snap.Timeline = new Timeline(new TrackNode(track));
                    snap.OwnedProperties.Add("offsetX");
                    LoweringPlan plan = planner.Plan(snap);
                    PropertyPlan? pp = plan.Find("offsetX");
                    dispatcher.Submit(snap);
                    double got = PropX();
                    bool ok = pp is not null && pp.Kind == PlanKind.Hold && Math.Abs(pp.HoldValue - 120.0) <= 0.01
                        && dispatcher.LiveAnimationCount() == 0 && Math.Abs(got - 120.0) <= 0.01;
                    Check("hold-paused", ok, $"kind={pp?.Kind} hold={F(pp?.HoldValue ?? double.NaN, 2)} live={dispatcher.LiveAnimationCount()} propX={F(got, 2)}");
                    dispatcher.Withdraw(14, EndReason.Cancelled);
                }

                // OWN1 handoff + OWN2 withdrawing a non-owner is a no-op.
                {
                    CompReset(0, "backend own zero"); await Task.Delay(300);
                    long qA = Qpc;
                    dispatcher.Submit(SnapOverride(1, 0, 240));
                    await Task.Delay(600);
                    double medA = MedWindow(qA, Qpc);
                    Both($"RAW own-a n/a {RawWindow(qA, Qpc)}");
                    if (double.IsNaN(medA))
                    {
                        Check("own-handoff", false, "reason=no-samples medA=NaN");
                        Check("own-noop-withdraw-other", false, "reason=no-samples skipped");
                        dispatcher.Withdraw(1, EndReason.Cancelled);
                    }
                    else
                    {
                        long qB = Qpc;
                        dispatcher.Submit(SnapOverride(2, medA, 0));
                        bool count1 = dispatcher.LiveAnimationCount() == 1;
                        await Task.Delay(1200);
                        double medB = MedWindow(qB, Qpc);
                        Both($"RAW own-b n/a {RawWindow(qB, Qpc)}");
                        Check("own-handoff", count1 && medA > 100 && Math.Abs(medB) <= 5, $"medA={F(medA, 2)} liveAfterB={dispatcher.LiveAnimationCount()} medB={F(medB, 2)}");
                        // A no longer owns the path: withdrawing A must not stop B.
                        dispatcher.Withdraw(1, EndReason.Cancelled);
                        bool count2 = dispatcher.LiveAnimationCount() == 1;
                        long qW2 = Qpc;
                        await Task.Delay(400);
                        double medB2 = MedWindow(qW2, Qpc);
                        Check("own-noop-withdraw-other", count2 && Math.Abs(medB2) <= 5, $"liveAfterWithdrawA={dispatcher.LiveAnimationCount()} medB2={F(medB2, 2)}");
                        dispatcher.Withdraw(2, EndReason.Cancelled);
                    }
                    CompReset(0, "backend own end"); await Task.Delay(300);
                }

                // WD1: Withdraw(Completed) ends exactly on the final value.
                {
                    CompReset(0, "backend wd1 zero"); await Task.Delay(300);
                    dispatcher.Submit(SnapOverride(3, 0, 240));
                    await Task.Delay(1200);
                    long qW1 = Qpc;
                    dispatcher.Withdraw(3, EndReason.Completed);
                    bool count0 = dispatcher.LiveAnimationCount() == 0;
                    await Task.Delay(500);
                    double medW1 = MedWindow(qW1, Qpc);
                    double pxW1 = PropX();
                    Both($"RAW wd1 n/a {RawWindow(qW1, Qpc)}");
                    Check("withdraw-completed-holds-final", count0 && Math.Abs(medW1 - 240) <= 2 && Math.Abs(pxW1 - 240) <= 0.5, $"live={dispatcher.LiveAnimationCount()} med={F(medW1, 2)} propX={F(pxW1, 2)}");
                    CompReset(0, "backend wd1 end"); await Task.Delay(300);
                }

                // WD2: Withdraw(Cancelled) freezes the value mid-flight (K5).
                {
                    CompReset(0, "backend wd2 zero"); await Task.Delay(300);
                    dispatcher.Submit(SnapOverride(4, 0, 240));
                    await Task.Delay(200);
                    long qS = Qpc;
                    dispatcher.Withdraw(4, EndReason.Cancelled);
                    bool count0 = dispatcher.LiveAnimationCount() == 0;
                    await Task.Delay(250);
                    double medW2a = MedWindow(qS, Qpc);
                    long qS2 = Qpc;
                    await Task.Delay(250);
                    double medW2b = MedWindow(qS2, Qpc);
                    Both($"RAW wd2 n/a {RawWindow(qS, Qpc)}");
                    Check("withdraw-cancelled-freezes", count0 && Math.Abs(medW2a - medW2b) <= 2 && medW2a > 40 && medW2a < 210, $"live={dispatcher.LiveAnimationCount()} medA={F(medW2a, 2)} medB={F(medW2b, 2)}");
                    CompReset(0, "backend wd2 end"); await Task.Delay(300);
                }

                // CTRL: controller readback through TryGetAnimationController.
                {
                    var cells = new[] { ("P", 0.5, 1.0, false, 0.5, 1.0), ("R", 0.0, 2.0, false, 0.0, 2.0), ("V", 1.0, 1.0, true, 1.0, -1.0) };
                    foreach (var (cell, pos, rate, rev, expProg, expRate) in cells)
                    {
                        CompReset(0, $"backend ctrl {cell} zero"); await Task.Delay(300);
                        var track = new Track("offsetX", 0);
                        track.To(240, 1.0);
                        var snap = new ControllerSnapshot { Id = 5, Target = 1, ClockTime = 0, Position = pos, Rate = rate, Reversed = rev, Playing = true };
                        snap.Timeline = new Timeline(new TrackNode(track));
                        snap.OwnedProperties.Add("offsetX");
                        dispatcher.Submit(snap);
                        var ctrl = _visual!.TryGetAnimationController("Translation.X");
                        bool ok = ctrl is not null && Math.Abs(ctrl.Progress - expProg) <= 0.05 && Math.Abs(ctrl.PlaybackRate - expRate) <= 1e-6;
                        Check($"ctrl-{cell}-readback", ok, $"ctrl={(ctrl is null ? "null" : $"Progress={F(ctrl.Progress, 4)} rate={F(ctrl.PlaybackRate, 4)}")} expectProgress={F(expProg, 2)} expectRate={F(expRate, 2)}");
                        dispatcher.Withdraw(5, EndReason.Cancelled);
                        CompReset(0, $"backend ctrl {cell} end"); await Task.Delay(200);
                    }
                    // CTRL0 record-only: the no-controller plan still exposes
                    // the compositor's default controller (0059 finding).
                    CompReset(0, "backend ctrl0 zero"); await Task.Delay(300);
                    var track0 = new Track("offsetX", 0);
                    track0.To(240, 1.0);
                    var snap0 = new ControllerSnapshot { Id = 5, Target = 1, ClockTime = 0, Position = 0, Rate = 1, Playing = true };
                    snap0.Timeline = new Timeline(new TrackNode(track0));
                    snap0.OwnedProperties.Add("offsetX");
                    dispatcher.Submit(snap0);
                    var ctrl0 = _visual!.TryGetAnimationController("Translation.X");
                    Both($"CTRL0 record-only ctrl={(ctrl0 is null ? "null" : $"Progress={F(ctrl0.Progress, 4)} rate={F(ctrl0.PlaybackRate, 4)}")} (default controller exposed by the compositor; no gate)");
                    dispatcher.Withdraw(5, EndReason.Cancelled);
                    CompReset(0, "backend ctrl0 end"); await Task.Delay(200);
                }

                Both($"BACKEND VERDICT={(passes == total ? "PASS" : "FAIL")} passes={passes}/{total}");
            }
            Both("===== BACKEND DONE =====");
            art.Close();
            Log($"Backend probe wrote {artPath}");
            try { MfProbe.mf_cap_stop(); } catch { }
        }
        catch (Exception ex)
        {
            Both("BACKEND EXCEPTION " + ex);
            try { art.Close(); } catch { }
            try { MfProbe.mf_cap_stop(); } catch { }
        }
        finally
        {
            _suiteRunning = false; MeasureButton.IsEnabled = true; FlushLog();
            try { CloseMainWindowSoon(); } catch { }
        }
    }
}
