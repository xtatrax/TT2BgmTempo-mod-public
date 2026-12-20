// Runs production Plugin.cs against UnityStubs.cs. This verifies our controller
// decisions and call ordering, not a real loader, Unity mixer or paused voice.
using System;
using System.Collections;
using System.Reflection;
using System.Threading;
using UnityEngine;
using Xtatrax.BgmSpeed;

static class ControllerTests
{
    const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    sealed class Fixture : IDisposable
    {
        internal readonly AudioSource source;
        internal readonly TempoController controller;
        internal Fixture()
        {
            Debug.Messages.Clear();
            AudioClip.Created.Clear();
            AudioClip.NextSetDataResult = true;
            GameObject.FailNextAudioSource = false;
            Time.realtimeSinceStartup = 0;
            GameManager.currentGameManager = new GameManager();
            var go = new GameObject();
            source = go.AddComponent<AudioSource>();
            go.AddComponent<BgmManager>().audioSource = source;
            controller = go.AddComponent<TempoController>();
        }
        internal void Select(AudioClip clip, int frame)
        {
            source.clip = clip;
            source.timeSamples = 0;
            source.Play();
            source.timeSamples = frame;
        }
        internal void StartSong(AudioClip clip)
        {
            var manager = source.GetComponent<BgmManager>();
            Harmony_Patch.BeforeBgmPlay(manager);
            if (source.isPlaying) source.Stop();
            source.clip = clip;
            Harmony_Patch.PlayAtTempo(source);
            Harmony_Patch.AfterBgmPlay(manager);
        }
        internal void Tick(float? gameVolume = null)
        {
            Time.realtimeSinceStartup += 0.016f;
            var manager = source.GetComponent<BgmManager>();
            Harmony_Patch.BeforeBgmUpdate(manager);
            if (gameVolume.HasValue) source.volume = gameVolume.Value;
            Harmony_Patch.AfterBgmUpdate(manager);
            Invoke(controller, "LateUpdate");
        }
        internal void Until(Func<bool> complete, string label)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(3);
            while (!complete())
            {
                Tick();
                if (DateTime.UtcNow >= deadline) throw new Exception("Timed out: " + label + "\n" + string.Join("\n", Debug.Messages.ToArray()));
                Thread.Sleep(1);
            }
        }
        public void Dispose()
        {
            object worker = Field(controller, "worker");
            Invoke(controller, "OnDestroy");
            if (worker != null)
            {
                DateTime deadline = DateTime.UtcNow.AddSeconds(3);
                while (!(bool)Field(worker, "done"))
                {
                    if (DateTime.UtcNow >= deadline) throw new Exception("Worker did not cancel on teardown");
                    Thread.Sleep(1);
                }
            }
        }
    }

    static void Main()
    {
        Console.WriteLine("Controller tests use host stubs; Unity and loader integration remain unverified.");
        UnsupportedTracksDoNotDisableController();
        GameRequestedPlaybackClearsRetainedSeek();
        FirstPlayUsesRequestedTempo();
        OpeningTrackChangesAndPauses();
        OpeningFailuresRecover();
        EarlySpeedSelection();
        NewSongDuringConversion();
        PauseAndStopKeepClipUntilPlayback();
        PauseDefersCompletedConversion();
        PositionMappingAndVariantSwitches();
        PreferredVariantPublishesBeforeWorkerCompletes();
        LaterWorkerFailureRestoresPreferredVariant();
        FailedWorkerDoesNotRestoreAnotherCachedTrack();
        PreparationAtUnitSpeed();
        PendingReadsCancelOnTrackChangeAndManagementEnd();
        WorkerCancellation();
        BudgetAndEviction();
        FailedSetDataRecovers();
        TeardownRestoresOriginal();
        CrossfadeUsesLinearGainsAndGameVolume();
        CrossfadeCancelsForGamePlaybackChanges();
        RapidSpeedChangesUseOneOutgoingVoice();
        CrossfadeFailureFallsBackToDirectSwitch();
    }

    static AudioClip Track(string name, int frames = 2048)
    {
        var clip = new AudioClip { name = name, samples = frames, channels = 2, frequency = 8000 };
        if (frames <= 200000)
        {
            clip.data = new float[frames * 2];
            for (int i = 0; i < frames; i++)
            {
                float sample = (float)(0.2 * Math.Sin(2 * Math.PI * 440 * i / clip.frequency));
                clip.data[2 * i] = sample;
                clip.data[2 * i + 1] = -sample;
            }
        }
        return clip;
    }

    static void UnsupportedTracksDoNotDisableController()
    {
        using (var f = new Fixture())
        {
            var unreadable = Track("unreadable");
            unreadable.readable = false;
            f.Select(unreadable, 128); f.Tick(); f.Tick();
            Check(f.source.clip == unreadable && unreadable.getDataCalls == 1, "unreadable PCM is skipped once");
            var compressed = Track("compressed"); compressed.loadType = AudioClipLoadType.CompressedInMemory;
            f.Select(compressed, 128); f.Tick(); f.Tick();
            Check(compressed.getDataCalls == 0 && f.source.clip == compressed, "compressed PCM is never read");
            var good = Track("good after skipped tracks"); f.Select(good, 512);
            f.Until(() => f.source.clip != good, "next normal clip conversion");
            Check(!(bool)Field(f.controller, "failed"), "skipped tracks do not disable later conversion");
            foreach (string message in Debug.Messages) if (message.StartsWith("ERROR")) throw new Exception(message);
        }
    }

    static void FirstPlayUsesRequestedTempo()
    {
        foreach (int level in new[] { 2, 3 })
        using (var f = new Fixture())
        {
            var original = Track("cold " + level, 150001);
            // Make the intro non-periodic so a raw copy, a gap, or a repeated
            // window cannot pass a comparison based only on frequency.
            for (int i = 0; i < original.samples; i++)
            {
                original.data[2*i] *= (float)(i % 2231) / 2231;
                original.data[2*i+1] = -original.data[2*i];
            }
            GameManager.currentGameManager.gameSpeedLevel = level;
            double speed = level == 2 ? 1.5 : 2;
            float[] expected = Tempo.Stretch(original.data, original.channels, original.frequency, speed);
            f.StartSong(original);
            AudioClip fast = f.source.clip;
            Check(fast != original && fast == f.source.lastPlayed && f.source.playCalls == 1 &&
                f.source.timeSamples == 0 && f.source.pitch == 1 && fast.samples * fast.channels == expected.Length,
                "first Play uses the correct duration and starts at zero with unchanged pitch x" + speed);
            Check(original.getDataCalls == 1 && !(bool)Field(Field(f.controller, "active"), "started")
                && !(bool)Field(f.controller, "crossfadeActive"), "cold start needs one chunk and no normal-speed voice x" + speed);
            Check(SamePcm(fast.data, expected, 2000 * fast.channels), "first 250 ms match fully stretched PCM x" + speed);
            f.source.timeSamples = 800;
            f.Tick();
            Check(SamePcm(fast.data, expected, 2600 * fast.channels), "next PCM block is contiguous before the worker starts x" + speed);
            f.Until(() => (bool)Field(Field(f.controller, "active"), "done") && Field(f.controller, "worker") == null, "opening completion");
            Check(f.source.clip == fast && f.source.timeSamples == 800 && f.source.playCalls == 1
                && SamePcm(fast.data, expected, expected.Length), "full render completes in place without seek or replay x" + speed);
            int reads = original.getDataCalls;
            f.StartSong(original);
            Check(f.source.lastPlayed == fast && f.source.timeSamples == 0 && f.source.playCalls == 2
                && original.getDataCalls == reads, "cached replay starts immediately on the same fast clip x" + speed);
            GameManager.currentGameManager.gameSpeedLevel = 5 - level;
            f.StartSong(original);
            Check(f.source.lastPlayed != fast && f.source.lastPlayed != original && f.source.timeSamples == 0
                && f.source.playCalls == 3 && original.getDataCalls == reads, "other ready speed is selected before Play x" + speed);
        }
    }

    static bool SamePcm(float[] actual, float[] expected, int length)
    {
        if (actual == null || actual.Length < length) return false;
        for (int i = 0; i < length; i++) if (actual[i] != expected[i]) return false;
        return true;
    }

    static void OpeningTrackChangesAndPauses()
    {
        using (var f = new Fixture())
        {
            var a = Track("cold A", 150000); f.StartSong(a);
            var first = f.source.clip;
            f.source.timeSamples = 1000; f.source.Pause(); f.Tick();
            Check(!f.source.isPlaying && f.source.clip == first && f.source.timeSamples == 1000 && a.getDataCalls == 1,
                "paused opening retains position and does not read or restart");
            f.source.UnPause(); f.Tick();
            Check(f.source.clip == first && f.source.playCalls == 1 && a.getDataCalls == 2, "opening refill resumes on same voice");
            GameManager.currentGameManager.gameSpeedLevel = 3;
            var b = Track("cold B", 150000); f.StartSong(b);
            Check(first.destroyed && !a.destroyed && f.source.clip.samples == b.samples / 2
                && f.source.timeSamples == 0 && f.source.playCalls == 2, "cold track change cancels old opening and starts new TT2 speed");
            var second = f.source.clip;
            f.source.Stop(); f.Tick();
            Check(!f.source.isPlaying && f.source.playCalls == 2 && f.source.clip == second, "stop during opening never restarts playback");
            f.source.Play(); f.source.timeSamples = 400;
            GameManager.currentGameManager.ManageStarted = false; f.Tick();
            Check(f.source.clip == b && f.source.timeSamples == 800 && second.destroyed && !b.destroyed
                && Count(f.controller, "originals") == 0, "end of management restores mapped position before dropping opening");
            f.StartSong(a);
            Check(f.source.clip == a && f.source.timeSamples == 0, "outside management keeps original song");
        }
    }

    static void OpeningFailuresRecover()
    {
        using (var f = new Fixture())
        {
            var unsupported = Track("stream"); unsupported.loadType = AudioClipLoadType.Streaming;
            f.StartSong(unsupported);
            Check(f.source.lastPlayed == unsupported && unsupported.getDataCalls == 0, "streaming song starts unchanged");
            var bad = Track("opening write failure", 150000);
            AudioClip.NextSetDataResult = false;
            f.StartSong(bad);
            Check(f.source.lastPlayed == bad && !bad.destroyed && f.source.playCalls == 2 && Count(f.controller, "originals") == 0,
                "initial SetData failure plays original once and frees the partial clip");
            var refill = Track("refill failure", 150000);
            f.StartSong(refill); var fast = f.source.clip;
            f.source.timeSamples = 200; fast.writable = false; f.Tick();
            Check(f.source.clip == refill && f.source.timeSamples == 300 && fast.destroyed && !refill.destroyed,
                "mid-opening refill failure restores the original at matching position");
            var read = Track("second read failure", 150000);
            f.StartSong(read); f.source.timeSamples = 600; read.readable = false; f.Tick();
            Check(f.source.clip == read && f.source.timeSamples == 900 && f.source.isPlaying, "read failure cannot leave unwritten audio playing");
            var good = Track("healthy opening", 150000); f.StartSong(good);
            Check(f.source.clip != good && f.source.isPlaying && !(bool)Field(f.controller, "failed"), "a new song still starts fast after failures");
        }
    }

    static void EarlySpeedSelection()
    {
        using (var f = new Fixture())
        {
            GameManager.currentGameManager.gameSpeedLevel = 1;
            var clip = Track("TT2 during intro", 150000);
            f.StartSong(clip); f.Tick();
            Check(f.source.lastPlayed == clip && AudioClip.Created.Count == 0, "normal-speed start keeps the original");
            GameManager.currentGameManager.gameSpeedLevel = 3;
            f.source.timeSamples = 800; f.Tick();
            Check(f.source.clip.samples == clip.samples / 2 && f.source.timeSamples == 400
                && (bool)Field(f.controller, "crossfadeActive") && clip.getDataCalls == 2,
                "TT2 just after song start crossfades before the last PCM read");
        }
    }

    static void NewSongDuringConversion()
    {
        using (var f = new Fixture())
        {
            var converting = Track("converting", 65536);
            converting.frequency = 44100;
            f.StartSong(converting);
            var first = f.source.clip;
            GameManager.currentGameManager.gameSpeedLevel = 3;
            var next = Track("new song", 150000);
            f.StartSong(next);
            Check(f.source.lastPlayed.samples == next.samples / 2 && f.source.playCalls == 2 && f.source.timeSamples == 0
                && f.source.clip != first && !converting.destroyed, "another song starts fast while a previous conversion is winding down");
            f.source.timeSamples = 6000; f.Tick();
            Check(f.source.clip == next && f.source.timeSamples == 12000 && f.source.isPlaying,
                "a seek beyond the opening falls back at the mapped frame");
            var custom = Track("high rate", 150000);
            custom.frequency = 192000;
            f.StartSong(custom);
            Check(f.source.clip.samples == 75000 && custom.getDataCalls == 2 && f.source.timeSamples == 0,
                "a high-rate opening reads enough input to include its search window");
        }
    }

    static void PauseAndStopKeepClipUntilPlayback()
    {
        using (var f = new Fixture())
        {
            var original = Track("pause original"); f.Select(original, 1024);
            f.Until(() => f.source.clip != original, "pause variant");
            AudioClip variant = f.source.clip;
            f.source.timeSamples = variant.samples / 3;
            int pausedFrame = f.source.timeSamples, plays = f.source.playCalls;
            f.source.Pause(); GameManager.currentGameManager.gameSpeedLevel = 1; f.Tick(); f.Tick();
            Check(f.source.clip == variant && f.source.timeSamples == pausedFrame && f.source.playCalls == plays,
                "pause defers clip replacement and preserves frame");
            f.source.UnPause(); f.source.operations.Clear(); f.source.seekValues.Clear(); f.Tick();
            Check(f.source.clip == original && f.source.timeSamples == PlaybackPolicy.MapFrame(pausedFrame, variant.samples, original.samples),
                "resume maps position back to original");
            Check(string.Join(",", f.source.operations.ToArray()) == "clip,seek,play,seek", "replacement clears retained seek before Play then restores mapped position");
            Check(f.source.seekValues.Count == 2 && f.source.seekValues[0] == 0
                && f.source.seekValues[1] == PlaybackPolicy.MapFrame(pausedFrame, variant.samples, original.samples),
                "replacement seek values are safe zero followed by mapped frame");
            f.source.Stop(); GameManager.currentGameManager.gameSpeedLevel = 3; f.Tick();
            Check(f.source.clip == original && !f.source.isPlaying && f.source.timeSamples == 0, "stopped voice stays stopped");
            f.source.Play(); f.Until(() => f.source.clip != original, "stopped speed change after playback resumes");
            Check(f.source.clip != original && f.source.isPlaying, "stopped speed change applies after game playback resumes");
        }
    }

    static void GameRequestedPlaybackClearsRetainedSeek()
    {
        using (var f = new Fixture())
        {
            var original = Track("old game track");
            var replacement = Track("new game track");
            var bgm = f.source.GetComponent<BgmManager>();
            f.Select(original, 700);
            f.source.nextPlayFrame = 700;
            bgm.PlayBgm(replacement);
            Check(f.source.timeSamples == 700, "stub reproduces retained seek on game-requested playback");
            int plays = f.source.playCalls;
            Harmony_Patch.AfterBgmPlay(bgm);
            Check(f.source.clip == replacement && f.source.timeSamples == 0 && f.source.isPlaying && f.source.playCalls == plays,
                "game PlayBgm postfix starts replacement at zero without another Play");
            f.source.nextPlayFrame = 900;
            bgm.PlayBgm(replacement);
            Harmony_Patch.AfterBgmPlay(bgm);
            Check(f.source.timeSamples == 0, "game-requested same-track restart also clears retained seek");
            f.source.timeSamples = 321; f.source.Pause(); plays = f.source.playCalls;
            Harmony_Patch.AfterBgmPlay(bgm);
            Check(f.source.timeSamples == 321 && !f.source.isPlaying && f.source.playCalls == plays,
                "PlayBgm postfix does not seek or resume a nonplaying source");
            Harmony_Patch.BeforeBgmPlay(bgm);
            Check(f.source.timeSamples == 0 && !f.source.isPlaying && f.source.playCalls == plays,
                "PlayBgm prefix clears paused cursor without resuming playback");
            var shortTrack = Track("short replacement", 256);
            f.Select(original, 700);
            bool rejected = false;
            try { bgm.PlayBgm(shortTrack); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "stub rejects a retained seek beyond a shorter target at Play");
            f.Select(original, 700);
            Harmony_Patch.BeforeBgmPlay(bgm);
            bgm.PlayBgm(shortTrack);
            Harmony_Patch.AfterBgmPlay(bgm);
            Check(f.source.clip == shortTrack && f.source.timeSamples == 0 && f.source.isPlaying,
                "PlayBgm prefix and postfix safely start a shorter replacement from zero");
            f.source.clip = null; f.source.timeSamples = 12;
            Harmony_Patch.AfterBgmPlay(bgm);
            Harmony_Patch.BeforeBgmPlay(bgm);
            Harmony_Patch.AfterBgmPlay(null);
            Harmony_Patch.BeforeBgmPlay(null);
            Harmony_Patch.AfterBgmPlay(new GameObject().AddComponent<BgmManager>());
            Harmony_Patch.BeforeBgmPlay(new GameObject().AddComponent<BgmManager>());
            Check(f.source.timeSamples == 12, "PlayBgm postfix safely handles absent clip source and manager");
        }
    }

    static void PositionMappingAndVariantSwitches()
    {
        Check(PlaybackPolicy.MapFrame(75, 100, 40) == 30 && PlaybackPolicy.MapFrame(40, 40, 100) == 99,
            "frame mapping scales and clamps");
        Check(PlaybackPolicy.MapFrame(-1, 100, 50) == 0 && PlaybackPolicy.MapFrame(1, 0, 50) == 0,
            "frame mapping handles invalid boundaries");
        using (var f = new Fixture())
        {
            var original = Track("mapping"); f.Select(original, 1024);
            f.source.nextPlayFrame = 777;
            f.Until(() => f.source.clip != original, "mapping variant 1.5");
            Check(f.source.timeSamples == PlaybackPolicy.MapFrame(1024, original.samples, f.source.clip.samples), "original to 1.5 position fraction");
            AudioClip fast = f.source.clip; f.source.timeSamples = fast.samples / 2; int previousFrame = f.source.timeSamples;
            GameManager.currentGameManager.gameSpeedLevel = 3;
            f.Until(() => f.source.clip.samples == (int)Math.Round(original.samples / 2.0), "mapping variant 2");
            Check(f.source.clip.samples == (int)Math.Round(original.samples / 2.0)
                && f.source.timeSamples == PlaybackPolicy.MapFrame(previousFrame, fast.samples, f.source.clip.samples), "1.5 to 2 position fraction");
            AudioClip fastest = f.source.clip; previousFrame = f.source.timeSamples;
            GameManager.currentGameManager.gameSpeedLevel = 1;
            f.Until(() => f.source.clip == original, "mapping back to original after fade");
            Check(f.source.clip == original && f.source.timeSamples == PlaybackPolicy.MapFrame(previousFrame, fastest.samples, original.samples), "2 to original position fraction");
            Check(f.source.GetComponent<BgmManager>().playBgmCalls == 0, "TT2 variant switches bypass game PlayBgm reset postfix");
        }
    }

    static void PauseDefersCompletedConversion()
    {
        using (var f = new Fixture())
        {
            // A short conversion can finish inside the first Tick. Prepare at
            // 1x so the first fast request always occurs while paused.
            GameManager.currentGameManager.gameSpeedLevel = 1;
            var original = Track("pause during conversion", 16384); f.Select(original, 4096); f.Tick();
            object job = Field(f.controller, "active"); f.source.Pause();
            GameManager.currentGameManager.gameSpeedLevel = 2;
            f.Until(() => (bool)Field(job, "done"), "conversion while source paused");
            f.Tick();
            Check(f.source.clip == original && f.source.timeSamples == 4096 && AudioClip.Created.Count == 0,
                "completed conversion waits through pause without creating a replacement voice");
            f.source.UnPause(); f.Tick();
            Check(f.source.clip != original && f.source.timeSamples == PlaybackPolicy.MapFrame(4096, original.samples, f.source.clip.samples),
                "completed conversion applies after resume at retained fraction");
        }
    }

    static void PreparationAtUnitSpeed()
    {
        using (var f = new Fixture())
        {
            var original = Track("prepare at 1x");
            f.Select(original, 200);
            GameManager game = GameManager.currentGameManager;
            game.ManageStarted = false;
            game.gameSpeedLevel = 1;
            f.Tick();
            Check(original.getDataCalls == 0, "preparation waits for management to start");

            game.ManageStarted = true;
            f.Tick();
            object job = Field(f.controller, "active");
            f.Until(() => (bool)Field(job, "done"), "1x preparation to finish");
            f.Tick();
            Check(f.source.clip == original && f.source.timeSamples == 200 && AudioClip.Created.Count == 0,
                "1x preparation leaves playback unchanged and defers Unity clip creation");

            game.gameSpeedLevel = 3;
            f.Tick();
            Check(f.source.clip.samples == original.samples / 2 && original.getDataCalls == 1,
                "prepared 2x applies without another PCM read");
        }
    }

    static void PendingReadsCancelOnTrackChangeAndManagementEnd()
    {
        using (var f = new Fixture())
        {
            var a = Track("partial A", 150000); f.Select(a, 0); f.Tick();
            object first = Field(f.controller, "active");
            Check((int)Field(first, "readFrames") == PlaybackPolicy.ReadFramesPerTick && !(bool)Field(first, "started"), "PCM reads are chunked");
            var b = Track("partial B", 150000); f.Select(b, 0); f.Tick();
            Check((bool)Field(first, "cancel") && Field(first, "pcm") == null && Count(f.controller, "originals") == 1,
                "track change cancels partial PCM allocation");
            object second = Field(f.controller, "active"); GameManager.currentGameManager.gameSpeedLevel = 1; f.Tick();
            Check(!(bool)Field(second, "cancel") && ReferenceEquals(second, Field(f.controller, "active")) && b.getDataCalls == 2,
                "returning to 1x preserves in-progress preparation for the same track");
            GameManager.currentGameManager.ManageStarted = false; f.Tick();
            Check((bool)Field(second, "cancel") && Count(f.controller, "originals") == 0 && (long)Field(f.controller, "reservedBytes") == 0,
                "management end cancels partial PCM allocation");
        }
    }

    // Inject a published first result without starting a thread. This makes the
    // publication/reaping state machine deterministic independently of scheduler
    // timing; the other cases continue to run the actual conversion worker.
    static object InjectPreferredResult(Fixture f, AudioClip original, int index)
    {
        f.Select(original, original.samples / 2);
        f.Tick();
        object job = Field(f.controller, "active");
        if ((bool)Field(job, "started")) throw new Exception("Injection requires a partial PCM read");
        SetField(job, "started", true);
        SetField(job, "pcm", null);
        SetField(job, "readBuffer", null);
        var ready = (float[][])Field(job, "ready");
        ready[index] = new float[(int)Math.Round(original.samples / (index == 0 ? 1.5 : 2.0)) * original.channels];
        SetField(job, "readyMask", 1 << index);
        SetField(f.controller, "worker", job);
        return job;
    }

    static void PreferredVariantPublishesBeforeWorkerCompletes()
    {
        foreach (int index in new[] { 0, 1 })
        {
            using (var f = new Fixture())
            {
                GameManager.currentGameManager.gameSpeedLevel = index + 2;
                var original = Track("preferred first " + index, 150000);
                object job = InjectPreferredResult(f, original, index);
                try
                {
                    f.Tick();
                    Check(f.source.clip != original && !(bool)Field(job, "done")
                        && (int)Field(job, "readyMask") == (1 << index), "preferred variant applies before second conversion completes " + index);
                    Check(f.source.timeSamples == PlaybackPolicy.MapFrame(original.samples / 2, original.samples, f.source.clip.samples),
                        "early preferred variant retains position fraction " + index);
                    AudioClip preferred = f.source.clip;
                    GameManager.currentGameManager.gameSpeedLevel = 3 - index;
                    f.Tick();
                    Check(f.source.clip == preferred && !(bool)Field(f.controller, "failed"), "unpublished second variant waits safely " + index);
                }
                finally
                {
                    SetField(job, "done", true);
                    f.Tick();
                }
            }
        }
    }

    static void LaterWorkerFailureRestoresPreferredVariant()
    {
        foreach (bool cancelled in new[] { false, true })foreach (bool paused in new[] { false, true })
        {
            using (var f = new Fixture())
            {
                var original = Track("second conversion failure " + cancelled, 150000);
                object job = InjectPreferredResult(f, original, 0);
                try
                {
                    f.Tick();
                    AudioClip preferred = f.source.clip;
                    int position = f.source.timeSamples;
                    if (paused) f.source.Pause();
                    if (cancelled) SetField(job, "cancel", true);
                    else SetField(job, "error", new InvalidOperationException("injected second conversion error"));
                    SetField(job, "done", true);
                    // Outside management, the worker is still reaped, but no
                    // new preparation starts after a cancellation.
                    GameManager.currentGameManager.ManageStarted = false;
                    f.Tick();
                    if (paused)
                    {
                        Check(f.source.clip == preferred && !preferred.destroyed && f.source.timeSamples == position
                            && Field(f.controller, "worker") == job, "second conversion failure defers restore while paused " + cancelled);
                        f.source.UnPause();
                        f.Tick();
                    }
                    Check(f.source.clip == original && f.source.timeSamples == PlaybackPolicy.MapFrame(position, preferred.samples, original.samples),
                        "second conversion failure restores first variant to original " + cancelled + "/" + paused);
                    Check(preferred.destroyed && !original.destroyed && !TrackCached(f.controller, job)
                        && Count(f.controller, "variants") == 0 && (long)Field(f.controller, "reservedBytes") <= PlaybackPolicy.CacheBudgetBytes,
                        "second conversion failure destroys generated cache " + cancelled + "/" + paused);
                    Check(!(bool)Field(f.controller, "failed") && Count(f.controller, "skipped") == (cancelled ? 0 : 1),
                        "second conversion failure remains local to track " + cancelled + "/" + paused);
                }
                finally { SetField(job, "done", true); }
            }
        }
    }

    static void FailedWorkerDoesNotRestoreAnotherCachedTrack()
    {
        using (var f = new Fixture())
        {
            var cachedOriginal = Track("unrelated cached track"); f.Select(cachedOriginal, 0);
            f.Until(() => f.source.clip != cachedOriginal, "unrelated cached variant");
            f.Until(() => Field(f.controller, "worker") == null, "unrelated cached worker completion");
            AudioClip cachedVariant = f.source.clip;
            var failingOriginal = Track("failing worker", 150000);
            object job = InjectPreferredResult(f, failingOriginal, 0);
            try
            {
                f.Tick(); AudioClip failingVariant = f.source.clip;
                SetField(job, "error", new InvalidOperationException("injected background failure"));
                SetField(job, "done", true);
                f.Select(cachedVariant, 300);
                int plays = f.source.playCalls;
                f.Tick();
                Check(f.source.clip == cachedVariant && f.source.timeSamples == 300 && f.source.playCalls == plays
                    && !cachedVariant.destroyed && failingVariant.destroyed,
                    "failed worker preserves another track's cached voice and position");
            }
            finally { SetField(job, "done", true); }
        }
    }

    static void WorkerCancellation()
    {
        using (var f = new Fixture())
        {
            var clip = Track("worker cancellation", 65536); f.Select(clip, 0); f.Tick();
            object job = Field(f.controller, "active");
            Check((bool)Field(job, "started"), "conversion is queued after PCM read");
            // Set cancel deterministically via the controller path. A worker may
            // finish first; the production code then legitimately caches it.
            GameManager.currentGameManager.ManageStarted = false; f.Tick();
            f.Until(() => Field(f.controller, "worker") == null, "worker cancellation reaping");
            if ((bool)Field(job, "cancel"))
                Check(Count(f.controller, "originals") == 0 && (long)Field(f.controller, "reservedBytes") == 0,
                    "cancelled worker releases reserved cache");
            else Check((bool)Field(job, "done"), "already completed worker remains a valid cache entry");
        }
    }

    static void BudgetAndEviction()
    {
        using (var f = new Fixture())
        {
            var large = Track("over budget", 100000000); f.Select(large, 0); f.Tick();
            Check(large.getDataCalls == 0 && Count(f.controller, "originals") == 0, "over budget clip is skipped before PCM allocation");
            AudioClip firstVariant = null;
            for (int i = 0; i < PlaybackPolicy.MaxTracks + 1; i++)
            {
                var original = Track("cache " + i); f.Select(original, 0);
                f.Until(() => f.source.clip != original, "cache variant " + i);
                f.Until(() => Field(f.controller, "worker") == null, "complete both cached variants " + i);
                if (i == 0) firstVariant = f.source.clip;
                Check(!original.destroyed, "cache retains game original " + i);
            }
            Check(Count(f.controller, "originals") == PlaybackPolicy.MaxTracks && firstVariant.destroyed, "least recently used variant evicted at track cap");
            Check((long)Field(f.controller, "reservedBytes") <= PlaybackPolicy.CacheBudgetBytes, "cache accounting stays within budget");
        }
    }

    static void FailedSetDataRecovers()
    {
        using (var f = new Fixture())
        {
            var original = Track("SetData failure"); f.Select(original, 100);
            AudioClip.NextSetDataResult = false;
            f.Until(() => Count(f.controller, "skipped") == 1, "SetData failure");
            Check(f.source.clip == original && !(bool)Field(f.controller, "failed") && Count(f.controller, "originals") == 0,
                "SetData failure retains original and releases track");
            Check(AudioClip.Created.Count == 1 && AudioClip.Created[0].destroyed, "failed generated clip is destroyed");
            var next = Track("after SetData failure"); f.Select(next, 100);
            f.Until(() => f.source.clip != next, "conversion after SetData failure");
            Check(true, "later track converts after SetData failure");
        }
    }

    static void TeardownRestoresOriginal()
    {
        foreach (bool paused in new[] { false, true })
        {
            using (var f = new Fixture())
            {
                var original = Track("teardown " + paused); f.Select(original, 1024);
                f.Until(() => f.source.clip != original, "teardown variant");
                AudioClip variant = f.source.clip; f.source.timeSamples = variant.samples / 2;
                int frame = f.source.timeSamples, plays = f.source.playCalls;
                if (paused) f.source.Pause();
                Invoke(f.controller, "OnDestroy");
                Check(f.source.clip == original && f.source.timeSamples == PlaybackPolicy.MapFrame(frame, variant.samples, original.samples), "teardown restores original position " + paused);
                Check(f.source.isPlaying == !paused && f.source.playCalls == plays + (paused ? 0 : 1), "teardown preserves playing state " + paused);
                Check(variant.destroyed && !original.destroyed && Count(f.controller, "originals") == 0 && (long)Field(f.controller, "reservedBytes") == 0,
                    "teardown destroys generated clips only " + paused);
            }
        }
    }

    static AudioClip PrepareCrossfade(Fixture f)
    {
        var original = Track("crossfade"); f.Select(original, 1024);
        f.Until(() => f.source.clip != original, "first crossfade variant");
        f.Until(() => Field(f.controller, "worker") == null && !(bool)Field(f.controller, "crossfadeActive"), "cached variants and completed initial fade");
        return original;
    }

    static void CrossfadeUsesLinearGainsAndGameVolume()
    {
        using (var f = new Fixture())
        {
            PrepareCrossfade(f);
            AudioClip previous = f.source.clip;
            f.source.timeSamples = previous.samples / 3;
            int previousFrame = f.source.timeSamples;
            var route = new object(); f.source.outputAudioMixerGroup = route;
            f.source.loop = true; f.source.panStereo = 0.2f;
            GameManager.currentGameManager.gameSpeedLevel = 3;
            f.Tick(0.6f);
            var outgoing = (AudioSource)Field(f.controller, "outgoingSource");
            Check((bool)Field(f.controller, "crossfadeActive") && outgoing.isPlaying && outgoing.clip == previous
                && outgoing.timeSamples == previousFrame && f.source.clip != previous, "same-track switch overlaps outgoing at its current position");
            Check(Near(f.source.volume, 0) && Near(outgoing.volume, 0.6f), "crossfade starts with the outgoing gain only");
            Check(outgoing.outputAudioMixerGroup == route && outgoing.loop && Near(outgoing.panStereo, 0.2f)
                && outgoing.transform.parent == f.source.transform && outgoing.pitch == f.source.pitch,
                "outgoing voice follows the BGM route playback settings and parent");
            float start = (float)Field(f.controller, "crossfadeStartedAt");
            Time.realtimeSinceStartup = start + 0.024f; f.Tick(0.4f);
            Check(Near(f.source.volume, 0.2f) && Near(outgoing.volume, 0.2f)
                && Near(f.source.volume + outgoing.volume, 0.4f), "linear midpoint follows changed game volume without a gain peak");
            var manager = f.source.GetComponent<BgmManager>();
            Harmony_Patch.BeforeBgmUpdate(manager);
            Harmony_Patch.AfterBgmUpdate(manager);
            Check(Near(f.source.volume, 0.2f) && Near(outgoing.volume, 0.2f),
                "Update postfix reapplies gains before potentially expensive LateUpdate work");
            Time.realtimeSinceStartup = start + 0.044f; f.Tick();
            Check(Near(f.source.volume + outgoing.volume, 0.4f), "game Update without a volume write does not compound fade attenuation");
            f.source.volume = 0.25f;
            Time.realtimeSinceStartup = start + 0.048f; f.Tick();
            Check(Near(f.source.volume + outgoing.volume, 0.25f), "external volume change before Update becomes the new fade baseline");
            Time.realtimeSinceStartup = start + TempoController.CrossfadeSeconds; f.Tick();
            Check(!(bool)Field(f.controller, "crossfadeActive") && !outgoing.isPlaying && outgoing.clip == null
                && Near(f.source.volume, 0.25f), "unscaled fade completes and restores the full current game volume");
        }
    }

    static void CrossfadeCancelsForGamePlaybackChanges()
    {
        foreach (string change in new[] { "pause", "stop", "clip", "game_play", "disable", "destroy" })
        {
            using (var f = new Fixture())
            {
                PrepareCrossfade(f);
                GameManager.currentGameManager.gameSpeedLevel = 3; f.Tick(0.7f);
                var outgoing = (AudioSource)Field(f.controller, "outgoingSource");
                int frame = f.source.timeSamples;
                if (change == "pause") f.source.Pause();
                else if (change == "stop") f.source.Stop();
                else if (change == "clip") f.Select(Track("new game clip"), 100);
                else if (change == "game_play") Harmony_Patch.BeforeBgmPlay(f.source.GetComponent<BgmManager>());
                else if (change == "disable") Invoke(f.controller, "OnDisable");
                else Invoke(f.controller, "OnDestroy");
                if (change != "disable" && change != "destroy" && change != "game_play") f.Tick();
                Check(!(bool)Field(f.controller, "crossfadeActive") && !outgoing.isPlaying
                    && outgoing.clip == null && Near(f.source.volume, 0.7f), "game playback change cancels outgoing voice and restores volume: " + change);
                if (change == "pause") Check(!f.source.isPlaying && f.source.timeSamples == frame, "pause cancellation preserves the main paused voice");
                if (change == "stop") Check(!f.source.isPlaying && f.source.timeSamples == 0, "stop cancellation never restarts the main voice");
                if (change == "destroy") Check(outgoing.gameObject.destroyed, "controller teardown destroys its outgoing child");
            }
        }
    }

    static void RapidSpeedChangesUseOneOutgoingVoice()
    {
        using (var f = new Fixture())
        {
            PrepareCrossfade(f); AudioClip firstVariant = f.source.clip;
            GameManager.currentGameManager.gameSpeedLevel = 3; f.Tick();
            var outgoing = (AudioSource)Field(f.controller, "outgoingSource");
            AudioClip firstTarget = f.source.clip;
            int mainPlays = f.source.playCalls, outgoingPlays = outgoing.playCalls;
            GameManager.currentGameManager.gameSpeedLevel = 1; f.Tick();
            GameManager.currentGameManager.gameSpeedLevel = 2; f.Tick();
            Check(f.source.clip == firstTarget && f.source.playCalls == mainPlays && outgoing.playCalls == outgoingPlays,
                "rapid requests wait for the active bounded crossfade");
            f.Until(() => f.source.clip == firstVariant, "latest rapid speed selection");
            Check((AudioSource)Field(f.controller, "outgoingSource") == outgoing && outgoing.playCalls == outgoingPlays + 1,
                "latest speed wins with one reused outgoing voice");
        }
    }

    static void CrossfadeFailureFallsBackToDirectSwitch()
    {
        using (var f = new Fixture())
        {
            var original = Track("no auxiliary audio source"); f.Select(original, 1024);
            GameObject.FailNextAudioSource = true;
            f.Until(() => f.source.clip != original, "fallback direct variant");
            Check(!(bool)Field(f.controller, "failed") && !(bool)Field(f.controller, "crossfadeActive")
                && Near(f.source.volume, 1f) && f.source.isPlaying, "auxiliary allocation failure preserves direct tempo switching");
        }
    }

    static bool Near(float a, float b) { return Math.Abs(a - b) < 0.00001f; }

    static object Field(object target, string name) { return target.GetType().GetField(name, PrivateInstance | BindingFlags.Public).GetValue(target); }
    static void SetField(object target, string name, object value) { target.GetType().GetField(name, PrivateInstance | BindingFlags.Public).SetValue(target, value); }
    static int Count(object target, string name) { return (int)Field(target, name).GetType().GetProperty("Count").GetValue(Field(target, name), null); }
    static bool TrackCached(object controller, object track)
    {
        foreach (object candidate in ((IDictionary)Field(controller, "originals")).Values) if (candidate == track) return true;
        return false;
    }
    static void Invoke(object target, string name) { target.GetType().GetMethod(name, PrivateInstance).Invoke(target, null); }
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS " + message); }
}
