using HarmonyLib;
using System.Reflection;
using System.Diagnostics;
using System.Reflection.Emit;
using M=Cosmoteer.Ships.Construction.ConstructionManager;
using Q=Cosmoteer.Ships.Construction.QueuedPartConstruction;
using I=Cosmoteer.Ships.Construction.ConstructionManager.IQueuedConstructionMembers;
namespace CloudBuild;
public static partial class Entry {
 static readonly string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CloudBuild.log");
 static void Log(string s){try{File.AppendAllText(path,DateTime.Now.ToString("s")+" "+s+"\n");}catch{}}
 static int started;
 static Action<M,I> original=null!;
 sealed class Window {
   internal M? owner; 
   internal readonly HashSet<Q> seen=new(ReferenceEqualityComparer.Instance);
   internal long calls,skip,changed,elapsed,start;
   internal int generation;
   internal void Reset(){seen.Clear();generation++;}
 }
 [ThreadStatic] static Window? pool;
 [ThreadStatic] static int depth;
 static long underlying,ums;
 static long windows,total,skips,changes,readyTime,rectTime;
 static void Begin(M __instance){   if(++depth!=1){pool?.Reset();return;}
   var w=pool??=new Window();w.owner=__instance;w.start=Stopwatch.GetTimestamp();
   w.calls=w.skip=w.changed=w.elapsed=0;
 }
 static void End(){
   if(--depth!=0)return;
   var w=pool!;w.Reset();w.owner=null;
   Interlocked.Add(ref rectTime,Stopwatch.GetTimestamp()-w.start);
   Interlocked.Add(ref total,w.calls);Interlocked.Add(ref skips,w.skip);
   Interlocked.Add(ref changes,w.changed);Interlocked.Add(ref readyTime,w.elapsed);
   long n=Interlocked.Increment(ref windows);
   if(n==1||n%250==0)Log($"regions={n} checks={total} skipped={skips} transitions={changes} ready_ms={Ms(readyTime):F2} rect_ms={Ms(rectTime):F2} underlying={underlying} emptySkip={emptyPass} hasBuild={buildPass} hasTearOnly={tearPass} fallback={fallback} rebuilds={rebuilds} faults={faults} uTotal_ms={Ms(ums):F2} "+string.Join(" ",timers.Select(x=>x.Value.ToString())));
 }
 static double Ms(long ticks)=>ticks*1000d/Stopwatch.Frequency;
 static void Visit(M manager,I item){
   var w=pool;
   if(depth!=1||w==null||!ReferenceEquals(manager,w.owner)||item is not Q q){
     w?.Reset();original(manager,item);return;
   }
   w.calls++;
   if(w.seen.Contains(q)){w.skip++;return;}
   bool before=q.IsReady;int gen=w.generation;long t=Stopwatch.GetTimestamp();
   original(manager,item);
   w.elapsed+=Stopwatch.GetTimestamp()-t;
   if(before!=q.IsReady){w.changed++;w.Reset();}
   else if(gen==w.generation)w.seen.Add(q);
 }
 static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod){
   var code=instructions.ToList();int n=0;
   foreach(var c in code)if(c.Calls(original.Method)){
     c.opcode=OpCodes.Call;c.operand=AccessTools.Method(typeof(Entry),nameof(Visit));n++;
   }
   if(n!=7)throw new InvalidOperationException("RefreshReady sites "+n);
   return code;
 }
 sealed class Meter(string label){
   public long count,time;
   public override string ToString()=>$"{label}={count}/{Ms(time):F2}ms";
 }
 static readonly Dictionary<MethodBase,Meter> timers=new();
 static void Start(out long __state)=>__state=Stopwatch.GetTimestamp();
 static void Stop(MethodBase __originalMethod,long __state){
   var m=timers[__originalMethod];Interlocked.Add(ref m.time,Stopwatch.GetTimestamp()-__state);Interlocked.Increment(ref m.count);
 }
 internal static void InstallModule(){
   if(Interlocked.Exchange(ref started,1)!=0)return;
   var game=typeof(M).Assembly;
   if(game.ManifestModule.ModuleVersionId!=Guid.Parse("fd7c0bba-64d3-40b4-a571-bf8b34eb4277")){Log("Unsupported game build");return;}
   var h=new Harmony("cloudsuite.cloudbuild");
   HarmonyMethod P(string name)=>new(typeof(Entry),name);
   try{
     original=AccessTools.DeclaredMethod(typeof(M),"RefreshReady").CreateDelegate<Action<M,I>>();
     foreach(var (type,name) in new[]{("Parts.PartsManager","CreatePart"),("Parts.PartsManager","RemovePart"),("Parts.Construction.PartConstructionTracker","CompleteConstruction"),("Parts.Construction.PartConstructionTracker","CheckCompleted"),("Construction.ConstructionManager","EndBatchUpdate")}){
       var method=AccessTools.DeclaredMethod(game.GetType("Cosmoteer.Ships."+type,true),name);
       timers.Add(method,new Meter(name));
     }
     if(CloudSuite.Bootstrap.Diagnostics)foreach(var m in timers.Keys)h.Patch(m,P(nameof(Start)),P(nameof(Stop)));
     h.Patch(AccessTools.DeclaredMethod(typeof(M),"RefreshPartRect"),prefix:P(nameof(Begin)),transpiler:P(nameof(Rewrite)),finalizer:P(nameof(End)));
     foreach(var (method,hook) in new[]{("AddPartConstruct",nameof(Put)),("TryUntrackPartConstruct",nameof(Drop)),("AddPartDeconstruct",nameof(PutD)),("TryRemovePartDeconstruct",nameof(DropD))})
       h.Patch(AccessTools.DeclaredMethod(typeof(M),method,hook==nameof(DropD)?new[]{typeof(Cosmoteer.Ships.Parts.Part)}:null),prefix:P(hook),finalizer:P(nameof(Finish)));
     h.Patch(AccessTools.DeclaredMethod(typeof(M),"RefreshUnderlyingPartRemoves"),prefix:P(nameof(Under)),finalizer:P(nameof(UnderEnd)));
     Log("CloudBuild 0.3.0 active index=4 sites=7 timers="+(CloudSuite.Bootstrap.Diagnostics?5:0)+" cumulative calls/ms");
   }catch(Exception e){Log("failed "+e);h.UnpatchAll(h.Id);}
 }
}
