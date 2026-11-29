// Module 7 / MF-02 — K4 post-completion hold probe.
//
// K4 claim (docs/module7-plan.md, unverified): "after an
// animation completes, the property keeps its final value.
// Probe: sample after completion with no further animation."
//
// The old #21 probe (RunK4Probe, --k4-probe, 0 -> 100 in
// 0.40s with EnterC easing, single run) does not meet the
// current standard: single-sample calibration with a
// RasterizationScale fallback plus a restLast overwrite of
// cx0 (the S4 zero-bias lesson: absolute cx0 scale, no
// fresh-zero differencing); one trial, no passes verdict, no
// INVALID guard, no Duration readback; a ~500-650ms hold
// window with a coarse range gate; and NO Windows report on
// file. Its ScopedBatch.Completed cross-check is record-only
// context and is intentionally NOT repeated here: the plan
// asks for post-completion sampling, and the batch signal
// would add a second clock without changing the gate.
//
// This probe: two cells, same linear keyframes over 1.0s
// with an EXPLICIT LinearEasingFunction (the 0042 lesson:
// no-easing keyframes are warped by the default evaluation,
// explicit linear easing restores linearity), 3 trials
// each, no controller, observe 2.0s (1.0s of hold after
// completion):
//   F: 0 -> 240 (preset 0, animate up, hold at 240)
//   B: 240 -> 0 (preset 240, animate down, hold at 0)
// Per trial: fresh-zero differencing (S4 0036 PollStable),
// Duration readback, trajectory RMS vs the linear model
// (tau +-100ms, <= 3 dips, S3 thresholds) to prove the
// animation actually ran (a preset-at-final trial must not
// pass on the hold gate alone), and a HOLD gate on the
// post-completion window t in [1.2, 2.0]s: median within 2
// dips of the final value AND range within 2 dips (no
// snap-back, no drift, no creep). No further animation is
// started between completion and the end of observation;
// the trial-end CompReset runs only AFTER qEnd.
// Flag: --k4-hold-probe / MF_K4_HOLD_PROBE=1.
// Log: m63_k4_hold_ui.txt. Artifact: win_k4_hold_raw.txt.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;

namespace MotionSoftDemo;

