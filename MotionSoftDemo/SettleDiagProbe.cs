// MF-02 settled-spring reset test (0067): single-variable follow-up to
// the 0066 diagnostic. In 0066, CompReset 1600ms after a dispatcher
// spring (zeta=0.25, still oscillating: S5 freeze 2.367s, model settle
// 2.781s) did not move the presented value, while reset after a
// completed keyframe did. Hypothesis: reset presents only once the
// spring has settled. This probe waits 3200ms (past freeze and model
// settle) before the reset, and fixes the 0066 sampling limitation:
// observations filter captures to those arriving at/after the reset and
// record the newest capture's time, so a frozen median can be told apart
// from a stalled capture stream. Keyframe control phase included.
// Only OBSERVES: no gates, DIAG VERDICT=OBSERVED, never a claim.
// Artifact: win_settle_diag_raw.txt.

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
    private async Task RunSettleDiagProbe()
    {
        if (_suiteRunning || _comp is null || _visual is null) return;
        _suiteRunning = true; MeasureButton.IsEnabled = false;
        string artDir = DevLog.Directory();
        Directory.CreateDirectory(artDir);
        string artPath = Path.Combine(artDir, "win_settle_diag_raw.txt");
        var art = new StreamWriter(artPath, false, new UTF8Encoding(false));
        void Both(string s) { Log(s); art.WriteLine(s); art.Flush(); }
        Both("# win_settle_diag_raw.txt — MF-02 settled-spring reset test");
        Both("# wall=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "; OS=" + Environment.OSVersion.Version);
        Both("# PHASES: S settled-spring-via-dispatcher (3200ms wait), K keyframe-via-dispatcher control");
        Both("# Each OBS line: captures at/after the reset only, with the newest capture time; beside the property-set read");
        Both("# VERDICT rule: none. DIAG VERDICT=OBSERVED only; no gate is claimed on any phase");
        try
        {
            var hwnd = Process.GetCurrentProcess().MainWindowHandle;
            if (hwnd != IntPtr.Zero) { ShowWindow(hwnd, 9); SetForegroundWindow(hwnd); }
            await DwmFlushProbe(120);
            Both($"DwmFlushVerdict={_dwmFlushVerdict}");
            SetMode(true, "settle-diag");
            CompReset(0, "settle-diag start"); await Task.Delay(300);
            hwnd = Process.GetCurrentProcess().MainWindowHandle;
            Both($"WGC start hr=0x{MfProbe.mf_cap_start(hwnd):X8}");
            CompReset(0, "settle-diag cal settle"); await Task.Delay(400);
            var calQ0 = Qpc; CompReset(37, "settle-diag cal"); await Task.Delay(400); var calQ1 = Qpc;
            CompReset(0, "settle-diag cal end"); await Task.Delay(500);
            var cc = ReadCaptures().Where(c => c.N > 50).ToList();
            var preCal = cc.Where(c => c.QpcArrive < calQ0).Select(c => c.Cx).ToList();
            var midCal = cc.Where(c => c.QpcArrive >= calQ0 && c.QpcArrive < calQ1).Select(c => c.Cx).ToList();
            double cx0 = preCal.Count > 0 ? MedianS1(preCal.Skip(Math.Max(0, preCal.Count - 5)).ToList()) : double.NaN;
            double cx37 = midCal.Count > 0 ? MedianS1(midCal.Skip(Math.Max(0, midCal.Count - 5)).ToList()) : double.NaN;
            double pxPerDip = (double.IsNaN(cx0) || double.IsNaN(cx37)) ? double.NaN : (cx37 - cx0) / 37.0;
            Both($"cal cx0={F(cx0, 3)} cx37={F(cx37, 3)} pxPerDip={F(pxPerDip, 4)} nPre={preCal.Count} nMid={midCal.Count}");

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

                double PropX(out string status)
                {
                    var st = _visual!.Properties.TryGetVector3("Translation", out var v);
                    status = st.ToString();
                    return st == CompositionGetValueStatus.Succeeded ? v.X : double.NaN;
                }

                // Median of the last 5 captures overall (pre-reset state).
                void PreLine(string phase)
                {
                    var caps = ReadCaptures().Where(c => c.N > 50).OrderBy(c => c.QpcArrive).TakeLast(5).ToList();
                    double capDip = caps.Count > 0
                        ? MedianS1(caps.Select(c => (c.Cx - cx0) / pxPerDip).ToList())
                        : double.NaN;
                    double prop = PropX(out string st);
                    Both($"PRE phase={phase} capDip={F(capDip, 2)} propX={F(prop, 2)} propStatus={st} nCap={caps.Count}");
                }

                // Reset, then sample only captures arriving at/after the
                // reset, every 250ms. An empty window (nCap=0) is logged
                // as NaN: no new frame presented is itself evidence.
                async Task ObserveSettle(string phase, int samples)
                {
                    CompReset(0, $"settle-diag {phase}");
                    long qReset = Qpc;
                    long t0 = Stopwatch.GetTimestamp();
                    double minCap = double.PositiveInfinity;
                    double lastCap = double.NaN, lastProp = double.NaN;
                    string lastStatus = "";
                    double maxNewestMs = double.NaN;
                    for (int i = 0; i < samples; i++)
                    {
                        await Task.Delay(250);
                        var caps = ReadCaptures().Where(c => c.N > 50 && c.QpcArrive >= qReset).OrderBy(c => c.QpcArrive).TakeLast(5).ToList();
                        double capDip = caps.Count > 0
                            ? MedianS1(caps.Select(c => (c.Cx - cx0) / pxPerDip).ToList())
                            : double.NaN;
                        double newestMs = caps.Count > 0 ? SecSince(qReset, caps[caps.Count - 1].QpcArrive) * 1000.0 : double.NaN;
                        double prop = PropX(out string st);
                        lastCap = capDip; lastProp = prop; lastStatus = st;
                        if (!double.IsNaN(capDip)) minCap = Math.Min(minCap, capDip);
                        if (!double.IsNaN(newestMs)) maxNewestMs = double.IsNaN(maxNewestMs) ? newestMs : Math.Max(maxNewestMs, newestMs);
                        double elapsedMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                        Both($"OBS phase={phase} t={F(elapsedMs, 0)}ms capDip={F(capDip, 2)} propX={F(prop, 2)} propStatus={st} nCap={caps.Count} newestMs={F(newestMs, 0)}");
                    }
                    Both($"SUMMARY phase={phase} lastCap={F(lastCap, 2)} lastProp={F(lastProp, 2)} propStatus={lastStatus} minCap={F(minCap, 2)} maxNewestMs={F(maxNewestMs, 0)} presentedZero={(Math.Abs(minCap) <= 2.0 ? "yes" : "no")} propZero={(Math.Abs(lastProp) <= 0.5 ? "yes" : "no")}");
                }

                // Phase S: spring through the dispatcher, waited past
                // freeze (S5 2.367s) and model settle (2.781s), then reset.
                var snapS = new ControllerSnapshot { Id = 1, Target = 1, ClockTime = 0 };
                snapS.OwnedProperties.Add("offsetX");
                snapS.Overrides.Add(new SpringOverrideInfo
                {
                    Property = "offsetX",
                    // Fully qualified: MotionSoftDemo has its own
                    // SpringParams (MotionSystem.cs; 0061 lesson).
                    Params = new FluidMotion.Composition.SpringParams(0.5, 0.25),
                    From = 0, FromVelocity = 0, Target = 240, StartClock = 0,
                });
                LoweringPlan planS = planner.Plan(snapS);
                Both($"SUBMIT phase=S plan={planS}");
                dispatcher.Submit(snapS);
                await Task.Delay(3200);
                PreLine("S");
                await ObserveSettle("S", 12);

                // Phase K: keyframe control, completed before the reset.
                var track = new Track("offsetX", 0);
                track.To(240, 1.0);
                var snapK = new ControllerSnapshot { Id = 1, Target = 1, ClockTime = 0, Position = 0, Rate = 1, Playing = true };
                snapK.Timeline = new Timeline(new TrackNode(track));
                snapK.OwnedProperties.Add("offsetX");
                LoweringPlan planK = planner.Plan(snapK);
                Both($"SUBMIT phase=K plan={planK}");
                dispatcher.Submit(snapK);
                await Task.Delay(1500);
                PreLine("K");
                await ObserveSettle("K", 12);

                dispatcher.Withdraw(1, EndReason.Cancelled);
                CompReset(0, "settle-diag end"); await Task.Delay(300);
                Both("DIAG VERDICT=OBSERVED");
            }
            Both("===== SETTLE DIAG DONE =====");
            art.Close();
            Log($"Settle diag probe wrote {artPath}");
            try { MfProbe.mf_cap_stop(); } catch { }
        }
        catch (Exception ex)
        {
            Both("SETTLE DIAG EXCEPTION " + ex);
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
