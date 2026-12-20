// Host-only reflection contracts. The Harmony types below are API fixtures,
// not Harmony itself; passing these tests does not prove real patch execution.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;
using Xtatrax.BgmSpeed;

#if HARMONY_1
using TestCodeInstruction = Harmony.CodeInstruction;
#elif HARMONY_2
using TestCodeInstruction = HarmonyLib.CodeInstruction;
#endif

#if HARMONY_1 && HARMONY_2
#error Compile each Harmony contract in a separate executable.
#endif

#if HARMONY_1
namespace Harmony
{
    public sealed class CodeInstruction
    {
        public OpCode opcode;
        public object operand;
        public readonly List<Label> labels = new List<Label>();
        public CodeInstruction(OpCode opcode, object operand = null) { this.opcode = opcode; this.operand = operand; }
    }

    public sealed class HarmonyMethod
    {
        public readonly MethodInfo method;
        public HarmonyMethod(MethodInfo method) { this.method = method; }
    }

    public sealed class HarmonyInstance
    {
        HarmonyInstance(string id) { HarmonyFixture.Created(id); }
        public static HarmonyInstance Create(string id) { return new HarmonyInstance(id); }
        // Harmony 1.0.9.1's public manual patch signature.
        public void Patch(MethodBase original, HarmonyMethod prefix, HarmonyMethod postfix, HarmonyMethod transpiler = null)
        {
            HarmonyFixture.Patched(original, prefix == null ? null : prefix.method,
                postfix == null ? null : postfix.method, transpiler == null ? null : transpiler.method, null);
        }
    }
}
#elif HARMONY_2
namespace HarmonyLib
{
    public sealed class CodeInstruction
    {
        public OpCode opcode;
        public object operand;
        public readonly List<Label> labels = new List<Label>();
        public CodeInstruction(OpCode opcode, object operand = null) { this.opcode = opcode; this.operand = operand; }
    }

    public sealed class HarmonyMethod
    {
        public readonly MethodInfo method;
        public HarmonyMethod(MethodInfo method) { this.method = method; }
    }

    public sealed class Harmony
    {
        public Harmony(string id) { HarmonyFixture.Created(id); }
        // Harmony 2's constructor and additional optional finalizer argument.
        public MethodInfo Patch(MethodBase original, HarmonyMethod prefix = null, HarmonyMethod postfix = null,
            HarmonyMethod transpiler = null, HarmonyMethod finalizer = null)
        {
            HarmonyFixture.Patched(original, prefix == null ? null : prefix.method,
                postfix == null ? null : postfix.method, transpiler == null ? null : transpiler.method,
                finalizer == null ? null : finalizer.method);
            return original as MethodInfo;
        }
    }
}
#endif

internal static class HarmonyFixture
{
    internal sealed class AppliedPatch
    {
        internal MethodBase original;
        internal MethodInfo prefix;
        internal MethodInfo postfix;
        internal MethodInfo transpiler;
        internal MethodInfo finalizer;
    }

    internal static int createCalls, patchCalls;
    internal static string id;
    internal static readonly List<AppliedPatch> Patches = new List<AppliedPatch>();

    internal static void Created(string value) { createCalls++; id = value; }
    internal static void Patched(MethodBase target, MethodInfo before, MethodInfo after, MethodInfo transpiler, MethodInfo finalizer)
    {
        patchCalls++;
        Patches.Add(new AppliedPatch {
            original = target, prefix = before, postfix = after, transpiler = transpiler, finalizer = finalizer
        });
    }
}

internal static class HarmonyTests
{
    sealed class OtherVoice
    {
        public void Play() { }
    }

    static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    static int LogCount(string text)
    {
        int count = 0;
        foreach (string message in Debug.Messages)
            if (message.Contains(text)) count++;
        return count;
    }

    static void CheckInjection(MethodInfo method, string name)
    {
        ParameterInfo[] parameters = method.GetParameters();
        Check(method.ReturnType == typeof(void) && parameters.Length == 1
            && parameters[0].ParameterType == typeof(BgmManager) && parameters[0].Name == "__instance",
            name + " exposes the instance injection contract");
    }

