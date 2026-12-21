using System.Linq;
using System.Reflection;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Every test class sits in this namespace: the fast gate selects a class by "FullyQualifiedName~.<Class>." (the dot before the
/// class name is the namespace's), so a class with no namespace never ran in a fast gate, only in the full one.
/// </summary>
public sealed class TestNamespaceTests
{
    [Fact]
    public void EveryTestClassHasTheTestsNamespace()
    {
        var outside = typeof(TestNamespaceTests).Assembly.GetTypes()
            .Where(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Any(m => m.GetCustomAttributes<FactAttribute>(true).Any()))
            .Where(t => t.Namespace == null || !t.Namespace.StartsWith("ProceduralRoads.Tests", System.StringComparison.Ordinal))
            .Select(t => t.FullName).OrderBy(n => n, System.StringComparer.Ordinal).ToList();
        Assert.True(outside.Count == 0, "Test classes outside the ProceduralRoads.Tests namespace (the fast gate never selects them):\n"
            + string.Join("\n", outside));
    }
}
