using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace GDGC;

[StaticConstructorOnStartup]
public static class Bootstrap {
    static Bootstrap() {
        var harmony = new Harmony("local.goblinsdontdeservegenevaconvention");
        harmony.PatchAll(Assembly.GetExecutingAssembly());
        DynamicVictimContextPatches.Apply(harmony);
        GoblinPheromonePreferenceCompat.Apply(harmony);
        Wce2Compat.Apply(harmony);
        PrisonerManagementPanelCompat.Apply(harmony);
        AlienRacesCompat.Apply(harmony);
        GDGCLog.Message("[GDGC] Goblin-exception logic loaded. The exemption requires the GDGC meme and an MUGB goblin target.");
    }
}

internal static class GoblinExemption {
    internal const string MemeDefName = "GDGC_GoblinExceptionalism";

    private static readonly HashSet<string> GoblinXenotypes = ["MUGB_Goblin", "MUGB_Hobgoblin"];

    private static readonly HashSet<string> GoblinCoreGenes = ["MUGB_Gene_GoblinCore", "MUGB_Gene_HobgoblinFrame"];

    private static readonly HashSet<string> GoblinFoodThoughts = [
        "MUGB_AteGoblinMeatDirect",
        "MUGB_AteGoblinMeatDirectCannibal",
        "MUGB_AteGoblinMeatAsIngredient",
        "MUGB_AteGoblinMeatAsIngredientCannibal",
    ];

    private static readonly SearchValues<string> MoralNameFragments = SearchValues.Create([
        "OrganHarvest",
        "HarvestedOrgan",
        "Butcher",
        "Cannibal",
        "HumanMeat",
        "HumanlikeMeat",
        "Executed",
        "Execution",
        "InnocentPrisoner",
        "PrisonerDied",
        "PrisonerDeath",
        // Charity-refusal memories are raised while Pawn.Kill still supplies the goblin context.
        "CharityRefused",
        "Tortur",
        "Vivisect",
        "Mutilat",
        "SoldSlave",
        "SoldPrisoner",
        "PrisonerBanishedToDie",
        // Not "Slaughter", which also names animal and fish slaughter: only MUGB's livestock slaughter has a goblin victim.
        "LivestockSlaughter",
    ], StringComparison.OrdinalIgnoreCase);

    // A slave or prisoner who watches livestock butchery fears for their own fate, whoever the victim was.
    private static readonly HashSet<string> OwnFateThoughts = ["MUGB_WitnessedLivestockButchery", "MUGB_WitnessedLivestockResigned"];

    // Mirrors MUGB's GoblinUtility.IsGoblin: only males count, so a female given goblin genes is a normal person.
    internal static bool IsMugbGoblin(Pawn? pawn) =>
        pawn is { genes: { } genes, gender: Gender.Male }
        && (genes.Xenotype is { } xenotype && GoblinXenotypes.Contains(xenotype.defName)
            || genes.GenesListForReading.Any(gene => gene is { Active: true, def: { } def } && GoblinCoreGenes.Contains(def.defName)));

    internal static bool HasGoblinExceptionalism(Pawn? pawn) =>
        pawn?.Ideo is { } ideo
        && DefDatabase<MemeDef>.GetNamedSilentFail(MemeDefName) is { } meme
        && ideo.HasMeme(meme);

    internal static bool TreatsGoblinAsGuilty(Pawn? receiver, Pawn? victim) =>
        HasGoblinExceptionalism(receiver) && IsMugbGoblin(victim) && receiver != victim;

    internal static bool ShouldSuppress(Pawn? receiver, ThoughtDef? thoughtDef, Pawn? victim) {
        if (receiver is null || thoughtDef is null || !HasGoblinExceptionalism(receiver)) {
            return false;
        }

        // MUGB's four goblin-meat thoughts already encode that the consumed ingredient was goblin meat.
        if (GoblinFoodThoughts.Contains(thoughtDef.defName)) {
            return IsNegativeThought(thoughtDef);
        }

        // Every MUGB goblin/hobgoblin is ideologically guilty to followers of this meme.
        // Keep this observer-relative instead of changing RimWorld's global guilt tracker.
        return TreatsGoblinAsGuilty(receiver, victim)
            && IsNegativeThought(thoughtDef)
            && !OwnFateThoughts.Contains(thoughtDef.defName)
            && thoughtDef.defName.AsSpan().ContainsAny(MoralNameFragments);
    }

