using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;

namespace ProceduralRoads;

/// <summary>A detached observation. Slot is logical, never an OS thread identity.</summary>
public sealed class RoadIslandProgress
{
    public int Slot { get; }
    public int Island { get; }
    public long Assignment { get; }
    public bool Active { get; }
    public string Stage { get; }
    public int Processed { get; }
    public int Destinations { get; }
    public int Reached { get; }
    public double Kilometres { get; }
    public int PricesCompleted { get; }
    public int PricesTotal { get; }
    public long SearchSteps { get; }
    public int ActiveSearches { get; }
    /// <summary>Seconds since this island was claimed (not since the stage began).</summary>
    public double IslandSeconds { get; }
    /// <summary>Settled locations the network did not reach: no road was built to them.</summary>
    public int Unreached { get; }
    public int Bridges { get; }
    public int Staircases { get; }
    /// <summary>Prefab name of the location being connected, and its distance from the road it starts from; null before the first.</summary>
    public string? Destination { get; }
    public double DestinationMetres { get; }
    /// <summary>An island left for later, built in the background beside or after a staged first load's starting area
    /// (StagedIslands.Activity), not one of the run's own: its slot is numbered after every one of the run's.</summary>
    public bool Background { get; }
    internal RoadIslandProgress(int slot, int island, long assignment, bool active, string stage,
        int processed, int destinations, int reached, double metres, int pricesCompleted, int pricesTotal,
        long searchSteps, int activeSearches, double seconds,
        int unreached = 0, int bridges = 0, int staircases = 0, string? destination = null, double destinationMetres = 0, bool background = false)
    { Background=background; Slot=slot; Island=island; Assignment=assignment; Active=active; Stage=stage; Processed=processed;
      Destinations=destinations; Reached=reached; Kilometres=metres/1000; PricesCompleted=pricesCompleted;
      PricesTotal=pricesTotal; SearchSteps=searchSteps; ActiveSearches=activeSearches; IslandSeconds=seconds;
      Unreached=unreached; Bridges=bridges; Staircases=staircases; Destination=destination; DestinationMetres=destinationMetres; }
}

