// MF-02 flag probe (design §7): is Offset.X, the path in the C++
// capability table (composition.h:106 offsetX -> Offset.X), a viable
// lowering target on this demo, or does only Translation.X (the path
// every probe and hand-written demo path uses) carry the motion?
// No code in the demo has ever animated or set Offset.X (single
// mention in the whole file is the §7 comment); Offset is layout-owned
// until proven otherwise.
//
// Cells (single run, no re-runs, FAILs retained), 3 trials each:
//   SPR-T spring r=0.5 z=0.25 via Translation.X (control, S1 gates)
//   KEY-T linear keyframes 0->240 1.0s via Translation.X (control, K3 gates)
//   SPR-O same spring via Offset.X (same gates)
//   KEY-O same keyframes via Offset.X (same gates, absolute differencing:
//     Offset.X animations drive ABSOLUTE values, so samples are read as
//     animated Offset.X = differenced Cx + the at-rest Offset.X baseline
//     read once before any Offset animation; per-trial zero differencing
//     would be wrong here because each animation replaces the value)
// 0065: the KEY-T zero poll accepts only a stable median within 2 dips
// of the commanded reset value (0); timeout 3000ms unchanged.
// 0064: settle 300ms after CompReset before the KEY-T zero poll only;
// gates, tolerances, cells and the Offset absolute differencing unchanged.
// Verdict: PASS iff 12/12. A CONCLUSION line states only the observed
// asymmetry (or equivalence); it changes no code and settles no policy.
// Artifact: win_path_raw.txt.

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
    private async Task RunPathProbe()
    {
        if (_suiteRunning || _comp is null || _visual is null) return;
        _suiteRunning = true; MeasureButton.IsEnabled = false;
        string artDir = DevLog.Directory();
        Directory.CreateDirectory(artDir);
        string artPath = Path.Combine(artDir, "win_path_raw.txt");
        var art = new StreamWriter(artPath, false, new UTF8Encoding(false));
        void Both(string s) { Log(s); art.WriteLine(s); art.Flush(); }
        Both("# win_path_raw.txt — MF-02 Translation.X vs Offset.X flag probe");
        Both("# wall=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "; OS=" + Environment.OSVersion.Version);
        Both("# CELLS SPR-T / KEY-T (Translation.X controls) / SPR-O / KEY-O (Offset.X); 3 trials each");
        Both("# VERDICT rule: all 12 trials pass their S1/K3 gates; no-calibration => INVALID");
        Both("# MODE backend-only (dispatcher + WinRT backend; both paths through the same lowering)");
        try
        {
            var hwnd = Process.GetCurrentProcess().MainWindowHandle;
            if (hwnd != IntPtr.Zero) { ShowWindow(hwnd, 9); SetForegroundWindow(hwnd); }
            await DwmFlushProbe(120);
            Both($"DwmFlushVerdict={_dwmFlushVerdict}");
            SetMode(true, "path-probe");
            CompReset(0, "path start"); await Task.Delay(300);
            hwnd = Process.GetCurrentProcess().MainWindowHandle;
            Both($"WGC start hr=0x{MfProbe.mf_cap_start(hwnd):X8}");
            // Settle AFTER capture start so pre-calibration captures exist
            // (patch 0023 lesson).
            CompReset(0, "path cal settle"); await Task.Delay(400);
            // px/dip calibration, same as MAPTEST/S1/S2/S3/S4/S5/K2/K1: 0 -> 37 dips,
            // medians of the last few captures in each window (patch 0026).
            var calQ0 = Qpc; CompReset(37, "path cal"); await Task.Delay(400); var calQ1 = Qpc;
            CompReset(0, "path cal end"); await Task.Delay(500);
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
                Both("PATH VERDICT=INVALID reason=no-calibration");
            }
            else
            {
                // At-rest Offset.X baseline, read once before any Offset.X
                // animation has run. Layout owns this value; the probe only
                // reads it, never writes it.
                double offsetBase = _visual!.Offset.X;
                Both($"OFFSETBASE x={F(offsetBase, 2)} (visual.Offset.X at rest; record-only)");

                var probeT = new StaticCapabilityProbe();
                probeT.Add("offsetX", new[] { "Translation.X" });
                var plannerT = new CompositionLoweringPlanner(probeT);
                var dispatcherT = new CompositionDispatcher(probeT, new WinRtCompositorBackend(_comp!, _ => _visual));
                var probeO = new StaticCapabilityProbe();
                probeO.Add("offsetX", new[] { "Offset.X" });
                var plannerO = new CompositionLoweringPlanner(probeO);
                var dispatcherO = new CompositionDispatcher(probeO, new WinRtCompositorBackend(_comp!, _ => _visual));

                double tPred = 0.5 / Math.Sqrt(1 - 0.25 * 0.25);
                double tRival = 0.5 / (2 * Math.PI);
                const double tol = 0.05;

                // Poll-until-stable helper (S4 0036/0037, as in K3): median
                // of the last 5 captures after the reset, requiring 3
                // consecutive FRESH medians spanning <= 0.5 dips.
                // 0065: the poll accepts only a stable median near the
                // commanded reset value. In 0063/0064 it returned early on
                // a stale plateau (238.68, stable=True) because its three
                // medians overlap and it never compared the value against
                // the reset target.
                async Task<(double medDip, double medPx, int waitedMs, bool stable)> PollStablePath(long qAfterReset, double expectedDip)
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
                            if (recent.Count == 3 && recent.Max() - recent.Min() <= 0.5 && Math.Abs(lastMedDip - expectedDip) <= 2.0)
                                return (lastMedDip, lastMedPx, (int)((Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency), true);
                        }
                        if ((Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency >= 3000)
                            return (lastMedDip, lastMedPx, (int)((Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency), false);
                    }
                }

                // One spring trial, S1 gates. Timing only: peak intervals do
                // not depend on the differencing baseline.
                async Task RunSpringTrial(string label, CompositionLoweringPlanner planner, CompositionDispatcher dispatcher, string path, int k)
                {
                    total++;
                    try
                    {
                        CompReset(0, $"path {label} t={k}"); await Task.Delay(250);
                        long q0 = Qpc;
                        var snap = new ControllerSnapshot { Id = 1, Target = 1, ClockTime = 0 };
                        snap.OwnedProperties.Add("offsetX");
                        snap.Overrides.Add(new SpringOverrideInfo
                        {
                            Property = "offsetX",
                            // Fully qualified: MotionSoftDemo has its own
                            // SpringParams (MotionSystem.cs; 0061 lesson).
                            Params = new FluidMotion.Composition.SpringParams(0.5, 0.25),
                            From = 0, FromVelocity = 0, Target = 240, StartClock = 0,
                        });
                        LoweringPlan plan = planner.Plan(snap);
                        PropertyPlan? pp = plan.Find("offsetX");
                        if (pp is null || pp.Kind != PlanKind.CompositorSpring || !pp.Paths.Contains(path))
                            throw new InvalidOperationException($"path spring plan is not a compositor spring plan: {plan}");
                        dispatcher.Submit(snap);
                        await Task.Delay(1600);
                        var samples = ReadCaptures().Where(c => c.N > 50 && c.QpcArrive > q0).OrderBy(c => c.QpcArrive)
                            .Select(c => (t: SecSince(q0, c.QpcArrive), x: (c.Cx - cx0) / pxPerDip)).ToList();
                        CompReset(0, $"path {label} t={k} end");
                        Both($"RAW {label} t={k} n={samples.Count} " + string.Join(" ", samples.Select(s => $"{F(s.t * 1000, 2)}:{F(s.x, 2)}")));
                        var (peaks, intervals) = ExtractPeriodsPath(samples);
                        if (peaks.Count < 3 || intervals.Count < 2)
                        {
                            Both($"TRIAL {label} t={k} VERDICT=INVALID reason=insufficient-peaks peaks={peaks.Count}");
                            return;
                        }
                        double median = MedianS1(intervals);
                        double err = Math.Abs(median - tPred) / tPred;
                        bool pass = err <= tol;
                        if (pass) passes++;
                        Both($"TRIAL {label} t={k} VERDICT={(pass ? "PASS" : "FAIL")} medianInterval={F(median, 4)}s predicted={F(tPred, 4)}s rival={F(tRival, 4)}s err={F(err * 100, 2)}%");
                    }
                    catch (Exception ex)
                    {
                        Both($"TRIAL {label} t={k} VERDICT=FAIL reason=exception {ex.GetType().Name}: {ex.Message}");
                    }
                }

                // One keyframe trial, K3 gates. Translation cells difference
                // to the per-trial polled zero; Offset cells use absolute
                // animated values (differenced Cx + offsetBase).
                async Task RunKeyTrial(string label, CompositionLoweringPlanner planner, CompositionDispatcher dispatcher, string path, bool absolute, int k)
                {
                    total++;
                    try
                    {
                        double zeroDip = 0;
                        if (!absolute)
                        {
                            CompReset(0, $"path {label} t={k} zero");
                            // 0064 (S4 0037 lesson): let the reset present
                            // before polling the zero. In 0063 the poll
                            // read the previous trial's settled value
                            // (stable=True, 238.56) because the reset had
                            // not presented within the poll window.
                            await Task.Delay(300);
                            long qZero = Qpc;
                            var (zd, _, zw, zs) = await PollStablePath(qZero, 0.0);
                            Both($"ZERO {label} t={k} waitedMs={zw} zero={F(zd, 2)} stable={zs}");
                            if (!zs || double.IsNaN(zd))
                            {
                                Both($"TRIAL {label} t={k} FAIL reason=zero-not-stable");
                                return;
                            }
                            zeroDip = zd;
                        }
                        else
                        {
                            CompReset(0, $"path {label} t={k}"); await Task.Delay(300);
                        }
                        long q0 = Qpc;
                        var track = new Track("offsetX", 0);
                        track.To(240, 1.0);
                        var snap = new ControllerSnapshot { Id = 1, Target = 1, ClockTime = 0, Position = 0, Rate = 1, Playing = true };
                        snap.Timeline = new Timeline(new TrackNode(track));
                        snap.OwnedProperties.Add("offsetX");
                        LoweringPlan plan = planner.Plan(snap);
                        PropertyPlan? pp = plan.Find("offsetX");
                        if (pp is null || pp.Kind != PlanKind.CompositorKeyframes || !pp.Paths.Contains(path))
                            throw new InvalidOperationException($"path keyframe plan is not a compositor keyframe plan: {plan}");
                        dispatcher.Submit(snap);
                        await Task.Delay(2000);
                        long qEnd = Qpc;
                        CompReset(0, $"path {label} t={k} end");
                        await Task.Delay(300);
                        var samples = ReadCaptures().Where(c => c.N > 50 && c.QpcArrive >= q0 && c.QpcArrive <= qEnd)
                            .Select(c => (t: SecSince(q0, c.QpcArrive), x: (c.Cx - cx0) / pxPerDip + (absolute ? offsetBase : 0))).OrderBy(p => p.t).ToList();
                        string rawLine = samples.Count > 0
                            ? string.Join(" ", samples.Select(p => $"{F(p.t * 1000, 0)}:{F(p.x, 2)}"))
                            : "(no samples)";
                        Both($"RAW {label} t={k} n={samples.Count} zero={F(zeroDip, 2)} {rawLine}");
                        var settleSet = samples.Where(p => p.t >= 1.5).Select(p => p.x).ToList();
                        if (settleSet.Count < 3)
                        {
                            Both($"TRIAL {label} t={k} FAIL reason=no-settle-samples");
                            return;
                        }
                        double settled = MedianS1(settleSet);
                        double expectEnd = absolute ? 240.0 : zeroDip + 240.0;
                        double Model(double t) => (absolute ? 0.0 : zeroDip) + 240 * Math.Clamp(t, 0, 1);
                        double Rms(double tau)
                        {
                            var e = samples.Where(p => p.t - tau > 0 && p.t - tau < 1.05)
                                .Select(p => p.x - Model(p.t - tau)).ToList();
                            return e.Count < 5 ? double.NaN : Math.Sqrt(e.Average(z => z * z));
                        }
                        double bestTau = 0, bestRms = double.PositiveInfinity;
                        bool found = false;
                        for (int ms = -100; ms <= 100; ms++)
                        {
                            double r = Rms(ms / 1000.0);
                            if (!double.IsNaN(r) && r < bestRms) { bestRms = r; bestTau = ms / 1000.0; found = true; }
                        }
                        if (!found)
                        {
                            Both($"TRIAL {label} t={k} FAIL reason=no-rms-samples");
                            return;
                        }
                        bool ok = Math.Abs(settled - expectEnd) <= 2.0 && bestRms <= 3.0;
                        if (ok) passes++;
                        Both($"TRIAL {label} t={k} settled={F(settled, 2)} expectEnd={F(expectEnd, 2)} tau={F(bestTau * 1000, 0)}ms rms={F(bestRms, 2)} {(ok ? "PASS" : "FAIL")}");
                    }
                    catch (Exception ex)
                    {
                        Both($"TRIAL {label} t={k} VERDICT=FAIL reason=exception {ex.GetType().Name}: {ex.Message}");
                    }
                }

                // Translation controls first (Offset untouched), then Offset.
                for (int k = 0; k < 3; k++) await RunSpringTrial("SPR-T", plannerT, dispatcherT, "Translation.X", k);
                for (int k = 0; k < 3; k++) await RunKeyTrial("KEY-T", plannerT, dispatcherT, "Translation.X", false, k);
                for (int k = 0; k < 3; k++) await RunSpringTrial("SPR-O", plannerO, dispatcherO, "Offset.X", k);
                for (int k = 0; k < 3; k++) await RunKeyTrial("KEY-O", plannerO, dispatcherO, "Offset.X", true, k);

                dispatcherT.Withdraw(1, EndReason.Cancelled);
                dispatcherO.Withdraw(1, EndReason.Cancelled);
                _visual!.StopAnimation("Offset.X");
                CompReset(0, "path end"); await Task.Delay(300);

                Both($"PATH VERDICT={(passes == total ? "PASS" : "FAIL")} passes={passes}/{total}");
                Both($"CONCLUSION record-only: see the 12 TRIAL lines; Offset.X viable here iff SPR-O and KEY-O pass on the same gates as the Translation.X controls");
            }
            Both("===== PATH DONE =====");
            art.Close();
            Log($"Path probe wrote {artPath}");
            try { MfProbe.mf_cap_stop(); } catch { }
        }
        catch (Exception ex)
        {
            Both("PATH EXCEPTION " + ex);
            try { art.Close(); } catch { }
            try { MfProbe.mf_cap_stop(); } catch { }
        }
        finally
        {
            _suiteRunning = false; MeasureButton.IsEnabled = true; FlushLog();
            try { CloseMainWindowSoon(); } catch { }
        }
    }

    // Copy of the S1 peak extractor (same logic, suffixed name: the S1
    // member already exists on this partial class).
    private static (List<double> peaks, List<double> intervals) ExtractPeriodsPath(List<(double t, double x)> s)
    {
        var peaks = new List<double>();
        const double window = 0.35;
        const double minProminence = 4.0;
        for (int i = 1; i + 1 < s.Count; i++)
        {
            if (!(s[i].x > s[i - 1].x && s[i].x >= s[i + 1].x)) continue;
            double leftMin = s[i].x, rightMin = s[i].x;
            for (int j = i - 1; j >= 0 && s[i].t - s[j].t <= window; j--) leftMin = Math.Min(leftMin, s[j].x);
            for (int j = i + 1; j < s.Count && s[j].t - s[i].t <= window; j++) rightMin = Math.Min(rightMin, s[j].x);
            if (s[i].x - Math.Max(leftMin, rightMin) < minProminence) continue;
            double h = (s[i + 1].t - s[i - 1].t) / 2;
            double denom = s[i - 1].x - 2 * s[i].x + s[i + 1].x;
            double offset = denom == 0 ? 0 : h * (s[i - 1].x - s[i + 1].x) / (2 * denom);
            peaks.Add(s[i].t + Math.Clamp(offset, -h, h));
        }
        var intervals = new List<double>();
        for (int i = 1; i < peaks.Count; i++) intervals.Add(peaks[i] - peaks[i - 1]);
        return (peaks, intervals);
    }
}