    // A believer neither suffers over a goblin victim nor resents whoever did it.
    private static bool IsNegativeThought(ThoughtDef thoughtDef) =>
        thoughtDef.stages?.Any(stage => stage is { baseMoodEffect: < 0f } or { baseOpinionOffset: < 0f }) == true;
}

// Optional Humanoid Alien Races compatibility for the exalted precept's "amazing aliens!" thoughts. HAR counts a
// humanlike as an alien when its race ThingDef differs, and MUGB goblins share the Human ThingDef: goblins amaze only
// a believer of another race, while a goblin believer is amazed by real aliens alone.
internal static class AlienRacesCompat {
    private static Func<ThingDef, ThingDef, bool>? differentRace;

    internal static void Apply(Harmony harmony) {
        if (AccessTools.Method("AlienRace.Utilities:DifferentRace", [typeof(ThingDef), typeof(ThingDef)]) is not { } differentRaceMethod
            || AccessTools.DeclaredMethod("AlienRace.ThoughtWorker_Precept_AlienRaces:ShouldHaveThought") is not { } mood
            || AccessTools.DeclaredMethod("AlienRace.ThoughtWorker_Precept_AlienRaces_Social:ShouldHaveThought") is not { } social) {
            return;
        }

        differentRace = AccessTools.MethodDelegate<Func<ThingDef, ThingDef, bool>>(differentRaceMethod);
        harmony.Patch(mood, postfix: new HarmonyMethod(typeof(AlienRacesCompat), nameof(MoodPostfix)));
        harmony.Patch(social, postfix: new HarmonyMethod(typeof(AlienRacesCompat), nameof(SocialPostfix)));
        GDGCLog.Message("[GDGC] HAR compatibility loaded: goblins do not count as amazing aliens for followers of the GDGC meme.");
    }

    // ShouldHaveThought(Pawn p): HAR stops at the first alien it finds, so rerun its scan without goblins.
    private static void MoodPostfix(Pawn __0, ref ThoughtState __result) {
        if (__result.Active && GoblinExemption.HasGoblinExceptionalism(__0)) {
            __result = HasNonGoblinAlienCompany(__0);
        }
    }

    // ShouldHaveThought(Pawn p, Pawn otherPawn): the believer's opinion of one pawn.
    private static void SocialPostfix(Pawn __0, Pawn __1, ref ThoughtState __result) {
        if (__result.Active && GoblinExemption.HasGoblinExceptionalism(__0) && GoblinExemption.IsMugbGoblin(__1)) {
            __result = ThoughtState.Inactive;
        }
    }

    // HAR's scopes in HAR's order: the lord, the caravan, then the map's spawned pawns of the same faction,
    // or every non-hostile spawned pawn for a factionless pawn.
    private static bool HasNonGoblinAlienCompany(Pawn p) =>
        p.GetLord() is { } lord && AnyNonGoblinAlien(p, lord.ownedPawns, nonHostileOnly: false)
        || p.GetCaravan() is { } caravan && AnyNonGoblinAlien(p, caravan.PawnsListForReading, nonHostileOnly: false)
        || p.MapHeld is { } map && (p.Faction is { } faction
            ? AnyNonGoblinAlien(p, map.mapPawns.SpawnedPawnsInFaction(faction), nonHostileOnly: false)
            : AnyNonGoblinAlien(p, map.mapPawns.AllPawnsSpawned, nonHostileOnly: true));

    // An indexed loop: situational thoughts are re-evaluated continually, so the scan must not allocate.
    private static bool AnyNonGoblinAlien(Pawn p, IReadOnlyList<Pawn> pawns, bool nonHostileOnly) {
        for (var index = 0; index < pawns.Count; index++) {
            var other = pawns[index];
            if (differentRace!(p.def, other.def) && !GoblinExemption.IsMugbGoblin(other) && !(nonHostileOnly && p.HostileTo(other))) {
                return true;
            }
        }

        return false;
    }
}

