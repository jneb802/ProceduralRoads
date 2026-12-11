#nullable enable
namespace SoftReferenceableAssets;

// Valheim 1.0.31 renamed SoftReference.Name to name. The doubles package still has Name.
public partial struct SoftReference<T>
{
    public string? name => Name;
}
