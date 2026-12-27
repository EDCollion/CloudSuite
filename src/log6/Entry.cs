using System.Diagnostics;
using System.Collections.Concurrent;
using Cosmoteer.Data;
using Cosmoteer.Resources;
using Cosmoteer.Game.Multiplayer;
using System.Runtime.CompilerServices;
using Cosmoteer.Crew;
using Cosmoteer.Ships.Construction;
using Cosmoteer.Ships.Crew.Jobs;
using Cosmoteer.Ships.Resources;
using Cosmoteer.Ships.Parts.Resources;
using Cosmoteer.Simulation;
using HarmonyLib;
using Sink=Cosmoteer.Ships.Resources.ResourceManager.SinkInfo;
namespace CloudLogistics;

public static partial class Entry
{
    static readonly string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CloudLogistics.log");
    static readonly object io=new();
    static void Log(string s){try{lock(io){if(File.Exists(path)&&new FileInfo(path).Length>8*1024*1024)File.Move(path,path+".previous",true);File.AppendAllText(path,$"{DateTime.Now:s} {s}\n");}}catch(Exception){}}
    static int started;
    [ThreadStatic] static int dispatchDepth;
    static void Enter(){dispatchDepth++;}
    static void Exit(){dispatchDepth--;}
    static volatile bool active;
    static Timer? reporter;
    static long work,stable,empty,material,assign,queues,peak;
    static readonly ConditionalWeakTable<SimRoot,Gate> gates=new();

