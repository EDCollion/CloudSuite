using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Cosmoteer.Simulation;
using Halfling.Scene2D;
using Halfling.Timing;
using HarmonyLib;
namespace CloudProfiler;

// Trace only the two requested buckets. Each thread owns its own nested frames.
internal static class Trace {
 internal sealed class Meter {
   internal long calls,total,self,bytes,own,gc;
   internal void Push(long dt,long sub,long mem,long below,bool collected){
     lock(this){calls++;total+=dt;self+=Math.Max(0,dt-sub);bytes+=mem;own+=Math.Max(0,mem-below);if(collected)gc++;}
   }
 }
 internal struct Scope{
   internal Meter? m;
   internal long tick,bytes,child,sub;
   internal int gc;
 }
 [ThreadStatic] static Scope frame;
 [ThreadStatic] static int phase;
 [ThreadStatic] static uint rng;
 static readonly ConcurrentDictionary<(int,string),Meter> meters=new();
 static readonly ConcurrentDictionary<Type,string> typeNames=new();
 static readonly ConcurrentDictionary<MethodInfo,string> cbNames=new();
 static readonly Dictionary<MethodBase,string> labels=new();
 static int fixedId,viewId;
 static volatile bool enabled;
 static int hooks;
 internal static Scope Start(string name){
   var prior=frame;
   frame=new Scope{m=meters.GetOrAdd((phase,name),static _=>new()),gc=GC.CollectionCount(0),bytes=GC.GetAllocatedBytesForCurrentThread(),tick=Stopwatch.GetTimestamp()};
   return prior;
 }
 internal static void Stop(Scope prior){
   var s=frame;frame=prior;
   if(s.m==null)return;
   long dt=Stopwatch.GetTimestamp()-s.tick, mem=GC.GetAllocatedBytesForCurrentThread()-s.bytes;
   frame.child+=dt;frame.sub+=mem;
   s.m.Push(dt,s.child,mem,s.sub,s.gc!=GC.CollectionCount(0));
 }
 internal static void Root(int family,int bucket){
   if(!enabled)return;
   if(family==0&&bucket==fixedId)phase=1;
   else if(family==1&&bucket==viewId)phase=2;
   else return;
   frame=default;Start("Total");
 }
 internal static void Close(){
   if(phase==0)return;
   Stop(default);phase=0;frame=default;
 }
 static void Before(MethodBase __originalMethod,out Scope __state){
   __state=phase==0?default:Start(labels[__originalMethod]);
 }
 static void After(Scope __state){if(phase!=0)Stop(__state);}
 static void Hook(Harmony h,Type type,string name,string label){
   var method=AccessTools.DeclaredMethod(type,name)??throw new MissingMethodException(name);
   labels.Add(method,label);
   h.Patch(method,new HarmonyMethod(typeof(Trace),nameof(Before)),new HarmonyMethod(typeof(Trace),nameof(After)));hooks++;
 }
 static void View(IUpdateableSceneObject item,SceneRoot scene){
   if(phase!=2){item.Update(scene);return;}
   var old=Start(typeNames.GetOrAdd(item.GetType(),static k=>"Component."+k.FullName));
   try{item.Update(scene);}finally{Stop(old);}
 }
 static void Fixed(IFixedUpdateableSceneObject item,FixedUpdater time,SceneRoot scene){
   if(phase!=1){item.FixedUpdate(time,scene);return;}
   var old=Start(typeNames.GetOrAdd(item.GetType(),static k=>"Component."+k.FullName));
   try{item.FixedUpdate(time,scene);}finally{Stop(old);}
 }
 static void Sort<T>(List<T> list){
   if(phase==0){list.Sort();return;}
   var old=Start("Queue.Sort");
   try{list.Sort();}finally{Stop(old);}
 }
 static bool Sample(){
   if(rng==0)rng=0x13579bdu;
   rng^=rng<<13;rng^=rng>>17;rng^=rng<<5;
   return (rng&15)==0;
 }
 static string Callback(Delegate a){try{return cbNames.GetOrAdd(a.Method,static k=>"Sample16."+k.DeclaringType?.FullName+"."+k.Name);}catch{return "Sample16.Unknown";}}
 static void Run(Action a){
   if(phase==0){a();return;}
   var old=Start("Queue.NonDet");bool sample=Sample();
   var parent=sample?Start(Callback(a)):default;
   try{a();}finally{if(sample)Stop(parent);Stop(old);}
 }
 static void RunData(Action<object?> a,object? data){
   if(phase==0){a(data);return;}
   var old=Start("Queue.Det");bool sample=Sample();
   var parent=sample?Start(Callback(a)):default;
   try{a(data);}finally{if(sample)Stop(parent);Stop(old);}
 }
 static readonly ConcurrentDictionary<MethodInfo,string> partNames=new();
 static void PartCall(SceneComponent.UpdateCallback cb,SceneRoot root){
    if(phase!=2||!Sample()||(rng&112)!=0){cb(root);return;}
    string label;
    try{label=partNames.GetOrAdd(cb.Method,static m=>"Part128."+m.DeclaringType?.Name+"."+m.Name);}catch{label="Part128.Unknown";}
    var old=Start(label);
    try{cb(root);}finally{Stop(old);}
 }
 static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions,MethodBase __originalMethod){
   var code=instructions.ToList();int edits=0;
   foreach(var ci in code){
     if(ci.opcode!=OpCodes.Callvirt||ci.operand is not MethodInfo f||f.DeclaringType is not {} owner)continue;
     MethodInfo? replacement=null;
     if(owner==typeof(SceneComponent.UpdateCallback)&&f.Name=="Invoke")replacement=AccessTools.Method(typeof(Trace),nameof(PartCall));
     if(owner==typeof(IUpdateableSceneObject)&&f.Name=="Update")replacement=AccessTools.Method(typeof(Trace),nameof(View));
     if(owner==typeof(IFixedUpdateableSceneObject)&&f.Name=="FixedUpdate")replacement=AccessTools.Method(typeof(Trace),nameof(Fixed));
     if(f.Name=="Invoke"&&owner==typeof(Action))replacement=AccessTools.Method(typeof(Trace),nameof(Run));
     if(f.Name=="Invoke"&&owner==typeof(Action<object>))replacement=AccessTools.Method(typeof(Trace),nameof(RunData));
     if(f.Name=="Sort"&&owner.IsGenericType&&owner.GetGenericTypeDefinition()==typeof(List<>)&&f.GetParameters().Length==0)
        replacement=AccessTools.Method(typeof(Trace),nameof(Sort)).MakeGenericMethod(owner.GetGenericArguments());
     if(replacement==null)continue;
     if(!replacement.GetParameters().Select(x=>x.ParameterType).SequenceEqual(new[]{owner}.Concat(f.GetParameters().Select(x=>x.ParameterType))))throw new InvalidOperationException(f.Name);
     ci.opcode=OpCodes.Call;ci.operand=replacement;edits++;
   }
   if(edits!=(__originalMethod.Name=="ExecuteQueued"?4:1))throw new InvalidOperationException(__originalMethod.Name+" edits="+edits);
   return code;
 }
 internal static string Install(Harmony h,Assembly game){
   try{
     fixedId=(int)game.GetType("Cosmoteer.FixedUpdateBuckets")!.GetField("SpaceCrew",(BindingFlags)56)!.GetRawConstantValue()!;
     viewId=(int)game.GetType("Cosmoteer.UpdateBuckets")!.GetField("ViewController",(BindingFlags)56)!.GetRawConstantValue()!;
     void Add(string type,string names,string key){
       foreach(var name in names.Split(' '))Hook(h,game.GetType("Cosmoteer."+type,true)!,name,key+"."+name);
     }
     Add("Simulation.Cameras.ViewController","Update","Camera");
     Add("Simulation.Cameras.BaseViewController","Update TrackFocusTargets TrackTargetRotation TrackTargetZoom","BaseCamera");
     Add("Simulation.Cameras.AutoTrackingFrameOfReference","Update UpdateTrackedShips UpdateLocVel","AutoFrame");
     Add("Crew.SimCrewManager","FixedUpdateSpaceCrew UpdateCrewJobs","Crew");
     Add("Nebulas.SimNebulasManager","RefreshCrewNebulaType","Nebula");
     Add("Simulation.SimRoot","ExecuteQueued","Queue");
     Add("Ships.Crew.Jobs.ResourceTransferJob","OnCrewArrived PickupResources DeliverResources RefreshAnticipated","Transfer");
     Add("Ships.Crew.Jobs.ConstructPartJob","OnCrewArrived GetOrCreatePart","Build");
     Add("Ships.Parts.Construction.PartConstructionTracker","DoConstruction CheckCompleted RenewConstructionProgressEffects","Build");
     Add("Ships.Parts.Part","AddDamageAndSalvage","Build");
     foreach(var m in new[]{AccessTools.DeclaredMethod(game.GetType("Cosmoteer.Ships.Parts.PartsManager+UpdateCallbacks",true)!,"Update"),AccessTools.DeclaredMethod(typeof(SceneRoot),"UpdateForBucket"),AccessTools.DeclaredMethod(typeof(SceneRoot),"FixedUpdateForBucket"),AccessTools.DeclaredMethod(typeof(SimRoot),"ExecuteQueued")}){
       h.Patch(m,transpiler:new HarmonyMethod(typeof(Trace),nameof(Rewrite)));hooks++;
     }
     enabled=true;return $"trace active hooks={hooks} fixed={fixedId} view={viewId}";
   }catch(Exception e){return "trace failed "+e;}
 }
 internal static void Report(StringBuilder b){
   b.AppendLine("trace,phase,scope,calls,total_ms,self_ms,threadBytes,selfBytes,gcOverlap");
   foreach(var (k,m) in meters){
     lock(m){
       if(m.calls==0)continue;
       b.AppendLine(FormattableString.Invariant($"trace,{(k.Item1==1?"SpaceCrew":"View")},{k.Item2.Replace(",","_")},{m.calls},{1000d*m.total/Stopwatch.Frequency:F4},{1000d*m.self/Stopwatch.Frequency:F4},{m.bytes},{m.own},{m.gc}"));
       m.calls=m.total=m.self=m.bytes=m.own=m.gc=0;
     }
   }
 }
}
