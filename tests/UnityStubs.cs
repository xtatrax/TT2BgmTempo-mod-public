// Host-only substitutes for controller regression tests. These model the
// state transitions our code relies on; they do not prove Unity audio behavior.
using System;
using System.Collections.Generic;

namespace UnityEngine
{
    public class Object
    {
        public bool destroyed;
        public static void Destroy(Object value) { if (value != null) value.destroyed = true; }
    }

    public class Component : Object
    {
        public GameObject gameObject;
        public T GetComponent<T>() where T : Component { return gameObject.GetComponent<T>(); }
        public Transform transform { get { return gameObject.transform; } }
    }

    public class MonoBehaviour : Component { public bool enabled = true; }

    public sealed class GameObject : Object
    {
        public static bool FailNextAudioSource;
        public readonly Transform transform;
        readonly Dictionary<Type, Component> components = new Dictionary<Type, Component>();
        public GameObject(string name = "") { transform = new Transform { gameObject = this }; }
        public T AddComponent<T>() where T : Component, new()
        {
            if (typeof(T) == typeof(AudioSource) && FailNextAudioSource)
            {
                FailNextAudioSource = false;
                throw new InvalidOperationException("Injected AudioSource allocation failure");
            }
            var value = new T { gameObject = this };
            components.Add(typeof(T), value);
            return value;
        }
        public T GetComponent<T>() where T : Component
        {
            Component value;
            return components.TryGetValue(typeof(T), out value) ? (T)value : null;
        }
    }

    public sealed class Transform : Component
    {
        public Transform parent;
        public void SetParent(Transform value, bool worldPositionStays) { parent = value; }
    }

    public static class Time { public static float realtimeSinceStartup; }

    public enum AudioClipLoadType { DecompressOnLoad, CompressedInMemory, Streaming }
    public enum AudioDataLoadState { Unloaded, Loading, Loaded, Failed }

    public sealed class AudioClip : Object
    {
        public string name;
        public int samples, channels, frequency;
        public AudioClipLoadType loadType = AudioClipLoadType.DecompressOnLoad;
        public AudioDataLoadState loadState = AudioDataLoadState.Loaded;
        public bool readable = true, writable = true;
        public int getDataCalls;
        public float[] data;
        public static bool NextSetDataResult = true;
        public static readonly List<AudioClip> Created = new List<AudioClip>();

        public static AudioClip Create(string name, int lengthSamples, int channels, int frequency, bool stream)
        {
            if (lengthSamples < 1) throw new ArgumentException("AudioClip requires a positive frame count");
            var clip = new AudioClip {
                name = name, samples = lengthSamples, channels = channels, frequency = frequency,
                writable = NextSetDataResult
            };
            NextSetDataResult = true;
            Created.Add(clip);
            return clip;
        }

        public bool GetData(float[] buffer, int offsetSamples)
        {
            getDataCalls++;
            if (!readable) return false;
            // Unity GetData wraps at the end of the clip. The controller copies
            // only the requested remaining frames from its final read buffer.
            for (int i = 0; i < buffer.Length; i++)
            {
                int index = (offsetSamples * channels + i) % (samples * channels);
                buffer[i] = data == null ? 0 : data[index];
            }
            return true;
        }

        public bool SetData(float[] buffer, int offsetSamples)
        {
            if (!writable) return false;
            if (offsetSamples < 0 || buffer.Length % channels != 0 || offsetSamples + buffer.Length / channels > samples)
                throw new ArgumentOutOfRangeException("offsetSamples");
            if (data == null) data = new float[samples * channels];
            Array.Copy(buffer, 0, data, offsetSamples * channels, buffer.Length);
            return true;
        }
    }

    public sealed class AudioSource : Component
    {
        AudioClip currentClip;
        int position;
        public bool isPlaying;
        public float volume = 1f, pitch = 1f, panStereo, spatialBlend;
        public bool loop, mute, playOnAwake, bypassEffects, bypassListenerEffects, bypassReverbZones, ignoreListenerPause, ignoreListenerVolume;
        public int priority;
        public object outputAudioMixerGroup;
        public int playCalls;
        public AudioClip lastPlayed;
        // Optional one-shot model of a cursor retained by a subsequent Play.
        // This is an observed runtime failure, not a general Unity guarantee.
        public int nextPlayFrame;
        public readonly List<string> operations = new List<string>();
        public readonly List<int> seekValues = new List<int>();
        public AudioClip clip
        {
            get { return currentClip; }
            set { operations.Add("clip"); currentClip = value; position = 0; isPlaying = false; }
        }
        public int timeSamples
        {
            get { return position; }
            set { operations.Add("seek"); seekValues.Add(value); position = value; nextPlayFrame = value; }
        }
        public void Play()
        {
            operations.Add("play"); playCalls++;
            lastPlayed = currentClip;
            if (currentClip != null && (nextPlayFrame < 0 || nextPlayFrame >= currentClip.samples))
                throw new InvalidOperationException("An invalid seek position was passed");
            position = nextPlayFrame; nextPlayFrame = 0; isPlaying = true;
        }
        public void Pause() { operations.Add("pause"); isPlaying = false; }
        public void UnPause() { operations.Add("unpause"); isPlaying = true; }
        public void Stop() { operations.Add("stop"); position = 0; isPlaying = false; }
    }

    public static class Debug
    {
        public static readonly List<string> Messages = new List<string>();
        public static void Log(object value) { Messages.Add("INFO " + value); }
        public static void LogWarning(object value) { Messages.Add("WARN " + value); }
        public static void LogError(object value) { Messages.Add("ERROR " + value); }
    }
}

public sealed class BgmManager : UnityEngine.MonoBehaviour
{
    public UnityEngine.AudioSource audioSource;
    public UnityEngine.AudioClip fallback, unique;
    public int playBgmCalls;
    void Update() { }
    public void PlayBgm(UnityEngine.AudioClip clip)
    {
        playBgmCalls++;
        if (audioSource.isPlaying) audioSource.Stop();
        if (clip == null) { audioSource.clip = fallback; audioSource.Play(); return; }
        audioSource.clip = clip;
        audioSource.Play();
    }
    public void LoadUniqueBgm(string src)
    {
        if (unique == null) return;
        audioSource.Stop();
        audioSource.clip = unique;
        audioSource.Play();
    }
}

public sealed class GameManager
{
    public static GameManager currentGameManager;
    public bool ManageStarted = true;
    public int gameSpeedLevel = 2;
}
