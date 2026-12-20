using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using UnityEngine;

namespace Xtatrax.BgmSpeed
{
    // BaseMod/LMM discovers this simple type name and invokes its public constructor.
    public class Harmony_Patch
    {
        static bool installed;

        public Harmony_Patch()
        {
            if (installed) return;
            try
            {
                Type harmony = null;
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    harmony = assembly.GetType("Harmony.HarmonyInstance") ?? assembly.GetType("HarmonyLib.Harmony");
                    if (harmony != null) break;
                }
                if (harmony == null) throw new InvalidOperationException("BaseMod/LMM with Harmony 1.x or 2.x is required");
                Type harmonyMethod = harmony.Assembly.GetType(harmony.Namespace + ".HarmonyMethod", true);
                const BindingFlags methods = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                MethodInfo update = typeof(BgmManager).GetMethod("Update", methods, null, Type.EmptyTypes, null);
                if (update == null) throw new MissingMethodException("BgmManager.Update");
                MethodInfo playBgm = typeof(BgmManager).GetMethod("PlayBgm", methods, null, new[] { typeof(AudioClip) }, null);
                if (playBgm == null) throw new MissingMethodException("BgmManager.PlayBgm(AudioClip)");
                MethodInfo unique = typeof(BgmManager).GetMethod("LoadUniqueBgm", methods, null, new[] { typeof(string) }, null);
                var targets = new[] { update, playBgm, unique };
                Type instruction = harmony.Assembly.GetType(harmony.Namespace + ".CodeInstruction", true);
                MethodInfo route = typeof(Harmony_Patch).GetMethod("RouteBgmPlay").MakeGenericMethod(instruction);
                object transpiler = Activator.CreateInstance(harmonyMethod, new object[] { route });
                var postfixes = new[] {
                    Activator.CreateInstance(harmonyMethod, new object[] { typeof(Harmony_Patch).GetMethod("AfterBgmUpdate") }),
                    Activator.CreateInstance(harmonyMethod, new object[] { typeof(Harmony_Patch).GetMethod("AfterBgmPlay") })
                };
                var prefixes = new[] {
                    Activator.CreateInstance(harmonyMethod, new object[] { typeof(Harmony_Patch).GetMethod("BeforeBgmUpdate") }),
                    Activator.CreateInstance(harmonyMethod, new object[] { typeof(Harmony_Patch).GetMethod("BeforeBgmPlay") })
                };
                MethodInfo patchMethod = null;
                int prefixIndex = -1, postfixIndex = -1, transpilerIndex = -1;
                foreach (MethodInfo patch in harmony.GetMethods())
                {
                    if (patch.Name != "Patch") continue;
                    ParameterInfo[] parameters = patch.GetParameters();
                    if (parameters.Length < 3 || !typeof(MethodBase).IsAssignableFrom(parameters[0].ParameterType)) continue;
                    postfixIndex = Array.FindIndex(parameters, p => p.Name == "postfix" && p.ParameterType == harmonyMethod);
                    prefixIndex = Array.FindIndex(parameters, p => p.Name == "prefix" && p.ParameterType == harmonyMethod);
                    transpilerIndex = Array.FindIndex(parameters, p => p.Name == "transpiler" && p.ParameterType == harmonyMethod);
                    if (postfixIndex < 0 || prefixIndex < 0 || transpilerIndex < 0) continue;
                    patchMethod = patch;
                    break;
                }
                if (patchMethod == null) throw new MissingMethodException("Harmony.Patch(original, ..., postfix)");
                object instance = harmony.FullName == "Harmony.HarmonyInstance"
                    ? harmony.GetMethod("Create", new[] { typeof(string) }).Invoke(null, new object[] { "xtatrax.lobotomy.bgmtempo" })
                    : Activator.CreateInstance(harmony, new object[] { "xtatrax.lobotomy.bgmtempo" });
                for (int i = 0; i < targets.Length; i++)
                {
                    if (targets[i] == null) continue;
                    var arguments = new object[patchMethod.GetParameters().Length];
                    arguments[0] = targets[i];
                    if (i < prefixes.Length)
                    {
                        arguments[prefixIndex] = prefixes[i];
                        arguments[postfixIndex] = postfixes[i];
                    }
                    if (targets[i] != update) arguments[transpilerIndex] = transpiler;
                    patchMethod.Invoke(instance, arguments);
                }
                installed = true;
                Debug.Log("[BgmTempo] Initialized with " + harmony.FullName);
            }
            catch (Exception error) { Debug.LogError("[BgmTempo] Init failed: " + error); }
        }

