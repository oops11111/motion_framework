// Module 7 / MF-02 — real capability probe.
//
// The plan (docs/module7-plan.md, Scope item 2) requires "a
// real capability probe replacing the all-on defaults,
// using ApiInformation presence checks, recording the OS
// build each probe ran on". Until now the only
// implementation is StaticCapabilityProbe in the frozen
// code/composition.h, whose all-on defaults
// (springNaturalMotion, cubicBezier, bezierOvershoot all
// true, maxKeyframes 512) carry the comment "Module 7
// supplies a real probe (API presence checks via
// ApiInformation: unverified)", and no ApiInformation call
// exists anywhere in the tree. The S/K probes verified
// BEHAVIOR (S1 period, S2 damping, K2 overshoot, K3
// controller, ...); this probe verifies PRESENCE + minimal
// exercise and records the four Capabilities fields with
// the OS build in one CAPS line, so the defaults can be
// checked against a real machine instead of assumed.
//
// Presence queries MUST name the namespace the code actually
// exercises (Microsoft.UI.Composition, the WinUI 3 /
// Windows App SDK projection). Patch 0049 queried
// Windows.UI.Composition and its SpringScalarAnimation
// type check returned False while the method check
// returned True -- the two namespaces are not equivalent
// for presence purposes, and that FAIL (3/4) stands as
// recorded. Patch 0050 re-queried Microsoft.UI and got
// the SAME split (type False, method True), while the
// other two types returned True/True -- two rounds of
// evidence that IsTypePresent is NOT a reliable gate for
// SpringScalarAnimation in this environment, although
// the type is demonstrably usable (every spring probe,
// S1/S2/S5, creates and runs it on this same machine).
// That FAIL (3/4) also stands as recorded. From this
// patch on, presence is RECORDED, not gating: the
// exercise is always attempted, and for an activatable
// WinRT type a successful factory call IS the presence
// proof (an absent type throws). A throw or a failed
// exercise FAILs the capability by name.
// Four checks, each presence-then-exercise; a check that
// fails records its reason and the rest still run:
//   SPRING: IsTypePresent SpringScalarAnimation +
//     IsMethodPresent Compositor.CreateSpringScalarAnimation;
//     create, set Period/DampingRatio/FinalValue, read back,
//     start, observe motion > 1 dip, stop.
//   BEZIER: IsTypePresent CubicBezierEasingFunction +
//     IsMethodPresent CreateCubicBezierEasingFunction;
//     create an in-range easing, 2-keyframe animation,
//     Duration readback, start, observe motion, stop.
//   OVERSHOOT: create an easing with y outside [0,1]
//     (0.2,-0.5)-(0.8,1.5, the K2 shape) without throw,
//     start one trial, coarse one-sided gate peak-settled
//     > 5 dips. This is a CAPABILITY confirmation, NOT a
//     re-verification of K2's +/-2-dip measurement (0038
//     PASS stands on its own evidence).
//   KEYFRAMES: IsTypePresent ScalarKeyFrameAnimation +
//     IsMethodPresent CreateScalarKeyFrameAnimation;
//     insert 512 keyframes (ramp 0->240, 1.0s), Duration
//     readback, start, observe motion, stop. maxKeyframes
//     is a planner-side gate (segments+1 > cap falls back),
//     not a documented OS limit: 512 inserted+started
//     without throw is LOWER-BOUND evidence only; the true
//     OS maximum is not measured and is not claimed.
// VERDICT=PASS iff all four checks succeed; any false
// capability FAILs by name, because the planner assumes
// all-on. Motion checks use the standard WGC + 0/37
// median calibration and one fresh-zero PollStable
// (S4 0036), differenced. No controller is exercised:
// AnimationController is not a Capabilities field (K3
// verified it behaviorally in 0043).
// Flag: --cap-probe / MF_CAP_PROBE=1.
// Log: m67_cap_ui.txt. Artifact: win_cap_raw.txt.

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
using Windows.Foundation.Metadata;

