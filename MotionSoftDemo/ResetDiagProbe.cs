// MF-02 reset diagnostic (0066): after the 0063-0065 flag runs, the
// question is whether CompReset (StopAnimation + InsertVector3) presents
// 0 after a dispatcher-started spring, after a dispatcher-started
// keyframe, and after a direct hand-written spring. In 0065 the KEY-T
// zero poll timed out three times reading 238.66 although CompReset(0)
// had run, while in 0063 the same reset presented 0 after a keyframe.
// This probe only OBSERVES: each phase logs WGC capture medians beside
// property-set reads (TryGetVector3) so a stuck presentation can be told
// apart from a stuck property set. No gates, no PASS/FAIL on the
// mechanism: the verdict line is OBSERVED, never a claim.
// Artifact: win_reset_diag_raw.txt.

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
    private async Task RunResetDiagProbe()
    {
        if (_suiteRunning || _comp is null || _visual is null) return;
        _suiteRunning = true; MeasureButton.IsEnabled = false;
        string artDir = DevLog.Directory();
        Directory.CreateDirectory(artDir);
        string artPath = Path.Combine(artDir, "win_reset_diag_raw.txt");
        var art = new StreamWriter(artPath, false, new UTF8Encoding(false));
        void Both(string s) { Log(s); art.WriteLine(s); art.Flush(); }
        Both("# win_reset_diag_raw.txt — MF-02 CompReset presentation diagnostic");
        Both("# wall=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "; OS=" + Environment.OSVersion.Version);
        Both("# PHASES: A spring-via-dispatcher, B Withdraw+reset, C keyframe-via-dispatcher, D direct spring");
        Both("# Each OBS line: WGC capture median (differenced) beside the property-set Translation.X read");
        Both("# VERDICT rule: none. DIAG VERDICT=OBSERVED only; no gate is claimed on any phase");
        try
        {
            var hwnd = Process.GetCurrentProcess().MainWindowHandle;
            if (hwnd != IntPtr.Zero) { ShowWindow(hwnd, 9); SetForegroundWindow(hwnd); }
            await DwmFlushProbe(120);
            Both($"DwmFlushVerdict={_dwmFlushVerdict}");
            SetMode(true, "reset-diag");
            CompReset(0, "reset-diag start"); await Task.Delay(300);
            hwnd = Process.GetCurrentProcess().MainWindowHandle;
            Both($"WGC start hr=0x{MfProbe.mf_cap_start(hwnd):X8}");
            CompReset(0, "reset-diag cal settle"); await Task.Delay(400);
            var calQ0 = Qpc; CompReset(37, "reset-diag cal"); await Task.Delay(400); var calQ1 = Qpc;
            CompReset(0, "reset-diag cal end"); await Task.Delay(500);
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

                // One observation window: CompReset(0), then sample the
                // presented median and the property-set value every 250ms.
                async Task Observe(string phase, int samples)
                {
                    CompReset(0, $"reset-diag {phase}");
                    long t0 = Stopwatch.GetTimestamp();
                    double minCap = double.PositiveInfinity;
                    double lastCap = double.NaN, lastProp = double.NaN;
                    string lastStatus = "";
                    for (int i = 0; i < samples; i++)
                    {
                        await Task.Delay(250);
                        var caps = ReadCaptures().Where(c => c.N > 50).OrderBy(c => c.QpcArrive).TakeLast(5).ToList();
                        double capDip = caps.Count > 0
                            ? MedianS1(caps.Select(c => (c.Cx - cx0) / pxPerDip).ToList())
                            : double.NaN;
                        double prop = PropX(out string st);
                        lastCap = capDip; lastProp = prop; lastStatus = st;
                        if (!double.IsNaN(capDip)) minCap = Math.Min(minCap, capDip);
                        double elapsedMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                        Both($"OBS phase={phase} t={F(elapsedMs, 0)}ms capDip={F(capDip, 2)} propX={F(prop, 2)} propStatus={st} nCap={caps.Count}");
                    }
                    Both($"SUMMARY phase={phase} lastCap={F(lastCap, 2)} lastProp={F(lastProp, 2)} propStatus={lastStatus} minCap={F(minCap, 2)} presentedZero={(Math.Abs(minCap) <= 2.0 ? "yes" : "no")} propZero={(Math.Abs(lastProp) <= 0.5 ? "yes" : "no")}");
                }

                // Phase A: spring through the dispatcher, then reset.
                var snapA = new ControllerSnapshot { Id = 1, Target = 1, ClockTime = 0 };
                snapA.OwnedProperties.Add("offsetX");
                snapA.Overrides.Add(new SpringOverrideInfo
                {
                    Property = "offsetX",
                    // Fully qualified: MotionSoftDemo has its own
                    // SpringParams (MotionSystem.cs; 0061 lesson).
                    Params = new FluidMotion.Composition.SpringParams(0.5, 0.25),
                    From = 0, FromVelocity = 0, Target = 240, StartClock = 0,
                });
                LoweringPlan planA = planner.Plan(snapA);
                Both($"SUBMIT phase=A plan={planA}");
                dispatcher.Submit(snapA);
                await Task.Delay(1600);
                await Observe("A", 12);

                // Phase B: Withdraw the live spring, then reset again.
                dispatcher.Withdraw(1, EndReason.Cancelled);
                Both($"WITHDRAW phase=B live={dispatcher.LiveAnimationCount()}");
                await Observe("B", 8);

                // Phase C: keyframe through the dispatcher, then reset.
                var track = new Track("offsetX", 0);
                track.To(240, 1.0);
                var snapC = new ControllerSnapshot { Id = 1, Target = 1, ClockTime = 0, Position = 0, Rate = 1, Playing = true };
                snapC.Timeline = new Timeline(new TrackNode(track));
                snapC.OwnedProperties.Add("offsetX");
                LoweringPlan planC = planner.Plan(snapC);
                Both($"SUBMIT phase=C plan={planC}");
                dispatcher.Submit(snapC);
                await Task.Delay(1500);
                await Observe("C", 12);

                // Phase D: direct hand-written spring (no dispatcher), then reset.
                var a = _comp!.CreateSpringScalarAnimation();
                a.Period = TimeSpan.FromSeconds(0.5); a.DampingRatio = 0.25f;
                a.InitialValue = 0f; a.InitialVelocity = 0f; a.FinalValue = 240f;
                _visual!.StartAnimation("Translation.X", a);
                Both("SUBMIT phase=D direct-spring");
                await Task.Delay(1600);
                await Observe("D", 12);

                dispatcher.Withdraw(1, EndReason.Cancelled);
                CompReset(0, "reset-diag end"); await Task.Delay(300);
                Both("DIAG VERDICT=OBSERVED");
            }
            Both("===== RESET DIAG DONE =====");
            art.Close();
            Log($"Reset diag probe wrote {artPath}");
            try { MfProbe.mf_cap_stop(); } catch { }
        }
        catch (Exception ex)
        {
            Both("RESET DIAG EXCEPTION " + ex);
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