// Tale opinions such as ExecutedPrisoner and SoldPrisoner are situational, not memories: the worker finds the other pawn's
// latest tale of its TaleDef, and a double-pawn tale's second pawn is the victim.
[HarmonyPatch(typeof(ThoughtWorker_Tale), "CurrentSocialStateInternal")]
internal static class ThoughtWorker_Tale_Patch {
    // Social thoughts are re-evaluated continually: look the tale up again only once the opinion is active for a believer.
    private static void Postfix(ThoughtWorker __instance, Pawn p, Pawn other, ref ThoughtState __result) {
        if (__result.Active && GoblinExemption.HasGoblinExceptionalism(p)
            && Find.TaleManager.GetLatestTale(__instance.def.taleDef, other) is Tale_DoublePawn { secondPawnData.pawn: { } victim }
            && (GoblinExemption.ShouldSuppress(p, __instance.def, victim) || IsExemptGoblinColonistKiller(p, __instance.def, victim))) {
            __result = ThoughtState.Inactive;
        }
    }

    // Killing is no moral fragment: a goblin colonist's killer is forgiven only while the setting is on.
    private static bool IsExemptGoblinColonistKiller(Pawn p, ThoughtDef def, Pawn victim) =>
        (GDGCMod.CurrentSettings?.exemptGoblinColonistKiller ?? true)
        && def.defName == "KilledColonist"
        && GoblinExemption.TreatsGoblinAsGuilty(p, victim);
}

// A gift pod records SoldSlave once per gifted humanlike, naming a random free colonist as the doer:
// keep that pawn in context for its own event.
[HarmonyPatch(typeof(TransportersArrivalAction_GiveGift), nameof(TransportersArrivalAction_GiveGift.Arrived))]
internal static class GiftPodSoldSlave_Patch {
    private static readonly MethodInfo RecordEvent = AccessTools.Method(typeof(HistoryEventsManager), nameof(HistoryEventsManager.RecordEvent));

    // Arrived(...): `if (innerContainer[j] is Pawn pawn)` stores the pod's pawn before its only RecordEvent call.
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
        List<CodeInstruction> original = [.. instructions];
        var matcher = new CodeMatcher(original).MatchEndForward(new CodeMatch(OpCodes.Isinst, typeof(Pawn)), new CodeMatch(instruction => instruction.IsStloc()));
        if (matcher.IsValid) {
            var loadPawn = CodeInstruction.LoadLocal(matcher.Instruction.LocalIndex());
            matcher.MatchStartForward(new CodeMatch(instruction => instruction.Calls(RecordEvent)));
            if (matcher.IsValid) {
                return matcher.Set(OpCodes.Call, AccessTools.Method(typeof(GiftPodSoldSlave_Patch), nameof(RecordForGiftedPawn)))
                    .Insert(loadPawn)
                    .InstructionEnumeration();
            }
        }

        GDGCLog.Warning("[GDGC] TransportersArrivalAction_GiveGift.Arrived changed: gifting goblin slaves by transport pod still upsets believers.");
        return original;
    }

    private static void RecordForGiftedPawn(HistoryEventsManager manager, HistoryEvent historyEvent, bool canApplySelfTookThoughts, Pawn gifted) {
        var state = VictimContext.Push(gifted);
        try {
            manager.RecordEvent(historyEvent, canApplySelfTookThoughts);
        } finally {
            VictimContext.Pop(state);
        }
    }
}

// MUGB goblins are Biotech xenotypes on the vanilla Human ThingDef, so a normal
// ThingDef/category filter cannot distinguish their corpses from other human corpses.
// These workers expose the distinction as SpecialThingFilterDefs in the bill UI.
public sealed class SpecialThingFilterWorker_MugbGoblinCorpse : SpecialThingFilterWorker {
    public override bool Matches(Thing thing) => thing is Corpse corpse && GoblinExemption.IsMugbGoblin(corpse.InnerPawn);
}

public sealed class SpecialThingFilterWorker_OtherHumanlikeCorpse : SpecialThingFilterWorker {
    public override bool Matches(Thing thing) =>
        thing is Corpse { InnerPawn: { RaceProps.Humanlike: true } pawn } && !GoblinExemption.IsMugbGoblin(pawn);
}

// Corpse.GiveObservedThought returns nothing: the observer records an ObservedLaying(Rotting)Corpse history event
// with the corpse as its subject, and Corpses_Ugly's self-took comps turn it into the mood. Gating those comps'
// thoughts leaves every other reaction to the event alone and only runs once an observation has produced an event.
[HarmonyPatch(typeof(PreceptComp_SelfTookMemoryThought), nameof(PreceptComp_SelfTookMemoryThought.Notify_MemberTookAction))]
internal static class GoblinCorpseObservation_Patch {
    private static readonly ThoughtDef? ObservedCorpse = DefDatabase<ThoughtDef>.GetNamedSilentFail("ObservedLayingCorpse");
    private static readonly ThoughtDef? ObservedRottingCorpse = DefDatabase<ThoughtDef>.GetNamedSilentFail("ObservedLayingRottingCorpse");

