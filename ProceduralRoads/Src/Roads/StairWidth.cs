namespace ProceduralRoads;

/// <summary>
/// How wide a staircase is laid, as data (the one owner of a staircase's width and what follows from it): its lanes, a
/// piece's run each (<see cref="StairLayout.Lanes"/>), whether it is a row of them (<see cref="StairLayout.IsRow"/>), and its
/// square end landing, as many rows deep as it has lanes, so as deep as it is wide (StairEnds.StraightOnOnly). Every reader
/// of a width-dependent shape asks this, so a kit of another width is data, not code. Pure logic.
/// </summary>
public readonly struct StairWidth
{
    /// <summary>Its metres: the one width a staircase is laid at, the default of every builder that takes a width (StairLayout.Build,
    /// StairLayout.BuildDown, StairLayout.LayFlight, StairEnds, StairRailing.Lay).</summary>
    public const float TwoStairsMetres = 2f * StairLayout.PieceRun;
    /// <summary>Two stairs wide, one wider stair (StairLanes): every staircase (RoadStairRuns.Width). A flight off a deck
    /// is the deck's end stairs' width (BridgeLayout.EndStairsWidth).</summary>
    public static readonly StairWidth TwoStairs = new(TwoStairsMetres);

    /// <summary>Its width, metres.</summary>
    public readonly float Metres;

    public StairWidth(float metres) { Metres = metres; }

    /// <summary>The width <paramref name="metres"/> wide.</summary>
    public static StairWidth Of(float metres) => new(metres);

    /// <summary>Its lanes, pieces side by side in a row.</summary>
    public int Lanes => StairLayout.Lanes(Metres);

    /// <summary>Whether it is wider than one stair (<see cref="StairLayout.IsRow"/>).</summary>
    public bool IsRow => StairLayout.IsRow(Metres);

    /// <summary>The rows of its square end landing: as many as its lanes.</summary>
    public int SquareRows => Lanes;

    /// <summary>The depth of its square end landing along the walk.</summary>
    public float SquareDepth => SquareRows * StairLayout.PieceRun;

    /// <summary>Lane <paramref name="lane"/>'s centre across its row from the row's middle (lane 0 leftmost).</summary>
    public float LaneAside(int lane) => (lane - (Lanes - 1) / 2f) * StairLayout.PieceRun;
}
