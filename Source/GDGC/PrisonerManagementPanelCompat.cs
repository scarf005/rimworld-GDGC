using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace GDGC;

internal static class PrisonerManagementPanelCompat {
    private const string MarkerDefName = "GDGC_MugbGoblinPolicyRace";
    private const string RaceUtilsTypeName = "PrisonerManagementPanel.Utils.RaceUtils";
    private const string StorageTypeName = "PrisonerManagementPanel.Surgery.PawnSurgeryPolicyStorage";

    // Only surgery policies resolve the marker; prisoner interaction tabs match pawn.def and would show a dead tab.
    private const string RaceSelectionMethodName = "PrisonerManagementPanel.Surgery.Dialog_ManageSurgeryPolicies:DoRaceSelection";
    private const string RecipeFilterLoadMethodName = "PrisonerManagementPanel.Surgery.RecipeFilter:ExposeData";

    private static readonly FieldInfo ThingDefField = AccessTools.Field(typeof(Thing), nameof(Thing.def));
    private static readonly MethodInfo PawnRaceMatchMethod =
        AccessTools.Method(typeof(PrisonerManagementPanelCompat), nameof(IsPawnRaceMatch));
    private static readonly MethodInfo AppendMarkerMethod =
        AccessTools.Method(typeof(PrisonerManagementPanelCompat), nameof(AppendMarker));

    private static MethodInfo? prisonerManagementPanelRaceMatchMethod;
    private static MethodInfo? getAllRacesMethod;

    internal static void Apply(Harmony harmony) {
        if (AccessTools.TypeByName(RaceUtilsTypeName) is not { } raceUtilsType
            || AccessTools.TypeByName(StorageTypeName) is not { } storageType) {
            return;
        }

        getAllRacesMethod = AccessTools.Method(raceUtilsType, "GetAllRaces");
        prisonerManagementPanelRaceMatchMethod = AccessTools.Method(raceUtilsType, "IsRaceMatch");
        var setPolicyMethod = AccessTools.Method(storageType, "SetPolicyForPawn");
        var updatePawnsMethod = AccessTools.Method(storageType, "UpdatePawnsWithPolicy");
        var raceSelectionMethod = AccessTools.Method(RaceSelectionMethodName);
        var recipeFilterLoadMethod = AccessTools.Method(RecipeFilterLoadMethodName);
        var transpilerMethod =
            AccessTools.Method(typeof(PrisonerManagementPanelCompat), nameof(RaceCheckTranspiler));
        var racesTranspilerMethod =
            AccessTools.Method(typeof(PrisonerManagementPanelCompat), nameof(SurgeryRacesTranspiler));

        if (getAllRacesMethod is null || prisonerManagementPanelRaceMatchMethod is null || setPolicyMethod is null || updatePawnsMethod is null
            || raceSelectionMethod is null || recipeFilterLoadMethod is null) {
            GDGCLog.Warning("[GDGC] Prisoner Management Panel was found, but its race-selection API is incompatible.");
            return;
        }

        try {
            var transpiler = new HarmonyMethod(transpilerMethod);
            harmony.Patch(setPolicyMethod, transpiler: transpiler);
            harmony.Patch(updatePawnsMethod, transpiler: transpiler);
            var racesTranspiler = new HarmonyMethod(racesTranspilerMethod);
            harmony.Patch(raceSelectionMethod, transpiler: racesTranspiler);
            harmony.Patch(recipeFilterLoadMethod, transpiler: racesTranspiler);
            GDGCLog.Message("[GDGC] Prisoner Management Panel compatibility loaded for MUGB goblins and hobgoblins.");
        } catch (Exception exception) {
            GDGCLog.Error($"[GDGC] Failed to patch Prisoner Management Panel: {exception}");
        }
    }

    private static IEnumerable<CodeInstruction> RaceCheckTranspiler(IEnumerable<CodeInstruction> instructions,
                                                                    MethodBase __originalMethod) {
        List<CodeInstruction> patchedInstructions = [.. instructions];
        var replacementCount = 0;

        for (var index = 0; index < patchedInstructions.Count; index++) {
            if (!patchedInstructions[index].Calls(prisonerManagementPanelRaceMatchMethod)) {
                continue;
            }

            for (var argumentIndex = index - 1; argumentIndex >= Math.Max(0, index - 8); argumentIndex--) {
                var instruction = patchedInstructions[argumentIndex];
                if (instruction.opcode != OpCodes.Ldfld || !Equals(instruction.operand, ThingDefField)) {
                    continue;
                }

                instruction.opcode = OpCodes.Nop;
                instruction.operand = null;
                patchedInstructions[index].operand = PawnRaceMatchMethod;
                replacementCount++;
                break;
            }
        }

        if (replacementCount != 1) {
            throw new InvalidOperationException(
                $"Expected one prisoner race check in {__originalMethod.Name}, found {replacementCount}.");
        }

        return patchedInstructions;
    }

    private static bool IsPawnRaceMatch(Pawn? pawn, ThingDef selectedRace) =>
        selectedRace == DefDatabase<ThingDef>.GetNamedSilentFail(MarkerDefName)
            ? GoblinExemption.IsMugbGoblin(pawn)
            : pawn is not null && pawn.def == selectedRace;

    private static IEnumerable<CodeInstruction> SurgeryRacesTranspiler(IEnumerable<CodeInstruction> instructions) {
        foreach (var instruction in instructions) {
            yield return instruction;
            if (instruction.Calls(getAllRacesMethod)) {
                yield return new CodeInstruction(OpCodes.Call, AppendMarkerMethod);
            }
        }
    }

    // GetAllRaces only returns defs with race properties, so it never already contains the marker.
    private static IEnumerable<ThingDef> AppendMarker(IEnumerable<ThingDef> races) =>
        DefDatabase<ThingDef>.GetNamedSilentFail(MarkerDefName) is { } marker ? races.Append(marker) : races;
}
