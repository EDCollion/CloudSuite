using Cosmoteer.Ships.Networks;
using Cosmoteer.Ships.Networks.Queries;
using Cosmoteer.Ships.Parts.Resources;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Cosmoteer.Ships.Parts;
using Cosmoteer.Ships.Statuses;
using Cosmoteer.Source.Ships.Parts.Regions;
using Halfling.Geometry;
using Halfling.Pooling;
using HarmonyLib;
using R=Cosmoteer.Ships.Statuses.StatusValueRegulator;
namespace CloudHeat;

internal static class Exchange
{
    delegate StatusValueModificationInput Input(R r,out float source,out float target);
    delegate void Consume(in StatusValueModificationResult change,ref StatusValueModificationInput data,ref float total);
    static Input input=null!;
    static Consume consume=null!;
    static Func<R,TempList<IntVector2>> area=null!;
    static Action<R,float,float,float> store=null!;
    static readonly ConditionalWeakTable<R,Cache> cache=new();
    sealed class Stamp { public int Tick=int.MinValue; }
    static readonly ConditionalWeakTable<ISubnetworkResourceSinkQueryResult,Stamp> seen=new();
    static AccessTools.FieldRef<PartNetworkResourceInput,ISubnetworkResourceSinkQueryResult> query=null!;
    static long skipped,positive,repeated,valueTicks,zeroTicks;
    static int traceError;
    internal static bool Skip(float total,bool networkOnly)=>networkOnly && total==0f;
    static void Trace(PartNetworkResourceInput target){
        if(traceError!=0)return;
        try{
            var q=query(target);
            if(q==null||target.Sim is not {} sim)return;
            var stamp=seen.GetValue(q,static _=>new());
            int tick=sim.Tick;
            if(Interlocked.Exchange(ref stamp.Tick,tick)==tick)Interlocked.Increment(ref repeated);
            Interlocked.Increment(ref positive);
        }catch(Exception e){if(Interlocked.Exchange(ref traceError,1)==0)Entry.Log("Write tracing disabled "+e.Message);}
    }
    internal static void Install()
    {
        query=AccessTools.FieldRefAccess<PartNetworkResourceInput,ISubnetworkResourceSinkQueryResult>("_subnetworkSinks");
        input=AccessTools.DeclaredMethod(typeof(R),"GetInputData").CreateDelegate<Input>();
        consume=AccessTools.DeclaredMethod(typeof(R),"HandleModificationResult").CreateDelegate<Consume>();
        area=AccessTools.DeclaredMethod(typeof(R),"GetAffectedCells").CreateDelegate<Func<R,TempList<IntVector2>>>();
        store=AccessTools.DeclaredMethod(typeof(R),"UpdateStorages").CreateDelegate<Action<R,float,float,float>>();
        new Harmony("cloudsuite.cloudheat.exchange").Patch(AccessTools.DeclaredMethod(typeof(R),"DoCellBehaviour"),
            prefix:new HarmonyMethod(typeof(Exchange),nameof(Before)));
        Entry.Log("Exchange cache active");
    }
    sealed class Cache
    {
        public Cache() {}
        internal IntVector2[]? Cells;
        internal IntRect Rect;
        internal Vector2 Center;
        internal bool Disabled;
        internal bool Match(IntRect rect,Vector2 center) => Cells!=null && Rect.Equals(rect) && Center.Equals(center);
    }
    static long calls,builds,visited,changed,idle,ticks,writeTicks,buildTicks;
    static bool Before(R __instance,TileStatusHandler __0,IResourceStorage? ____sourceStorage,IResourceStorage? ____targetStorage)
    {
        var r=__instance;
        if(r.Part is not { } p || r.Rules.Region is not PartRelativeEdgeDistance edge || edge.Distance!=5f ||
           r.Rules.Falloff!=0f || !string.Equals(p.Rules.ID.ToString(),"cosmoteer.heat_exchanger",StringComparison.OrdinalIgnoreCase) ||
           !string.Equals(r.Rules.ID.ToString(),"HeatExchanger",StringComparison.OrdinalIgnoreCase))return true;
        long start=Stopwatch.GetTimestamp();
        var data=cache.GetOrCreateValue(r);
        if(data.Disabled)return true;
        try {
            var rect=p.GetRect(edge.RectType);
            var center=p.LocalCenter;
            if(!data.Match(rect,center)){
                using var original=area(r);
                data.Cells=original.ToArray();
                data.Rect=rect;data.Center=center;
                Interlocked.Increment(ref builds);
                Interlocked.Add(ref buildTicks,Stopwatch.GetTimestamp()-start);
            }
        }catch(Exception ex){
            data.Disabled=true;
            Entry.Log("Exchange vanilla fallback: "+ex.Message);
            return true;
        }
        // No fallback once the original handler has modified any tile.
        var state=input(r,out var from,out var to);
        float total=0,delta=state.ValueDelta;
        int n=0,m=0;
        foreach(var tile in data.Cells!){
            n++;
            state.ValueDelta=delta;
            var result=__0.ApplyValueModification(tile,in state);
            if(result.ValueChange!=0f){
                m++;
            }
            consume(in result,ref state,ref total);
            if(state.MaxConsumed<=0f)break;
        }
        long writing=Stopwatch.GetTimestamp();
        var target=____targetStorage as PartNetworkResourceInput;
        bool skip=Skip(total,target!=null && ____sourceStorage==null);
        if(!skip)store(r,total,from,to);
        long stored=Stopwatch.GetTimestamp();
        r.Value=total;
        long end=Stopwatch.GetTimestamp();
        if(skip)Interlocked.Increment(ref skipped);
        else if(total>0 && target!=null)Trace(target);
        Interlocked.Add(ref valueTicks,end-stored);
        if(total==0)Interlocked.Add(ref zeroTicks,end-writing);
        Interlocked.Add(ref writeTicks,stored-writing);
        Interlocked.Add(ref ticks,end-start);
        Interlocked.Add(ref visited,n); Interlocked.Add(ref changed,m);
        if(total==0)Interlocked.Increment(ref idle);
        long k=Interlocked.Increment(ref calls);
        if(k==1 || k==1000 || k%10000==0)
            Entry.Log(FormattableString.Invariant($"Exchange calls={k} builds={builds} cells={visited} changed={changed} idle={idle} total_ms={Ms(ticks):F3} rebuild_ms={Ms(buildTicks):F3} store_ms={Ms(writeTicks):F3} value_ms={Ms(valueTicks):F3} idle_tail_ms={Ms(zeroTicks):F3} zero_skipped={skipped} positive_calls={positive} same_tick_extra={repeated}"));
        return false;
    }
    static double Ms(long v)=>v*1000.0/Stopwatch.Frequency;
}
