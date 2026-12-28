// Roads' part of the network doubles (Valheim.Testing.Doubles): Jotunn's sending routine, which a mod waits on, and the
// routines the mod starts on ZNet, run on when a test says.
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace Jotunn.Entities
{
    public sealed partial class CustomRPC
    {
        /// <summary>The peers whose packages stay on their way (<see cref="Sent"/> already) until taken off.</summary>
        public readonly HashSet<long> Slow = new();
        private int m_sending;
        public bool IsSending => m_sending > 0;

        public IEnumerator SendPackageRoutine(long target, ZPackage package)
        {
            m_sending++;
            try
            {
                Sent.Add((target, package));
                while (Slow.Contains(target)) yield return null;
            }
            finally { m_sending--; }
        }
    }
}

public sealed partial class ZNet
{
    private readonly List<Stack<IEnumerator>> m_routines = new();

    /// <summary>Runs on to the first wait at once, as Unity does; on from there at <see cref="RunRoutines"/>.</summary>
    public new UnityEngine.Coroutine StartCoroutine(IEnumerator routine)
    {
        var stack = new Stack<IEnumerator>();
        stack.Push(routine);
        if (Runs(stack)) m_routines.Add(stack);
        return null!;
    }

    public void RunRoutines()
    {
        foreach (var stack in m_routines.ToList())
            if (!Runs(stack)) m_routines.Remove(stack);
    }

    /// <summary>The routines dropped where they are, unfinished, as when one of them threw.</summary>
    public void BreakOffRoutines()
    {
        foreach (var stack in m_routines)
            while (stack.Count > 0) (stack.Pop() as System.IDisposable)?.Dispose();
        m_routines.Clear();
    }

    private static bool Runs(Stack<IEnumerator> stack)
    {
        while (stack.Count > 0)
        {
            if (!stack.Peek().MoveNext()) { stack.Pop(); continue; }
            if (stack.Peek().Current is not IEnumerator nested) return true;
            stack.Push(nested);
        }
        return false;
    }
}
