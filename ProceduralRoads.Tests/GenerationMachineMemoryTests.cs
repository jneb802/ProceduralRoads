using System.Collections.Generic;
using System.Linq;
using Xunit;
using M = ProceduralRoads.GenerationMemory.MachineMemory;

namespace ProceduralRoads.Tests;

/// <summary>
/// The machine's memory on each platform (GenerationMemory.MachineMemory): what Linux's /proc and cgroup files and macOS's vm
/// statistics say, read by the pure readers. The native calls (macOS host_statistics64, task_info, sysctl) run only on a Mac and
/// are not exercised here.
/// </summary>
public sealed class GenerationMachineMemoryTests
{
    private const long Gb = 1L << 30;

    private const string Meminfo = "MemTotal:       16303428 kB\nMemFree:          812344 kB\nMemAvailable:    9876544 kB\nBuffers:  1 kB\n";

    [Fact]
    public void MemAvailableIsReadFromMeminfoInBytes()
    {
        Assert.Equal(9876544L * 1024, M.KbField(Meminfo, "MemAvailable"));
        Assert.Equal(812344L * 1024, M.KbField(Meminfo.Replace("\n", "\r\n"), "MemFree"));
        Assert.Null(M.KbField("MemTotal: 1 kB\n", "MemAvailable"));
        Assert.Null(M.KbField("MemAvailable: lots kB\n", "MemAvailable"));
        Assert.Null(M.KbField("MemAvailableX: 5 kB\n", "MemAvailable"));
        Assert.Null(M.KbField(null, "MemAvailable"));
    }

    [Fact]
    public void AProcessHoldsItsResidentAnonymousMemoryAndSwap()
    {
        Assert.Equal((300L + 20) * 1024, M.ProcessHeld("Name:\tx\nVmRSS:\t 900 kB\nRssAnon:\t 300 kB\nVmSwap:\t 20 kB\n"));
        Assert.Equal(900L * 1024, M.ProcessHeld("VmRSS:\t 900 kB\n"));
        Assert.Null(M.ProcessHeld("Name:\tx\n"));
    }

    [Fact]
    public void TheProcessCgroupIsFoundForV2AndV1()
    {
        Assert.Equal("/", M.CgroupPath("0::/\n", v2: true));
        Assert.Equal("/docker/abc", M.CgroupPath("0::/docker/abc\n", v2: true));
        const string v1 = "12:pids:/docker/abc\n7:cpu,cpuacct:/docker/abc\n4:memory:/docker/abc\n1:name=systemd:/docker/abc\n";
        Assert.Equal("/docker/abc", M.CgroupPath(v1, v2: false));
        Assert.Null(M.CgroupPath(v1, v2: true));
        Assert.Equal("/x", M.CgroupPath("9:blkio,memory:/x\n0::/y\n", v2: false));
        Assert.Equal("/y", M.CgroupPath("9:blkio,memory:/x\n0::/y\n", v2: true));
        Assert.Equal(new[] { "/r/a/b", "/r/a", "/r" }, M.CgroupDirs("/r", "/a/b").ToArray());
        Assert.Equal(new[] { "/r" }, M.CgroupDirs("/r", "/").ToArray());
    }

    [Fact]
    public void ACgroupLimitIsANumberNotMaxOrV1Unlimited()
    {
        Assert.Equal(2 * Gb, M.CgroupLimit("2147483648\n"));
        Assert.Null(M.CgroupLimit("max\n"));
        Assert.Null(M.CgroupLimit("9223372036854771712\n"));
        Assert.Null(M.CgroupLimit("0"));
        Assert.Null(M.CgroupLimit(null));
    }

    [Fact]
    public void ACgroupLeavesItsLimitLessWhatItUsesBeyondInactivePageCache()
    {
        string stat = "anon 100\nfile 200\ninactive_file " + Gb + "\nactive_file 5\n";
        Assert.Equal(2 * Gb, M.Room((4 * Gb).ToString(), (3 * Gb).ToString(), stat, "inactive_file"));
        Assert.Equal(Gb, M.Room((4 * Gb).ToString(), (3 * Gb).ToString(), null, "inactive_file"));
        Assert.Equal(0L, M.Room((4 * Gb).ToString(), (5 * Gb).ToString(), null, "inactive_file"));
        Assert.Null(M.Room("max", (3 * Gb).ToString(), stat, "inactive_file"));
        Assert.Null(M.Room((4 * Gb).ToString(), null, stat, "inactive_file"));
    }

    private static (long? available, string source) Linux(Dictionary<string, string> files) =>
        M.Linux(path => files.TryGetValue(path, out string? text) ? text : null);

    [Fact]
    public void ADockerServerOnCgroupV2IsHeldToItsContainersLimit()
    {
        // A namespaced container sees "0::/" and its own cgroup at the root of /sys/fs/cgroup; the host's MemAvailable is larger.
        var (available, source) = Linux(new Dictionary<string, string>
        {
            ["/proc/meminfo"] = Meminfo,
            ["/proc/self/cgroup"] = "0::/\n",
            ["/sys/fs/cgroup/memory.max"] = (4 * Gb) + "\n",
            ["/sys/fs/cgroup/memory.current"] = (3 * Gb) + "\n",
            ["/sys/fs/cgroup/memory.stat"] = "inactive_file 0\n",
        });
        Assert.Equal(Gb, available);
        Assert.Contains("cgroup v2", source);
    }

