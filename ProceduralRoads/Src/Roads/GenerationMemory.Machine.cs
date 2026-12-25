using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProceduralRoads;

internal static partial class GenerationMemory
{
    /// <summary>The machine's memory, read where the generation asks (<see cref="AvailableBytes"/>): the one reader on every
    /// platform the game and its dedicated server run on. Windows: available physical memory. Linux: MemAvailable, within the
    /// room the process's memory cgroup leaves (v2 or v1, its own and every ancestor's limit; a Docker server's limit). macOS:
    /// free, file-backed and purgeable pages (<see cref="MacAvailable"/>), the pages macOS hands out without compressing or
    /// swapping, as Linux's MemAvailable counts free and page cache. Anything unread is null (holds back nothing, as before).
    /// The text and numbers each platform gives are read by pure functions below (tested); the native calls are not testable
    /// off their platform.</summary>
    internal static class MachineMemory
    {
        /// <summary>Where the last read came from, for the generation's memory line ("unread" when nothing could be read).</summary>
        internal static string Source { get; private set; } = "unread";

        /// <summary>Available memory now, or null where it cannot be read; with <see cref="SimulatedMachineBytes"/> at most that
        /// less what this process holds.</summary>
        internal static long? Available()
        {
            long? read = Read();
            long machine = SimulatedMachineBytes;
            if (machine <= 0) return read;
            long? held = Held();
            if (held is not long h) return read;
            long left = Math.Max(0L, machine - h);
            return read is long r ? Math.Min(r, left) : left;
        }

        /// <summary>macOS has no /proc and reports Unix under Mono (Environment.OSVersion), so it is told by this file, which
        /// every macOS has (sw_vers reads it) and no Linux or Windows does; no native call is needed to tell.</summary>
        private const string MacMarker = "/System/Library/CoreServices/SystemVersion.plist";

        /// <summary>The room a low-memory Mac has for a second background island (<see cref="PairRoomNow"/>), by the game's
        /// physical footprint, which counts its compressed and swapped pages. None where it is not a Mac or is simulated
        /// (<see cref="SimulatedMachineBytes"/>); low where a reading failed.</summary>
        internal static PairRoom MacPair(long? free, bool starting)
        {
            if (SimulatedMachineBytes != 0 || !File.Exists(MacMarker)) return PairRoom.None;
            if (free == null) return PairRoom.Low;
            try { return Mac.Pair(free.Value, starting); }
            catch (Exception) { return PairRoom.Low; }
        }

        /// <summary>The room for a pair: none at critical pressure or with the footprint over the machine's memory less the
        /// reserve (and both shares to start one); low where the footprint is unread or only the pages free now are short.</summary>
        internal static PairRoom RoomForPair(long free, long total, long? held, long pressure, bool starting)
        {
            if (pressure is not (1 or 2)) return PairRoom.None;
            if (held is not > 0) return PairRoom.Low;
            if (total - held.Value < ReserveBytes + (starting ? 2 * IslandShareBytes : 0)) return PairRoom.None;
            return free >= ((starting ? 640L : 512L) << 20) ? PairRoom.Fits : PairRoom.Low;
        }

        private static long? Read()
        {
            (long? read, string source) = (null, "unread");
            try
            {
                if (Environment.OSVersion.Platform == PlatformID.Win32NT) (read, source) = (Win.Available(), "Windows available physical memory");
                else if (File.Exists("/proc/meminfo")) (read, source) = Linux(ReadText);
                else if (File.Exists(MacMarker)) (read, source) = (Mac.Available(), "macOS free + file-backed + purgeable pages");
            }
            catch (Exception) { read = null; }
            Source = read == null ? "unread" : source;
            return read;
        }

