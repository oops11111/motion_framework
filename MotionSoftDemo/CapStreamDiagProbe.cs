// MF-02 capture-stream diagnostic (0068): follow-up to the Win11
// 0067 report (REPORT-win11-0067.md). There, each settle-diag phase
// showed exactly one post-reset capture (nCap=1, newestMs frozen at
// 16ms/24ms), so its 12 OBS lines repeated a single sample and could
// not tell a stuck presentation apart from a stalled capture stream.
// This probe does not re-judge the reset phenomenon. It measures the
// stream itself: absolute DLL counters (mf_cap_count / mf_cap_frames),
// the SystemRelativeTime delta between successive captures, and
// records arriving with N<=50 (which the 0067 filter hides), across
// three situations: after a settled-spring reset, after a forced
// property-set change with no animation, and while a spring runs.
// Only OBSERVES: no gates, DIAG VERDICT=OBSERVED, never a claim.
// Artifact: win_cap_stream_raw.txt.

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
    private async Task RunCapStreamDiagProbe()
    {
        if (_suiteRunning || _comp is null || _visual is null) return;
        _suiteRunning = true; MeasureButton.IsEnabled = false;
        string artDir = DevLog.Directory();
        Directory.CreateDirectory(artDir);
        string artPath = Path.Combine(artDir, "win_cap_stream_raw.txt");
        var art = new StreamWriter(artPath, false, new UTF8Encoding(false));
        void Both(string s) { Log(s); art.WriteLine(s); art.Flush(); }
        Both("# win_cap_stream_raw.txt — MF-02 capture-stream diagnostic");
        Both("# wall=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "; OS=" + Environment.OSVersion.Version);
        Both("# PHASES: A settled-spring reset, B forced property-set change (no animation), C spring running then reset");
        Both("# STREAM lines: dCount/dFrames are deltas of the absolute DLL counters since the mark; srtDeltaMs is the");
        Both("# SystemRelativeTime delta between successive filtered captures only — SRT is never compared to Qpc.");
        Both("# VERDICT rule: none. DIAG VERDICT=OBSERVED only; no gate is claimed on any phase");
        try
        {
            var hwnd = Process.GetCurrentProcess().MainWindowHandle;
            if (hwnd != IntPtr.Zero) { ShowWindow(hwnd, 9); SetForegroundWindow(hwnd); }
            await DwmFlushProbe(120);
            Both($"DwmFlushVerdict={_dwmFlushVerdict}");
            SetMode(true, "cap-stream-diag");
            CompReset(0, "cap-stream-diag start"); await Task.Delay(300);
            hwnd = Process.GetCurrentProcess().MainWindowHandle;
            Both($"WGC start hr=0x{MfProbe.mf_cap_start(hwnd):X8}");
            CompReset(0, "cap-stream-diag cal settle"); await Task.Delay(400);
            var calQ0 = Qpc; CompReset(37, "cap-stream-diag cal"); await Task.Delay(400); var calQ1 = Qpc;
            CompReset(0, "cap-stream-diag cal end"); await Task.Delay(500);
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

                double PropXCapStream(out string status)
                {
                    var st = _visual!.Properties.TryGetVector3("Translation", out var v);
                    status = st.ToString();
                    return st == CompositionGetValueStatus.Succeeded ? v.X : double.NaN;
                }

                void PreLineCapStream(string phase)
                {
                    var caps = ReadCaptures().Where(c => c.N > 50).OrderBy(c => c.QpcArrive).TakeLast(5).ToList();
                    double capDip = caps.Count > 0
                        ? MedianS1(caps.Select(c => (c.Cx - cx0) / pxPerDip).ToList())
                        : double.NaN;
                    double prop = PropXCapStream(out string st);
                    Both($"PRE phase={phase} capDip={F(capDip, 2)} propX={F(prop, 2)} propStatus={st} nCap={caps.Count} count={MfProbe.mf_cap_count()} frames={MfProbe.mf_cap_frames()} lastHr=0x{MfProbe.mf_cap_last_hr():X8}");
                }

                // Sample the stream after qMark. baseCount/baseFrames are
                // the absolute counters read at the mark. postRaw counts
                // every record at/after the mark (no N filter); the median
                // uses only N>50 records, as in 0067. srtDeltaMs tracks
                // successive filtered captures only.
                async Task ObserveCapStream(string phase, long qMark, int baseCount, int baseFrames, int samples)
                {
                    double lastSrt = -1;
                    var markCaps = ReadCaptures().OrderBy(c => c.QpcArrive).ToList();
                    Cap? lastBefore = markCaps.Where(c => c.QpcArrive < qMark).LastOrDefault();
                    Both($"MARK phase={phase} lastBeforeSrt={F(lastBefore is null ? double.NaN : lastBefore.T100ns, 0)} lastBeforeCx={F(lastBefore is null ? double.NaN : lastBefore.Cx, 2)} lastBeforeN={(lastBefore is null ? -1 : lastBefore.N)} baseCount={baseCount} baseFrames={baseFrames}");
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
                        double prop = PropXCapStream(out string st);
                        double elapsedMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                        Both($"STREAM phase={phase} t={F(elapsedMs, 0)}ms dCount={MfProbe.mf_cap_count() - baseCount} dFrames={MfProbe.mf_cap_frames() - baseFrames} lastHr=0x{MfProbe.mf_cap_last_hr():X8} postRaw={postCaps.Count} postFilt={filtCaps.Count} nCap={lastFive.Count} capDip={F(capDip, 2)} newestMs={F(newestMs, 0)} srtDeltaMs={F(srtDeltaMs, 2)} propX={F(prop, 2)} propStatus={st} rawLastN={(rawLast is null ? -1 : rawLast.N)} rawLastCx={F(rawLast is null ? double.NaN : rawLast.Cx, 2)}");
                    }
                }

                ControllerSnapshot SpringSnapCapStream()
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

                // Phase A: settled-spring reset, reproducing 0067 S.
                var snapA = SpringSnapCapStream();
                LoweringPlan planA = planner.Plan(snapA);
                Both($"SUBMIT phase=A plan={planA}");
                dispatcher.Submit(snapA);
                await Task.Delay(3200);
                PreLineCapStream("A");
                CompReset(0, "cap-stream A");
                long qMarkA = Qpc;
                await ObserveCapStream("A", qMarkA, MfProbe.mf_cap_count(), MfProbe.mf_cap_frames(), 12);

                // Phase B: forced property-set change, no animation.
                CompReset(120, "cap-stream B");
                long qMarkB = Qpc;
                await ObserveCapStream("B", qMarkB, MfProbe.mf_cap_count(), MfProbe.mf_cap_frames(), 6);
                CompReset(0, "cap-stream B back");
                long qMarkB2 = Qpc;
                await ObserveCapStream("B2", qMarkB2, MfProbe.mf_cap_count(), MfProbe.mf_cap_frames(), 6);

                // Phase C: spring running, then reset.
                var snapC = SpringSnapCapStream();
                LoweringPlan planC = planner.Plan(snapC);
                Both($"SUBMIT phase=C plan={planC}");
                dispatcher.Submit(snapC);
                long qMarkC = Qpc;
                await ObserveCapStream("C-motion", qMarkC, MfProbe.mf_cap_count(), MfProbe.mf_cap_frames(), 4);
                await Task.Delay(2200);
                PreLineCapStream("C");
                CompReset(0, "cap-stream C");
                long qMarkC2 = Qpc;
                await ObserveCapStream("C-reset", qMarkC2, MfProbe.mf_cap_count(), MfProbe.mf_cap_frames(), 6);

                dispatcher.Withdraw(1, EndReason.Cancelled);
                CompReset(0, "cap-stream-diag end"); await Task.Delay(300);
                Both($"TOTALS count={MfProbe.mf_cap_count()} frames={MfProbe.mf_cap_frames()} lastHr=0x{MfProbe.mf_cap_last_hr():X8}");
                Both("DIAG VERDICT=OBSERVED");
            }
            Both("===== CAP STREAM DIAG DONE =====");
            art.Close();
            Log($"Cap stream diag probe wrote {artPath}");
            try { MfProbe.mf_cap_stop(); } catch { }
        }
        catch (Exception ex)
        {
            Both("CAP STREAM DIAG EXCEPTION " + ex);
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