    private static bool Prefix(PreceptComp_SelfTookMemoryThought __instance, HistoryEvent ev) =>
        !((GDGCMod.CurrentSettings?.exemptGoblinCorpseObservation ?? true)
          && __instance.thought is { } thought && (thought == ObservedCorpse || thought == ObservedRottingCorpse)
          && ev.args.TryGetArg(HistoryEventArgsNames.Subject, out Corpse corpse)
          && ev.args.TryGetArg(HistoryEventArgsNames.Doer, out Pawn observer)
          && GoblinExemption.TreatsGoblinAsGuilty(observer, corpse.InnerPawn));
}

// Holds the victim of the action in progress, goblin or not: a non-goblin victim must shadow
// TryGainMemory's other pawn, which precept memories set to the doer.
internal static class VictimContext {
    [ThreadStatic]
    private static Stack<Pawn>? victims;

    internal static Pawn? Current => victims is { Count: > 0 } stack ? stack.Peek() : null;

    internal static Pawn? Push(Pawn? pawn) {
        if (pawn is not null) {
            (victims ??= []).Push(pawn);
        }

        return pawn;
    }

    internal static void Pop(Pawn? state) {
        if (state is not null && victims is { Count: > 0 } stack) {
            stack.Pop();
        }
    }
}

// The ThoughtDef overload builds the memory and calls this one, so every memory passes through it once.
[HarmonyPatch(typeof(MemoryThoughtHandler), nameof(MemoryThoughtHandler.TryGainMemory), typeof(Thought_Memory), typeof(Pawn))]
internal static class MemoryThoughtHandler_TryGainMemory_Patch {
    // During death/butchery/organ-harvest processing, the action context identifies the
    // actual victim. Prefer it over TryGainMemory's optional "other pawn" argument, which
    // can instead be the butcher, executioner, or another participant. A social memory's other pawn
    // is always whom the opinion is about, usually the doer, and a precept's "knows" memory always gets
    // the event's doer, so only the context names their victim.
    private static bool Prefix(MemoryThoughtHandler __instance, Thought_Memory newThought, Pawn? otherPawn) =>
        !GoblinExemption.ShouldSuppress(__instance.pawn, newThought.def,
            VictimContext.Current ?? (newThought is ISocialThought || KnowsMemoryThought_Patch.otherPawnIsDoer ? null : otherPawn));
}

// PreceptComp_KnowsMemoryThought gives every memory, mood or social, the event's doer as its other pawn:
// a goblin who tortured or sold a human must not exempt believers from the human victim's memories.
[HarmonyPatch(typeof(PreceptComp_KnowsMemoryThought), nameof(PreceptComp_KnowsMemoryThought.Notify_MemberWitnessedAction))]
internal static class KnowsMemoryThought_Patch {
    [ThreadStatic]
    internal static bool otherPawnIsDoer;

    private static void Prefix(ref bool __state) {
        __state = otherPawnIsDoer;
        otherPawnIsDoer = true;
    }

    private static void Finalizer(bool __state) => otherPawnIsDoer = __state;
}

// Corpse.ButcherProducts is an iterator. A normal prefix/postfix only surrounds iterator creation,
// while humanlike-butchery memories are generated during enumeration. Keep the victim
// context active until the enumeration is disposed.
[HarmonyPatch]
internal static class Corpse_ButcherProducts_VictimContext_Patch {
    private static IEnumerable<MethodBase> TargetMethods() =>
        AccessTools.GetDeclaredMethods(typeof(Corpse))
            .Where(method => method.Name == nameof(Corpse.ButcherProducts) && typeof(IEnumerable<Thing>).IsAssignableFrom(method.ReturnType));

    private static void Postfix(Corpse? __instance, ref IEnumerable<Thing>? __result) {
        if (__result is not null && __instance?.InnerPawn is { } victim) {
            __result = EnumerateWithVictimContext(__result, victim);
        }
    }