        // Intercept only the two BgmManager methods that start a new voice.
        // The game has chosen its actual clip (including the null fallback)
        // and stopped the previous voice, but has not yet mixed any new audio.
        public static IEnumerable<T> RouteBgmPlay<T>(IEnumerable<T> instructions)
        {
            FieldInfo opcode = typeof(T).GetField("opcode"), operand = typeof(T).GetField("operand");
            MethodInfo play = typeof(AudioSource).GetMethod("Play", Type.EmptyTypes);
            MethodInfo replacement = typeof(Harmony_Patch).GetMethod("PlayAtTempo");
            foreach (T instruction in instructions)
            {
                OpCode code = (OpCode)opcode.GetValue(instruction);
                if ((code == OpCodes.Callvirt || code == OpCodes.Call) && play.Equals(operand.GetValue(instruction)))
                {
                    opcode.SetValue(instruction, OpCodes.Call);
                    operand.SetValue(instruction, replacement);
                }
                yield return instruction;
            }
        }

        public static void PlayAtTempo(AudioSource source)
        {
            if (source == null) return;
            if (source.clip != null)
            {
                BgmManager manager = source.GetComponent<BgmManager>();
                if (manager != null && manager.audioSource == source)
                {
                    TempoController controller = manager.GetComponent<TempoController>();
                    if (controller == null) controller = manager.gameObject.AddComponent<TempoController>();
                    controller.PrepareStart(source);
                    source.timeSamples = 0;
                }
            }
            source.Play();
        }

        public static void AfterBgmUpdate(BgmManager __instance)
        {
            TempoController controller = __instance.GetComponent<TempoController>();
            if (controller == null) controller = __instance.gameObject.AddComponent<TempoController>();
            controller.AfterGameUpdate(__instance);
        }

        public static void BeforeBgmUpdate(BgmManager __instance)
        {
            TempoController controller = __instance.GetComponent<TempoController>();
            if (controller != null) controller.BeforeGameUpdate();
        }

        public static void AfterBgmPlay(BgmManager __instance)
        {
            if (__instance == null) return;
            AudioSource source = __instance.audioSource;
            // Game-requested playback starts a track from its beginning. A seek
            // used by our internal Switch must not leak into this later Play.
            // Switch calls AudioSource.Play directly and retains its own cursor.
            if (source != null && source.clip != null && source.isPlaying) source.timeSamples = 0;
        }