namespace MotionSoftDemo;

public sealed partial class MainPage
{
    private async Task RunCapProbe()
    {
        if (_suiteRunning || _comp is null || _visual is null) return;
        _suiteRunning = true; MeasureButton.IsEnabled = false;
        string artDir = DevLog.Directory();
        Directory.CreateDirectory(artDir);
        string artPath = Path.Combine(artDir, "win_cap_raw.txt");
        var art = new StreamWriter(artPath, false, new UTF8Encoding(false));
        void Both(string s) { Log(s); art.WriteLine(s); art.Flush(); }
        Both("# win_cap_raw.txt — MF-02 real capability probe (ApiInformation presence + exercise)");
        Both("# wall=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "; OS=" + Environment.OSVersion.Version);
        Both("# CHECKS springNaturalMotion / cubicBezier / bezierOvershoot / maxKeyframes(512); presence recorded (not gating), exercise decides; CAPS line records OS build + four fields");
        Both("# VERDICT rule: PASS iff all four exercises succeed; presence values recorded only; a failed exercise FAILs by name; no-calibration => INVALID");
        try
        {
            var hwnd = Process.GetCurrentProcess().MainWindowHandle;
            if (hwnd != IntPtr.Zero) { ShowWindow(hwnd, 9); SetForegroundWindow(hwnd); }
            await DwmFlushProbe(120);
            Both($"DwmFlushVerdict={_dwmFlushVerdict}");
            SetMode(true, "cap-probe");
            CompReset(0, "cap start"); await Task.Delay(300);
            hwnd = Process.GetCurrentProcess().MainWindowHandle;
            Both($"WGC start hr=0x{MfProbe.mf_cap_start(hwnd):X8}");
            // Settle AFTER capture start so pre-calibration captures exist
            // (patch 0023 lesson).
            CompReset(0, "cap cal settle"); await Task.Delay(400);
            // px/dip calibration, same as MAPTEST/S1/S2/S3/S4/S5/K2/K1/K3/K4/K5: 0 -> 37 dips,
            // medians of the last few captures in each window (patch 0026).
            var calQ0 = Qpc; CompReset(37, "cap cal"); await Task.Delay(400); var calQ1 = Qpc;
            CompReset(0, "cap cal end"); await Task.Delay(500);
            var cc = ReadCaptures().Where(c => c.N > 50).ToList();
            var preCal = cc.Where(c => c.QpcArrive < calQ0).Select(c => c.Cx).ToList();
            var midCal = cc.Where(c => c.QpcArrive >= calQ0 && c.QpcArrive < calQ1).Select(c => c.Cx).ToList();
            double cx0 = preCal.Count > 0 ? MedianS1(preCal.Skip(Math.Max(0, preCal.Count - 5)).ToList()) : double.NaN;
            double cx37 = midCal.Count > 0 ? MedianS1(midCal.Skip(Math.Max(0, midCal.Count - 5)).ToList()) : double.NaN;
            double pxPerDip = (double.IsNaN(cx0) || double.IsNaN(cx37)) ? double.NaN : (cx37 - cx0) / 37.0;
            Both($"cal cx0={F(cx0,3)} cx37={F(cx37,3)} pxPerDip={F(pxPerDip,4)} nPre={preCal.Count} nMid={midCal.Count}");
            string osBuild = Environment.OSVersion.Version.ToString();

            bool TypePresent(string name)
            {
                try { return ApiInformation.IsTypePresent(name); }
                catch (Exception ex) { Both($"ApiInformation IsTypePresent({name}) THROW {ex.GetType().Name}"); return false; }
            }
            bool MethodPresent(string type, string method)
            {
                try { return ApiInformation.IsMethodPresent(type, method); }
                catch (Exception ex) { Both($"ApiInformation IsMethodPresent({type}.{method}) THROW {ex.GetType().Name}"); return false; }
            }

            if (double.IsNaN(cx0) || pxPerDip <= 0)
            {
                Both("CAP VERDICT=INVALID reason=no-calibration");
            }
            else
            {
                // Poll-until-stable helper (S4 0036/0037): median of
                // the last 5 captures after the reset, requiring 3
                // consecutive FRESH medians (newest capture
                // advancing) spanning <= 0.5 dips.
                async Task<(double medDip, double medPx, int waitedMs, bool stable)> PollStable(long qAfterReset)
                {
                    long t0 = Stopwatch.GetTimestamp();
                    var recent = new List<double>();
                    long lastNewest = -1;
                    double lastMedDip = double.NaN, lastMedPx = double.NaN;
                    while (true)
                    {
                        await Task.Delay(50);
                        var caps = ReadCaptures().Where(c => c.N > 50 && c.QpcArrive >= qAfterReset).OrderBy(c => c.QpcArrive).TakeLast(5).ToList();
                        if (caps.Count == 5 && caps[caps.Count - 1].QpcArrive > lastNewest)
                        {
                            lastNewest = caps[caps.Count - 1].QpcArrive;
                            lastMedDip = MedianS1(caps.Select(c => (c.Cx - cx0) / pxPerDip).ToList());
                            lastMedPx = MedianS1(caps.Select(c => c.Cx).ToList());
                            recent.Add(lastMedDip);
                            if (recent.Count > 3) recent.RemoveAt(0);
                            if (recent.Count == 3 && recent.Max() - recent.Min() <= 0.5)
                                return (lastMedDip, lastMedPx, (int)((Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency), true);
                        }
                        if ((Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency >= 3000)
                            return (lastMedDip, lastMedPx, (int)((Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency), false);
                    }
                }
                CompReset(0, "cap zero");
                long qZero = Qpc;
                var (zeroDip, zeroPx, zeroWait, zeroStable) = await PollStable(qZero);
                Both($"ZERO waitedMs={zeroWait} zero={F(zeroDip, 2)} zeroPx={F(zeroPx, 2)} stable={zeroStable}");
                if (!zeroStable || double.IsNaN(zeroDip))
                {
                    Both("CAP VERDICT=INVALID reason=zero-not-stable");
                }
                else
                {
                    var failures = new List<string>();
                    bool springOk = false, bezierOk = false, overshootOk = false, keyframesOk = false;

                    // Observe helper: samples in [q0, qEnd], differenced.
                    List<(double t, double x)> Samples(long q0, long qEnd) =>
                        ReadCaptures().Where(c => c.N > 50 && c.QpcArrive >= q0 && c.QpcArrive <= qEnd)
                            .Select(c => (t: SecSince(q0, c.QpcArrive), x: (c.Cx - cx0) / pxPerDip))
                            .OrderBy(p => p.t).ToList();

                    // ---- SPRING ----
                    try
                    {
                        bool typeOk = TypePresent("Microsoft.UI.Composition.SpringScalarAnimation");
                        bool methodOk = MethodPresent("Microsoft.UI.Composition.Compositor", "CreateSpringScalarAnimation");
                        Both($"CHECK spring typePresent={typeOk} methodPresent={methodOk} presence-recorded-only");
                        // Exercise always attempted (see header).
                        {
                            var a = _comp!.CreateSpringScalarAnimation();
                            a.Period = TimeSpan.FromSeconds(0.32);
                            a.DampingRatio = 0.78f;
                            a.InitialValue = 0f;
                            a.FinalValue = 240f;
                            // FinalValue is float? (patch 0031 lesson):
                            // a null readback after assignment means the
                            // spring did not take the value.
                            bool finalOk = a.FinalValue.HasValue;
                            string rb = $"readback periodMs={F(a.Period.TotalMilliseconds, 0)} damping={F(a.DampingRatio, 2)} final={(finalOk ? F(a.FinalValue!.Value, 0) : "null")}";
                            long q0 = Qpc;
                            _visual!.StartAnimation("Translation.X", a);
                            await Task.Delay(600);
                            long qEnd = Qpc;
                            _visual!.StopAnimation("Translation.X");
                            CompReset(0, "cap spring end"); await Task.Delay(300);
                            var s = Samples(q0, qEnd);
                            double moved = s.Count > 0 ? s.Max(p => Math.Abs(p.x - zeroDip)) : double.NaN;
                            Both($"CHECK spring {rb} n={s.Count} maxMoved={F(moved, 2)} finalOk={finalOk}");
                            springOk = finalOk && !double.IsNaN(moved) && moved > 1.0;
                            if (!springOk) failures.Add("springNaturalMotion");
                        }

                    }
                    catch (Exception ex)
                    {
                        Both($"CHECK spring THROW {ex.GetType().Name}: {ex.Message}");
                        failures.Add("springNaturalMotion");
                        try { _visual!.StopAnimation("Translation.X"); CompReset(0, "cap spring throw-end"); await Task.Delay(300); } catch { }
                    }

                    // ---- BEZIER ----
                    try
                    {
                        bool typeOk = TypePresent("Microsoft.UI.Composition.CubicBezierEasingFunction");
                        bool methodOk = MethodPresent("Microsoft.UI.Composition.Compositor", "CreateCubicBezierEasingFunction");
                        Both($"CHECK bezier typePresent={typeOk} methodPresent={methodOk} presence-recorded-only");
                        // Exercise always attempted (see header).
                        {
                            var ease = _comp!.CreateCubicBezierEasingFunction(new Vector2(0.42f, 0f), new Vector2(1f, 1f));
                            var k = _comp!.CreateScalarKeyFrameAnimation();
                            k.InsertKeyFrame(0f, 0f);
                            k.InsertKeyFrame(1f, 240f, ease);
                            k.Duration = TimeSpan.FromSeconds(1.0);
                            string rb = $"readback durationMs={F(k.Duration.TotalMilliseconds, 0)}";
                            long q0 = Qpc;
                            _visual!.StartAnimation("Translation.X", k);
                            await Task.Delay(600);
                            long qEnd = Qpc;
                            _visual!.StopAnimation("Translation.X");
                            CompReset(0, "cap bezier end"); await Task.Delay(300);
                            var s = Samples(q0, qEnd);
                            double moved = s.Count > 0 ? s.Max(p => Math.Abs(p.x - zeroDip)) : double.NaN;
                            Both($"CHECK bezier {rb} n={s.Count} maxMoved={F(moved, 2)}");
                            bezierOk = !double.IsNaN(moved) && moved > 1.0;
                            if (!bezierOk) failures.Add("cubicBezier");
                        }

                    }
                    catch (Exception ex)
                    {
                        Both($"CHECK bezier THROW {ex.GetType().Name}: {ex.Message}");
                        failures.Add("cubicBezier");
                        try { _visual!.StopAnimation("Translation.X"); CompReset(0, "cap bezier throw-end"); await Task.Delay(300); } catch { }
                    }

                    // ---- OVERSHOOT (coarse capability confirmation only) ----
                    try
                    {
                        var ease = _comp!.CreateCubicBezierEasingFunction(new Vector2(0.2f, -0.5f), new Vector2(0.8f, 1.5f));
                        var k = _comp!.CreateScalarKeyFrameAnimation();
                        k.InsertKeyFrame(0f, 0f);
                        k.InsertKeyFrame(1f, 240f, ease);
                        k.Duration = TimeSpan.FromSeconds(1.0);
                        long q0 = Qpc;
                        _visual!.StartAnimation("Translation.X", k);
                        await Task.Delay(1600);
                        long qEnd = Qpc;
                        _visual!.StopAnimation("Translation.X");
                        CompReset(0, "cap overshoot end"); await Task.Delay(300);
                        var s = Samples(q0, qEnd);
                        var tail = s.Where(p => p.t >= 1.4).Select(p => p.x).ToList();
                        var peakSet = s.Where(p => p.t <= 1.3).Select(p => p.x).ToList();
                        double settled = tail.Count > 0 ? MedianS1(tail) : double.NaN;
                        double peak = peakSet.Count > 0 ? peakSet.Max() : double.NaN;
                        Both($"CHECK overshoot n={s.Count} peak={F(peak, 2)} settled={F(settled, 2)} over={F(peak - settled, 2)}");
                        overshootOk = !double.IsNaN(peak) && !double.IsNaN(settled) && (peak - settled) > 5.0;
                        if (!overshootOk) failures.Add("bezierOvershoot");
                    }
                    catch (Exception ex)
                    {
                        Both($"CHECK overshoot THROW {ex.GetType().Name}: {ex.Message}");
                        failures.Add("bezierOvershoot");
                        try { _visual!.StopAnimation("Translation.X"); CompReset(0, "cap overshoot throw-end"); await Task.Delay(300); } catch { }
                    }

                    // ---- KEYFRAMES (512) ----
                    try
                    {
                        bool typeOk = TypePresent("Microsoft.UI.Composition.ScalarKeyFrameAnimation");
                        bool methodOk = MethodPresent("Microsoft.UI.Composition.Compositor", "CreateScalarKeyFrameAnimation");
                        Both($"CHECK keyframes typePresent={typeOk} methodPresent={methodOk} presence-recorded-only");
                        // Exercise always attempted (see header).
                        {
                            var k = _comp!.CreateScalarKeyFrameAnimation();
                            for (int i = 0; i < 512; i++)
                                k.InsertKeyFrame((float)i / 511f, (float)(240.0 * i / 511.0));
                            k.Duration = TimeSpan.FromSeconds(1.0);
                            string rb = $"readback durationMs={F(k.Duration.TotalMilliseconds, 0)} inserted=512";
                            long q0 = Qpc;
                            _visual!.StartAnimation("Translation.X", k);
                            await Task.Delay(600);
                            long qEnd = Qpc;
                            _visual!.StopAnimation("Translation.X");
                            CompReset(0, "cap keyframes end"); await Task.Delay(300);
                            var s = Samples(q0, qEnd);
                            double moved = s.Count > 0 ? s.Max(p => Math.Abs(p.x - zeroDip)) : double.NaN;
                            Both($"CHECK keyframes {rb} n={s.Count} maxMoved={F(moved, 2)}");
                            keyframesOk = !double.IsNaN(moved) && moved > 1.0;
                            if (!keyframesOk) failures.Add("maxKeyframes");
                        }

                    }
                    catch (Exception ex)
                    {
                        Both($"CHECK keyframes THROW {ex.GetType().Name}: {ex.Message}");
                        failures.Add("maxKeyframes");
                        try { _visual!.StopAnimation("Translation.X"); CompReset(0, "cap keyframes throw-end"); await Task.Delay(300); } catch { }
                    }

                    Both($"CAPS osBuild={osBuild} springNaturalMotion={springOk.ToString().ToLowerInvariant()} cubicBezier={bezierOk.ToString().ToLowerInvariant()} bezierOvershoot={overshootOk.ToString().ToLowerInvariant()} maxKeyframesProbed=512 maxKeyframesOk={keyframesOk.ToString().ToLowerInvariant()}");
                    if (failures.Count == 0)
                        Both("CAP VERDICT=PASS passes=4/4");
                    else
                        Both($"CAP VERDICT=FAIL passes={4 - failures.Count}/4 failed={string.Join(",", failures)}");
                }
            }
            Both("===== CAP DONE =====");
            art.Close();
            Log($"Cap probe wrote {artPath}");
            try { MfProbe.mf_cap_stop(); } catch { }
        }
        catch (Exception ex)
        {
            Both("CAP EXCEPTION " + ex);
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
