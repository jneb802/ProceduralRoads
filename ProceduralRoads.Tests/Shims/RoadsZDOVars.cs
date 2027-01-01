// Roads' part of the ZDOVars double (Valheim.Testing.Doubles): the keys the clutter spawn writes (StructurePlacement), as the
// game names them (ZDOVars: a piece's health, a fire's fuel, a sign's text).
public static partial class ZDOVars
{
    public static readonly int s_health = "health".GetStableHashCode();
    public static readonly int s_fuel = "fuel".GetStableHashCode();
    public static readonly int s_text = "text".GetStableHashCode();
}