    private static IEnumerable<Thing> EnumerateWithVictimContext(IEnumerable<Thing> source, Pawn victim) {
        var state = VictimContext.Push(victim);
        try {
            foreach (var thing in source) {
                yield return thing;
            }
        } finally {
            VictimContext.Pop(state);
        }
    }
}

internal static class DynamicVictimContextPatches {
    private static readonly HarmonyMethod PrefixMethod = new(typeof(DynamicVictimContextPatches), nameof(ContextPrefix));
    private static readonly HarmonyMethod SecondArgumentPrefixMethod = new(typeof(DynamicVictimContextPatches), nameof(SecondArgumentContextPrefix));
    private static readonly HarmonyMethod FinalizerMethod = new(typeof(DynamicVictimContextPatches), nameof(ContextFinalizer));
    private static readonly HarmonyMethod PreserveHumanlikeThoughtsPrefixMethod =
        new(typeof(DynamicVictimContextPatches), nameof(PreserveHumanlikeThoughtsPrefix));

    internal static void Apply(Harmony harmony) {
        // Innocent-prisoner/responsibility memories are generated in the death path.
        PatchNamedMethod(harmony, typeof(Pawn), nameof(Pawn.Kill));
        PatchNamedMethod(harmony, typeof(ThoughtUtility), nameof(ThoughtUtility.GiveThoughtsForPawnOrganHarvested));

        // Execution precept memories are recorded after the victim's Kill has returned.
        PatchNamedMethod(harmony, typeof(ThoughtUtility), nameof(ThoughtUtility.GiveThoughtsForPawnExecuted));

        // Selling a pawn records SoldSlave after GiveSoldThingToTrader returns, so the
        // pawn cannot be recovered from the history event itself. Keep the sold pawn
        // in context for the resulting ideology memories.
        PatchNamedMethod(harmony, typeof(Tradeable_Pawn), nameof(Tradeable_Pawn.ResolveTrade));

        PatchNamedMethod(harmony, AccessTools.TypeByName("MUGB.Recipe_ExtractFleshChunks"), "ApplyLiveButcheryConsequences");

        // WCE2's torture events name only the torturer, and every torture recipe calls this helper with the victim first.
        PatchNamedMethod(harmony, AccessTools.TypeByName("WarCrimesExpanded2.WCE2_ThoughtHelper"), "WCE2_GiveThoughtsForPawnTortured");

        // MUGB's livestock slaughter gives its memories after the execution, taking the butcher first and the victim second.
        PatchNamedMethod(harmony, AccessTools.TypeByName("MUGB.Livestock.MUGB_LivestockUtility"), "ApplySlaughterThoughts", SecondArgumentPrefixMethod);

        // Keep ordinary human/HAR cannibalism memories intact for followers of the GDGC meme (KO: "단, 고블린은 제외").
        // MUGB's goblin-specific food memories are suppressed separately above.
        if (AccessTools.Method("MUGB.Thing_Ingested_GoblinFoodReaction_Patch:RemoveVanillaHumanlikeMeatThoughts") is { } removeVanillaThoughts) {
            harmony.Patch(removeVanillaThoughts, prefix: PreserveHumanlikeThoughtsPrefixMethod);
        }
    }

    private static void PatchNamedMethod(Harmony harmony, Type? type, string methodName, HarmonyMethod? prefix = null) {
        if (type is null) {
            return;
        }

        foreach (var method in AccessTools.GetDeclaredMethods(type).Where(method => method.Name == methodName)) {
            harmony.Patch(method, prefix: prefix ?? PrefixMethod, finalizer: FinalizerMethod);
        }
    }

    private static void ContextPrefix(object? __instance, object?[]? __args, ref Pawn? __state) =>
        __state = VictimContext.Push(ExtractVictim(__instance, __args));

    private static void SecondArgumentContextPrefix(Pawn? __1, ref Pawn? __state) => __state = VictimContext.Push(__1);

    // Finalizers run after both normal returns and exceptions, and a void finalizer rethrows unchanged.
    private static void ContextFinalizer(Pawn? __state) => VictimContext.Pop(__state);

    // The static targets take the victim first and the doer second, so a goblin doer must not become the victim.
    private static Pawn? ExtractVictim(object? instance, object?[]? args) =>
        instance switch {
            Pawn pawn => pawn,
            Tradeable_Pawn { thingsColony: { } things } => things.OfType<Pawn>().FirstOrDefault(),
            _ => args is [Pawn victim, ..] ? victim : null,
        };

