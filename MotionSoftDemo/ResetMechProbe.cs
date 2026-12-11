// MF-02 reset-mechanism diagnostic (0069): follow-up to the 0068
// capture-stream result. In 0068, a dispatcher spring (offsetX mapped
// to Translation.X) followed by CompReset(0) left the captured value at
// 240 with no new captures, while a forced property-set change to 120
// and back to 0 each produced exactly one new capture showing the new
// value. The capture stream follows content change; it is not dead.
// What is still unknown is why the spring reset presents no new frame.
// This probe changes one thing per variant and only observes: no gates,
// DIAG VERDICT=OBSERVED, never a claim about the mechanism.
// V1: CompReset only (0068 A reproduction). V2: Withdraw(Cancelled)
// then CompReset. V3: dispatcher Hold plan at 0, no CompReset.
// V4: stuck reset, then 120, then 0 again, to see whether the stuck
// state survives an intervening presented change. Controller readback
// is recorded only as the compositor's exposed controller (see 0059:
// TryGetAnimationController returns a default controller even with no
// explicitly created controller); it is never read as proof of one.
// Artifact: win_reset_mech_raw.txt.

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
    private async Task RunResetMechProbe()
    {
        if (_suiteRunning || _comp is null || _visual is null) return;
        _suiteRunning = true; MeasureButton.IsEnabled = false;
        string artDir = DevLog.Directory();
        Directory.CreateDirectory(artDir);
        string artPath = Path.Combine(artDir, "win_reset_mech_raw.txt");
        var art = new StreamWriter(artPath, false, new UTF8Encoding(false));
        void Both(string s) { Log(s); art.WriteLine(s); art.Flush(); }
        Both("# win_reset_mech_raw.txt — MF-02 reset-mechanism diagnostic");
        Both("# wall=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "; OS=" + Environment.OSVersion.Version);
        Both("# QUESTION: why does CompReset(0) after a settled dispatcher spring present no new frame, while a forced change does?");
        Both("# PHASES: V1 CompReset only; V2 Withdraw(Cancelled) then CompReset; V3 dispatcher Hold at 0; V4 stuck reset, 120, 0 again");
        Both("# STREAM lines: dCount/dFrames are deltas of the absolute DLL counters since the mark; srtDeltaMs is the");
        Both("# SystemRelativeTime delta between successive filtered captures only — SRT is never compared to Qpc.");
        Both("# VERDICT rule: none. DIAG VERDICT=OBSERVED only; no gate is claimed on any phase");
        try
        {
            var hwnd = Process.GetCurrentProcess().MainWindowHandle;
            if (hwnd != IntPtr.Zero) { ShowWindow(hwnd, 9); SetForegroundWindow(hwnd); }
            await DwmFlushProbe(120);
            Both($"DwmFlushVerdict={_dwmFlushVerdict}");
            SetMode(true, "reset-mech");
            CompReset(0, "reset-mech start"); await Task.Delay(300);
            hwnd = Process.GetCurrentProcess().MainWindowHandle;
            Both($"WGC start hr=0x{MfProbe.mf_cap_start(hwnd):X8}");
            CompReset(0, "reset-mech cal settle"); await Task.Delay(400);
            var calQ0 = Qpc; CompReset(37, "reset-mech cal"); await Task.Delay(400); var calQ1 = Qpc;
            CompReset(0, "reset-mech cal end"); await Task.Delay(500);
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

                double PropXResetMech(out string status)
                {
                    var st = _visual!.Properties.TryGetVector3("Translation", out var v);
                    status = st.ToString();
                    return st == CompositionGetValueStatus.Succeeded ? v.X : double.NaN;
                }

                double PropOffResetMech(out string status)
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

                void PreLineResetMech(string phase)
                {
                    var caps = ReadCaptures().Where(c => c.N > 50).OrderBy(c => c.QpcArrive).TakeLast(5).ToList();
                    double capDip = caps.Count > 0
                        ? MedianS1(caps.Select(c => (c.Cx - cx0) / pxPerDip).ToList())
                        : double.NaN;
                    double prop = PropXResetMech(out string st);
                    double off = PropOffResetMech(out string stOff);
                    Both($"PRE phase={phase} capDip={F(capDip, 2)} propX={F(prop, 2)} propStatus={st} offX={F(off, 2)} offStatus={stOff} ctrl={CtrlDescSafe()} live={dispatcher.LiveAnimationCount()} nCap={caps.Count} count={MfProbe.mf_cap_count()} frames={MfProbe.mf_cap_frames()} lastHr=0x{MfProbe.mf_cap_last_hr():X8}");
                }

                // Sample the stream after qMark. baseCount/baseFrames are
                // the absolute counters read at the mark. postRaw counts
                // every record at/after the mark (no N filter); the median
                // uses only N>50 records, as in 0068. srtDeltaMs tracks
                // successive filtered captures only.
                async Task ObserveResetMech(string phase, long qMark, int baseCount, int baseFrames, int samples)
                {
                    double lastSrt = -1;
                    var markCaps = ReadCaptures().OrderBy(c => c.QpcArrive).ToList();
                    Cap? lastBefore = markCaps.Where(c => c.QpcArrive < qMark).LastOrDefault();
                    Both($"MARK phase={phase} lastBeforeSrt={F(lastBefore is null ? double.NaN : lastBefore.T100ns, 0)} lastBeforeCx={F(lastBefore is null ? double.NaN : lastBefore.Cx, 2)} lastBeforeN={(lastBefore is null ? -1 : lastBefore.N)} baseCount={baseCount} baseFrames={baseFrames} live={dispatcher.LiveAnimationCount()} ctrl={CtrlDescSafe()}");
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
                        double prop = PropXResetMech(out string st);
                        double off = PropOffResetMech(out string stOff);
                        double elapsedMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                        Both($"STREAM phase={phase} t={F(elapsedMs, 0)}ms dCount={MfProbe.mf_cap_count() - baseCount} dFrames={MfProbe.mf_cap_frames() - baseFrames} lastHr=0x{MfProbe.mf_cap_last_hr():X8} postRaw={postCaps.Count} postFilt={filtCaps.Count} nCap={lastFive.Count} capDip={F(capDip, 2)} newestMs={F(newestMs, 0)} srtDeltaMs={F(srtDeltaMs, 2)} propX={F(prop, 2)} propStatus={st} offX={F(off, 2)} offStatus={stOff} ctrl={CtrlDescSafe()} rawLastN={(rawLast is null ? -1 : rawLast.N)} rawLastCx={F(rawLast is null ? double.NaN : rawLast.Cx, 2)}");
                    }
                }

                ControllerSnapshot SpringSnapResetMech()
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

                ControllerSnapshot HoldSnapResetMech()
                {
                    var track = new Track("offsetX", 0);
                    track.To(0, 1.0);
                    var snap = new ControllerSnapshot { Id = 1, Target = 1, ClockTime = 0, Position = 0, Rate = 1, Playing = false };
                    snap.Timeline = new Timeline(new TrackNode(track));
                    snap.OwnedProperties.Add("offsetX");
                    return snap;
                }

                // Phase V1: CompReset only, reproducing 0068 A.
                var snapV1 = SpringSnapResetMech();
                LoweringPlan planV1 = planner.Plan(snapV1);
                Both($"SUBMIT phase=V1 plan={planV1}");
                dispatcher.Submit(snapV1);
                await Task.Delay(3200);
                PreLineResetMech("V1");
                CompReset(0, "reset-mech V1");
                long qMarkV1 = Qpc;
                await ObserveResetMech("V1", qMarkV1, MfProbe.mf_cap_count(), MfProbe.mf_cap_frames(), 12);

                // Phase V2: Withdraw(Cancelled) first, then CompReset.
                var snapV2 = SpringSnapResetMech();
                LoweringPlan planV2 = planner.Plan(snapV2);
                Both($"SUBMIT phase=V2 plan={planV2}");
                dispatcher.Submit(snapV2);
                await Task.Delay(3200);
                PreLineResetMech("V2");
                Both($"WITHDRAW phase=V2 liveBefore={dispatcher.LiveAnimationCount()} ctrlBefore={CtrlDescSafe()}");
                dispatcher.Withdraw(1, EndReason.Cancelled);
                Both($"WITHDRAWN phase=V2 liveAfter={dispatcher.LiveAnimationCount()} ctrlAfter={CtrlDescSafe()}");
                CompReset(0, "reset-mech V2");
                long qMarkV2 = Qpc;
                await ObserveResetMech("V2", qMarkV2, MfProbe.mf_cap_count(), MfProbe.mf_cap_frames(), 12);

                // Phase V3: dispatcher Hold plan at 0, no CompReset.
                var snapV3 = SpringSnapResetMech();
                LoweringPlan planV3 = planner.Plan(snapV3);
                Both($"SUBMIT phase=V3 plan={planV3}");
                dispatcher.Submit(snapV3);
                await Task.Delay(3200);
                PreLineResetMech("V3");
                var snapH = HoldSnapResetMech();
                LoweringPlan planH = planner.Plan(snapH);
                Both($"SUBMIT phase=V3-hold plan={planH}");
                string kind0 = planH.Props.Count > 0 ? planH.Props[0].Kind.ToString() : "none";
                string hold0 = planH.Props.Count > 0 ? F(planH.Props[0].HoldValue, 2) : "none";
                Both($"V3PLAN props={planH.Props.Count} kind0={kind0} hold0={hold0}");
                dispatcher.Submit(snapH);
                long qMarkV3 = Qpc;
                await ObserveResetMech("V3", qMarkV3, MfProbe.mf_cap_count(), MfProbe.mf_cap_frames(), 12);

                // Phase V4: stuck reset, then 120, then 0 again.
                var snapV4 = SpringSnapResetMech();
                LoweringPlan planV4 = planner.Plan(snapV4);
                Both($"SUBMIT phase=V4 plan={planV4}");
                dispatcher.Submit(snapV4);
                await Task.Delay(3200);
                PreLineResetMech("V4");
                CompReset(0, "reset-mech V4 stuck");
                long qMarkV4a = Qpc;
                await ObserveResetMech("V4-stuck", qMarkV4a, MfProbe.mf_cap_count(), MfProbe.mf_cap_frames(), 6);
                CompReset(120, "reset-mech V4 mid");
                long qMarkV4b = Qpc;
                await ObserveResetMech("V4-mid", qMarkV4b, MfProbe.mf_cap_count(), MfProbe.mf_cap_frames(), 6);
                CompReset(0, "reset-mech V4 back");
                long qMarkV4c = Qpc;
                await ObserveResetMech("V4-back", qMarkV4c, MfProbe.mf_cap_count(), MfProbe.mf_cap_frames(), 6);

                dispatcher.Withdraw(1, EndReason.Cancelled);
                CompReset(0, "reset-mech end"); await Task.Delay(300);
                Both($"TOTALS count={MfProbe.mf_cap_count()} frames={MfProbe.mf_cap_frames()} lastHr=0x{MfProbe.mf_cap_last_hr():X8}");
                Both("DIAG VERDICT=OBSERVED");
            }
            Both("===== RESET MECH DIAG DONE =====");
            art.Close();
            Log($"Reset mech diag probe wrote {artPath}");
            try { MfProbe.mf_cap_stop(); } catch { }
        }
        catch (Exception ex)
        {
            Both("RESET MECH DIAG EXCEPTION " + ex);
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
