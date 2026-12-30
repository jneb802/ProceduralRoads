using System;

namespace ProceduralRoads;

/// <summary>Undoes once what was set, as it is disposed: a thread's overlay, put on for a search.</summary>
internal sealed class Undoing : IDisposable
{
    private Action? m_undo;
    internal Undoing(Action undo) => m_undo = undo;
    public void Dispose() { m_undo?.Invoke(); m_undo = null; }
}
