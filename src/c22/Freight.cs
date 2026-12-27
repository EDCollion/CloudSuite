using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using Cosmoteer.Crew;
using Cosmoteer.Ships;
using Cosmoteer.Ships.Crew.Jobs;
using HarmonyLib;
using R=Cosmoteer.Ships.Crew.Jobs.ResourceTransferJob;
using Pair=System.ValueTuple<Cosmoteer.Crew.CrewSoul,float>;

namespace CloudCrew;
internal static partial class Freight {
 static volatile bool active;
 static int errors;
 [ThreadStatic] static int depth;
 [ThreadStatic] static R? focus;
 [ThreadStatic] static bool idle;
 [ThreadStatic] static int rejected;
 [ThreadStatic] static int attempts,occupied;
 [ThreadStatic] static bool badSource;
 static Timer? timer;
 static readonly ConditionalWeakTable<R,History> history=new();
 static readonly ConcurrentDictionary<string,Counter> counters=new();

 internal sealed class Counter{
   internal long npcPause,locations,hits,requests,nuggets,noTests,allBusy,invalid,other,manualBuild,longWait,collision,wait,full,runs,offers,filtered,first,peak,relaxed;
 }
 internal readonly record struct Key(object From,object To,object? A,object? B,int Need,int Request,int Hand,int Route,int Crew,int Category,int Stock,int ReceivingCrew);
 internal sealed class History{
   internal Key Key;
   internal Counter? Count;
   internal double Last=double.NegativeInfinity,Until,Started;
   internal bool Npc,Pending,Outside;
   internal int Misses,Staff=-1;
 }
 internal readonly record struct Probe(History? H,Counter? C,int Kind,int Want,int Before,double Now,bool Prefer);
 static void Error(Exception e){active=false;if(Interlocked.Increment(ref errors)==1)Entry.Log("Freight fallback "+e);}
 static void Enter(){depth++;}
 static void Exit(){
   if(--depth==0){focus=null;idle=false;ResetLocations();}
 }
 static string Name(Ship? s)=>s==null?"outside":(s.Metadata.PlainShipName??"?").Replace("\n"," ").Replace("\r"," ").Replace("|","_");
 static Counter Meter(R job,int kind){
   string key=kind switch{
    1=>"Manual|"+job.ResourceType+"|"+Name(job.Source?.Ship)+" -> "+Name(job.Sink.Ship),
    2 when job.TradeType==TradeType.NpcTrade=>"NpcTrade|NPC",
    2=>"Trade|"+(job.Ship?.IsLocalPlayerShip==true?"Player":"NPC"),
    _=>"BuildSupply|Player"};
   return counters.GetOrAdd(key,static _=>new());
 }
 internal static double Delay(int misses,bool staffed)=>staffed?.5:misses switch{<=1=>.25,2=>.5,_=>1};
 internal static bool Wait(double now,double last,double until,int staff,int previous,int need)=>
    now>=last&&now<until&&staff==previous&&(staff==0||staff==need);
 internal static bool Prefer(double age,int staff,int need)=>staff<need&&age>=0&&age<.25;
 static bool Valid(R job){
   var a=job.AssignedCrew;
   for(int i=0;i<a.Count;i++){
     var c=a[i];
     if(c.Job!=job||!job.IsValidFor(c)||!job.GetPriority(c,true).HasValue)return false;
   }
   return true;
 }
 internal static int Classify(bool construction,bool local,bool manual,bool trade) =>
   construction?(local?3:0):trade?2:manual&&local?1:0;
 internal static double Retry(int misses,bool staffed,bool outside)=>
   outside&&!staffed&&misses>3?(misses==4?2:4):Delay(misses,staffed);
 static void SourceChecked(R __instance,bool __result){if(!__result&&ReferenceEquals(focus,__instance))badSource=true;}
 internal static bool NpcWait(double now,double last,double until,int staff,int previous,int need)=>
    now>=last&&now<until&&staff==previous&&staff>=0&&staff<=need;
 internal static double NpcDelay(bool proposal,int staff,int desired,int misses)=>
    staff==desired?1.0:proposal?.25:staff>0?.4:Math.Min(1.5,.25*(1<<Math.Clamp(misses,0,3)));
 static bool Begin(Job __0,List<CrewSoul> __1,HashSet<CrewSoul> __2,int __3,ref bool __result,out Probe __state){
   __state=default;
   if(!active||depth!=1||focus!=null||__3<=0||__1.Count!=0||__2.Count!=0||__0 is not R job)return true;
   try{
     if(job.Source is not {} source||source is CrewSoul||job.StaticCrewAssignments||job.Ship is not {} ship||job.Sim is not {} sim)return true;
     int kind=Classify(job.Sink.IsConstructionSink,ship.IsLocalPlayerShip,job.IsManual,job.TradeType!=TradeType.None);
     int staff=job.AssignedCrew.Count;
     if(kind==0||staff>__3||job.IsNonActive)return true;
     double now=sim.LogicalTime.Seconds;
     var h=history.GetValue(job,static j=>new History{Started=j.Sim!.LogicalTime.Seconds});
     bool npc=kind==2&&job.TradeType==TradeType.NpcTrade&&!ship.IsLocalPlayerShip;
     bool outside=kind==1&&source is Cosmoteer.Resources.Nugget;
     var key=new Key(source,job.Sink,source.Ship,job.Sink.Ship,__3,job.ResourcesRequested.Confirmed,job.ResourcesInHand,job.ResourcesInRoute,ship.Crew.Assigned.Count,npc?4:kind,outside?source.Resources:0,(outside||npc)?(job.Sink.Ship?.Crew.Assigned.Count??0):0);
     if(h.Count==null||!h.Key.Equals(key)||now<h.Last){
       if(h.Count==null||!ReferenceEquals(h.Key.A,key.A)||!ReferenceEquals(h.Key.B,key.B)||key.Category!=h.Key.Category){
         h.Count=Meter(job,kind);Interlocked.Increment(ref h.Count.first);
       }
       h.Npc=npc;h.Outside=outside;h.Key=key;h.Until=0;h.Misses=0;h.Staff=-1;
     }
     var m=h.Count!;
     Interlocked.Increment(ref m.requests);
     if(outside)Interlocked.Increment(ref m.nuggets);
     if(kind==3&&job.IsManual)Interlocked.Increment(ref m.manualBuild);
     long old=Volatile.Read(ref m.peak);
     while(key.Request>old){long actual=Interlocked.CompareExchange(ref m.peak,key.Request,old);if(actual==old)break;old=actual;}
     if(npc&&NpcWait(now,h.Last,h.Until,staff,h.Staff,__3)&&Valid(job)){
       Interlocked.Increment(ref m.npcPause);
       __result=false;return false;
     }
     if(!npc&&kind!=3&&Wait(now,h.Last,h.Until,staff,h.Staff,__3)&&Valid(job)){
       if(h.Pending)Interlocked.Increment(ref m.collision);else if(staff==0)Interlocked.Increment(ref m.wait);else Interlocked.Increment(ref m.full);
       __result=false;return false;
     }
     if(h.Staff!=staff)h.Misses=0;
     h.Until=0;h.Pending=false;
     bool prefer=kind==3&&Prefer(now-h.Started,staff,__3);
     if(kind==3&&staff<__3&&!prefer)Interlocked.Increment(ref m.relaxed);
     __state=new(h,m,kind,__3,staff,now,prefer);
     ResetLocations();reused=computed=0;attempts=occupied=0;badSource=false;focus=job;idle=prefer;rejected=0;
     return true;
   }catch(Exception e){Error(e);return true;}
 }
 static void Finish(Probe __state,bool __runOriginal,bool __result){
   if(__state.H is not {} h)return;
   focus=null;idle=false;ResetLocations();
   if(!__runOriginal||!active)return;
   var m=__state.C!;
   Interlocked.Increment(ref m.runs);Interlocked.Add(ref m.locations,computed);Interlocked.Add(ref m.hits,reused);
   Interlocked.Add(ref m.filtered,rejected);
   if(__result)Interlocked.Increment(ref m.offers);
   h.Last=__state.Now;h.Staff=__state.Before;
   if(__state.Kind==3)return;
   if(h.Npc){
     h.Until=h.Last+NpcDelay(__result,h.Staff,__state.Want,h.Misses);
     h.Misses=__result||h.Staff>0?0:Math.Min(3,h.Misses+1);
     return;
   }
   if(__result){
     h.Misses=0;
     // A proposal is only applied after the parallel pass. Any actual assignment
     // changes the staff count, so only an unresolved empty job can be deferred.
     if(h.Staff==0&&__state.Kind==2){h.Pending=true;h.Until=h.Last+.15;}
     return;
   }
   if(h.Staff==0||h.Staff==__state.Want){
     h.Misses=Math.Min(5,h.Misses+1);
     if(h.Staff==0){
       if(badSource)Interlocked.Increment(ref m.invalid);
       else if(attempts==0)Interlocked.Increment(ref m.noTests);
       else if(occupied==attempts)Interlocked.Increment(ref m.allBusy);
       else Interlocked.Increment(ref m.other);
       if(h.Outside&&h.Misses>3)Interlocked.Increment(ref m.longWait);
     }
     h.Until=h.Last+Retry(h.Misses,h.Staff!=0,h.Outside);
   }
 }
 internal static bool Allow(bool prefer,bool vacant,bool incumbent)=>!prefer||vacant||incumbent;
 static bool Filter(CrewSoul __0){
   if(focus==null||!active)return true;
   var task=__0.Job;
   attempts++;if(task is not (null or IdleJob))occupied++;
   if(Allow(idle,task is null or IdleJob,task==focus))return true;
   rejected++;return false;
 }
 static long Take(ref long v)=>Interlocked.Exchange(ref v,0);
 static void Report(object? _){
   try{
     var sb=new StringBuilder();
     foreach(var (name,m) in counters){
       var n=Take(ref m.requests);if(n==0)continue;
       sb.AppendLine($"{name} calls={n} npcDeferred={Take(ref m.npcPause)} avoidComputed={Take(ref m.locations)} avoidReused={Take(ref m.hits)} newJobs={Take(ref m.first)} maxRequested={Take(ref m.peak)} unmatchedSkip={Take(ref m.collision)} retrySkip={Take(ref m.wait)} staffedSkip={Take(ref m.full)} original={Take(ref m.runs)} proposals={Take(ref m.offers)} busyFiltered={Take(ref m.filtered)} relaxed={Take(ref m.relaxed)} manualBuild={Take(ref m.manualBuild)} nuggetCalls={Take(ref m.nuggets)} sourceInvalid={Take(ref m.invalid)} noTests={Take(ref m.noTests)} allBusy={Take(ref m.allBusy)} otherMiss={Take(ref m.other)} longWait={Take(ref m.longWait)}");
     }
     if(sb.Length>0)Entry.Log($"Freight 30s\n"+sb);
   }catch(Exception e){Error(e);}
 }
 internal static void Install(Harmony h,MethodInfo target){
   var jm=typeof(JobManager);
   MethodInfo Local(string part)=>AccessTools.GetDeclaredMethods(jm).Single(m=>m.Name.Contains("g___"+part+"|"));
   HarmonyMethod Hook(string name)=>new(typeof(Freight),name);
   h.Patch(AccessTools.DeclaredMethod(jm,"AsyncGetCrewForNextJob"),prefix:Hook(nameof(Enter)),finalizer:Hook(nameof(Exit)));
   h.Patch(Local("TestAndInsert"),prefix:Hook(nameof(Filter)));
   h.Patch(AccessTools.DeclaredMethod(typeof(R),"IsSourceValid"),postfix:Hook(nameof(SourceChecked)));
   var pre=Hook(nameof(Begin));pre.priority=Priority.High-10;pre.after=["cloudsuite.cloudlogistics"];
   h.Patch(target,prefix:pre,postfix:Hook(nameof(Finish)));
   try{h.Patch(AccessTools.DeclaredMethod(typeof(R),"IsValidFor"),transpiler:Hook(nameof(Locations)));Entry.Log("Locations active");}
   catch(Exception e){Entry.Log("Location fallback "+e);}
   timer=new Timer(Report,null,30000,30000);active=true;
   Entry.Log("Freight active 0.2.2 manual+trade retry 0.25/0.5/1s staffed 0.5s trade proposal 0.15s build idle-first 0.25s nugget max 4s; NPC stagger enabled");
 }
}