    // MUGB's RemoveVanillaHumanlikeMeatThoughts(Pawn pawn) is static.
    private static bool PreserveHumanlikeThoughtsPrefix(object?[]? __args) =>
        !GoblinExemption.HasGoblinExceptionalism(__args?.OfType<Pawn>().FirstOrDefault());
}

// MUGB tracks repeated goblin-meat consumption as pheromone conditioning, then promotes
// it to pheromone adaptation. Followers of this meme never gain either state.
internal static class GoblinPheromonePreferenceCompat {
    private const string PreferenceUtilityTypeName = "MUGB.GoblinPheromonePreferenceUtility";
    private const string ConditioningCompTypeName = "MUGB.HediffComp_GoblinPheromoneConditioning";
    private const string ConditioningDefName = "MUGB_GoblinPheromoneConditioning";
    private const string PreferenceDefName = "MUGB_GoblinPheromonePreference";

    private static readonly HarmonyMethod GainConditioningPrefixMethod = new(typeof(GoblinPheromonePreferenceCompat), nameof(GainConditioningPrefix));
    private static readonly HarmonyMethod ConditioningGainPrefixMethod = new(typeof(GoblinPheromonePreferenceCompat), nameof(ConditioningGainPrefix));

    internal static void Apply(Harmony harmony) {
        if (AccessTools.TypeByName(PreferenceUtilityTypeName) is not { } preferenceUtilityType
            || AccessTools.TypeByName(ConditioningCompTypeName) is not { } conditioningCompType) {
            return;
        }

        // MUGB's food and mood code asks HasPreference, so a pawn adapted before converting loses the
        // adaptation on the next query instead of the next load. A skipped bool original returns false.
        PatchNamedMethods(harmony, preferenceUtilityType, GainConditioningPrefixMethod,
            "TryGainConditioning", "ForceGainConditioning", "NotifyPreferenceGoblinFoodEaten", "HasPreference");
        PatchNamedMethods(harmony, conditioningCompType, ConditioningGainPrefixMethod, "AddConditioning", "AddForcedConditioning");
        GDGCLog.Message("[GDGC] MUGB goblin pheromone adaptation is disabled for followers of the GDGC meme.");
    }

    internal static void RemovePheromoneAdaptation(Pawn? pawn) {
        if (pawn?.health?.hediffSet is null || !GoblinExemption.HasGoblinExceptionalism(pawn)) {
            return;
        }

        RemoveHediff(pawn, PreferenceDefName);
        RemoveHediff(pawn, ConditioningDefName);
    }

    private static bool GainConditioningPrefix(object?[]? __args) => AllowConditioning(__args?.OfType<Pawn>().FirstOrDefault());

    private static bool ConditioningGainPrefix(HediffComp? __instance) => AllowConditioning(__instance?.Pawn);

    private static bool AllowConditioning(Pawn? pawn) {
        if (!GoblinExemption.HasGoblinExceptionalism(pawn)) {
            return true;
        }

        RemovePheromoneAdaptation(pawn);
        return false;
    }

    private static void PatchNamedMethods(Harmony harmony, Type type, HarmonyMethod prefix, params string[] methodNames) {
        foreach (var method in AccessTools.GetDeclaredMethods(type).Where(method => methodNames.Contains(method.Name))) {
            harmony.Patch(method, prefix: prefix);
        }
    }

    private static void RemoveHediff(Pawn pawn, string defName) {
        if (DefDatabase<HediffDef>.GetNamedSilentFail(defName) is { } def && pawn.health.hediffSet.GetFirstHediffOfDef(def) is { } hediff) {
            pawn.health.RemoveHediff(hediff);
        }
    }
}

// Existing adaptation is a migration concern, not a per-tick condition. GameComponent.LoadedGame
// runs after every map and world pawn has finished loading, so this scans each saved pawn once.
public sealed class GameComponent_GoblinPheromoneAdaptationCleanup : GameComponent {
    // RimWorld instantiates game components through a Game constructor.
    public GameComponent_GoblinPheromoneAdaptationCleanup(Game game) { }

    public override void LoadedGame() {
        foreach (var pawn in PawnsFinder.AllMapsWorldAndTemporary_Alive) {
            GoblinPheromonePreferenceCompat.RemovePheromoneAdaptation(pawn);
        }
    }
}