/// <summary>Fixed storage belonging to one generation. No event queue or per-node synchronization.</summary>
internal sealed class RoadIslandActivity
{
#if ROADS_TESTS
    internal static Func<long>? ClockForTests;
    private static long Now=>ClockForTests?.Invoke() ?? Stopwatch.GetTimestamp();
#else
    private static long Now=>Stopwatch.GetTimestamp();
#endif
    internal sealed class Token
    {
        private readonly RoadIslandActivity owner;
        internal readonly int Slot, Island;
        internal readonly long Epoch;
        private long nextReachSample;
        internal Token(RoadIslandActivity owner, int slot, int island, long epoch)
        { this.owner=owner; Slot=slot; Island=island; Epoch=epoch; }
        /// <summary>The location being connected belongs to the connecting stage only; any other stage forgets it.</summary>
        internal void Stage(string stage) => owner.Update(this, s => { s.Stage=stage; if (stage!="Connecting") s.Destination=null; });
        internal void Pricing(int total) => owner.Update(this, s => { s.Stage="Pricing"; s.Destination=null; s.PricesTotal=total; s.PricesCompleted=0; });
        internal void Priced() => owner.Update(this, s => s.PricesCompleted++);
        /// <summary>A location is done: built to, joined, or given up on. <paramref name="served"/> is false when the network does not reach it.</summary>
        internal void Settled(int index, bool served = true) => owner.Update(this, s =>
        {
            if (index<0 || index>=s.Settled.Length || s.Settled[index]) return;
            s.Settled[index]=true;
            if (!served) s.Unreached++;
        });
        /// <summary>The location the serial planner is connecting now, and how far it is from the road it starts from.</summary>
        internal void Connecting(string name, float metres) => owner.Update(this, s =>
        {
            s.Destination=name; s.DestinationMetres=metres;
        });
        // Called only by this island's serial planner, outside the snapshot lock.
        internal bool ReachSampleDue()
        {
            long now=Now;
            if(now<nextReachSample) return false;
            nextReachSample=now+Stopwatch.Frequency/2;
            return true;
        }
        internal void Reached(int count) => owner.Update(this, s => s.Reached=count);
        /// <summary>A measurement of which locations the network serves now, by index. Only the island's chosen locations
        /// (the slots <see cref="RoadIslandActivity.Claim"/> made) are counted, so reached never exceeds the total shown: replacement
        /// destinations, appended after them, are not in the panel's totals. Reached counts the chosen ones served; unreached the
        /// settled ones it does not serve, so a location a later road passes leaves "unreached".</summary>
        internal void Measured(bool[] served) => owner.Update(this, s => Measure(s, served));
        private static void Measure(Slot s, bool[] served)
        {
            int reached=0, unreached=0;
            for (int i=0;i<served.Length && i<s.Settled.Length;i++)
            {
                if (served[i]) reached++;
                else if (s.Settled[i]) unreached++;
            }
            s.Reached=reached; s.Unreached=unreached;
        }
        /// <summary>The island is built on from a checkpoint (IslandRoute): the row holds what that checkpoint does, whatever a row of the
        /// island said before, and counts on from there. <paramref name="settled"/> and <paramref name="served"/> by index, as
        /// <see cref="Settled"/> and <see cref="Measured"/> take them.</summary>
        internal void BuildsOn(bool[] settled, bool[] served, double metres, int bridges, int staircases) => owner.Update(this, s =>
        {
            Array.Copy(settled, s.Settled, Math.Min(settled.Length, s.Settled.Length));
            Measure(s, served);
            s.Metres=metres; s.Bridges=bridges; s.Staircases=staircases;
        });
        internal void Committed(float metres) => owner.Update(this, s => s.Metres+=metres);
        internal void BuiltStaircases(int count) { if (count>0) owner.Update(this, s => s.Staircases+=count); }
        internal void BuiltBridges(int count) { if (count>0) owner.Update(this, s => s.Bridges+=count); }
        internal void Search(int steps, int activeDelta) => owner.Search(this,steps,activeDelta);
        internal void Finish() => owner.Release(this);
    }
    private sealed class Slot
    {
        internal long Epoch;
        internal int Island, Reached, PricesCompleted, PricesTotal, ActiveSearches, Unreached, Bridges, Staircases;
        internal bool Active;
        internal bool[] Settled=Array.Empty<bool>();
        internal string Stage="Waiting";
        internal long Claimed, Ended, SearchSteps;
        internal double Metres, DestinationMetres;
        internal string? Destination;
    }
    private readonly object gate = new();
    private readonly Slot[] slots;
    private readonly int slotBase;
    private readonly bool background;
    private bool closed;
    /// <summary>Slots for as many islands built at once as <paramref name="workers"/> and <paramref name="islands"/> allow; a staged
    /// queue's islands (<paramref name="background"/>) numbered from <paramref name="slotBase"/>, after the run's.</summary>
    internal RoadIslandActivity(int workers, int islands, int slotBase = 0, bool background = false)
    { this.slotBase=slotBase; this.background=background; slots=new Slot[Math.Min(Math.Max(0,workers),Math.Max(0,islands))]; for(int i=0;i<slots.Length;i++) slots[i]=new Slot(); }
    /// <summary><see cref="Claim"/>, or null where the activity is closed or every slot is taken (a staged queue's rows: an island
    /// built with no row rather than not built).</summary>
    internal Token? TryClaim(int island, int destinations)
    {
        try { return Claim(island, destinations); }
        catch (InvalidOperationException) { return null; }
    }
    internal Token Claim(int island, int destinations)
    {
        lock(gate)
        {
            if(closed) throw new InvalidOperationException("Generation activity is closed.");
            // The island's own slot when it is built again, else one never used, so a finished island keeps its row while there is room.
            int free=Array.FindIndex(slots,s => !s.Active && s.Epoch>0 && s.Island==island);
            if(free<0) free=Array.FindIndex(slots,s => s.Epoch==0);
            if(free<0) free=Array.FindIndex(slots,s => !s.Active);
            if(free<0) throw new InvalidOperationException("No generation slot available.");
            long epoch=slots[free].Epoch+1;
            slots[free]=new Slot { Active=true, Island=island, Epoch=epoch, Settled=new bool[destinations], Stage="Preparing", Claimed=Now };
            return new Token(this,free,island,epoch);
        }
    }
    private void Update(Token token, Action<Slot> update)
    { lock(gate) { var s=slots[token.Slot]; if(!closed && s.Active && s.Epoch==token.Epoch && s.Island==token.Island) update(s); } }
    /// <summary>A search's counters, without the gate: every search worker of an island (its pricing workers too) adds to its
    /// slot, and under the gate they queued on each other and on the snapshot every 256 steps. A slot the token no longer
    /// holds (claimed again, released, closed) is left alone, as under the gate; a count that races a release lands on a
    /// slot no snapshot reads as active.</summary>
    private void Search(Token token,int steps,int activeDelta)
    {
        var s=System.Threading.Volatile.Read(ref slots[token.Slot]);
        if(System.Threading.Volatile.Read(ref closed) || !s.Active || s.Epoch!=token.Epoch || s.Island!=token.Island) return;
        if(steps!=0) System.Threading.Interlocked.Add(ref s.SearchSteps,steps);
        if(activeDelta!=0) System.Threading.Interlocked.Add(ref s.ActiveSearches,activeDelta);
    }
    private void Release(Token token)
    { Update(token,s=> { s.Stage="Finished"; s.Ended=Now; s.Active=false; }); }
    internal void Close() { lock(gate) closed=true; }
    internal ReadOnlyCollection<RoadIslandProgress> Snapshot()
    {
        lock(gate)
        {
            var result=new RoadIslandProgress[slots.Length];
            for(int i=0;i<slots.Length;i++)
            {
                var s=slots[i]; int processed=0; foreach(bool done in s.Settled) if(done) processed++;
                result[i]=new RoadIslandProgress(slotBase+i,s.Island,s.Epoch,s.Active,s.Stage,processed,s.Settled.Length,s.Reached,
                    s.Metres,s.PricesCompleted,s.PricesTotal,System.Threading.Interlocked.Read(ref s.SearchSteps),System.Threading.Volatile.Read(ref s.ActiveSearches),
                    s.Claimed==0?0:((s.Ended!=0?s.Ended:Now)-s.Claimed)/(double)Stopwatch.Frequency,
                    s.Unreached,s.Bridges,s.Staircases,s.Destination,s.DestinationMetres,background);
            }
            return Array.AsReadOnly(result);
        }
    }
}

/// <summary>One search's local batch; only every 256 iterations touches shared counters.</summary>
internal sealed class RoadSearchActivity : IDisposable
{
    private readonly RoadIslandActivity.Token? token;
    private int pending;
    internal RoadSearchActivity(RoadIslandActivity.Token? token) { this.token=token; token?.Search(0,1); }
    internal void Step() { if(token!=null && ++pending==256) { token.Search(pending,0); pending=0; } }
    public void Dispose() { token?.Search(pending,-1); }
}

internal sealed class RoadFittingActivity : IDisposable
{
    private readonly RoadIslandActivity.Token? token;
    internal RoadFittingActivity(RoadIslandActivity.Token? token) { this.token=token; token?.Stage("Fitting"); }
    public void Dispose() => token?.Stage("Connecting");
}