        public static void BeforeBgmPlay(BgmManager __instance)
        {
            if (__instance == null) return;
            TempoController controller = __instance.GetComponent<TempoController>();
            if (controller != null) controller.CancelCrossfade();
            AudioSource source = __instance.audioSource;
            // Reset before the game changes clips, so Play cannot validate a
            // retained old cursor against a shorter track's frame count.
            if (source != null && source.clip != null) source.timeSamples = 0;
        }
    }

    internal static class PlaybackPolicy
    {
        internal const long CacheBudgetBytes = 384L * 1024 * 1024;
        internal const int ReadFramesPerTick = 65536;
        internal const int MaxTracks = 4;

        // Includes input PCM, both output arrays and Unity copies, the read
        // buffer and space for two small WSOLA opening buffers and windows.
        internal static long PeakBytes(int frames, int channels)
        {
            if (frames < 1 || channels < 1) throw new ArgumentOutOfRangeException();
            checked
            {
                long outputs = ((long)Math.Round(frames / 1.5) + (long)Math.Round(frames / 2.0)) * channels * sizeof(float);
                return (long)frames * channels * sizeof(float) + 2 * outputs
                    + 3L * Math.Min(frames, ReadFramesPerTick) * channels * sizeof(float);
            }
        }

        internal static int MapFrame(int position, int fromFrames, int toFrames)
        {
            if (fromFrames < 1 || toFrames < 1) return 0;
            return (int)Math.Min(toFrames - 1L, Math.Max(0L, (long)position * toFrames / fromFrames));
        }
    }

    public sealed class TempoController : MonoBehaviour
    {
        sealed class Opening
        {
            internal Tempo.Renderer renderer;
            internal float[] block;
        }

        sealed class Track
        {
            internal AudioClip original;
            internal readonly AudioClip[] variants = new AudioClip[2];
            internal readonly Opening[] openings = new Opening[2];
            internal float[] pcm, readBuffer;
            internal float[][] ready = new float[2][];
            internal Exception error;
            internal volatile bool done, cancel;
            internal volatile int readyMask;
            internal bool started;
            internal int readFrames;
            internal long bytes, lastUse;
        }

        readonly Dictionary<AudioClip, Track> originals = new Dictionary<AudioClip, Track>();
        readonly Dictionary<AudioClip, Track> variants = new Dictionary<AudioClip, Track>();
        readonly HashSet<AudioClip> skipped = new HashSet<AudioClip>();
        static readonly FieldInfo Level = typeof(GameManager).GetField("gameSpeedLevel", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Track active, worker;
        AudioSource source;
        long reservedBytes, clock;
        bool failed;
        internal const float CrossfadeSeconds = 0.08f;
        AudioSource outgoingSource, crossfadeSource;
        AudioClip crossfadeTarget;
        Track crossfadeTrack;
        float crossfadeStartedAt, crossfadeBaseVolume, crossfadeAppliedVolume;
        bool crossfadeActive, crossfadeUnavailable;

        static int SelectedIndex()
        {
            if (Level == null) throw new MissingFieldException("GameManager.gameSpeedLevel");
            int level = (int)Level.GetValue(GameManager.currentGameManager);
            return level == 2 ? 0 : level == 3 ? 1 : -1;
        }

        internal void PrepareStart(AudioSource voice)
        {
            CancelCrossfade();
            if (failed || !enabled) return;
            source = voice;
            AudioClip original = voice.clip;
            Track track = null;
            try
            {
                var game = GameManager.currentGameManager;
                if (game == null || !game.ManageStarted || skipped.Contains(original)) return;
                int index = SelectedIndex();
                if (index < 0 || variants.ContainsKey(original)) return;
                ReapWorker();
                originals.TryGetValue(original, out track);
                if (track != active)
                {
                    CancelPending();
                    active = track;
                }
                // A previous job observes cancellation once per WSOLA window.
                // Never wait for conversion of an entire track on the game thread.
                if (worker != null && (worker != track || worker.cancel))
                {
                    if (worker.cancel)
                    {
                        lock (worker) { if (!worker.done) Monitor.Wait(worker, 20); }
                    }
                    ReapWorker();
                    originals.TryGetValue(original, out track);
                }
                if (track == null)
                {
                    if (worker != null) return;
                    active = track = BeginTrack(original);
                }
                if (track == null || track.cancel) return;
                track.lastUse = ++clock;
                if (track.readFrames == 0 && !ReadChunk(track, index)) return;
                if ((track.readyMask & (1 << index)) != 0)
                {
                    if (track.ready[index] != null && !CreateVariant(track, index)) return;
                }
                else if (track.variants[index] == null && !StartOpening(track, index)) return;
                voice.clip = track.variants[index];
            }
            catch (Exception error)
            {
                if (voice.clip != original) voice.clip = original;
                if (track != null) FailTrack(track, "opening failed: " + error.Message);
                else Skip(original, "opening failed: " + error.Message);
            }
        }

        // A full-duration clip keeps Unity's loop, end and seek semantics.
        // Prime only the first fraction of a second before the one native Play.
        bool StartOpening(Track track, int index)
        {
            AudioClip original = track.original;
            var opening = new Opening {
                renderer = new Tempo.Renderer(original.samples, original.channels, original.frequency, index == 0 ? 1.5 : 2)
            };
            int frames = Math.Min(opening.renderer.TotalFrames, Math.Max(1, original.frequency / 4));
            int required = opening.renderer.RequiredInput(frames);
            // At game rates the first chunk already suffices. A higher-rate
            // custom song can require a second read to cover the search window.
            while (required > track.readFrames)
                if (!ReadChunk(track, index)) return false;
            AudioClip clip = NewVariant(original, index, opening.renderer.TotalFrames);
            track.variants[index] = clip;
            variants.Add(clip, track);
            track.openings[index] = opening;
            WriteOpening(track, index, frames);
            Debug.Log("[BgmTempo] Primed " + clip.name + " from frame zero");
            return true;
        }

        void WriteOpening(Track track, int index, int frames)
        {
            Opening opening = track.openings[index];
            Tempo.Renderer renderer = opening.renderer;
            int offset = renderer.Position;
            frames = Math.Min(frames, renderer.TotalFrames - offset);
            if (frames == 0) return;
            if (renderer.RequiredInput(frames) > track.readFrames)
                throw new InvalidOperationException("insufficient PCM for opening");
            int samples = checked(frames * track.original.channels);
            if (opening.block == null || opening.block.Length != samples) opening.block = new float[samples];
            renderer.Render(track.pcm, opening.block);
            if (!track.variants[index].SetData(opening.block, offset)) throw new InvalidOperationException("opening SetData failed");
        }

        bool FillOpenings(Track track, int requested)
        {
            for (int index = 0; index < 2; index++)
            {
                Opening opening = track.openings[index];
                if (opening == null) continue;
                if ((track.readyMask & (1 << index)) != 0)
                {
                    // The same renderer produced both buffers. Finish the clip
                    // in place, without a second Play, seek, or gain change.
                    if (!CreateVariant(track, index)) return false;
                    continue;
                }
                AudioClip clip = track.variants[index];
                if (clip != source.clip && index != requested) continue;
                int position = PlaybackPolicy.MapFrame(source.timeSamples, source.clip.samples, clip.samples);
                int ahead = opening.renderer.Position - position;
                if (ahead >= clip.frequency || opening.renderer.Position == clip.samples) continue;
                try
                {
                    // Top up faster than real time. After a slow frame, rebuild
                    // the safety margin without stretching an entire seek gap.
                    int frames = Math.Max(1, clip.frequency / 12);
                    if (clip == source.clip)
                    {
                        if (ahead < 0)
                        {
                            Restore();
                            Debug.LogWarning("[BgmTempo] Playback passed the prepared audio; awaiting refill");
                            return false;
                        }
                        frames = Math.Max(frames, clip.frequency / 4 - ahead);
                    }
                    WriteOpening(track, index, frames);
                }
                catch (Exception error)
                {
                    FailTrack(track, "opening refill failed: " + error.Message);
                    return false;
                }
            }
            return true;
        }

        void LateUpdate()
        {
            if (failed) return;
            try { ValidateCrossfade(); Tick(); UpdateCrossfade(); }
            catch (Exception error)
            {
                failed = true;
                CancelCrossfade();
                CancelPending();
                Restore();
                Debug.LogError("[BgmTempo] Controller disabled: " + error);
            }
        }

        void Tick()
        {
            source = GetComponent<BgmManager>().audioSource;
            ReapWorker();
            Track track = null;
            if (source != null && source.clip != null)
            {
                if (!variants.TryGetValue(source.clip, out track)) originals.TryGetValue(source.clip, out track);
            }
            if (track != active)
            {
                CancelPending();
                active = track;
            }
            if (source == null || source.clip == null) return;
            // Pause and Stop both report false. Do not replace their clip or voice.
            if (!source.isPlaying) return;

            var game = GameManager.currentGameManager;
            if (game == null || !game.ManageStarted)
            {
                if (track != null && source.clip != track.original) Switch(track.original, track.done);
                CancelPending();
                return;
            }
            int index = SelectedIndex();
            bool fast = index >= 0;
            if (!fast && track != null && source.clip != track.original) Switch(track.original);

            bool preparing = track != null && track.readFrames > 0;
            if (track == null)
            {
                if (skipped.Contains(source.clip) || worker != null) return;
                track = BeginTrack(source.clip);
                active = track;
                if (track == null) return;
            }
            track.lastUse = ++clock;
            if (!track.started)
            {
                // Prepare the active management track at normal speed too. Keep
                // the original playing and defer Unity clip creation until needed.
                if (!ReadChunk(track, fast ? index : 0)) return;
            }
            if (track.cancel) return;
            // TT2 may be selected just after the game started a song at 1x.
            // Catch up in small blocks instead of waiting for the full result.
            if (fast && preparing && !crossfadeActive && track.pcm != null
                && (track.readyMask & (1 << index)) == 0 && track.variants[index] == null
                && source.timeSamples < 5L * source.clip.frequency)
            {
                try { if (!StartOpening(track, index)) return; }
                catch (Exception error) { FailTrack(track, "opening failed: " + error.Message); return; }
            }
            if (!FillOpenings(track, index)) return;
            if (!fast || crossfadeActive || track.variants[index] == source.clip) return;
            if (track.openings[index] != null)
            {
                Opening opening = track.openings[index];
                AudioClip clip = track.variants[index];
                int position = PlaybackPolicy.MapFrame(source.timeSamples, source.clip.samples, clip.samples);
                if (opening.renderer.Position < clip.samples && opening.renderer.Position - position < clip.frequency / 5) return;
            }
            else if ((track.readyMask & (1 << index)) == 0) return;
            if (track.variants[index] == null && !CreateVariant(track, index)) return;
            AudioClip target = track.variants[index];
            if (target != null && target != source.clip) Switch(target);
        }

        Track BeginTrack(AudioClip clip)
        {
            if (clip.samples < 2 || clip.channels < 1 || clip.frequency < 1)
            {
                Skip(clip, "audio data is too short or has invalid dimensions");
                return null;
            }
            if (clip.loadType != AudioClipLoadType.DecompressOnLoad)
            {
                Skip(clip, "loadType=" + clip.loadType + "; GetData requires DecompressOnLoad");
                return null;
            }
            if (clip.loadState == AudioDataLoadState.Failed)
            {
                Skip(clip, "audio data failed to load");
                return null;
            }
            if (clip.loadState != AudioDataLoadState.Loaded) return null;
            long bytes;
            try { bytes = PlaybackPolicy.PeakBytes(clip.samples, clip.channels); }
            catch (OverflowException)
            {
                Skip(clip, "PCM size overflow");
                return null;
            }
            if (bytes > PlaybackPolicy.CacheBudgetBytes || (long)clip.samples * clip.channels > int.MaxValue)
            {
                Skip(clip, "PCM exceeds " + (PlaybackPolicy.CacheBudgetBytes / 1024 / 1024) + " MiB conversion budget");
                return null;
            }
            MakeRoom(bytes);
            if (originals.Count >= PlaybackPolicy.MaxTracks || reservedBytes + bytes > PlaybackPolicy.CacheBudgetBytes) return null;
            var track = new Track { original = clip, bytes = bytes, lastUse = ++clock };
            originals.Add(clip, track);
            reservedBytes += bytes;
            try
            {
                track.pcm = new float[checked(clip.samples * clip.channels)];
                track.readBuffer = new float[Math.Min(clip.samples, PlaybackPolicy.ReadFramesPerTick) * clip.channels];
            }
            catch (Exception error)
            {
                Remove(track);
                Skip(clip, "PCM allocation failed: " + error.Message);
                return null;
            }
            Debug.Log("[BgmTempo] Reading " + clip.name + "; reserved " + (bytes / 1024 / 1024) + " MiB");
            return track;
        }

        bool ReadChunk(Track track, int preferred)
        {
            try
            {
                if (!track.original.GetData(track.readBuffer, track.readFrames))
                    throw new InvalidOperationException("GetData returned false");
                int frames = Math.Min(track.readBuffer.Length / track.original.channels, track.original.samples - track.readFrames);
                Array.Copy(track.readBuffer, 0, track.pcm, track.readFrames * track.original.channels, frames * track.original.channels);
                track.readFrames += frames;
                if (track.readFrames < track.original.samples) return true;
                int channels = track.original.channels, rate = track.original.frequency;
                float[] pcm = track.pcm;
                float[][] ready = track.ready;
                track.readBuffer = null;
                track.started = true;
                worker = track;
                if (!ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        ready[preferred] = Tempo.Stretch(pcm, channels, rate, preferred == 0 ? 1.5 : 2, () => track.cancel);
                        track.readyMask = 1 << preferred;
                        int other = 1 - preferred;
                        ready[other] = Tempo.Stretch(pcm, channels, rate, other == 0 ? 1.5 : 2, () => track.cancel);
                        track.readyMask = 3;
                    }
                    catch (OperationCanceledException) { track.cancel = true; }
                    catch (Exception error) { track.error = error; }
                    finally
                    {
                        lock (track) { track.done = true; Monitor.PulseAll(track); }
                    }
                })) throw new InvalidOperationException("Could not queue conversion");
                return true;
            }
            catch (Exception error)
            {
                if (worker == track) worker = null;
                FailTrack(track, "PCM read/conversion start failed: " + error.Message);
                return false;
            }
        }

        void ReapWorker()
        {
            if (worker == null || !worker.done) return;
            Track track = worker;
            Track playing;
            bool ownsSource = source != null && source.clip != null && variants.TryGetValue(source.clip, out playing) && playing == track;
            // Even a failed second conversion must preserve an already paused voice.
            if ((track.cancel || track.error != null) && ownsSource && !source.isPlaying) return;
            worker = null;
            track.pcm = null;
            if (track.cancel || track.error != null)
            {
                if (ownsSource) Restore();
                Remove(track);
                if (track.error != null) Skip(track.original, "conversion failed: " + track.error.Message);
            }
            else Debug.Log("[BgmTempo] Converted " + track.original.name);
        }

        static AudioClip NewVariant(AudioClip original, int index, int frames)
        {
            AudioClip clip = AudioClip.Create(original.name + " [TT2 " + (index == 0 ? "1.5" : "2") + "]",
                frames, original.channels, original.frequency, false);
            if (clip == null) throw new InvalidOperationException("AudioClip.Create failed");
            return clip;
        }

        bool CreateVariant(Track track, int index)
        {
            try
            {
                float[] data = track.ready[index];
                AudioClip clip = track.variants[index];
                if (clip == null)
                {
                    track.variants[index] = clip = NewVariant(track.original, index, data.Length / track.original.channels);
                    variants.Add(clip, track);
                }
                if (!clip.SetData(data, 0)) throw new InvalidOperationException("SetData failed");
                track.ready[index] = null;
                track.openings[index] = null;
                Debug.Log("[BgmTempo] Ready " + track.original.name + " x" + (index == 0 ? "1.5" : "2"));
                return true;
            }
            catch (Exception error)
            {
                FailTrack(track, "variant creation failed: " + error.Message);
                return false;
            }
        }

        void FailTrack(Track track, string reason)
        {
            track.cancel = true;
            Track playing;
            if (source.clip != null && variants.TryGetValue(source.clip, out playing) && playing == track) Restore();
            Remove(track);
            Skip(track.original, reason);
        }

        void Switch(AudioClip target)
        {
            Switch(target, true);
        }

        void Switch(AudioClip target, bool smooth)
        {
            // Keep a bounded two-voice transition when speed buttons are tapped
            // repeatedly. Tick will retry the latest target after this fade.
            if (smooth && crossfadeActive) return;
            if (!smooth) CancelCrossfade();
            int frame = PlaybackPolicy.MapFrame(source.timeSamples, source.clip.samples, target.samples);
            if (smooth) TryStartCrossfade(target);
            source.clip = target;
            // Clear a seek retained by the previous voice before Play validates
            // it against a possibly shorter replacement clip.
            source.timeSamples = 0;
            // Play can reset the cursor; seek after starting the replacement voice.
            source.Play();
            source.timeSamples = frame;
        }

        internal void BeforeGameUpdate()
        {
            AdoptExternalVolume();
            ValidateCrossfade();
            // BgmManager.Update writes volume only during its own fades. Put
            // back the unattenuated value first, avoiding repeated attenuation.
            if (crossfadeActive) crossfadeSource.volume = crossfadeBaseVolume;
        }

        internal void AfterGameUpdate(BgmManager manager)
        {
            if (!crossfadeActive) return;
            if (manager.audioSource != crossfadeSource) { CancelCrossfade(); return; }
            crossfadeBaseVolume = crossfadeSource.volume;
            UpdateCrossfade();
        }

        bool FindTrack(AudioClip clip, out Track track)
        {
            return originals.TryGetValue(clip, out track) || variants.TryGetValue(clip, out track);
        }

        void TryStartCrossfade(AudioClip target)
        {
            Track from, to;
            if (crossfadeUnavailable || source == null || source.clip == null || !source.isPlaying || source.volume <= 0
                || !FindTrack(source.clip, out from) || !FindTrack(target, out to) || from != to) return;
            GameObject child = null;
            try
            {
                if (outgoingSource == null)
                {
                    child = new GameObject("BgmTempo outgoing");
                    child.transform.SetParent(transform, false);
                    outgoingSource = child.AddComponent<AudioSource>();
                    outgoingSource.playOnAwake = false;
                }
                outgoingSource.Stop();
                outgoingSource.outputAudioMixerGroup = source.outputAudioMixerGroup;
                outgoingSource.pitch = source.pitch;
                outgoingSource.loop = source.loop;
                outgoingSource.mute = source.mute;
                outgoingSource.panStereo = source.panStereo;
                outgoingSource.spatialBlend = source.spatialBlend;
                outgoingSource.priority = source.priority;
                outgoingSource.bypassEffects = source.bypassEffects;
                outgoingSource.bypassListenerEffects = source.bypassListenerEffects;
                outgoingSource.bypassReverbZones = source.bypassReverbZones;
                outgoingSource.ignoreListenerPause = source.ignoreListenerPause;
                outgoingSource.ignoreListenerVolume = source.ignoreListenerVolume;
                outgoingSource.volume = 0;
                outgoingSource.clip = source.clip;
                outgoingSource.timeSamples = 0;
                outgoingSource.Play();
                outgoingSource.timeSamples = source.timeSamples;
                crossfadeSource = source;
                crossfadeTarget = target;
                crossfadeTrack = from;
                crossfadeBaseVolume = source.volume;
                crossfadeStartedAt = Time.realtimeSinceStartup;
                crossfadeActive = true;
                source.volume = 0;
                crossfadeAppliedVolume = 0;
                outgoingSource.volume = crossfadeBaseVolume;
            }
            catch (Exception error)
            {
                CancelCrossfade();
                if (child != null) Destroy(child);
                crossfadeUnavailable = true;
                Debug.LogWarning("[BgmTempo] Crossfade unavailable; using direct tempo switches: " + error.Message);
            }
        }

        void ValidateCrossfade()
        {
            if (crossfadeActive && (crossfadeSource == null || !crossfadeSource.isPlaying
                || crossfadeSource.clip != crossfadeTarget || outgoingSource == null || !outgoingSource.isPlaying)) CancelCrossfade();
        }

        void UpdateCrossfade()
        {
            if (!crossfadeActive) return;
            ValidateCrossfade();
            if (!crossfadeActive) return;
            float amount = Math.Min(1f, Math.Max(0f, (Time.realtimeSinceStartup - crossfadeStartedAt) / CrossfadeSeconds));
            // Linear gains sum to one, including for similar correlated audio.
            crossfadeSource.volume = crossfadeBaseVolume * amount;
            crossfadeAppliedVolume = crossfadeSource.volume;
            outgoingSource.volume = crossfadeBaseVolume * (1f - amount);
            if (amount >= 1f) CancelCrossfade();
        }

        internal void CancelCrossfade()
        {
            AdoptExternalVolume();
            if (crossfadeActive && crossfadeSource != null) crossfadeSource.volume = crossfadeBaseVolume;
            if (outgoingSource != null) { outgoingSource.Stop(); outgoingSource.clip = null; outgoingSource.volume = 0; }
            crossfadeActive = false;
            crossfadeSource = null;
            crossfadeTarget = null;
            crossfadeTrack = null;
        }

        void AdoptExternalVolume()
        {
            if (crossfadeActive && crossfadeSource != null
                && Math.Abs(crossfadeSource.volume - crossfadeAppliedVolume) > 0.00001f)
                crossfadeBaseVolume = crossfadeSource.volume;
        }

        void Restore()
        {
            CancelCrossfade();
            Track track;
            if (source == null || source.clip == null || !variants.TryGetValue(source.clip, out track)) return;
            if (source.isPlaying) Switch(track.original, false);
            else
            {
                // Teardown must never start a stopped source. Normal pause/resume never enters here.
                int frame = PlaybackPolicy.MapFrame(source.timeSamples, source.clip.samples, track.original.samples);
                source.clip = track.original;
                source.timeSamples = frame;
            }
        }

        void Skip(AudioClip clip, string reason)
        {
            if (skipped.Add(clip)) Debug.LogWarning("[BgmTempo] Skipping " + clip.name + ": " + reason + "; original tempo retained");
        }

        void CancelPending()
        {
            if (active == null || (active.started && active.done)) return;
            active.cancel = true;
            if (!active.started) Remove(active);
        }

        void MakeRoom(long bytes)
        {
            while (originals.Count >= PlaybackPolicy.MaxTracks || reservedBytes + bytes > PlaybackPolicy.CacheBudgetBytes)
            {
                Track oldest = null;
                foreach (Track candidate in originals.Values)
                    if (candidate != active && candidate != worker && (oldest == null || candidate.lastUse < oldest.lastUse)) oldest = candidate;
                if (oldest == null) break;
                Remove(oldest);
            }
        }

        void Remove(Track track)
        {
            if (!originals.Remove(track.original)) return;
            if (crossfadeTrack == track) CancelCrossfade();
            reservedBytes -= track.bytes;
            foreach (AudioClip clip in track.variants)
                if (clip != null) { variants.Remove(clip); Destroy(clip); }
            track.pcm = track.readBuffer = null;
            track.ready = null;
            if (active == track) active = null;
        }

        void OnDestroy()
        {
            CancelCrossfade();
            if (worker != null) worker.cancel = true;
            Restore();
            foreach (Track track in new List<Track>(originals.Values)) Remove(track);
            skipped.Clear();
            if (outgoingSource != null) { Destroy(outgoingSource.gameObject); outgoingSource = null; }
        }

        void OnDisable() { CancelCrossfade(); Restore(); }
    }
}
