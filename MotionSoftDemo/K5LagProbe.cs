// Module 7 / MF-02 — K5 one-frame stop-application-lag probe
// (hypothesis test following 0045 and 0046).
//
// 0045 FAILed 5/6 and 0046 FAILed 5/6, both on the
// continuity gate alone: in all 12 trials the hold was
// perfectly flat (range 0.00) and no single capture step
// across the stop exceeded 4.31 dips (one frame of motion
// at 240 dips/s), yet the held value sat 0.93-5.42 dips
// FURTHER ALONG the direction of motion than the value
// predicted at qStop -- in all 12 trials, with no
// exception. That consistent direction is the signature
// of a stop that takes effect about one compositor frame
// AFTER the StopAnimation call returns, not of a jump.
// The two FAILs stand as recorded and are NOT re-judged
// here; this probe tests the lag hypothesis on FRESH
// trials, pre-registered: the continuity prediction is
// the 0046 local line fit evaluated at tStop + 1/60s
// (one nominal 60Hz frame), gate |holdMed - lagged| <= 4
// dips, every other gate identical to 0046. If the lag
// hypothesis is right, the lagged prediction should land
// within the gate in all trials; if the offset is a real
// snap, the lagged gate fails the same way. The
// unshifted prediction is still logged (record-only).
// Same cells (F: 0->240, B: 240->0), linear keyframes
// over 1.0s with an explicit LinearEasingFunction (the
// 0042 lesson), StopAnimation at ~0.5s, 3 trials each,
// no controller, observe 2.0s.
// Flag: --k5-lag-probe / MF_K5_LAG_PROBE=1.
// Log: m66_k5_lag_ui.txt. Artifact: win_k5_lag_raw.txt.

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
    private async Task RunK5LagProbe()
    {
        if (_suiteRunning || _comp is null || _visual is null) return;
        _suiteRunning = true; MeasureButton.IsEnabled = false;
        string artDir = DevLog.Directory();
        Directory.CreateDirectory(artDir);
        string artPath = Path.Combine(artDir, "win_k5_lag_raw.txt");
        var art = new StreamWriter(artPath, false, new UTF8Encoding(false));
        void Both(string s) { Log(s); art.WriteLine(s); art.Flush(); }
        Both("# win_k5_lag_raw.txt — MF-02 K5 one-frame stop-application-lag probe (0045/0046 follow-up)");
        Both("# wall=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "; OS=" + Environment.OSVersion.Version);
        Both("# CELL linear keyframes duration=1.0s explicit linear easing, StopAnimation at ~0.5s; F: 0->240; B: 240->0; trials=3 observe=2.0s; no controller");
        Both("# PREDICT HYPOTHESIS: stop takes effect one frame after the call; stop value = least-squares line fit to last 10 pre-stop captures evaluated at tStop+1/60s; hold median within 4 dips of lagged prediction; no single step >8 dips across the stop; hold range<=2 dips");
        Both("# VERDICT rule: readback match, zero stable by capture polling, approach line RMS<=2 and slope in [150,330], stop value in [40,200], hold median within 4 dips of LAGGED line prediction (tStop+1/60s), max step<=8 dips, hold range<=2 dips; no-calibration => INVALID");
        try
        {
            var hwnd = Process.GetCurrentProcess().MainWindowHandle;
            if (hwnd != IntPtr.Zero) { ShowWindow(hwnd, 9); SetForegroundWindow(hwnd); }
            await DwmFlushProbe(120);
            Both($"DwmFlushVerdict={_dwmFlushVerdict}");
            SetMode(true, "k5-lag-probe");
            CompReset(0, "k5-lag start"); await Task.Delay(300);
            hwnd = Process.GetCurrentProcess().MainWindowHandle;
            Both($"WGC start hr=0x{MfProbe.mf_cap_start(hwnd):X8}");
            // Settle AFTER capture start so pre-calibration captures exist
            // (patch 0023 lesson).
            CompReset(0, "k5-lag cal settle"); await Task.Delay(400);
            // px/dip calibration, same as MAPTEST/S1/S2/S3/S4/S5/K2/K1/K3/K4/K5: 0 -> 37 dips,
            // medians of the last few captures in each window (patch 0026).
            var calQ0 = Qpc; CompReset(37, "k5-lag cal"); await Task.Delay(400); var calQ1 = Qpc;
            CompReset(0, "k5-lag cal end"); await Task.Delay(500);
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
                Both("K5 LAG VERDICT=INVALID reason=no-calibration");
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
                        CompReset(preset, $"k5-lag {cell} t={trial} zero");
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
                            await Task.Delay(500);
                            _visual!.StopAnimation("Translation.X");
                            long qStop = Qpc;
                            await Task.Delay(1500);
                            long qEnd = Qpc;
                            CompReset(0, $"k5-lag {cell} t={trial} end");
                            // Let the stop present before the next
                            // trial's zero poll (S4 0037 lesson).
                            await Task.Delay(300);
                            if (readDur != TimeSpan.FromSeconds(1.0))
                            {
                                Both($"TRIAL cell={cell} trial={trial} {assignNote} FAIL reason=readback-mismatch");
                                continue;
                            }
                            double tStop = SecSince(q0, qStop);
                            var samples = ReadCaptures().Where(c => c.N > 50 && c.QpcArrive >= q0 && c.QpcArrive <= qEnd)
                                .Select(c => (t: SecSince(q0, c.QpcArrive), x: (c.Cx - cx0) / pxPerDip))
                                .OrderBy(p => p.t).ToList();
                            string rawLine = samples.Count > 0
                                ? string.Join(" ", samples.Select(p => $"{F(p.t * 1000, 0)}:{F(p.x, 2)}"))
                                : "(no samples)";
                            Both($"RAW cell={cell} trial={trial} n={samples.Count} zero={F(zeroDip, 2)} tStopMs={F(tStop * 1000, 0)} {rawLine}");
                            // Approach line: least squares over the
                            // last 10 pre-stop captures.
                            var preSet = samples.Where(p => p.t < tStop).TakeLast(10).ToList();
                            if (preSet.Count < 5)
                            {
                                Both($"TRIAL cell={cell} trial={trial} {assignNote} zero={F(zeroDip, 2)} n={samples.Count} tStopMs={F(tStop * 1000, 0)} FAIL reason=no-prefit-samples");
                                continue;
                            }
                            double nPre = preSet.Count;
                            double meanT = preSet.Average(p => p.t), meanX = preSet.Average(p => p.x);
                            double sxx = preSet.Sum(p => (p.t - meanT) * (p.t - meanT));
                            double slope = sxx > 0 ? preSet.Sum(p => (p.t - meanT) * (p.x - meanX)) / sxx : double.NaN;
                            double intercept = meanX - slope * meanT;
                            double fitRms = Math.Sqrt(preSet.Average(p => Math.Pow(p.x - (intercept + slope * p.t), 2)));
                            double lineStop = intercept + slope * tStop;
                            // Pre-registered lag hypothesis: the
                            // freeze lands one nominal frame after
                            // the StopAnimation call returns.
                            double lineStopLag = intercept + slope * (tStop + 1.0 / 60.0);
                            // Record-only 0045-style tau-model
                            // prediction, for offline comparison.
                            double Model(double t)
                            {
                                if (cell == "F") return zeroDip + 240 * Math.Clamp(t, 0, 1);
                                return zeroDip - 240 * Math.Clamp(t, 0, 1);
                            }
                            double RmsTau(double tau)
                            {
                                var e = samples.Where(p => p.t - tau > 0 && p.t - tau < 0.55 && p.t < tStop)
                                    .Select(p => p.x - Model(p.t - tau)).ToList();
                                return e.Count < 5 ? double.NaN : Math.Sqrt(e.Average(z => z * z));
                            }
                            double bestTau = 0, bestRmsTau = double.PositiveInfinity;
                            for (int ms = -100; ms <= 100; ms++)
                            {
                                double r = RmsTau(ms / 1000.0);
                                if (!double.IsNaN(r) && r < bestRmsTau) { bestRmsTau = r; bestTau = ms / 1000.0; }
                            }
                            double tauStop = double.IsInfinity(bestRmsTau) ? double.NaN : Model(tStop - bestTau);
                            var holdSet = samples.Where(p => p.t >= tStop + 0.1).Select(p => p.x).ToList();
                            if (holdSet.Count < 10)
                            {
                                Both($"TRIAL cell={cell} trial={trial} {assignNote} zero={F(zeroDip, 2)} n={samples.Count} tStopMs={F(tStop * 1000, 0)} FAIL reason=no-hold-samples");
                                continue;
                            }
                            double holdMed = MedianS1(holdSet);
                            double holdRange = holdSet.Max() - holdSet.Min();
                            // No-jump: largest single step across the
                            // stop, [tStop-0.05, tStop+0.3].
                            var transSet = samples.Where(p => p.t >= tStop - 0.05 && p.t <= tStop + 0.3).OrderBy(p => p.t).ToList();
                            double maxStep = 0;
                            for (int i = 1; i < transSet.Count; i++)
                                maxStep = Math.Max(maxStep, Math.Abs(transSet[i].x - transSet[i - 1].x));
                            bool approachOk = fitRms <= 2.0 && Math.Abs(slope) >= 150 && Math.Abs(slope) <= 330;
                            bool midFlight = lineStop >= 40 && lineStop <= 200;
                            if (!approachOk || !midFlight)
                            {
                                string why = !approachOk ? "reason=bad-approach" : "reason=stop-not-midflight";
                                Both($"TRIAL cell={cell} trial={trial} {assignNote} zero={F(zeroDip, 2)} tStopMs={F(tStop * 1000, 0)} fitRms={F(fitRms, 2)} slope={F(slope, 1)} lineStop={F(lineStop, 2)} lineStopLag={F(lineStopLag, 2)} tauStop={F(tauStop, 2)} holdMed={F(holdMed, 2)} holdRange={F(holdRange, 2)} maxStep={F(maxStep, 2)} nHold={holdSet.Count} FAIL {why}");
                                continue;
                            }
                            bool ok = Math.Abs(holdMed - lineStopLag) <= 4.0 && maxStep <= 8.0 && holdRange <= 2.0;
                            Both($"TRIAL cell={cell} trial={trial} {assignNote} zero={F(zeroDip, 2)} tStopMs={F(tStop * 1000, 0)} fitRms={F(fitRms, 2)} slope={F(slope, 1)} lineStop={F(lineStop, 2)} lineStopLag={F(lineStopLag, 2)} tauStop={F(tauStop, 2)} holdMed={F(holdMed, 2)} holdRange={F(holdRange, 2)} maxStep={F(maxStep, 2)} nHold={holdSet.Count} {(ok ? "PASS" : "FAIL")}");
                            if (ok) passes++;
                        }
                        catch (Exception ex)
                        {
                            Both($"TRIAL cell={cell} trial={trial} assign THROW {ex.GetType().Name}: {ex.Message} FAIL reason=trial-throw");
                            try { _visual!.StopAnimation("Translation.X"); } catch { }
                            try { CompReset(0, $"k5-lag {cell} t={trial} throw-end"); await Task.Delay(300); } catch { }
                        }
                    }
                }
                Both($"K5 LAG VERDICT={(passes == total ? "PASS" : "FAIL")} passes={passes}/{total}");
            }
            Both("===== K5 LAG DONE =====");
            art.Close();
            Log($"K5 lag probe wrote {artPath}");
            try { MfProbe.mf_cap_stop(); } catch { }
        }
        catch (Exception ex)
        {
            Both("K5 LAG EXCEPTION " + ex);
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
