// MF-02 post-spring reset discriminator (0070): follow-up to 0069.
// In 0069, CompReset(0) after a settled dispatcher spring left the
// captured value at 240, Withdraw and a dispatcher Hold plan did not
// change it, and only an intervening presented change (120, then 0)
// presented 0. Two live models fit that record, both unproven:
// (a) the first post-spring commit is swallowed, whatever its value;
// (b) an insert that leaves the visual's base value unchanged (0, the
// value already in place before the spring) produces no new frame,
// while an insert that changes the base value does. Variant A repeats
// the same reset (0, then 0 again); variant B goes to a different
// value first (120, then 0). A presenting on the repeat supports (a);
// B presenting on the first change supports (b). This probe only
// observes: no gates, DIAG VERDICT=OBSERVED, never a claim about the
// mechanism. Controller readback is expected null for spring
// (NaturalMotion) animations and Offset is not a member of the
// property set here; both fields are kept for format continuity and
// carry no discriminating information. Artifact:
// win_post_spring_reset_raw.txt.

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
    private async Task RunPostSpringResetProbe()
    {
        if (_suiteRunning || _comp is null || _visual is null) return;
        _suiteRunning = true; MeasureButton.IsEnabled = false;
        string artDir = DevLog.Directory();
        Directory.CreateDirectory(artDir);
        string artPath = Path.Combine(artDir, "win_post_spring_reset_raw.txt");
        var art = new StreamWriter(artPath, false, new UTF8Encoding(false));
        void Both(string s) { Log(s); art.WriteLine(s); art.Flush(); }
        Both("# win_post_spring_reset_raw.txt — MF-02 post-spring reset discriminator");
        Both("# wall=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "; OS=" + Environment.OSVersion.Version);
        Both("# QUESTION: after a settled dispatcher spring, does a repeated CompReset(0) present 0 (model a: first commit swallowed),");
        Both("# or does only a CompReset to a different value present first (model b: an unchanged base value produces no new frame)?");
        Both("# PHASES: A-first CompReset(0), A-repeat CompReset(0) again; B-mid CompReset(120), B-back CompReset(0).");
        Both("# STREAM lines: dCount/dFrames are deltas of the absolute DLL counters since the mark; srtDeltaMs is the");
        Both("# SystemRelativeTime delta between successive filtered captures only — SRT is never compared to Qpc.");
        Both("# VERDICT rule: none. DIAG VERDICT=OBSERVED only; no gate is claimed on any phase");
        try
        {
            var hwnd = Process.GetCurrentProcess().MainWindowHandle;
            if (hwnd != IntPtr.Zero) { ShowWindow(hwnd, 9); SetForegroundWindow(hwnd); }
            await DwmFlushProbe(120);
            Both($"DwmFlushVerdict={_dwmFlushVerdict}");
            SetMode(true, "post-spring-reset");
            CompReset(0, "post-spring-reset start"); await Task.Delay(300);
            hwnd = Process.GetCurrentProcess().MainWindowHandle;
            Both($"WGC start hr=0x{MfProbe.mf_cap_start(hwnd):X8}");
            CompReset(0, "post-spring-reset cal settle"); await Task.Delay(400);
            var calQ0 = Qpc; CompReset(37, "post-spring-reset cal"); await Task.Delay(400); var calQ1 = Qpc;
            CompReset(0, "post-spring-reset cal end"); await Task.Delay(500);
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

                double PropXPostSpring(out string status)
                {
                    var st = _visual!.Properties.TryGetVector3("Translation", out var v);
                    status = st.ToString();
                    return st == CompositionGetValueStatus.Succeeded ? v.X : double.NaN;
                }

                double PropOffPostSpring(out string status)
                {
                    var st = _visual!.Properties.TryGetVector3("Offset", out var v);
                    status = st.ToString();
                    return st == CompositionGetValueStatus.Succeeded ? v.X : double.NaN;
                }

                string CtrlDescPostSpring()
                {
                    try { return CtrlDesc(_visual!.TryGetAnimationController("Translation.X")); }
                    catch (Exception ex) { return "throw " + ex.GetType().Name + ": " + ex.Message; }
                }

                void PreLinePostSpring(string phase)
                {
                    var caps = ReadCaptures().Where(c => c.N > 50).OrderBy(c => c.QpcArrive).TakeLast(5).ToList();
                    double capDip = caps.Count > 0
                        ? MedianS1(caps.Select(c => (c.Cx - cx0) / pxPerDip).ToList())
                        : double.NaN;
                    double prop = PropXPostSpring(out string st);
                    double off = PropOffPostSpring(out string stOff);
                    Both($"PRE phase={phase} capDip={F(capDip, 2)} propX={F(prop, 2)} propStatus={st} offX={F(off, 2)} offStatus={stOff} ctrl={CtrlDescPostSpring()} live={dispatcher.LiveAnimationCount()} nCap={caps.Count} count={MfProbe.mf_cap_count()} frames={MfProbe.mf_cap_frames()} lastHr=0x{MfProbe.mf_cap_last_hr():X8}");
                }

                // Sample the stream after qMark. baseCount/baseFrames are
                // the absolute counters read at the mark. postRaw counts
                // every record at/after the mark (no N filter); the median
                // uses only N>50 records, as in 0068/0069. srtDeltaMs tracks
                // successive filtered captures only.
                async Task ObservePostSpring(string phase, long qMark, int baseCount, int baseFrames, int samples)
                {
                    double lastSrt = -1;
                    var markCaps = ReadCaptures().OrderBy(c => c.QpcArrive).ToList();
                    Cap? lastBefore = markCaps.Where(c => c.QpcArrive < qMark).LastOrDefault();
                    Both($"MARK phase={phase} lastBeforeSrt={F(lastBefore is null ? double.NaN : lastBefore.T100ns, 0)} lastBeforeCx={F(lastBefore is null ? double.NaN : lastBefore.Cx, 2)} lastBeforeN={(lastBefore is null ? -1 : lastBefore.N)} baseCount={baseCount} baseFrames={baseFrames} live={dispatcher.LiveAnimationCount()} ctrl={CtrlDescPostSpring()}");
                    long t0 = Stopwatch.GetTimestamp();
                    for (int i = 0; i < samples; i++)
                    {
                        await Task.Delay(250);
                        var allCaps = ReadCaptures().OrderBy(c => c.QpcArrive).ToList();
                        var postCaps = allCaps.Where(c => c.QpcArrive >= qMark).ToList();
                        var filtCaps = postCaps.Where(c => c.N > 50).ToList();
                        var lastFive = filtCaps.TakeLast(5).ToList();
                        double capDip = lastFive.Count > 0
                            ? MedianS1(lastFive.Select(c => (c.Cx - cx0) / pxPerDip).ToList())
                            : double.NaN;
                        double newestMs = filtCaps.Count > 0 ? SecSince(qMark, filtCaps[filtCaps.Count - 1].QpcArrive) * 1000.0 : double.NaN;
                        double srtDeltaMs = double.NaN;
                        if (filtCaps.Count > 0)
                        {
                            double srtNow = filtCaps[filtCaps.Count - 1].T100ns;
                            if (lastSrt >= 0) srtDeltaMs = (srtNow - lastSrt) / 10000.0;
                            lastSrt = srtNow;
                        }
                        Cap? rawLast = postCaps.Count > 0 ? postCaps[postCaps.Count - 1] : null;
                        double prop = PropXPostSpring(out string st);
                        double off = PropOffPostSpring(out string stOff);
                        double elapsedMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                        Both($"STREAM phase={phase} t={F(elapsedMs, 0)}ms dCount={MfProbe.mf_cap_count() - baseCount} dFrames={MfProbe.mf_cap_frames() - baseFrames} lastHr=0x{MfProbe.mf_cap_last_hr():X8} postRaw={postCaps.Count} postFilt={filtCaps.Count} nCap={lastFive.Count} capDip={F(capDip, 2)} newestMs={F(newestMs, 0)} srtDeltaMs={F(srtDeltaMs, 2)} propX={F(prop, 2)} propStatus={st} offX={F(off, 2)} offStatus={stOff} ctrl={CtrlDescPostSpring()} rawLastN={(rawLast is null ? -1 : rawLast.N)} rawLastCx={F(rawLast is null ? double.NaN : rawLast.Cx, 2)}");
                    }
                }

                ControllerSnapshot SpringSnapPostSpring()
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

                // Variant A: repeat the same reset (0, then 0 again).
                var snapA = SpringSnapPostSpring();
                LoweringPlan planA = planner.Plan(snapA);
                Both($"SUBMIT phase=A-spring plan={planA}");
                dispatcher.Submit(snapA);
                await Task.Delay(3200);
                PreLinePostSpring("A");
                CompReset(0, "post-spring A first");
                long qMarkA1 = Qpc;
                await ObservePostSpring("A-first", qMarkA1, MfProbe.mf_cap_count(), MfProbe.mf_cap_frames(), 6);
                CompReset(0, "post-spring A repeat");
                long qMarkA2 = Qpc;
                await ObservePostSpring("A-repeat", qMarkA2, MfProbe.mf_cap_count(), MfProbe.mf_cap_frames(), 6);

                // Variant B: a different value first (120, then 0).
                var snapB = SpringSnapPostSpring();
                LoweringPlan planB = planner.Plan(snapB);
                Both($"SUBMIT phase=B-spring plan={planB}");
                dispatcher.Submit(snapB);
                await Task.Delay(3200);
                PreLinePostSpring("B");
                CompReset(120, "post-spring B mid");
                long qMarkB1 = Qpc;
                await ObservePostSpring("B-mid", qMarkB1, MfProbe.mf_cap_count(), MfProbe.mf_cap_frames(), 6);
                CompReset(0, "post-spring B back");
                long qMarkB2 = Qpc;
                await ObservePostSpring("B-back", qMarkB2, MfProbe.mf_cap_count(), MfProbe.mf_cap_frames(), 6);

                dispatcher.Withdraw(1, EndReason.Cancelled);
                CompReset(0, "post-spring-reset end"); await Task.Delay(300);
                Both($"TOTALS count={MfProbe.mf_cap_count()} frames={MfProbe.mf_cap_frames()} lastHr=0x{MfProbe.mf_cap_last_hr():X8}");
                Both("DIAG VERDICT=OBSERVED");
            }
            Both("===== POST SPRING RESET DIAG DONE =====");
            art.Close();
            Log($"Post spring reset diag probe wrote {artPath}");
            try { MfProbe.mf_cap_stop(); } catch { }
        }
        catch (Exception ex)
        {
            Both("POST SPRING RESET DIAG EXCEPTION " + ex);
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
