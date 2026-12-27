using System.Linq.Expressions;
using Cosmoteer.Ships.Parts.Resources;
using Cosmoteer.Ships.Parts.Logic;
using Cosmoteer.Ships.Parts.Effects;
using Halfling.Timing;
using HarmonyLib;
using R=Cosmoteer.Ships.Parts.Resources.ResourceConverter;
using O=Cosmoteer.Ships.Networks.PartNetworkResourceOutput;
using Q=Cosmoteer.Ships.Networks.Queries.ISubnetworkResourceSourceQueryResult;
namespace CloudHeat;

internal static class Cooling
{
    static volatile bool active;
    static Action<object,R> enqueue=null!;
    static Action<R,bool> toggle=null!;
    static AccessTools.FieldRef<O,Q> source=null!;
    static AccessTools.FieldRef<R,ComponentValueProvider> last=null!;
    static long rounds,pulls,requests,peak,shifts;
    [ThreadStatic] static Work? work;
    [ThreadStatic] static int depth;
    internal static void Install()
    {
        var manager=AccessTools.Inner(typeof(R),"ResourceConverterManager");
        var m=Expression.Parameter(typeof(object));
        var r=Expression.Parameter(typeof(R));
        enqueue=Expression.Lambda<Action<object,R>>(Expression.Call(Expression.Convert(m,manager),
            AccessTools.DeclaredMethod(manager,"EnqueueConversion"),r),m,r).Compile();
        toggle=AccessTools.PropertySetter(typeof(R),"IsToggleOn").CreateDelegate<Action<R,bool>>();
        source=AccessTools.FieldRefAccess<O,Q>("_subnetworkSources");
        last=AccessTools.FieldRefAccess<R,ComponentValueProvider>("_lastConversionValue");
        var h=new Harmony("cloudsuite.cloudheat.network");
        h.Patch(AccessTools.DeclaredMethod(manager,"FixedUpdate"),
                prefix:new HarmonyMethod(typeof(Cooling),nameof(Begin)),
                postfix:new HarmonyMethod(typeof(Cooling),nameof(Finish)),
                finalizer:new HarmonyMethod(typeof(Cooling),nameof(End)));
        h.Patch(AccessTools.DeclaredMethod(typeof(R),"OnConversionTick"),
                prefix:new HarmonyMethod(typeof(Cooling),nameof(Tick)));
        if(CloudSuite.Bootstrap.Steam)h.Patch(AccessTools.DeclaredMethod(typeof(PartContinuousEffects),"RefreshEffects"),
                prefix:new HarmonyMethod(typeof(Cooling),nameof(Steam)));
        active=true;
        Entry.Log("Network cooling active, period=0.5s; rays enabled");
    }
    static bool Radiator(string? part,string? component,string target) =>
        string.Equals(part,"cosmoteer.radiator",StringComparison.OrdinalIgnoreCase) &&
        string.Equals(component,target,StringComparison.OrdinalIgnoreCase);
    internal static double Align(double due) => Math.Ceiling(due*2)*0.5;
    internal static int Share(long cumulative,int budget,long total) =>
        total==0 ? 0 : (int)(((Int128)cumulative*budget+total/2)/total);
    static void Begin(){depth++;}
    static void End(){if(--depth==0)work?.Clear();}
    static bool Tick(R __instance,object __0,IResourceStorage[] ____fromStorages,
        ref Time ____convertTime,ref Time ____lastInterval)
    {
        if(!active || depth!=1 || ____fromStorages.Length!=1 || ____fromStorages[0] is not O o ||
           !Radiator(o.Part?.Rules.ID.ToString(),o.Rules.ID.ToString(),"NetworkHeatOutput") ||
           !string.Equals(__instance.Rules.ID.ToString(),"HeatDissipationConverter",StringComparison.OrdinalIgnoreCase) ||
           o.Rules.Mode!=MultiResourceStorageMode.DistributeProportionallyByAvailable ||
           __instance.Rules.To.Count!=0 || !__instance.IsOperational) return true;
        Time interval=__instance.Rules.Interval.GetValue(o.Part!,1f);
        double due=____convertTime.Seconds;
        if(interval.Seconds!=0.5 || !double.IsFinite(due) || due<0) return true;
        double boundary=Align(due);
        if(__instance.Sim is not { } sim)return true;
        if(boundary>sim.LogicalTime.Seconds)
        {
            ____convertTime=boundary;
            Interlocked.Increment(ref shifts);
        }
        else
        {
            var q=source(o);
            if(q==null)return true;
            int cap=__instance.Rules.From[0].Quantity.GetValue(o.Part!,1f);
            if(cap<0)return true;
            (work??=new Work()).Add(new Item(__instance,o,cap),q,boundary);
            ____convertTime=boundary+0.5;
        }
        ____lastInterval=interval;
        enqueue(__0,__instance);
        return false;
    }
    readonly record struct Item(R Converter,O Output,int Cap);
    sealed class Group
    {
        public Q? Query;
        public double Due;
        public List<Item> Items=new();
        public long Total;
    }
    sealed class Work
    {
        public List<Group> Groups=new();
        public int Used;
        public void Add(Item item,Q q,double due)
        {
            int i=0;
            while(i<Used && !(ReferenceEquals(Groups[i].Query,q) && Groups[i].Due==due))i++;
            if(i==Used){
                if(i==Groups.Count)Groups.Add(new Group());
                Groups[i].Query=q; Groups[i].Due=due; Used++;
            }
            Groups[i].Items.Add(item); Groups[i].Total+=item.Cap;
        }
        public void Clear(){
            for(int i=0;i<Used;i++){
                var g=Groups[i];g.Items.Clear();g.Query=null;g.Total=0;
            }
            Used=0;
        }
    }
    static void Finish()
    {
        if(depth!=1 || work==null)return;
        for(int i=0;i<work.Used;i++) Settle(work.Groups[i]);
    }
    static void Settle(Group g)
    {
        var q=g.Query!;
        int before=q.AvailableResources;
        int amount=(int)Math.Min(g.Total,Math.Max(0,before));
        int delivered=0;
        if(amount>0){
            g.Items[0].Output.AddResources(-amount);
            Interlocked.Increment(ref pulls);
            delivered=Math.Clamp(before-q.AvailableResources,0,amount);
            if(delivered!=amount)Entry.Log($"Short pull requested={amount} actual={delivered}");
        }
        long sum=0;
        int used=0;
        bool running=q.AvailableResources>0;
        foreach(var item in g.Items){
            sum+=item.Cap;
            int cumulative=Share(sum,delivered,g.Total);
            last(item.Converter).Value=cumulative-used;
            used=cumulative;
            toggle(item.Converter,running && item.Converter.IsOperational);
        }
        int n=g.Items.Count;
        if(CloudSuite.Bootstrap.Diagnostics)Telemetry.Record(q,g.Items[0].Output,n,before,g.Total,delivered);
        long a=Interlocked.Add(ref requests,n), b=Interlocked.Increment(ref rounds);
        bool record=false;
        long prev=Interlocked.Read(ref peak);
        while(n>prev){
            if(Interlocked.CompareExchange(ref peak,n,prev)==prev){record=true;break;}
            prev=Interlocked.Read(ref peak);
        }
        if(record || b%500==0 || b==20)
            Entry.Log($"Radiators={a} groups={b} pulls={pulls} peak={peak} shifted={shifts} last={n} removed={delivered} assigned={used}");
    }
    static long steam;
    static bool Steam(PartContinuousEffects __instance)
    {
        if(!active || !Radiator(__instance.Part?.Rules.ID.ToString(),__instance.Rules.ID.ToString(),"SteamEffects"))return true;
        if(Interlocked.Increment(ref steam)==1) Entry.Log("SteamEffects suppressed");
        return false;
    }
}