    static HarmonyFixture.AppliedPatch CheckPatch(Type entry, string targetName, Type[] targetParameters,
        string postfixName, string prefixName, Type instructionType)
    {
        MethodInfo expectedOriginal = typeof(BgmManager).GetMethod(targetName,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, targetParameters, null);
        HarmonyFixture.AppliedPatch found = null;
        int count = 0;
        foreach (HarmonyFixture.AppliedPatch patch in HarmonyFixture.Patches)
            if (expectedOriginal != null && expectedOriginal.Equals(patch.original)) { found = patch; count++; }
        Check(expectedOriginal != null && count == 1, "patch targets BgmManager." + targetName + " exactly once");
        MethodInfo expectedPostfix = postfixName == null ? null : entry.GetMethod(postfixName, BindingFlags.Public | BindingFlags.Static);
        Check(postfixName == null ? found.postfix == null : expectedPostfix != null && expectedPostfix.Equals(found.postfix),
            targetName + " receives " + (postfixName ?? "no postfix"));
        if (expectedPostfix != null) CheckInjection(expectedPostfix, postfixName);
        MethodInfo expectedPrefix = prefixName == null ? null : entry.GetMethod(prefixName, BindingFlags.Public | BindingFlags.Static);
        Check(prefixName == null ? found.prefix == null : expectedPrefix != null && expectedPrefix.Equals(found.prefix),
            targetName + " receives " + (prefixName ?? "no prefix"));
        if (expectedPrefix != null) CheckInjection(expectedPrefix, prefixName);
        if (instructionType == null) Check(found.transpiler == null, targetName + " has no transpiler");
        else
        {
            MethodInfo expected = entry.GetMethod("RouteBgmPlay", BindingFlags.Public | BindingFlags.Static).MakeGenericMethod(instructionType);
            Check(expected.Equals(found.transpiler) && !found.transpiler.ContainsGenericParameters,
                targetName + " receives the closed RouteBgmPlay<" + instructionType.FullName + ">");
            Type sequence = typeof(IEnumerable<>).MakeGenericType(instructionType);
            ParameterInfo[] parameters = found.transpiler.GetParameters();
            Check(found.transpiler.ReturnType == sequence && parameters.Length == 1 && parameters[0].ParameterType == sequence,
                targetName + " transpiler consumes and returns the loader's CodeInstruction sequence");
        }
        return found;
    }

#if HARMONY_1 || HARMONY_2
    static void CheckRouting(HarmonyFixture.AppliedPatch patch)
    {
        MethodInfo play = typeof(AudioSource).GetMethod("Play", Type.EmptyTypes);
        MethodInfo pause = typeof(AudioSource).GetMethod("Pause", Type.EmptyTypes);
        MethodInfo stop = typeof(AudioSource).GetMethod("Stop", Type.EmptyTypes);
        MethodInfo other = typeof(OtherVoice).GetMethod("Play", Type.EmptyTypes);
        MethodInfo helper = typeof(Harmony_Patch).GetMethod("PlayAtTempo", new[] { typeof(AudioSource) });
        var code = new List<TestCodeInstruction> {
            new TestCodeInstruction(OpCodes.Nop),
            new TestCodeInstruction(OpCodes.Callvirt, play),
            new TestCodeInstruction(OpCodes.Call, play),
            new TestCodeInstruction(OpCodes.Callvirt, pause),
            new TestCodeInstruction(OpCodes.Callvirt, stop),
            new TestCodeInstruction(OpCodes.Callvirt, other),
            new TestCodeInstruction(OpCodes.Ldftn, play),
            new TestCodeInstruction(OpCodes.Ldstr, "Play"),
            new TestCodeInstruction(OpCodes.Ret)
        };
        code[1].labels.Add(default(Label));
        var result = new List<TestCodeInstruction>((IEnumerable<TestCodeInstruction>)patch.transpiler.Invoke(null, new object[] { code }));
        string name = patch.original.Name;
        Check(result.Count == code.Count, name + " transpiler preserves instruction count");
        bool identities = true;
        for (int i = 0; i < code.Count; i++) identities &= ReferenceEquals(code[i], result[i]);
        Check(identities && result[1].labels.Count == 1,
            name + " transpiler keeps instruction identity and existing labels");
        Check(result[1].opcode == OpCodes.Call && helper.Equals(result[1].operand)
            && result[2].opcode == OpCodes.Call && helper.Equals(result[2].operand),
            name + " transpiler routes only matching call/callvirt Play() sites to the static helper");
        Check(result[0].opcode == OpCodes.Nop && result[0].operand == null
            && result[3].opcode == OpCodes.Callvirt && pause.Equals(result[3].operand)
            && result[4].opcode == OpCodes.Callvirt && stop.Equals(result[4].operand)
            && result[5].opcode == OpCodes.Callvirt && other.Equals(result[5].operand)
            && result[6].opcode == OpCodes.Ldftn && play.Equals(result[6].operand)
            && result[7].opcode == OpCodes.Ldstr && (string)result[7].operand == "Play"
            && result[8].opcode == OpCodes.Ret,
            name + " transpiler leaves Pause, Stop, other-owner Play and non-call instructions unchanged");
    }
#endif

