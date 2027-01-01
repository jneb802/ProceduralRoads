namespace ProceduralRoads;

/// <summary>What removing a survey stake takes: nothing, it alone, those after it, or the whole plan (<see cref="PlayerRoadClientPlanner.RemovalAt"/>).</summary>
internal enum StakeRemoval { None, This, After, Plan }

/// <summary>What a stake or a post of a road's rope says to the player who looks at it, and whether it builds the road when used (<see cref="SurveyStake"/>).</summary>
internal readonly record struct StakeSays
{
    /// <summary>Whether it is of a Construction Yard's road, not of the one surveyed.</summary>
    internal bool OfYard { get; init; }
    /// <summary>Why the road surveyed cannot be built now, and whether that is a refusal; null where it can.</summary>
    internal string? Wait { get; init; }
    internal bool Refused { get; init; }
    /// <summary>The road's price, or how far its yard is with that and what comes next.</summary>
    internal string Materials { get; init; }
    internal bool NeedsYard { get; init; }
    /// <summary>Whether this is the last placed stake where the player interacts to build the slim crane &amp; supply boxes.</summary>
    internal bool IsLastStake { get; init; }
    /// <summary>Reason why the slim crane &amp; supply boxes cannot be bought at the last stake right now (e.g. missing Stonecutter or Wood); null when ready.</summary>
    internal string? SiteBlockReason { get; init; }
    /// <summary>Wood required to build the slim crane &amp; supply boxes at the last stake (0 under Free Build / NoBuildCost).</summary>
    internal int SiteWoodCost { get; init; }
    /// <summary>Whether the player was warned of their own buildings.</summary>
    internal bool Anyway { get; init; }
    /// <summary>What goes where it is removed; none where it is not to be, as a post.</summary>
    internal StakeRemoval Removes { get; init; }
    /// <summary>The tool that takes it, where the player does not hold one that does; else null.</summary>
    internal string? RemovesWith { get; init; }
    /// <summary>The game's key for the other thing a use does, held with Use for the whole plan to go; null where there is no plan to go.</summary>
    internal string? AllWith { get; init; }

    /// <summary>Whether using it builds the road at once: one that is ready and costs nothing. Else it is only looked at (or buys the site at the last stake).</summary>
    internal bool BuildsRoad => !OfYard && Wait == null && !NeedsYard;

    /// <summary>Whether using this last stake builds the slim crane &amp; supply boxes.</summary>
    internal bool BuildsSite => !OfYard && Wait == null && NeedsYard && IsLastStake && SiteBlockReason == null;

    /// <summary>What building the road is called, for one <paramref name="anyway"/> close to the player's own buildings.</summary>
    internal static string Build(bool anyway) => anyway ? "Build Road Anyway" : "Build Road";

    internal static string BuildSite(bool anyway, int woodCost)
    {
        string name = anyway ? "Set Up Road Supplies Anyway" : "Set Up Road Supplies";
        return woodCost > 0 ? $"{name} ({woodCost} Wood)" : name;
    }

    /// <summary>What there is to do next, somewhere else than where it is said.</summary>
    internal static string Hint(string next) => $"\n<color=#CCCCCC>{next}</color>";

    internal static string Prompt(string button, string does) => $"\n[<color=yellow><b>$KEY_{button}</b></color>] {does}";

    private string Removal(string does) => RemovesWith == null ? Prompt("Remove", does) : Hint($"[$KEY_Remove] {does} (with {RemovesWith})");

    internal string Text => (!OfYard && Wait != null
            ? $"Road Plan\n<color={(Refused ? "#FF8888" : "#FFDD66")}>{Wait}</color>"
            : $"{(OfYard ? "Road Supplies Plan" : "Road Plan")}\n{Materials}"
                + (NeedsYard && !OfYard
                    ? (!IsLastStake
                        ? Hint("To start building, interact with the last stake")
                        : SiteBlockReason != null
                            ? $"\n<color=#FF8888>{SiteBlockReason}</color>"
                            : string.Empty)
                    : string.Empty)
                + (Anyway && !OfYard ? "\n<color=#FFBB44>Close to your own buildings.</color>" : string.Empty)
                + (BuildsRoad ? Prompt("Use", Build(Anyway))
                    : BuildsSite ? Prompt("Use", BuildSite(Anyway, SiteWoodCost)) : string.Empty))
        + (Removes switch
        {
            StakeRemoval.This => Removal("Remove Stake"),
            StakeRemoval.After => Removal("Remove Stakes to Here"),
            StakeRemoval.Plan => Removal("Remove Whole Plan"),
            _ => string.Empty,
        })
        + (AllWith != null ? Prompt($"{AllWith} + $KEY_Use", "Remove Whole Plan") : string.Empty);
}
