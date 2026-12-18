using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>The one memo-cache helper (GenerationCache): each eviction policy, the stamp that forgets, the counters.</summary>
public class GenerationCacheTests
{
    private static GenerationCache<int, string> Of(int bound, CacheEviction how) => new("test", bound, how, 10);

    [Fact]
    public void Unbounded_keeps_everything_and_counts_hits_and_misses()
    {
        var c = Of(0, CacheEviction.None);
        for (int i = 0; i < 100; i++) c.Set(i, "v" + i);
        Assert.True(c.TryGet(7, out string? v));
        Assert.Equal("v7", v);
        Assert.False(c.TryGet(700, out _));
        Assert.Equal(100, c.Count);
        Assert.Equal(1, c.Hits);
        Assert.Equal(1, c.Misses);
        Assert.Equal(0, c.Evictions);
        Assert.Equal(100, c.Peak);
    }

    [Fact]
    public void Fifo_drops_the_oldest_even_if_it_was_asked_lately()
    {
        var c = Of(3, CacheEviction.Fifo);
        c.Set(1, "a"); c.Set(2, "b"); c.Set(3, "c");
        Assert.True(c.TryGet(1, out _));
        c.Set(4, "d");
        Assert.False(c.Contains(1));
        Assert.True(c.Contains(2) && c.Contains(3) && c.Contains(4));
        Assert.Equal(1, c.Evictions);
    }

    [Fact]
    public void Lru_drops_the_one_least_recently_asked()
    {
        var c = Of(3, CacheEviction.Lru);
        c.Set(1, "a"); c.Set(2, "b"); c.Set(3, "c");
        Assert.True(c.TryGet(1, out _));
        c.Set(4, "d");
        Assert.True(c.Contains(1));
        Assert.False(c.Contains(2));
        Assert.Equal(3, c.Count);
    }

    [Fact]
    public void ClearAll_forgets_everything_at_the_bound_and_counts_them_evicted()
    {
        var c = Of(3, CacheEviction.ClearAll);
        c.Set(1, "a"); c.Set(2, "b"); c.Set(3, "c");
        c.Set(4, "d");
        Assert.Equal(1, c.Count);
        Assert.True(c.Contains(4));
        Assert.Equal(3, c.Evictions);
        Assert.Equal(3, c.Peak);
    }

    [Fact]
    public void Forget_lets_go_of_the_dead_keys_only_and_keeps_the_bound_order()
    {
        // An island's own entries once it is built (StructureEnds.ForgetIslandGates): the rest are served as before.
        var c = Of(3, CacheEviction.Fifo);
        c.Set(1, "a"); c.Set(2, "b"); c.Set(3, "c");
        c.Forget(k => k == 2);
        Assert.False(c.Contains(2));
        Assert.True(c.TryGet(1, out string? a) && a == "a");
        Assert.True(c.Contains(3));
        Assert.Equal(2, c.Count);
        Assert.Equal(0, c.Evictions);
        c.Set(4, "d");
        Assert.Equal(3, c.Count);
        Assert.Equal(0, c.Evictions);
        c.Set(5, "e");
        Assert.False(c.Contains(1));
        Assert.Equal(1, c.Evictions);
    }

    [Fact]
    public void Setting_a_held_key_replaces_it_in_place_without_making_room()
    {
        var c = Of(2, CacheEviction.Fifo);
        c.Set(1, "a"); c.Set(2, "b");
        c.Set(1, "z");
        Assert.Equal(0, c.Evictions);
        Assert.True(c.TryGet(1, out string? v));
        Assert.Equal("z", v);
    }

    [Fact]
    public void A_new_network_or_world_forgets_what_was_made_on_the_old_one()
    {
        var c = Of(0, CacheEviction.None);
        var w1 = new object();
        c.Enter(1, w1);
        c.Set(1, "a");
        c.Enter(1, w1);
        Assert.True(c.Contains(1));
        c.Enter(2, w1);
        Assert.False(c.Contains(1));
        c.Set(1, "a");
        c.Enter(2, new object());
        Assert.False(c.Contains(1));
        Assert.Equal(2, c.Clears);
    }

    [Fact]
    public void Changed_settings_forget_every_cache()
    {
        var c = Of(0, CacheEviction.None);
        c.Enter(1);
        c.Set(1, "a");
        CacheRules.Changed();
        Assert.False(c.Contains(1));
    }

    [Fact]
    public void The_report_has_one_line_per_name_and_resets_the_counters()
    {
        var c = new GenerationCache<int, string>("reporttest", 0, CacheEviction.None, 10);
        c.Set(1, "a");
        c.TryGet(1, out _);
        c.TryGet(2, out _);
        string line = Assert.Single(GenerationCaches.Report().FindAll(l => l.StartsWith("[cache] reporttest ")));
        Assert.Contains("hit=1 miss=1 evict=0 size=1 peak=1", line);
        Assert.Equal(0, c.Hits);
    }

    [Fact]
    public void One_shared_budget_evicts_the_oldest_asked_across_its_caches()
    {
        var budget = new CacheBudget(30, CacheEviction.Lru, inBytes: true);
        var a = new GenerationCache<int, string>("sharedA", 0, CacheEviction.None, 10, null, budget);
        var b = new GenerationCache<int, string>("sharedB", 0, CacheEviction.None, 10, null, budget);
        a.Set(1, "a1"); b.Set(1, "b1"); a.Set(2, "a2");
        Assert.True(a.TryGet(1, out _));
        b.Set(2, "b2");
        Assert.False(b.Contains(1));
        Assert.True(a.Contains(1) && a.Contains(2) && b.Contains(2));
        Assert.Equal(1, b.Evictions);
        Assert.Equal(30, budget.Used);
    }
}