        /// <summary>This process's own memory, for <see cref="SimulatedMachineBytes"/>: Windows its private bytes (commit
        /// charge); Linux its resident anonymous memory and swap (RssAnon + VmSwap, else VmRSS); macOS its physical footprint
        /// (what Activity Monitor shows). Process.PrivateMemorySize64 is not used off Windows: Mono reports reserved address
        /// space there, not memory held.</summary>
        internal static long? Held()
        {
            try
            {
                if (Environment.OSVersion.Platform == PlatformID.Win32NT) return Win.Held();
                if (File.Exists("/proc/self/status")) return ProcessHeld(ReadText("/proc/self/status"));
                if (File.Exists(MacMarker)) return Mac.Held();
            }
            catch (Exception) { }
            return null;
        }

        private static string? ReadText(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path) : null; }
            catch (Exception) { return null; }
        }

        // ---- Pure readers (tested) ----

        /// <summary>The value of a "Key:   123 kB" line of /proc/meminfo or /proc/self/status, in bytes; null if absent.</summary>
        internal static long? KbField(string? text, string key)
        {
            if (text == null) return null;
            foreach (string line in text.Split('\n'))
            {
                if (!line.StartsWith(key, StringComparison.Ordinal) || line.Length <= key.Length || line[key.Length] != ':') continue;
                string[] parts = line.Substring(key.Length + 1).Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                return parts.Length >= 1 && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long kb) ? kb * 1024L : null;
            }
            return null;
        }

        /// <summary>A process's memory from /proc/self/status: RssAnon + VmSwap (older kernels: VmRSS + VmSwap).</summary>
        internal static long? ProcessHeld(string? status)
        {
            long? resident = KbField(status, "RssAnon") ?? KbField(status, "VmRSS");
            return resident is long r ? r + (KbField(status, "VmSwap") ?? 0L) : null;
        }

        /// <summary>Linux: MemAvailable, at most the room the process's memory cgroups leave (<see cref="CgroupRoom"/>);
        /// <paramref name="read"/> gives a file's text or null.</summary>
        internal static (long? available, string source) Linux(Func<string, string?> read)
        {
            long? available = KbField(read("/proc/meminfo"), "MemAvailable");
            (long? room, string? cgroup) = CgroupRoom(read);
            if (room is not long r) return (available, "Linux MemAvailable");
            return (available is long a ? Math.Min(a, r) : r, $"Linux MemAvailable within the {cgroup} memory limit");
        }

        private const string CgroupRoot = "/sys/fs/cgroup";

        /// <summary>The least room any memory cgroup of this process leaves (its own and each ancestor, cgroup v2 and v1), or
        /// null where none has a limit: limit less usage, page cache that is inactive counted as room (as MemAvailable counts
        /// it, and as Docker and the kubelet count a container's working set).</summary>
        internal static (long? room, string? which) CgroupRoom(Func<string, string?> read)
        {
            string? self = read("/proc/self/cgroup");
            if (self == null) return (null, null);
            long? least = null;
            string? which = null;
            if (CgroupPath(self, v2: true) is string v2)
                foreach (string dir in CgroupDirs(CgroupRoot, v2))
                    if (Room(read(dir + "/memory.max"), read(dir + "/memory.current"), read(dir + "/memory.stat"), "inactive_file") is long r &&
                        (least is not long l || r < l)) (least, which) = (r, "cgroup v2");
            if (CgroupPath(self, v2: false) is string v1)
                foreach (string dir in CgroupDirs(CgroupRoot + "/memory", v1))
                    if (Room(read(dir + "/memory.limit_in_bytes"), read(dir + "/memory.usage_in_bytes"), read(dir + "/memory.stat"), "total_inactive_file") is long r &&
                        (least is not long l || r < l)) (least, which) = (r, "cgroup v1");
            return (least, which);
        }

        /// <summary>The process's cgroup path from /proc/self/cgroup: v2 the "0::path" line, v1 the line whose controllers
        /// include memory.</summary>
        internal static string? CgroupPath(string self, bool v2)
        {
            foreach (string raw in self.Split('\n'))
            {
                string[] parts = raw.TrimEnd('\r').Split(new[] { ':' }, 3);
                if (parts.Length != 3) continue;
                if (v2 ? parts[0] == "0" && parts[1].Length == 0 : Array.IndexOf(parts[1].Split(','), "memory") >= 0) return parts[2];
            }
            return null;
        }

        /// <summary>The cgroup's directory under <paramref name="root"/> and each ancestor up to the root (a container sees its
        /// own cgroup mounted at the root).</summary>
        internal static IEnumerable<string> CgroupDirs(string root, string path)
        {
            string p = path.TrimEnd('/');
            while (p.Length > 0)
            {
                yield return root + p;
                int slash = p.LastIndexOf('/');
                p = slash <= 0 ? "" : p.Substring(0, slash);
            }
            yield return root;
        }

        /// <summary>A cgroup memory limit in bytes, or null for none: "max" (v2), v1's near-2^63 "unlimited", or unreadable.</summary>
        internal static long? CgroupLimit(string? text)
        {
            string? t = text?.Trim();
            if (t == null || t == "max") return null;
            return long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out long limit) && limit > 0 && limit < 1L << 62 ? limit : null;
        }

        /// <summary>A "key value" line of a cgroup memory.stat, or null.</summary>
        internal static long? StatField(string? stat, string key)
        {
            if (stat == null) return null;
            foreach (string line in stat.Split('\n'))
            {
                string[] parts = line.Trim().Split(' ');
                if (parts.Length == 2 && parts[0] == key && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long v)) return v;
            }
            return null;
        }

        /// <summary>Room a cgroup leaves: limit less (usage less inactive page cache), never below 0; null without a limit or
        /// usage.</summary>
        internal static long? Room(string? limitText, string? usageText, string? stat, string inactiveKey)
        {
            if (CgroupLimit(limitText) is not long limit) return null;
            if (!long.TryParse(usageText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long usage)) return null;
            long inactive = StatField(stat, inactiveKey) ?? 0L;
            return Math.Max(0L, limit - Math.Max(0L, usage - inactive));
        }

        /// <summary>The 32-bit words of host_statistics64(HOST_VM_INFO64) (struct vm_statistics64) this reader needs.</summary>
        internal const int MacFree = 0, MacPurgeable = 22, MacSpeculative = 23, MacExternal = 34, MacVmWords = 38;

        /// <summary>macOS available memory from vm_statistics64 words, in kernel pages of <paramref name="pageSize"/> (16 KB on
        /// Apple Silicon, 4 KB on Intel), at most <paramref name="total"/> (hw.memsize): free pages (free_count includes the
        /// speculative read-ahead pages, which are file-backed and counted again in external_page_count, so they are taken out
        /// once) + file-backed pages (the page cache, dropped without I/O when clean) + purgeable pages (dropped by their
        /// owners' consent). Inactive anonymous pages are not counted: they must be compressed or swapped first, as Linux's
        /// MemAvailable leaves out anonymous memory.</summary>
        internal static long? MacAvailable(int[] words, int count, long pageSize, long? total)
        {
            if (count <= MacExternal || words.Length <= MacExternal || pageSize <= 0) return null;
            long free = (uint)words[MacFree], speculative = (uint)words[MacSpeculative];
            long pages = Math.Max(0L, free - speculative) + (uint)words[MacExternal] + (uint)words[MacPurgeable];
            long bytes = pages * pageSize;
            return total is long t && t > 0 ? Math.Min(bytes, t) : bytes;
        }

        /// <summary>The word of task_info(TASK_VM_INFO) (struct task_vm_info) holding phys_footprint (a 64-bit value).</summary>
        internal const int MacFootprint = 36, MacTaskWords = 38;

        /// <summary>A process's physical footprint from task_vm_info words, or null when the kernel filled too few.</summary>
        internal static long? MacFootprintBytes(int[] words, int count) =>
            count >= MacFootprint + 2 && words.Length >= MacFootprint + 2
                ? (long)((ulong)(uint)words[MacFootprint] | (ulong)(uint)words[MacFootprint + 1] << 32)
                : null;

        // ---- Native calls: each platform's in its own class, reached only on that platform (P/Invoke resolves on first call). ----

        private static class Win
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            internal static long? Available()
            {
                var status = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
                return GlobalMemoryStatusEx(ref status) ? (long)status.AvailablePhysical : null;
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal static long? Held()
            {
                var counters = new ProcessCounters { Size = (uint)Marshal.SizeOf(typeof(ProcessCounters)) };
                return K32GetProcessMemoryInfo(GetCurrentProcess(), ref counters, counters.Size) ? (long)(ulong)counters.PrivateUsage : null;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct MemoryStatus
            {
                internal uint Length, MemoryLoad;
                internal ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct ProcessCounters
            {
                internal uint Size, PageFaultCount;
                internal UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage,
                    QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
            }

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

            [DllImport("kernel32.dll")]
            private static extern IntPtr GetCurrentProcess();

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool K32GetProcessMemoryInfo(IntPtr process, ref ProcessCounters counters, uint size);
        }

        private static class Mac
        {
            private const string LibSystem = "/usr/lib/libSystem.dylib";
            private const int HostVmInfo64 = 4, TaskVmInfo = 22, KernSuccess = 0;

            /// <summary>The host port, asked once (each mach_host_self adds a send right).</summary>
            private static uint s_host;

            internal static PairRoom Pair(long free, bool starting)
            {
                long total = 0, pressure = 0;
                var size = (UIntPtr)8;
                if (sysctlbyname("hw.memsize", ref total, ref size, IntPtr.Zero, UIntPtr.Zero) != 0) return PairRoom.Low;
                size = (UIntPtr)4;
                return sysctlbyname("kern.memorystatus_vm_pressure_level", ref pressure, ref size, IntPtr.Zero, UIntPtr.Zero) == 0
                    ? RoomForPair(free, total, Held(), pressure, starting) : PairRoom.Low;
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal static long? Available()
            {
                if (s_host == 0) s_host = mach_host_self();
                var words = new int[MacVmWords];
                uint count = MacVmWords;
                if (host_statistics64(s_host, HostVmInfo64, words, ref count) != KernSuccess) return null;
                // The kernel's page size, which the counts are in (host_page_size gives vm_kernel_page_size: 16 KB on Apple
                // Silicon even for a Rosetta process, whose hw.pagesize says 4 KB).
                if (host_page_size(s_host, out UIntPtr page) != KernSuccess) return null;
                long total = 0;
                var size = (UIntPtr)8;
                long? memsize = sysctlbyname("hw.memsize", ref total, ref size, IntPtr.Zero, UIntPtr.Zero) == 0 ? total : null;
                return MacAvailable(words, (int)count, (long)(ulong)page, memsize);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal static long? Held()
            {
                var words = new int[MacTaskWords];
                uint count = MacTaskWords;
                return task_info(mach_task_self(), TaskVmInfo, words, ref count) == KernSuccess ? MacFootprintBytes(words, (int)count) : null;
            }

            [DllImport(LibSystem)]
            private static extern uint mach_host_self();

            [DllImport(LibSystem)]
            private static extern uint mach_task_self();

            [DllImport(LibSystem)]
            private static extern int host_statistics64(uint host, int flavor, [Out] int[] info, ref uint count);

            [DllImport(LibSystem)]
            private static extern int host_page_size(uint host, out UIntPtr size);

            [DllImport(LibSystem)]
            private static extern int task_info(uint task, int flavor, [Out] int[] info, ref uint count);

            [DllImport(LibSystem)]
            private static extern int sysctlbyname(string name, ref long value, ref UIntPtr size, IntPtr newValue, UIntPtr newSize);
        }
    }
}
