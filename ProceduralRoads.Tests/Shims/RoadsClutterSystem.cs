// Roads' ClutterSystem double: the game's clutter list (ClutterSystem.m_clutter) with the fields the game tests a clutter by
// where it grows its patches, as Valheim 1.0.30 declares them. Valheim.Testing.Doubles 0.6.0 has no ClutterSystem; a test
// sets the instance (Use) and puts it back after.
using System.Collections.Generic;

public class ClutterSystem
{
    public class Clutter
    {
        public string m_name = "";
        public bool m_enabled = true;
        public Heightmap.Biome m_biome;
        public bool m_onUncleared = true;
        public bool m_onCleared;
        public float m_minVegetation;
        public float m_maxVegetation;
    }

    public List<Clutter> m_clutter = new List<Clutter>();

    private static ClutterSystem? m_instance;
    public static ClutterSystem instance => m_instance!;

    /// <summary>Tests: makes <paramref name="system"/> the game's clutter system (null: none, as before any loads) until the
    /// returned scope ends.</summary>
    internal static System.IDisposable Use(ClutterSystem? system)
    {
        ClutterSystem? before = m_instance;
        m_instance = system;
        return new Restore(() => m_instance = before);
    }

    private sealed class Restore : System.IDisposable
    {
        private System.Action? _undo;
        public Restore(System.Action undo) => _undo = undo;
        public void Dispose() { _undo?.Invoke(); _undo = null; }
    }
}