// Optional War Crimes Expanded 2 compatibility. No WCE2 assembly reference is required:
// the helper and MUGB recipe are resolved at runtime when both mods are active.
internal static class Wce2Compat {
    private const string TortureHelperTypeName = "WarCrimesExpanded2.WCE2_ThoughtHelper";
    private const string TortureHelperMethodName = "WCE2_GiveThoughtsForPawnTortured";
    private const string FleshExtractionRecipeTypeName = "MUGB.Recipe_ExtractFleshChunks";
    private const string RespectedGuiltyPreceptDefName = "WCE2_Torture_RespectedGuilty";
    private const string RespectedGuiltyDoerThoughtDefName = "WCE2_TorturedPrisonerGuiltyResponsibleRespected";

    private static Action<Pawn, Pawn?>? giveTortureThoughts;
    private static bool invocationErrorLogged;

    internal static void Apply(Harmony harmony) {
        if (AccessTools.TypeByName(TortureHelperTypeName) is not { } tortureHelperType
            || AccessTools.TypeByName(FleshExtractionRecipeTypeName) is not { } fleshExtractionType) {
            return;
        }

        if (AccessTools.Method(tortureHelperType, TortureHelperMethodName, [typeof(Pawn), typeof(Pawn)]) is not { } tortureHelper) {
            GDGCLog.Warning("[GDGC] WCE2 was found, but WCE2_GiveThoughtsForPawnTortured(Pawn, Pawn) was not found. Flesh extraction torture compatibility is disabled.");
            return;
        }

        // Only the recipe's own override: an inherited RecipeWorker.ApplyOnPawn would turn every surgery into torture.
        if (AccessTools.DeclaredMethod(fleshExtractionType, nameof(RecipeWorker.ApplyOnPawn),
                [typeof(Pawn), typeof(BodyPartRecord), typeof(Pawn), typeof(List<Thing>), typeof(Bill)]) is not { } applyOnPawn) {
            return;
        }

        giveTortureThoughts = AccessTools.MethodDelegate<Action<Pawn, Pawn?>>(tortureHelper);
        harmony.Patch(applyOnPawn, postfix: new HarmonyMethod(typeof(Wce2Compat), nameof(FleshExtractionPostfix)));
        GDGCLog.Message("[GDGC] WCE2 compatibility loaded: MUGB flesh extraction counts as torture.");
    }

    // ApplyOnPawn(Pawn pawn, BodyPartRecord part, Pawn billDoer, ...): the patient is the victim and the bill doer the torturer.
    // A failed extraction kills the patient, and WCE2's helper dereferences the needs RimWorld drops on death.
    private static void FleshExtractionPostfix(Pawn? __0, Pawn? __2) {
        if (giveTortureThoughts is null || __0 is not { Dead: false } victim) {
            return;
        }

        var torturer = __2;
        try {
            // Make MUGB_ExtractFleshChunks use WCE2's own torture-thought pipeline.
            // Non-goblins therefore keep WCE2's normal innocence/guilt result.
            giveTortureThoughts(victim, torturer);

            // The GDGC meme treats every MUGB goblin as guilty for that believer only.
            // Do not mutate Pawn_GuiltTracker because that would affect non-believers.
            if (GoblinExemption.TreatsGoblinAsGuilty(torturer, victim) && victim.guilt?.IsGuilty != true) {
                GiveRespectedGuiltyDoerThought(torturer);
            }
        } catch (Exception exception) {
            if (!invocationErrorLogged) {
                invocationErrorLogged = true;
                GDGCLog.Error($"[GDGC] WCE2 flesh-extraction compatibility failed: {exception}");
            }
        }
    }

    private static void GiveRespectedGuiltyDoerThought(Pawn? torturer) {
        if (torturer is not { Ideo: { } ideo, needs.mood: { } mood }
            || DefDatabase<PreceptDef>.GetNamedSilentFail(RespectedGuiltyPreceptDefName) is not { } preceptDef
            || DefDatabase<ThoughtDef>.GetNamedSilentFail(RespectedGuiltyDoerThoughtDefName) is not { } thoughtDef
            || ideo.GetPrecept(preceptDef) is not { } precept) {
            return;
        }

        mood.thoughts.memories.TryGainMemory(ThoughtMaker.MakeThought(thoughtDef, precept));
    }
}
