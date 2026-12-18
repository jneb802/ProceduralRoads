namespace ProceduralRoads;

/// <summary>
/// How a generation fits the machine's memory: islands start by the memory available (the island admission,
/// GenerationMemory.Admission). There is one way to generate: the caches kept for speed (the staircase search's pooled nodes
/// and kept search sets, the pathfinders' shared terrain, the whole-metre planning lattice, the layouts laid ahead, the
/// crossing facts, the support answers, the remembered searches and plans, the corner biomes, the height memo, the river index
/// and the move terrain) are always kept; each answers exactly as the work it saves would. A cache whose hit is a decision
/// (the stair plan cache, an island's pair prices, the entry-stair budget) is not one of them.
/// </summary>
internal static partial class GenerationMemory
{
}