public sealed partial class MainPage
{
    private async Task RunK4HoldProbe()
    {
        if (_suiteRunning || _comp is null || _visual is null) return;
        _suiteRunning = true; MeasureButton.IsEnabled = false;
        string artDir = DevLog.Directory();
        Directory.CreateDirectory(artDir);
        string artPath = Path.Combine(artDir, "win_k4_hold_raw.txt");
        var art = new StreamWriter(artPath, false, new UTF8Encoding(false));
        void Both(string s) { Log(s); art.WriteLine(s); art.Flush(); }
        Both("# win_k4_hold_raw.txt — MF-02 K4 post-completion hold probe");
        Both("# wall=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "; OS=" + Environment.OSVersion.Version);
        Both("# CELL linear keyframes duration=1.0s explicit linear easing; F: 0->240 hold at 240; B: 240->0 hold at 0; trials=3 observe=2.0s; no controller");
        Both("# PREDICT F: linear 0->240 over 1.0s then hold; B: linear 240->0 over 1.0s then hold (planner SimulateKeyframes, differenced to trial zero)");
        Both("# VERDICT rule: readback match, zero stable by capture polling, trajectory RMS<=3 dips (tau +-100ms, best by model), hold window [1.2,2.0]s median within 2 dips of final value and range<=2 dips; no-calibration => INVALID");
        try
        {
            var hwnd = Process.GetCurrentProcess().MainWindowHandle;
            if (hwnd != IntPtr.Zero) { ShowWindow(hwnd, 9); SetForegroundWindow(hwnd); }
            await DwmFlushProbe(120);
            Both($"DwmFlushVerdict={_dwmFlushVerdict}");
            SetMode(true, "k4-hold-probe");
            CompReset(0, "k4-hold start"); await Task.Delay(300);
            hwnd = Process.GetCurrentProcess().MainWindowHandle;
            Both($"WGC start hr=0x{MfProbe.mf_cap_start(hwnd):X8}");
            // Settle AFTER capture start so pre-calibration captures exist
            // (patch 0023 lesson).
            CompReset(0, "k4-hold cal settle"); await Task.Delay(400);
            // px/dip calibration, same as MAPTEST/S1/S2/S3/S4/S5/K2/K1/K3: 0 -> 37 dips,
            // medians of the last few captures in each window (patch 0026).
            var calQ0 = Qpc; CompReset(37, "k4-hold cal"); await Task.Delay(400); var calQ1 = Qpc;
            CompReset(0, "k4-hold cal end"); await Task.Delay(500);
            var cc = ReadCaptures().Where(c => c.N > 50).ToList();
            var preCal = cc.Where(c => c.QpcArrive < calQ0).Select(c => c.Cx).ToList();
            var midCal = cc.Where(c => c.QpcArrive >= calQ0 && c.QpcArrive < calQ1).Select(c => c.Cx).ToList();
            double cx0 = preCal.Count > 0 ? MedianS1(preCal.Skip(Math.Max(0, preCal.Count - 5)).ToList()) : double.NaN;
            double cx37 = midCal.Count > 0 ? MedianS1(midCal.Skip(Math.Max(0, midCal.Count - 5)).ToList()) : double.NaN;
            double pxPerDip = (double.IsNaN(cx0) || double.IsNaN(cx37)) ? double.NaN : (cx37 - cx0) / 37.0;
            Both($"cal cx0={F(cx0,3)} cx37={F(cx37,3)} pxPerDip={F(pxPerDip,4)} nPre={preCal.Count} nMid={midCal.Count}");

            int passes = 0, total = 0;
            if (double.IsNaN(cx0) || pxPerDip <= 0)
            {
                Both("K4 HOLD VERDICT=INVALID reason=no-calibration");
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
                var cells = new[] { "F", "B" };
                foreach (var cell in cells)
                {
                    double preset = cell == "F" ? 0 : 240;
                    for (int trial = 0; trial < 3; trial++)
                    {
                        total++;
                        CompReset(preset, $"k4-hold {cell} t={trial} zero");
                        long qZero = Qpc;
                        var (zeroDip, zeroPx, zeroWait, zeroStable) = await PollStable(qZero);
                        Both($"ZERO cell={cell} trial={trial} waitedMs={zeroWait} zero={F(zeroDip, 2)} zeroPx={F(zeroPx, 2)} stable={zeroStable}");
                        if (!zeroStable || double.IsNaN(zeroDip))
                        {
                            Both($"TRIAL cell={cell} trial={trial} zero={F(zeroDip, 2)} FAIL reason=zero-not-stable");
                            continue;
                        }
                        try
                        {
                            var k = _comp!.CreateScalarKeyFrameAnimation();
                            var linearEase = _comp!.CreateLinearEasingFunction();
                            if (cell == "F")
                            {
                                k.InsertKeyFrame(0f, 0f);
                                k.InsertKeyFrame(1f, 240f, linearEase);
                            }
                            else
                            {
                                k.InsertKeyFrame(0f, 240f);
                                k.InsertKeyFrame(1f, 0f, linearEase);
                            }
                            k.Duration = TimeSpan.FromSeconds(1.0);
                            TimeSpan readDur = k.Duration;
                            string assignNote = $"assign ok readback durationMs={F(readDur.TotalMilliseconds, 0)}";
                            long q0 = Qpc;
                            _visual!.StartAnimation("Translation.X", k);
                            await Task.Delay(2000);
                            long qEnd = Qpc;
                            CompReset(0, $"k4-hold {cell} t={trial} end");
                            // Let the stop present before the next
                            // trial's zero poll (S4 0037 lesson).
                            await Task.Delay(300);
                            if (readDur != TimeSpan.FromSeconds(1.0))
                            {
                                Both($"TRIAL cell={cell} trial={trial} {assignNote} FAIL reason=readback-mismatch");
                                continue;
                            }
                            var samples = ReadCaptures().Where(c => c.N > 50 && c.QpcArrive >= q0 && c.QpcArrive <= qEnd)
                                .Select(c => (t: SecSince(q0, c.QpcArrive), x: (c.Cx - cx0) / pxPerDip))
                                .OrderBy(p => p.t).ToList();
                            string rawLine = samples.Count > 0
                                ? string.Join(" ", samples.Select(p => $"{F(p.t * 1000, 0)}:{F(p.x, 2)}"))
                                : "(no samples)";
                            Both($"RAW cell={cell} trial={trial} n={samples.Count} zero={F(zeroDip, 2)} {rawLine}");
                            double expectEnd = cell == "F" ? zeroDip + 240 : zeroDip - 240;
                            double Model(double t)
                            {
                                if (cell == "F") return zeroDip + 240 * Math.Clamp(t, 0, 1);
                                return zeroDip - 240 * Math.Clamp(t, 0, 1);
                            }
                            double Rms(double tau)
                            {
                                var e = samples.Where(p => p.t - tau > 0 && p.t - tau < 1.05)
                                    .Select(p => p.x - Model(p.t - tau)).ToList();
                                return e.Count < 5 ? double.NaN : Math.Sqrt(e.Average(z => z * z));
                            }
                            // K1 lesson: a NaN first RMS must not
                            // poison the search; start from +Inf.
                            double bestTau = 0, bestRms = double.PositiveInfinity;
                            bool found = false;
                            for (int ms = -100; ms <= 100; ms++)
                            {
                                double r = Rms(ms / 1000.0);
                                if (!double.IsNaN(r) && r < bestRms) { bestRms = r; bestTau = ms / 1000.0; found = true; }
                            }
                            if (!found)
                            {
                                Both($"TRIAL cell={cell} trial={trial} {assignNote} zero={F(zeroDip, 2)} n={samples.Count} FAIL reason=no-rms-samples");
                                continue;
                            }
                            var holdSet = samples.Where(p => p.t >= 1.2).Select(p => p.x).ToList();
                            if (holdSet.Count < 10)
                            {
                                Both($"TRIAL cell={cell} trial={trial} {assignNote} zero={F(zeroDip, 2)} n={samples.Count} tau={F(bestTau * 1000, 0)}ms rms={F(bestRms, 2)} FAIL reason=no-hold-samples");
                                continue;
                            }
                            double holdMed = MedianS1(holdSet);
                            double holdRange = holdSet.Max() - holdSet.Min();
                            bool holdOk = Math.Abs(holdMed - expectEnd) <= 2.0 && holdRange <= 2.0;
                            bool ok = holdOk && bestRms <= 3.0;
                            Both($"TRIAL cell={cell} trial={trial} {assignNote} zero={F(zeroDip, 2)} expectEnd={F(expectEnd, 2)} tau={F(bestTau * 1000, 0)}ms rms={F(bestRms, 2)} holdMed={F(holdMed, 2)} holdRange={F(holdRange, 2)} nHold={holdSet.Count} {(ok ? "PASS" : "FAIL")}");
                            if (ok) passes++;
                        }
                        catch (Exception ex)
                        {
                            Both($"TRIAL cell={cell} trial={trial} assign THROW {ex.GetType().Name}: {ex.Message} FAIL reason=trial-throw");
                            try { _visual!.StopAnimation("Translation.X"); } catch { }
                            try { CompReset(0, $"k4-hold {cell} t={trial} throw-end"); await Task.Delay(300); } catch { }
                        }
                    }
                }
                Both($"K4 HOLD VERDICT={(passes == total ? "PASS" : "FAIL")} passes={passes}/{total}");
            }
            Both("===== K4 HOLD DONE =====");
            art.Close();
            Log($"K4 hold probe wrote {artPath}");
            try { MfProbe.mf_cap_stop(); } catch { }
        }
        catch (Exception ex)
        {
            Both("K4 HOLD EXCEPTION " + ex);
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
