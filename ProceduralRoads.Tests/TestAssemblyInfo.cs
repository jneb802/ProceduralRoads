using System.Runtime.CompilerServices;
using Xunit;

// The mod under test is built on static state (WorldGenerator.instance,
// RoadSpatialGrid, RoadNetworkGenerator) — parallel test classes would race
// on it, so the suite runs sequentially. It completes in seconds regardless.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ProceduralRoads.Tests
{
    internal static class TestMachine
    {
        /// <summary>The generation starts an island beside another by the memory available: here it is unread, which holds none back,
        /// so what is built at once is the same on a PC short of memory. A test of the memory gives its own amount.</summary>
        [ModuleInitializer]
        internal static void HasMemory() => GenerationMemory.AvailableBytes = () => null;
    }
}
