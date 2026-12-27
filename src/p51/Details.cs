using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Cosmoteer.Ships;
using Cosmoteer.Crew;
using Cosmoteer.Ships.Crew.Jobs;
using Cosmoteer.Ships.Resources;
using Cosmoteer.Ships.Parts.Resources;
using Cosmoteer.Modes.Career.TradeRoutes;
using HarmonyLib;
namespace CloudProfiler;
public static partial class Entry {
 static int errors,additional;
 static readonly Stat searchTotal=new("JobManager.GetCrewForJob");
 static readonly ConcurrentDictionary<Stat,Counts> phaseAlloc=new();
 static void Error(Exception e){if(Interlocked.Increment(ref errors)==1)Log("detail error "+e);}
 static string Group(Ship? s){
    if(s==null)return "Unknown";
    if(s.IsLocalPlayerShip)return "Player";
    if(s.TryGetSpecialComponent<Cosmoteer.Ships.Special.SpaceStation>(out _))return "Station";
    var ai=s.AI?.StrategyModules;
    if(ai!=null)for(int i=0;i<ai.Count;i++)if(ai[i] is AITradeShipModule)return "Merchant";
    return "OtherNPC";
 }
 static string Kind(Job? j)=>j switch{
    null=>"None",
    ResourceTransferJob r when r.Sink.IsConstructionSink=>"BuildSupply",
    ResourceTransferJob r when r.TradeType!=TradeType.None=>"Trade",
    ResourceTransferJob r when r.IsManual=>"Manual",
    ResourceTransferJob r when r.ResourceType.ToString()=="power"=>"Power",
    ResourceTransferJob=>"Transfer",
    _=>j.GetType().Name};
 static string Label(Job j)=>j is PartCrewJob?"Post."+j.Part?.Rules.ID.ToString():j is ResourceTransferJob r?Kind(j)+"."+r.ResourceType.ToString():Kind(j);
 sealed class Counts{
    public long failedOrigin,calls,ran,filled,proposed,empty,noTest,tests,busy,same,posts,bytes,elapsed,off,on,path,repeated,missing;
 }
 static readonly ConcurrentDictionary<(string,string),Counts> groups=new();
 sealed class Seen{public int tick=-1;}
 static readonly ConditionalWeakTable<Job,Seen> seen=new();
 struct Context{
    public Counts? stat;public Job? job;
    public int failedOrigin,tests,busy,same,posts,off,on,path;
 }
 [ThreadStatic]static Context current;
 readonly record struct Scope(Context Prior,long Time,long Bytes,int Filled,int Repeat,int Missing);
 static void BeginSearch(Job __0,int __3,out Scope __state){
    __state=new(current,0,0,0,0,0);current=default;
    if(!ready)return;
    try{
      var stat=groups.GetOrAdd((Group(__0.Ship),Kind(__0)),static _=>new());
      var prev=seen.GetValue(__0,static _=>new());
      int tick=__0.Sim?.Tick??-1;
      int again=tick>=0&&Interlocked.Exchange(ref prev.tick,tick)==tick?1:0;
      int missing=__0 is ResourceTransferJob r&&r.Source==null?1:0;
      current=new(){stat=stat,job=__0};
      __state=new(__state.Prior,Stopwatch.GetTimestamp(),GC.GetAllocatedBytesForCurrentThread(),__3>0&&__0.AssignedCrew.Count>=__3?1:0,again,missing);
    }catch(Exception e){current=default;Error(e);}
 }
 static void EndSearch(Scope __state,bool __runOriginal,bool __result){
    var x=current;current=__state.Prior;
    if(x.stat is not {} c)return;
    long dt=Stopwatch.GetTimestamp()-__state.Time;
    long bytes=GC.GetAllocatedBytesForCurrentThread()-__state.Bytes;
    searchTotal.Add(dt);
    lock(c){
      c.calls++;c.elapsed+=dt;c.bytes+=bytes;c.filled+=__state.Filled;c.repeated+=__state.Repeat;c.missing+=__state.Missing;
      if(__runOriginal){c.ran++;if(x.tests==0)c.noTest++;if(!__result&&x.job!.AssignedCrew.Count==0)c.empty++;}
      if(__result)c.proposed++;
      c.failedOrigin+=x.failedOrigin;c.tests+=x.tests;c.busy+=x.busy;c.same+=x.same;c.posts+=x.posts;c.off+=x.off;c.on+=x.on;c.path+=x.path;
    }
 }
 static void Candidate(CrewSoul __0){
    if(current.stat==null)return;
    current.tests++;var old=__0?.Job;
    if(old==null||old is IdleJob)return;
    if(old==current.job)current.same++;else {current.busy++;if(old is PartCrewJob)current.posts++;}
 }
 static void Origin(bool __result){if(!__result&&current.stat!=null)current.failedOrigin++;}
 static void On(){current.on++;}
 static void Off(){current.off++;}
 static void PathCall(){current.path++;}
 sealed class Leave{public int Tick;public string? Old;public Job? Prior;}
 static readonly ConditionalWeakTable<CrewSoul,Leave> last=new();
 static readonly ConcurrentDictionary<string,Counts> moves=new();
 static void Leaving(Job __instance,CrewSoul __0){
    if(!ready||__0?.Job!=__instance)return;
    try{var l=last.GetValue(__0,static _=>new());l.Prior=__instance;l.Tick=__0.HomeShip?.Sim?.Tick??-1;l.Old=Label(__instance);}catch(Exception e){Error(e);}
 }
 static void Joined(Job __instance,CrewSoul __0){
    if(!ready||__0?.Job!=__instance)return;
    try{
      string old="New";
      if(last.TryGetValue(__0,out var l)){
        if(l.Tick>=0&&l.Tick==__0.HomeShip?.Sim?.Tick&&l.Old!=null)old=l.Prior==__instance?"SameJob":l.Old;
        l.Old=null;l.Prior=null;
      }
      var c=moves.GetOrAdd(Group(__0.HomeShip)+"|"+old+">"+Label(__instance),static _=>new());
      Interlocked.Increment(ref c.calls);
    }catch(Exception e){Error(e);}
 }
 static readonly ConcurrentDictionary<(string,string),Stat> parts=new();
 static void DetailStart(object __instance,MethodBase __originalMethod,out SpanTime __state){
    Start(__originalMethod,out __state);if(__state.Target==null)return;
    try{
      var key=__instance switch{
        JobManager j=>("Scheduler",Group(j.Ship)),
        ResourceManager r=>("Logistics",Group(r.Ship)),
        SpaceCrew sc=>(__originalMethod.Name,Group(sc.Soul?.HomeShip)),
        ResourceConverter rc=>("Convert",rc.Part?.Rules.ID.ToString()??"Unknown"),
        _=>("Other","Unknown")};
      __state=__state with{Extra=parts.GetOrAdd(key,static k=>new Stat(k.Item1+"|"+k.Item2))};
    }catch(Exception e){Error(e);}
 }
 static void FlushDetail(StringBuilder sb){
    foreach(var (phase,count) in phaseAlloc){
      long bytes=Interlocked.Exchange(ref count.bytes,0);
      if(bytes>0)sb.AppendLine($"phaseBytes,{phase.Name},{bytes}");
    }
    sb.AppendLine("jobs,owner,type,calls,original,fullAtEntry,proposal,emptyUnchanged,noTest,tests,otherBusy,sameJob,otherPost,onShip,offShip,path,sameTickRepeat,noSource,failedOrigin,threadBytes,total_ms");
    foreach(var (k,c) in groups){
      lock(c){
        if(c.calls==0)continue;
        sb.AppendLine(FormattableString.Invariant($"jobs,{k.Item1},{k.Item2},{c.calls},{c.ran},{c.filled},{c.proposed},{c.empty},{c.noTest},{c.tests},{c.busy},{c.same},{c.posts},{c.on},{c.off},{c.path},{c.repeated},{c.missing},{c.failedOrigin},{c.bytes},{Ms(c.elapsed):F3}"));
        c.failedOrigin=c.calls=c.ran=c.filled=c.proposed=c.empty=c.noTest=c.tests=c.busy=c.same=c.posts=c.on=c.off=c.path=c.repeated=c.missing=c.bytes=c.elapsed=0;
      }
    }
    foreach(var (k,v) in moves){var n=Interlocked.Exchange(ref v.calls,0);if(n>0)sb.AppendLine($"assign,{k},{n}");}
    sb.AppendLine($"detail_errors={errors}");
 }
 static void Details(Harmony h){
    stats.Add(searchTotal);
    void Extra(MethodBase m,string? p,string? q=null){
      try{
        h.Patch(m,p==null?null:new HarmonyMethod(typeof(Entry),p){priority=Priority.First},q==null?null:new HarmonyMethod(typeof(Entry),q){priority=Priority.Last});
        additional++;Log("detail "+m.Name);
      }catch(Exception e){Log("detail skip "+e.GetBaseException().Message);errors++;}
    }
    var jm=typeof(JobManager);
    Bind(h,jm,"FixedUpdate","JobManager.FixedUpdate",nameof(DetailStart));
    Bind(h,typeof(ResourceManager),"FixedUpdate","ResourceManager.FixedUpdate",nameof(DetailStart));
    Bind(h,typeof(ResourceConverter),"OnConversionTick","Converter.Tick",nameof(DetailStart));
    foreach(var n in new[]{"UpdateDestinationAsync","UpdateAsync","Update","UpdateJets"})
      Bind(h,typeof(SpaceCrew),"Cosmoteer.Crew.SimCrewManager.ISpaceCrewMembers."+n,"EVA."+n,nameof(DetailStart));
    Bind(h,typeof(SpaceCrew),"UpdateCrewBeam","EVA.Beam");
    Bind(h,typeof(Cosmoteer.Ships.Parts.Crew.Airlock),"GetNearestOnShip","Airlock.Nearest");
    foreach(var n in new[]{"PickupResources","DeliverResources","GetSearchOrigin","IsSourceValid"})
      Bind(h,typeof(ResourceTransferJob),n,"Transfer."+n);

    Extra(AccessTools.DeclaredMethod(jm,"GetCrewForJob"),nameof(BeginSearch),nameof(EndSearch));
    Extra(AccessTools.DeclaredMethod(typeof(Job),"UnassignCrew"),nameof(Leaving));
    Extra(AccessTools.DeclaredMethod(typeof(Job),"AssignCrew"),null,nameof(Joined));
    Extra(methods.Keys.Single(m=>m.Name=="FindPath"),nameof(PathCall));
    foreach(var jt in new[]{typeof(ResourceTransferJob),typeof(ConstructPartJob),typeof(PartCrewJob)})
      Extra(AccessTools.DeclaredMethod(jt,"GetSearchOrigin"),null,nameof(Origin));
    foreach(var (name,p) in new[]{("TestAndInsert",nameof(Candidate)),("SearchOnShip",nameof(On)),("SearchOffShip",nameof(Off))})
      Extra(AccessTools.GetDeclaredMethods(jm).Single(m=>m.Name.Contains("g___"+name+"|")),p);
 }
}
