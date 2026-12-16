using UnityEngine;
using Verse;

namespace GDGC;

public sealed class GDGCMod : Mod {
    internal static GDGCSettings? CurrentSettings { get; private set; }

    private readonly GDGCSettings settings;

    public GDGCMod(ModContentPack content) : base(content) {
        settings = GetSettings<GDGCSettings>();
        CurrentSettings = settings;
    }

    public override string SettingsCategory() => "GDGC_SettingsCategory".Translate();

    public override void DoSettingsWindowContents(Rect inRect) {
        var listing = new Listing_Standard();
        listing.Begin(inRect);
        listing.CheckboxLabeled("GDGC_ExemptGoblinCorpseObservation".Translate(), ref settings.exemptGoblinCorpseObservation,
            "GDGC_ExemptGoblinCorpseObservationTip".Translate());
        listing.CheckboxLabeled("GDGC_ExemptGoblinColonistKiller".Translate(), ref settings.exemptGoblinColonistKiller,
            "GDGC_ExemptGoblinColonistKillerTip".Translate());
        listing.CheckboxLabeled("GDGC_DebugLogging".Translate(), ref settings.debugLogging, "GDGC_DebugLoggingTip".Translate());
        listing.End();
    }
}

public sealed class GDGCSettings : ModSettings {
    public bool debugLogging;

    // Read on every observation, so toggling it applies without a restart.
    public bool exemptGoblinCorpseObservation = true;

    // Read on every opinion re-evaluation, so toggling it applies without a restart.
    public bool exemptGoblinColonistKiller = true;

    public override void ExposeData() {
        Scribe_Values.Look(ref debugLogging, "debugLogging", false);
        Scribe_Values.Look(ref exemptGoblinCorpseObservation, "exemptGoblinCorpseObservation", true);
        Scribe_Values.Look(ref exemptGoblinColonistKiller, "exemptGoblinColonistKiller", true);
    }
}

internal static class GDGCLog {
    private static bool Enabled => GDGCMod.CurrentSettings?.debugLogging == true;

    internal static void Message(string message) {
        if (Enabled) {
            Log.Message(message);
        }
    }

    internal static void Warning(string message) {
        if (Enabled) {
            Log.Warning(message);
        }
    }

    internal static void Error(string message) {
        if (Enabled) {
            Log.Error(message);
        }
    }
}