    [Fact]
    public void AnAncestorsLimitHoldsAndTheLeastRoomIsTaken()
    {
        var (available, _) = Linux(new Dictionary<string, string>
        {
            ["/proc/meminfo"] = Meminfo,
            ["/proc/self/cgroup"] = "0::/a/b\n",
            ["/sys/fs/cgroup/a/b/memory.max"] = "max\n",
            ["/sys/fs/cgroup/a/b/memory.current"] = Gb + "\n",
            ["/sys/fs/cgroup/a/memory.max"] = (3 * Gb) + "\n",
            ["/sys/fs/cgroup/a/memory.current"] = Gb + "\n",
        });
        Assert.Equal(2 * Gb, available);
    }

    [Fact]
    public void ADockerServerOnCgroupV1IsHeldToItsLimitAndUnlimitedIsIgnored()
    {
        var files = new Dictionary<string, string>
        {
            ["/proc/meminfo"] = Meminfo,
            ["/proc/self/cgroup"] = "4:memory:/docker/abc\n",
            ["/sys/fs/cgroup/memory/memory.limit_in_bytes"] = (2 * Gb) + "\n",
            ["/sys/fs/cgroup/memory/memory.usage_in_bytes"] = Gb + "\n",
            ["/sys/fs/cgroup/memory/memory.stat"] = "cache 5\ntotal_inactive_file " + (Gb / 2) + "\n",
        };
        var (available, source) = Linux(files);
        Assert.Equal(2 * Gb - Gb / 2, available);
        Assert.Contains("cgroup v1", source);
        files["/sys/fs/cgroup/memory/memory.limit_in_bytes"] = "9223372036854771712\n";
        (available, source) = Linux(files);
        Assert.Equal(9876544L * 1024, available);
        Assert.Equal("Linux MemAvailable", source);
    }

    [Fact]
    public void ALimitAboveMemAvailableLeavesMemAvailable()
    {
        var (available, _) = Linux(new Dictionary<string, string>
        {
            ["/proc/meminfo"] = Meminfo,
            ["/proc/self/cgroup"] = "0::/\n",
            ["/sys/fs/cgroup/memory.max"] = (64 * Gb) + "\n",
            ["/sys/fs/cgroup/memory.current"] = Gb + "\n",
        });
        Assert.Equal(9876544L * 1024, available);
        Assert.Null(Linux(new Dictionary<string, string>()).available);
    }

    private static int[] VmStats(uint free, uint speculative, uint external, uint purgeable, uint inactive = 99999)
    {
        var words = new int[M.MacVmWords];
        words[M.MacFree] = (int)free;
        words[2] = (int)inactive;
        words[M.MacSpeculative] = (int)speculative;
        words[M.MacExternal] = (int)external;
        words[M.MacPurgeable] = (int)purgeable;
        return words;
    }

    [Fact]
    public void AMacHasItsFreeFileBackedAndPurgeablePagesInBytes()
    {
        // free_count includes the speculative pages, which external_page_count counts again: they are counted once. Inactive
        // anonymous pages are not counted.
        int[] words = VmStats(free: 1000, speculative: 100, external: 500, purgeable: 50);
        Assert.Equal((900L + 500 + 50) * 16384, M.MacAvailable(words, M.MacVmWords, 16384, null));
        Assert.Equal((900L + 500 + 50) * 4096, M.MacAvailable(words, M.MacVmWords, 4096, 64 * Gb));
        Assert.Equal(1L << 20, M.MacAvailable(words, M.MacVmWords, 16384, 1L << 20));
        Assert.Null(M.MacAvailable(words, M.MacExternal, 16384, null));
        Assert.Null(M.MacAvailable(words, M.MacVmWords, 0, null));
        // Counts are unsigned 32-bit: a 128 GB Mac's 4 KB pages pass 2^31.
        Assert.Equal(3_000_000_000L * 4096, M.MacAvailable(VmStats(3_000_000_000, 0, 0, 0), M.MacVmWords, 4096, null));
    }

    [Fact]
    public void AMacProcessHoldsItsPhysicalFootprint()
    {
        var words = new int[M.MacTaskWords];
        long footprint = 5L * Gb + 123;
        words[M.MacFootprint] = unchecked((int)(uint)footprint);
        words[M.MacFootprint + 1] = (int)(footprint >> 32);
        Assert.Equal(footprint, M.MacFootprintBytes(words, M.MacTaskWords));
        Assert.Null(M.MacFootprintBytes(words, M.MacFootprint + 1));
    }

    [Fact]
    public void TheGenerationsLineSaysWhereTheMachinesMemoryWasRead()
    {
        var machine = new GenerationMemory.IslandAdmission(M.Available);
        M.Available();
        Assert.Contains(" from " + M.Source, machine.Describe(2));
        Assert.DoesNotContain(" from ", new GenerationMemory.IslandAdmission(() => null).Describe(2));
    }
}