    static readonly ConditionalWeakTable<Job,Stamp> tasks=new();
    sealed class Gate { public Gate(){} public int Seen=int.MinValue; }
    sealed class Stamp { public Stamp(){} public double Last=double.NegativeInfinity; public int Size; public bool Failed; }
    internal static void InstallModule(){
        if(Interlocked.Exchange(ref started,1)!=0)return;
        var h=new Harmony("cloudsuite.cloudlogistics");
        try{
            if(typeof(Job).Module.ModuleVersionId!=Guid.Parse("fd7c0bba-64d3-40b4-a571-bf8b34eb4277")){Log("Unsupported build");return;}
            Manual=AccessTools.FieldRefAccess<Sink,System.Collections.IDictionary>("_manualJobsBySource");
            h.Patch(AccessTools.DeclaredMethod(typeof(ConstructionManager),"FixedUpdate"),prefix:new HarmonyMethod(typeof(Entry),nameof(Observe)));
            h.Patch(AccessTools.DeclaredMethod(typeof(ResourceManager),"SearchForSources",new[]{typeof(Sink)}),prefix:new HarmonyMethod(typeof(Entry),nameof(Search)),postfix:new HarmonyMethod(typeof(Entry),nameof(Searched)));
            h.Patch(AccessTools.DeclaredMethod(typeof(ResourceManager),"SearchForSources",new[]{typeof(Halfling.Timing.FixedUpdater)}),prefix:new HarmonyMethod(typeof(Entry),nameof(PriorityQueue)));
            foreach(string name in new[]{"AddSupplierTarget","RemoveSupplierTarget"})
                h.Patch(AccessTools.DeclaredMethod(typeof(BaseResourceConsumer),name),postfix:new HarmonyMethod(typeof(Entry),nameof(Rebind)));
            foreach(string name in new[]{"RegisterSource","UnregisterSource"})
                h.Patch(AccessTools.DeclaredMethod(typeof(ResourceManager),name),postfix:new HarmonyMethod(typeof(Entry),nameof(SourceChanged)));
            h.Patch(AccessTools.DeclaredMethod(typeof(JobManager),"AsyncGetCrewForNextJob"),
                prefix:new HarmonyMethod(typeof(Entry),nameof(Enter)),finalizer:new HarmonyMethod(typeof(Entry),nameof(Exit)));
            h.Patch(AccessTools.DeclaredMethod(typeof(JobManager),"GetCrewForJob",new[]{typeof(Job),typeof(List<CrewSoul>),typeof(HashSet<CrewSoul>),typeof(int),typeof(int)}),
                prefix:new HarmonyMethod(typeof(Entry),nameof(Crew)){priority=Priority.High,before=new[]{"cloudsuite.cloudcrew"}},
                postfix:new HarmonyMethod(typeof(Entry),nameof(After)));
            reporter=new Timer(Report,null,30000,30000);
            active=true;Log("CloudLogistics 0.6.0 active; mixed warehouse cache; construction crew only; report=30s");
        }catch(Exception e){Stop(e);}
    }
    static void Stop(Exception e){active=false;Log("Disabled; vanilla fallback "+e);}
    static void Observe(ConstructionManager __instance){
        if(!active)return;
        try{
            int n=__instance.QueuedPartConstructions.Count+__instance.QueuedDoorConstructions.Count;
            if(n==0 || __instance.Sim is not {} sim || !__instance.Ship.IsLocalPlayerShip)return;
            Volatile.Write(ref gates.GetOrCreateValue(sim).Seen,sim.Tick);
            Interlocked.Increment(ref queues);
            if(n>peak)Interlocked.Exchange(ref peak,n);
        }catch(Exception e){Stop(e);}
    }
    internal static bool Window(int now,int seen)=>unchecked((uint)(now-seen))<=1;
    static bool Building(SimRoot sim)=>gates.TryGetValue(sim,out var gate)&&Window(sim.Tick,Volatile.Read(ref gate.Seen));
    internal static bool Recent(double now,double last,double limit)=>now>=last && now-last<limit;
    static AccessTools.FieldRef<Sink,System.Collections.IDictionary> Manual=null!;
    static int bindings;
    static void Rebind()=>Interlocked.Increment(ref bindings);
    sealed class Generation { public readonly Supply Supply=new(); public int Value; }
    static readonly ConditionalWeakTable<ResourceManager,Generation> generations=new();
    static void SourceChanged(ResourceManager __instance){
        try{if(active)Interlocked.Increment(ref generations.GetValue(__instance,static _=>new()).Value);}catch(Exception e){Stop(e);}
    }
    static void PriorityQueue(ResourceManager __instance,List<ResourceManager.SourceInfo> ____sources,List<Sink> ____prioritySearchQueue){
        if(!active)return;
        try{
            if(__instance.Sim is not {} sim)return;
            foreach(var x in ____prioritySearchQueue){var c=mem.GetValue(x,static y=>new(y));c.Valid=false;c.Priority=true;}
            if(generations.TryGetValue(__instance,out var gen)&&gen.Supply.Needed){
                long t=Stopwatch.GetTimestamp();
                gen.Supply.Scan(__instance,____sources,sim.Tick,gen.Value);
                Interlocked.Add(ref scanTime,Stopwatch.GetTimestamp()-t);
            }
        }
        catch(Exception e){Stop(e);}
    }
    sealed class Meter {
        public long Direct,Shared,Deep,Absent,Calls,Skipped,EmptySkip,Zero,Covered,Cold,Ok,Miss,Elapsed,Wild;
    }
    static readonly ConcurrentDictionary<string,Meter> meters=new();
    sealed class Cache(Sink x){
        public readonly string Id=x.Sink.Part?.Rules.ID.ToString()??"no_part";
        public bool Priority;
        public readonly Meter M=meters.GetOrAdd(x.Sink.Ship?.IsLocalPlayerShip==false?"NPC|All|"+x.Sink.GetType().Name:"Player|"+(x.Sink.Ship?.Metadata.PlainShipName??"?").Replace(",","_").Replace("\n"," ").Replace("\r"," ")+"|"+(x.Sink.Part?.Rules.ID.ToString()??"no_part")+"|"+x.Sink.GetType().FullName,static _=>new());
        public Ledger? Pending;
        public Family Key;
        public bool Valid;
        public ResourceManager? Manager;
        public double Last;
        public int Count,Failures;
        public ID<ResourceRules> Result;
        public Snapshot State;
    }
    readonly record struct Snapshot(ID<ResourceRules> Kind,ID<ResourceRules> Want,int Free,int Req,int EnRoute,int Threshold,int Rank,int Binding,int Sources);
    static readonly ConditionalWeakTable<Sink,Cache> mem=new();
    readonly record struct Probe(Cache? C,long Start,bool Track);
    internal static double Interval(string id,bool construction,bool storage,bool power){
        if(construction)return .5;
        if(!id.StartsWith("cosmoteer.",StringComparison.Ordinal))return 0;
        var name=id.AsSpan("cosmoteer.".Length);
        if(storage && name.StartsWith("storage_"))return 1;
        if(name.StartsWith("factory_"))return power ? .1 : .5;
        if(name.StartsWith("thruster_")||name.StartsWith("mrt_")||name.SequenceEqual("engine_room"))return .15;
        if(name.StartsWith("shield_gen_")||name.StartsWith("laser_")||name.StartsWith("ion_beam_")||
            name.StartsWith("resonance_beam_")||name.SequenceEqual("point_defense")||name.SequenceEqual("disruptor"))return .1;
        if(name.StartsWith("cannon_")||name.StartsWith("chaingun")||name.StartsWith("missile_launcher")||
           name.StartsWith("flak_")||name.StartsWith("railgun_"))return power ? .1 : .15;
        return 0;
    }
    internal static double Limit(double interval,int failures,bool full,bool bound){
        if(interval<=0)return 0;
        if(full&&interval==1)return 2;
        // Source registration does not cover every stock change. Bound negative results are particularly short-lived.
        if(failures>0)return Math.Min(interval,(failures==1||bound) ? .25 : .5);
        return interval;
    }
    static bool Search(ResourceManager __instance,Sink __0,out Probe __state){
        __state=default;
        if(!active)return true;
        try{
            if(__instance.Sim is not {} sim)return true;
            bool local=__instance.Ship.IsLocalPlayerShip;
            var c=mem.GetValue(__0,static x=>new(x));
            var m=c.M;
            Interlocked.Increment(ref m.Calls);
            bool urgent=c.Priority||__0.HighPriority;c.Priority=false;
            var s=__0.Sink;
            var kind=s.ResourceType;
            bool stack=kind==ResourceRules.Stackable;
            if(stack)Interlocked.Increment(ref m.Wild);
            bool grid=s is FlexResourceGrid.ResourceTile or TypedResourceGrid.ResourceTile;
            bool build=s.IsConstructionSink;
            double period=Interval(c.Id,build,grid||s is BaseResourceStorage,!stack && (kind.ToString() is "power" or "battery"));
            if(urgent||(!local&&!(period==1&&s is FlexResourceGrid.ResourceTile))||period==0||(!grid&&!build&&s is not BaseResourceStorage)||(!grid&&stack)){
                c.Valid=false;__state=new(c,Stopwatch.GetTimestamp(),false);return true;
            }
            var want=__0.GetDesiredResourceType();
            bool wildcard=want==ResourceRules.Stackable;
            int free=wildcard?-1:s.GetRemainingCapacity(want,false);
            int req=__0.RequestedDelivery.Confirmed,del=__0.AnticipatedDelivery.Confirmed;
            int rank=grid?s.GetSortPriority(false,MPValueType.Confirmed):0;
            var generation=generations.GetValue(__instance,static _=>new());
            int gen=generation.Value;
            var state=new Snapshot(kind,want,free,req,del,s.ResupplyThreshold,rank,bindings,gen);
            bool full=free==0 && req==0 && del==0;
            if(free==0)Interlocked.Increment(ref m.Zero);
            if(free>0&&del>=free)Interlocked.Increment(ref m.Covered);
            double now=sim.LogicalTime.Seconds;
            bool same=c.Valid && ReferenceEquals(c.Manager,__instance) && !__0.HighPriority && c.State==state && c.Result==__0.SourceType && c.Count==__0.Sources.Count;
            c.Pending=null;
            bool flex=period==1 && s is FlexResourceGrid.ResourceTile;
            if(flex && s is FlexResourceGrid.ResourceTile tile){
                bool force=!c.Valid||!ReferenceEquals(c.Manager,__instance)||__0.HighPriority||c.Count!=0||c.Result!=__0.SourceType;
                bool changed=force||(c.State with {Sources=gen})!=state;
                if(Warehouse(__0,c,tile,generation,state,now,sim.Tick,changed)){
                    c.State=state;
                    c.Pending=null;
                    Interlocked.Increment(ref m.Skipped);
                    Interlocked.Increment(ref m.EmptySkip);
                    return false;
                }
                // Do not apply 0.4's per-tile miss cache to a reserved, rebound or newly supplied tile.
                if(c.Count==0||req!=0||del!=0||Manual(__0).Count!=0||__0.AutoJobs.Any()||tile.Grid.GetSupplierTargets().Any())same=false;
            }
            if(same && Recent(now,c.Last,Limit(period,c.Failures,full,!wildcard && c.Failures>0 && s.IsTargeted(want)))){
                // Never use a stale route to keep a removed or forbidden source in rotation.
                bool ok=true;
                for(int i=0;i<c.Count;i++){
                    var meta=__0.Sources[i].Item1;var src=meta.Source;
                    if(meta.Owner!=__instance||!src.IsValidResourceSource||src.ResourceType!=c.Result||
                       !s.CheckPriority(src,false,MPValueType.Confirmed)||!src.IsSinkReachable(s,false,true)){ok=false;break;}
                }
                if(ok){
                    Interlocked.Increment(ref m.Skipped);
                    if(c.Count==0)Interlocked.Increment(ref m.EmptySkip);
                    return false;
                }
            }
            if(!same){c.Failures=0;Interlocked.Increment(ref m.Cold);}
            c.Valid=false;c.Manager=__instance;c.State=state;c.Last=now;
            __state=new(c,Stopwatch.GetTimestamp(),true);return true;
        }catch(Exception e){Stop(e);return true;}
    }
    static void Searched(Sink __0,Probe __state,bool __runOriginal){
        if(!__runOriginal||__state.C is not {} c)return;
        try{
            var m=c.M;
            Interlocked.Add(ref m.Elapsed,Stopwatch.GetTimestamp()-__state.Start);
            int n=__0.Sources.Count;
            if(n==0)Interlocked.Increment(ref m.Miss);else Interlocked.Increment(ref m.Ok);
            if(!__state.Track)return;
            if(c.Pending is {} group){
                group.Complete(c.Key,__0,c.Last,n==0 && __0.SourceType==c.State.Want);
                c.Pending=null;
            }
            c.Count=n;c.Result=__0.SourceType;c.Failures=n==0?Math.Min(c.Failures+1,4):0;c.Valid=true;
        }catch(Exception e){Stop(e);}
    }
    internal static bool Cooldown(int wanted,int assigned,int previous,bool failed,double age) =>
        wanted>0 && wanted==previous && age>=0 && (failed?assigned==0 && age<0.25:assigned==wanted && age<0.5);
    static bool Crew(Job __0,List<CrewSoul> __1,HashSet<CrewSoul> __2,int __3,ref bool __result,out Stamp? __state){
        __state=null;
        if(!active || dispatchDepth!=1 || __3<=0 || __1.Count!=0 || __2.Count!=0)return true;
        try{
            bool delivery=__0 is ResourceTransferJob rt && rt.Sink.IsConstructionSink;
            if(!delivery && __0 is not ConstructPartJob)return true;
            if(__0.Sim is not {} sim || !Building(sim) || __0.Ship?.IsLocalPlayerShip!=true)return true;
            Interlocked.Increment(ref work);
            if(delivery)Interlocked.Increment(ref material);
            var assigned=__0.AssignedCrew;
            var stamp=tasks.GetOrCreateValue(__0);
            double now=sim.LogicalTime.Seconds;
            if(Cooldown(__3,assigned.Count,stamp.Size,stamp.Failed,now-stamp.Last)){
                bool valid=true;
                for(int i=0;i<assigned.Count;i++){
                    var c=assigned[i];
                    if(c.Job!=__0 || !__0.IsValidFor(c)){valid=false;break;}
                }
                if(valid){
                    if(stamp.Failed)Interlocked.Increment(ref empty);else Interlocked.Increment(ref stable);
                    __result=false;return false;
                }
            }
            stamp.Size=0;
            __state=stamp;
            return true;
        }catch(Exception e){Stop(e);return true;}
    }
    static void After(Job __0,int __3,bool __result,Stamp? __state){
        if(__state==null || !active)return;
        try{
            if(__result){Interlocked.Increment(ref assign);return;}
            int n=__0.AssignedCrew.Count;
            if((n==0 || n==__3) && __0.Sim is {} sim){
                __state.Last=sim.LogicalTime.Seconds;__state.Failed=n==0;__state.Size=__3;
            }
        }catch(Exception e){Stop(e);}
    }
    static long scanTime;
    static int busy;
    static long Take(ref long n)=>Interlocked.Exchange(ref n,0);
    static void Report(object? state){
        if(Interlocked.Exchange(ref busy,1)!=0)return;
        try{
            var rows=meters.Select(k=>{
                var m=k.Value;
                return new {key=k.Key,direct=Take(ref m.Direct),shared=Take(ref m.Shared),deep=Take(ref m.Deep),absent=Take(ref m.Absent),calls=Take(ref m.Calls),skip=Take(ref m.Skipped),emptySkip=Take(ref m.EmptySkip),
                 zero=Take(ref m.Zero),covered=Take(ref m.Covered),changed=Take(ref m.Cold),found=Take(ref m.Ok),
                 none=Take(ref m.Miss),stack=Take(ref m.Wild),ms=Take(ref m.Elapsed)*1000d/Stopwatch.Frequency};
            }).Where(x=>x.calls+x.found+x.none>0).OrderByDescending(x=>x.ms).ToArray();
            if(rows.Length==0)return;
            var sb=new System.Text.StringBuilder();
            sb.AppendLine(FormattableString.Invariant($"30s calls={rows.Sum(x=>x.calls)} skip={rows.Sum(x=>x.skip)} emptySkip={rows.Sum(x=>x.emptySkip)} zero={rows.Sum(x=>x.zero)} covered={rows.Sum(x=>x.covered)} found={rows.Sum(x=>x.found)} none={rows.Sum(x=>x.none)} stack={rows.Sum(x=>x.stack)} shared={rows.Sum(x=>x.shared)} deep={rows.Sum(x=>x.deep)} noSupply={rows.Sum(x=>x.absent)} direct={rows.Sum(x=>x.direct)} scan_ms={Take(ref scanTime)*1000d/Stopwatch.Frequency:F2} search_ms={rows.Sum(x=>x.ms):F2} cumulative_buildSteps={queues} maxQueue={peak} constructionJobs={work} materialJobs={material} stableSkipped={stable} retrySkipped={empty} changeProposals={assign}"));
            sb.AppendLine("side|ship|part|sink,calls,skip,emptySkip,zero,covered,changed,found,none,stack,shared,deep,noSupply,direct,search_ms");
            foreach(var side in rows.GroupBy(r=>r.key.StartsWith("NPC|")?"NPC":"Player")){
                sb.AppendLine(FormattableString.Invariant($"{side.Key} calls={side.Sum(r=>r.calls)} skip={side.Sum(r=>r.skip)} direct={side.Sum(r=>r.direct)} search_ms={side.Sum(r=>r.ms):F2}"));
                foreach(var x in side.Take(10))sb.AppendLine(FormattableString.Invariant($"{x.key},{x.calls},{x.skip},{x.emptySkip},{x.zero},{x.covered},{x.changed},{x.found},{x.none},{x.stack},{x.shared},{x.deep},{x.absent},{x.direct},{x.ms:F2}"));}
            Log(sb.ToString());
        }catch(Exception e){Log("Report error "+e.Message);}finally{Volatile.Write(ref busy,0);}
    }
}
