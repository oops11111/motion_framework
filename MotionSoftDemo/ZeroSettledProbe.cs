// MF-02 settled-presentation test (0072): after the unchanged
// zero poll, what does the settled presentation actually read? In
// 0071 the freshness-gated zero poll timed out for both the
// all-zero reset sequence and the via-120 sequence, but the probe
// sampled no captures during or after the sequence, so whether the
// via-120 sequence presented 0 was left unknown: the poll and the
// presentation were never separated. This probe separates them in
// one run: each segment starts from a settled dispatcher spring,
// runs three CompResets, runs the unchanged PollStablePath zero
// poll, and then reads the settled presentation from the latest
// captures (read-only; no freshness requirement). Segments differ
// only in the middle reset value and its dwell: OLD all 0, NEW250
// middle 120 for 250 ms (0071 timing), NEW1500 middle 120 for
// 1500 ms (0070 B timing). If the settled read is 0 while the poll
// times out, the poll criterion is the problem; if the settled
// read stays 240, the reset sequence is the problem. No gates;
// DIAG VERDICT=OBSERVED, never a claim about the mechanism.
// Artifact: win_zero_settled_raw.txt.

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
    private async Task RunZeroSettledProbe()
    {
        if (_suiteRunning || _comp is null || _visual is null) return;
        _suiteRunning = true; MeasureButton.IsEnabled = false;
        string artDir = DevLog.Directory();
        Directory.CreateDirectory(artDir);
        string artPath = Path.Combine(artDir, "win_zero_settled_raw.txt");
        var art = new StreamWriter(artPath, false, new UTF8Encoding(false));
        void Both(string s) { Log(s); art.WriteLine(s); art.Flush(); }
        Both("# win_zero_settled_raw.txt — MF-02 settled-presentation test");
        Both("# wall=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "; OS=" + Environment.OSVersion.Version);
        Both("# QUESTION: after the unchanged zero poll, what does the settled presentation read for each reset sequence?");
        Both("# PHASES: OLD three CompResets all 0; NEW250 middle CompReset 120 for 250 ms; NEW1500 middle CompReset 120 for 1500 ms. Poll criteria are PollStablePath unchanged; the SETTLED read is read-only and requires no fresh captures.");
        Both("# ZERO lines: waitedMs/zero/stable are the poll result; nPost counts N>50 captures at/after the poll mark; lastDip is the newest such capture in dips, NaN when none arrived.");
        Both("# SETTLED lines: capDip is the median dip of the latest 5 N>50 captures overall; newestDip/newestAgeMs describe the single newest capture; propX is the property-set readback, not the presentation.");
        Both("# VERDICT rule: none. DIAG VERDICT=OBSERVED only; no gate is claimed on any phase");
        try
        {
            var hwnd = Process.GetCurrentProcess().MainWindowHandle;
            if (hwnd != IntPtr.Zero) { ShowWindow(hwnd, 9); SetForegroundWindow(hwnd); }
            await DwmFlushProbe(120);
            Both($"DwmFlushVerdict={_dwmFlushVerdict}");
            SetMode(true, "zero-settled");
            CompReset(0, "zero-settled start"); await Task.Delay(300);
            hwnd = Process.GetCurrentProcess().MainWindowHandle;
            Both($"WGC start hr=0x{MfProbe.mf_cap_start(hwnd):X8}");
            CompReset(0, "zero-settled cal settle"); await Task.Delay(400);
            var calQ0 = Qpc; CompReset(37, "zero-settled cal"); await Task.Delay(400); var calQ1 = Qpc;
            CompReset(0, "zero-settled cal end"); await Task.Delay(500);
            var cc = ReadCaptures().Where(c => c.N > 50).ToList();
            var preCal = cc.Where(c => c.QpcArrive < calQ0).Select(c => c.Cx).ToList();
            var midCal = cc.Where(c => c.QpcArrive >= calQ0 && c.QpcArrive < calQ1).Select(c => c.Cx).ToList();
            double cx0 = preCal.Count > 0 ? MedianS1(preCal.Skip(Math.Max(0, preCal.Count - 5)).ToList()) : double.NaN;
            double cx37 = midCal.Count > 0 ? MedianS1(midCal.Skip(Math.Max(0, midCal.Count - 5)).ToList()) : double.NaN;
            double pxPerDip = (double.IsNaN(cx0) || double.IsNaN(cx37)) ? double.NaN : (cx37 - cx0) / 37.0;
            Both($"cal cx0={F(cx0, 3)} cx37={F(cx37, 3)} pxPerDip={F(pxPerDip, 4)} nPre={preCal.Count} nMid={midCal.Count} count={MfProbe.mf_cap_count()} frames={MfProbe.mf_cap_frames()} lastHr=0x{MfProbe.mf_cap_last_hr():X8}");

            if (double.IsNaN(cx0) || pxPerDip <= 0)
            {
                Both("DIAG VERDICT=INVALID reason=no-calibration");
            }
            else
            {
                var probe = new StaticCapabilityProbe();
                probe.Add("offsetX", new[] { "Translation.X" });
                var planner = new CompositionLoweringPlanner(probe);
                var dispatcher = new CompositionDispatcher(probe, new WinRtCompositorBackend(_comp!, _ => _visual));

                double PropXZeroSettled(out string status)
                {
                    var st = _visual!.Properties.TryGetVector3("Translation", out var v);
                    status = st.ToString();
                    return st == CompositionGetValueStatus.Succeeded ? v.X : double.NaN;
                }

                double PropOffZeroSettled(out string status)
                {
                    var st = _visual!.Properties.TryGetVector3("Offset", out var v);
                    status = st.ToString();
                    return st == CompositionGetValueStatus.Succeeded ? v.X : double.NaN;
                }

                string CtrlDescSafe()
                {
                    try { return CtrlDesc(_visual!.TryGetAnimationController("Translation.X")); }
                    catch (Exception ex) { return "throw " + ex.GetType().Name + ": " + ex.Message; }
                }

                void PreLineZeroSettled(string phase)
                {
                    var caps = ReadCaptures().Where(c => c.N > 50).OrderBy(c => c.QpcArrive).TakeLast(5).ToList();
                    double capDip = caps.Count > 0
                        ? MedianS1(caps.Select(c => (c.Cx - cx0) / pxPerDip).ToList())
                        : double.NaN;
                    double prop = PropXZeroSettled(out string st);
                    double off = PropOffZeroSettled(out string stOff);
                    Both($"PRE phase={phase} capDip={F(capDip, 2)} propX={F(prop, 2)} propStatus={st} offX={F(off, 2)} offStatus={stOff} ctrl={CtrlDescSafe()} live={dispatcher.LiveAnimationCount()} nCap={caps.Count} count={MfProbe.mf_cap_count()} frames={MfProbe.mf_cap_frames()} lastHr=0x{MfProbe.mf_cap_last_hr():X8}");
                }

                // Poll-until-stable, copied unchanged from PathProbe's
                // PollStablePath (0063/0065): median of the last 5
                // captures after the reset, requiring 3 consecutive
                // fresh medians spanning <= 0.5 dips and within 2 dips
                // of the expected value, 3000 ms timeout.
                async Task<(double medDip, double medPx, int waitedMs, bool stable)> PollStableSettled(long qAfterReset, double expectedDip)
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

                ControllerSnapshot SpringSnapZeroSettled()
                {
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
                    return snap;
                }

                // One segment: settled spring, then the three-reset
                // sequence, then the unchanged zero poll, then the
                // read-only settled-presentation read. Only the
                // middle reset value and its dwell differ between
                // segments.
                async Task RunZeroSettledSegment(string phase, double midValue, int midDelayMs)
                {
                    var snap = SpringSnapZeroSettled();
                    LoweringPlan plan = planner.Plan(snap);
                    Both($"SUBMIT phase={phase} plan={plan}");
                    dispatcher.Submit(snap);
                    await Task.Delay(3200);
                    PreLineZeroSettled(phase);
                    CompReset(0, $"zero-settled {phase} r1"); await Task.Delay(250);
                    CompReset(midValue, $"zero-settled {phase} r2"); await Task.Delay(midDelayMs);
                    CompReset(0, $"zero-settled {phase} r3"); await Task.Delay(300);
                    long qZero = Qpc;
                    int baseCount = MfProbe.mf_cap_count();
                    int baseFrames = MfProbe.mf_cap_frames();
                    var (zd, _, zw, zs) = await PollStableSettled(qZero, 0.0);
                    double prop = PropXZeroSettled(out string pst);
                    var postCaps = ReadCaptures().Where(c => c.N > 50 && c.QpcArrive >= qZero).OrderBy(c => c.QpcArrive).ToList();
                    double lastDip = postCaps.Count > 0 ? (postCaps[postCaps.Count - 1].Cx - cx0) / pxPerDip : double.NaN;
                    string capsList = string.Join(",", postCaps.TakeLast(20).Select(c => F((c.Cx - cx0) / pxPerDip, 2)));
                    Both($"ZERO phase={phase} midValue={F(midValue, 0)} midDelayMs={midDelayMs} waitedMs={zw} zero={F(zd, 2)} stable={zs} propX={F(prop, 2)} propStatus={pst} dCount={MfProbe.mf_cap_count() - baseCount} dFrames={MfProbe.mf_cap_frames() - baseFrames} nPost={postCaps.Count} lastDip={F(lastDip, 2)} caps=[{capsList}] count={MfProbe.mf_cap_count()} frames={MfProbe.mf_cap_frames()} lastHr=0x{MfProbe.mf_cap_last_hr():X8}");
                    var latest = ReadCaptures().Where(c => c.N > 50).OrderBy(c => c.QpcArrive).TakeLast(5).ToList();
                    double settledDip = latest.Count > 0
                        ? MedianS1(latest.Select(c => (c.Cx - cx0) / pxPerDip).ToList())
                        : double.NaN;
                    double newestDip = latest.Count > 0 ? (latest[latest.Count - 1].Cx - cx0) / pxPerDip : double.NaN;
                    double newestAgeMs = latest.Count > 0 ? SecSince(latest[latest.Count - 1].QpcArrive, Qpc) * 1000.0 : double.NaN;
                    double prop2 = PropXZeroSettled(out string pst2);
                    Both($"SETTLED phase={phase} capDip={F(settledDip, 2)} newestDip={F(newestDip, 2)} newestAgeMs={F(newestAgeMs, 0)} nCap={latest.Count} propX={F(prop2, 2)} propStatus={pst2} count={MfProbe.mf_cap_count()} frames={MfProbe.mf_cap_frames()} lastHr=0x{MfProbe.mf_cap_last_hr():X8}");
                }

                await RunZeroSettledSegment("OLD", 0, 250);
                await RunZeroSettledSegment("NEW250", 120, 250);
                await RunZeroSettledSegment("NEW1500", 120, 1500);

                dispatcher.Withdraw(1, EndReason.Cancelled);
                CompReset(0, "zero-settled end"); await Task.Delay(300);
                Both($"TOTALS count={MfProbe.mf_cap_count()} frames={MfProbe.mf_cap_frames()} lastHr=0x{MfProbe.mf_cap_last_hr():X8}");
                Both("DIAG VERDICT=OBSERVED");
            }
            Both("===== ZERO SETTLED DIAG DONE =====");
            art.Close();
            Log($"Zero settled diag probe wrote {artPath}");
            try { MfProbe.mf_cap_stop(); } catch { }
        }
        catch (Exception ex)
        {
            Both("ZERO SETTLED DIAG EXCEPTION " + ex);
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