    static void Main()
    {
        Console.WriteLine("Host reflection fixtures only; real Harmony patch execution is not tested.");
        Debug.Messages.Clear();
        Type entry = null;
        int matches = 0;
        // Match LMM's simple-name scan rather than assuming a namespace.
        foreach (Type type in typeof(Harmony_Patch).Assembly.GetTypes())
            if (type.Name == "Harmony_Patch") { entry = type; matches++; }
        Check(matches == 1 && entry != null && entry.IsPublic && !entry.IsAbstract,
            "loader discovers one public Harmony_Patch by simple name");
        Check(entry.GetConstructor(Type.EmptyTypes) != null, "loader entry has a public parameterless constructor");

        Activator.CreateInstance(entry);
        Activator.CreateInstance(entry);

#if HARMONY_1 || HARMONY_2
        Check(HarmonyFixture.createCalls == 1 && HarmonyFixture.patchCalls == 3,
            "two loader constructions install exactly three patches once");
        Check(HarmonyFixture.id == "xtatrax.lobotomy.bgmtempo", "Harmony instance receives the mod ID");
#if HARMONY_1
        Type instructionType = typeof(Harmony.CodeInstruction);
#else
        Type instructionType = typeof(HarmonyLib.CodeInstruction);
#endif
        HarmonyFixture.AppliedPatch updatePatch = CheckPatch(entry, "Update", Type.EmptyTypes, "AfterBgmUpdate", "BeforeBgmUpdate", null);
        HarmonyFixture.AppliedPatch playPatch = CheckPatch(entry, "PlayBgm", new[] { typeof(AudioClip) }, "AfterBgmPlay", "BeforeBgmPlay", instructionType);
        HarmonyFixture.AppliedPatch uniquePatch = CheckPatch(entry, "LoadUniqueBgm", new[] { typeof(string) }, null, null, instructionType);
        MethodInfo updatePostfix = updatePatch.postfix, playPostfix = playPatch.postfix;
        MethodInfo playPrefix = entry.GetMethod("BeforeBgmPlay", BindingFlags.Public | BindingFlags.Static);
        bool unusedWereNull = true;
        foreach (HarmonyFixture.AppliedPatch patch in HarmonyFixture.Patches)
            unusedWereNull &= patch.finalizer == null;
        Check(unusedWereNull, "all three patches leave the unused finalizer null");
        CheckRouting(playPatch);
        CheckRouting(uniquePatch);
#if HARMONY_1
        Check(LogCount("Initialized with Harmony.HarmonyInstance") == 1, "Harmony 1.x initialization is logged once");
#else
        Check(LogCount("Initialized with HarmonyLib.Harmony") == 1, "Harmony 2.x initialization is logged once");
#endif
        Check(LogCount("ERROR ") == 0, "compatible API fixture reports no initialization error");

        var gameObject = new GameObject();
        var manager = gameObject.AddComponent<BgmManager>();
        updatePostfix.Invoke(null, new object[] { manager });
        TempoController controller = gameObject.GetComponent<TempoController>();
        updatePostfix.Invoke(null, new object[] { manager });
        Check(controller != null && ReferenceEquals(controller, gameObject.GetComponent<TempoController>()),
            "postfix attaches one controller across repeated game updates");

        var source = gameObject.AddComponent<AudioSource>();
        manager.audioSource = source;
        var clip = new AudioClip { samples = 44100, channels = 2, frequency = 44100 };
        source.clip = clip;
        source.isPlaying = true;
        source.timeSamples = 1234;
        int playCalls = source.playCalls;
        playPrefix.Invoke(null, new object[] { manager });
        Check(source.timeSamples == 0 && source.isPlaying && ReferenceEquals(source.clip, clip)
            && source.playCalls == playCalls, "PlayBgm prefix clears the previous seek without replaying the voice");
        source.timeSamples = 2345;
        playPostfix.Invoke(null, new object[] { manager });
        Check(source.timeSamples == 0 && source.isPlaying && ReferenceEquals(source.clip, clip)
            && source.playCalls == playCalls, "PlayBgm postfix resets the cursor without replacing or replaying the voice");
        source.isPlaying = false;
        source.timeSamples = 4321;
        playPostfix.Invoke(null, new object[] { manager });
        Check(source.timeSamples == 4321 && !source.isPlaying,
            "PlayBgm postfix leaves a paused or stopped source untouched");
        source.clip = null;
        source.isPlaying = true;
        source.timeSamples = 321;
        playPostfix.Invoke(null, new object[] { manager });
        Check(source.timeSamples == 321, "PlayBgm postfix leaves a source without a clip untouched");
        manager.audioSource = null;
        playPrefix.Invoke(null, new object[] { manager });
        playPostfix.Invoke(null, new object[] { manager });
        Check(true, "PlayBgm prefix and postfix tolerate a missing source");
#else
        Check(HarmonyFixture.createCalls == 0 && HarmonyFixture.patchCalls == 0,
            "missing Harmony does not construct or install a patch");
        Check(LogCount("ERROR [BgmTempo] Init failed:") == 2
            && LogCount("BaseMod/LMM with Harmony 1.x or 2.x is required") == 2,
            "missing Harmony fails gracefully with an actionable log on each attempt");
        Check(LogCount("Initialized with ") == 0, "missing Harmony never reports initialization success");
#endif
    }
}
